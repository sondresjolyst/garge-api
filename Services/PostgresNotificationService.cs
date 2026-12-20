using garge_api.Hubs;
using garge_api.Models;
using garge_api.Models.Sensor;
using garge_api.Models.Switch;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using Npgsql;

namespace garge_api.Services
{
    public class PostgresNotificationService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<PostgresNotificationService> _logger;
        private readonly string _connectionString;
        private readonly CoalescingDispatcher _dispatcher;
        private readonly IDeviceOwnershipService _ownership;
        private readonly BatteryHealthAnalyzerService _batteryAnalyzer;

        public PostgresNotificationService(
            IServiceScopeFactory scopeFactory,
            ILogger<PostgresNotificationService> logger,
            IConfiguration configuration,
            CoalescingDispatcher dispatcher,
            IDeviceOwnershipService ownership,
            BatteryHealthAnalyzerService batteryAnalyzer)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
            _connectionString = configuration.GetConnectionString("DefaultConnection")
                                ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
            _dispatcher = dispatcher;
            _ownership = ownership;
            _batteryAnalyzer = batteryAnalyzer;
            _logger.LogWarning("PostgresNotificationService initialized");
        }

        private static readonly TimeSpan FirstRetryDelay = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);

        /// <summary>Waits between reconnect attempts. Tests replace it to skip the wait.</summary>
        internal Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

        /// <summary>The wait before the next attempt: doubled each time, at most 30 seconds.</summary>
        internal static TimeSpan NextRetryDelay(TimeSpan previous) =>
            previous <= TimeSpan.Zero ? FirstRetryDelay : TimeSpan.FromTicks(Math.Min(previous.Ticks * 2, MaxRetryDelay.Ticks));

        // A lost connection, such as after a database restart, is opened again and LISTEN is sent again.
        // Notifications sent while it was down are not delivered.
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var delay = TimeSpan.Zero;
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await ListenAsync(() => delay = TimeSpan.Zero, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    delay = NextRetryDelay(delay);
                    _logger.LogWarning(ex, "Lost the database notification connection, connecting again in {Delay}", delay);
                    // The database most likely dropped every connection, such as on a restart. Pooled ones
                    // would fail once each on their next use, which is the first notification handled.
                    NpgsqlConnection.ClearAllPools();
                    try
                    {
                        await Delay(delay, stoppingToken);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }
        }

        /// <summary>Opens a connection, listens and waits for notifications until the connection fails.</summary>
        internal virtual async Task ListenAsync(Action connected, CancellationToken stoppingToken)
        {
            // Keepalive notices a connection that died without being closed, so the wait does not hang.
            var builder = new NpgsqlConnectionStringBuilder(_connectionString) { KeepAlive = 30 };
            await using var connection = new NpgsqlConnection(builder.ConnectionString);
            await connection.OpenAsync(stoppingToken);

            connection.Notification += async (sender, args) =>
            {
                try
                {
                    if (args.Channel == "switchdata_channel")
                    {
                        await HandleSwitchNotificationAsync(args.Payload, stoppingToken);
                    }
                    else if (args.Channel == "sensordata_channel")
                    {
                        await HandleSensorNotificationAsync(args.Payload, stoppingToken);
                    }
                    else
                    {
                        _logger.LogDebug("Ignoring notification on unknown channel {Channel}", args.Channel);
                    }
                }
                catch (JsonException ex)
                {
                    _logger.LogWarning(ex, "Failed to deserialize notification payload from {Channel}", args.Channel);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Error processing notification from {Channel}", args.Channel);
                }
            };

            await using (var command = new NpgsqlCommand("LISTEN switchdata_channel; LISTEN sensordata_channel;", connection))
            {
                await command.ExecuteNonQueryAsync(stoppingToken);
            }
            _logger.LogInformation("Listening for database notifications");
            connected();

            while (!stoppingToken.IsCancellationRequested)
            {
                await connection.WaitAsync(stoppingToken);
            }
        }

        private async Task HandleSwitchNotificationAsync(string payload, CancellationToken ct)
        {
            var switchData = JsonConvert.DeserializeObject<SwitchData>(payload);
            if (switchData == null)
            {
                _logger.LogWarning("Deserialized SwitchData is null.");
                return;
            }

            _logger.LogDebug("Notification received for switch {SwitchId}", switchData.SwitchId);

            // Project to a wire-safe DTO. Never let EF entities (with RegistrationCode etc.) reach the hub.
            SwitchSummaryDto? summary = null;
            using (var scope = _scopeFactory.CreateScope())
            {
                var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                summary = await context.Switches
                    .AsNoTracking()
                    .Where(s => s.Id == switchData.SwitchId)
                    .Select(s => new SwitchSummaryDto(s.Id, s.Name, s.Type))
                    .FirstOrDefaultAsync(ct);
            }

            if (summary == null)
            {
                _logger.LogWarning("Switch with ID {SwitchId} not found.", switchData.SwitchId);
            }

            var evt = new SwitchEventDto(switchData.Id, switchData.SwitchId, switchData.Value, switchData.Timestamp, summary);

            // Fan out to bridges (e.g., garge-operator publishes MQTT /set) and to each owning user.
            _dispatcher.EnqueueSwitchForBridges(evt);

            var owners = await _ownership.ListSwitchOwnersAsync(switchData.SwitchId, ct);
            foreach (var userId in owners)
            {
                _dispatcher.EnqueueSwitchForUser(userId, evt);
            }
        }

        internal async Task HandleSensorNotificationAsync(string payload, CancellationToken ct)
        {
            var sensorData = JsonConvert.DeserializeObject<SensorData>(payload);
            if (sensorData == null)
            {
                _logger.LogWarning("Deserialized SensorData is null.");
                return;
            }

            _logger.LogDebug("Notification received for sensor {SensorId}", sensorData.SensorId);

            SensorSummaryDto? summary = null;
            using (var scope = _scopeFactory.CreateScope())
            {
                var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                summary = await context.Sensors
                    .AsNoTracking()
                    .Where(s => s.Id == sensorData.SensorId)
                    .Select(s => new SensorSummaryDto(s.Id, s.Name, s.Type))
                    .FirstOrDefaultAsync(ct);
            }

            if (summary == null)
            {
                _logger.LogWarning("Sensor with ID {SensorId} not found.", sensorData.SensorId);
            }

            var evt = new SensorEventDto(sensorData.Id, sensorData.SensorId, sensorData.Value, sensorData.Timestamp, summary);

            // A sensor that is off for a user sends them no live readings, as its stored readings are hidden too.
            var readers = await _ownership.ListSensorLiveReadersAsync(sensorData.SensorId, ct);
            foreach (var userId in readers)
            {
                _dispatcher.EnqueueSensorForUser(userId, evt);
            }

            // Voltage sensors get re-analyzed on new readings, throttled per
            // sensor. The analyzer self-filters by sensor type, so calling it
            // for all sensors is cheap.
            try
            {
                await _batteryAnalyzer.AnalyzeSensorForReadingAsync(sensorData.SensorId, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Battery health analyzer failed for sensor {SensorId}", sensorData.SensorId);
            }
        }
    }
}
