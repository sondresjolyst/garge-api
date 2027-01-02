using garge_api.Helpers;
using garge_api.Models;
using garge_api.Models.Electricity;
using garge_api.Services;
using Microsoft.EntityFrameworkCore;

namespace garge_api.Services
{
    public class ElectricityPriceFetchService : BackgroundService
    {
        private static readonly string[] Areas = ["NO1", "NO2", "NO3", "NO4", "NO5"];
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<ElectricityPriceFetchService> _logger;
        private readonly ILoggerFactory _loggerFactory;

        public ElectricityPriceFetchService(
            IServiceScopeFactory scopeFactory,
            IHttpClientFactory httpClientFactory,
            ILogger<ElectricityPriceFetchService> logger,
            ILoggerFactory loggerFactory)
        {
            _scopeFactory = scopeFactory;
            _httpClientFactory = httpClientFactory;
            _logger = logger;
            _loggerFactory = loggerFactory;
        }

        internal TimeSpan RetryDelay { get; init; } = TimeSpan.FromMinutes(5);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // Hourly prices and averages come from different Nord Pool endpoints, so one failing never holds back the other.
            try
            {
                await Task.WhenAll(
                    RunDailyAsync("hourly", FetchHourlyOnStartupAsync, () => FetchHourlyRefreshAsync, stoppingToken),
                    RunDailyAsync("averages", FetchAveragesOnStartupAsync, AveragesRefresh, stoppingToken));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        }

        private async Task RunDailyAsync(string name, Func<CancellationToken, Task<bool>> startup,
            Func<Func<CancellationToken, Task<bool>>> refresh, CancellationToken stoppingToken)
        {
            await FetchUntilDoneAsync(startup, stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                var now = DateTime.UtcNow;
                var next14 = new DateTime(now.Year, now.Month, now.Day, 14, 0, 0, DateTimeKind.Utc);
                if (now >= next14)
                    next14 = next14.AddDays(1);

                _logger.LogInformation("ElectricityPriceFetchService: next {Name} fetch at {Next14} UTC", name, next14);

                await Task.Delay(next14 - now, stoppingToken);
                await FetchUntilDoneAsync(refresh(), stoppingToken);
            }
        }

        private async Task FetchUntilDoneAsync(Func<CancellationToken, Task<bool>> fetch, CancellationToken stoppingToken)
        {
            while (true)
            {
                try
                {
                    if (await fetch(stoppingToken))
                        return;
                    _logger.LogInformation("ElectricityPriceFetchService: prices not stored yet, trying again in {RetryDelay}", RetryDelay);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "ElectricityPriceFetchService: fetch failed, retrying in {RetryDelay}", RetryDelay);
                }
                await Task.Delay(RetryDelay, stoppingToken);
            }
        }

        /// <summary>
        /// Fetches today's and tomorrow's hourly prices when they are missing, unless another instance is fetching them.
        /// Returns whether today's are stored.
        /// </summary>
        internal async Task<bool> FetchHourlyOnStartupAsync(CancellationToken stoppingToken)
        {
            var now = DateTime.UtcNow;
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await using var held = await JobLock.TryTakeAsync(db, JobLock.ElectricityPriceFetchKey, _logger, stoppingToken);
            if (held == null)
            {
                _logger.LogInformation("ElectricityPriceFetchService: startup hourly fetch skipped, another instance is fetching");
                return false;
            }

            var days = new List<DateTime>();
            if (!await HasHourlyDayAsync(db, now, stoppingToken))
                days.Add(now);
            // Tomorrow's prices are often not published yet at startup. The daily refresh waits for them.
            if (!await HasHourlyDayAsync(db, now.AddDays(1), stoppingToken))
                days.Add(now.AddDays(1));

            await Task.WhenAll(days.Select(d => FetchAndStoreAsync("HOURLY", d, stoppingToken)));
            return await HasHourlyDayAsync(db, now, stoppingToken);
        }

        /// <summary>
        /// Fetches the daily and monthly averages the database lacks, unless another instance is fetching them. Returns
        /// whether it ran.
        /// </summary>
        internal async Task<bool> FetchAveragesOnStartupAsync(CancellationToken stoppingToken)
        {
            var now = DateTime.UtcNow;
            var prevYear = now.Year - 1;
            var currYear = now.Year;

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await using var held = await JobLock.TryTakeAsync(db, JobLock.ElectricityAveragesFetchKey, _logger, stoppingToken);
            if (held == null)
            {
                _logger.LogInformation("ElectricityPriceFetchService: startup averages fetch skipped, another instance is fetching");
                return false;
            }

            var fetches = new List<(string Resolution, DateTime Date)>();

            if (!await HasDataForYearAsync(db, "DAILY", prevYear, stoppingToken))
                fetches.Add(("DAILY", new DateTime(prevYear, 12, 31, 0, 0, 0, DateTimeKind.Utc)));
            else
                _logger.LogInformation("ElectricityPriceFetchService: skipping DAILY {Year} — already in DB", prevYear);

            if (!await HasTodaysDailyAsync(db, stoppingToken))
                fetches.Add(("DAILY", new DateTime(currYear, 12, 31, 0, 0, 0, DateTimeKind.Utc)));
            else
                _logger.LogInformation("ElectricityPriceFetchService: skipping DAILY {Year} — already in DB", currYear);

            if (!await HasDataForYearAsync(db, "MONTHLY", prevYear, stoppingToken))
                fetches.Add(("MONTHLY", new DateTime(prevYear, 12, 31, 0, 0, 0, DateTimeKind.Utc)));
            else
                _logger.LogInformation("ElectricityPriceFetchService: skipping MONTHLY {Year} — already in DB", prevYear);

            if (!await HasThisMonthMonthlyAsync(db, stoppingToken))
                fetches.Add(("MONTHLY", new DateTime(currYear, 12, 31, 0, 0, 0, DateTimeKind.Utc)));
            else
                _logger.LogInformation("ElectricityPriceFetchService: skipping MONTHLY {Year} — already in DB", currYear);

            await Task.WhenAll(fetches.Select(f => FetchAndStoreAsync(f.Resolution, f.Date, stoppingToken)));
            return true;
        }

        // NordPool's date is the delivery day in Norway, which starts an hour or two before midnight UTC.
        private static Task<bool> HasHourlyDayAsync(ApplicationDbContext db, DateTime date, CancellationToken ct)
        {
            var start = date.Date;
            var end = start.AddHours(20);
            return db.StoredElectricityPrices
                .AnyAsync(p => p.Resolution == "HOURLY" && p.DeliveryStart >= start && p.DeliveryStart < end, ct);
        }

        private static Task<bool> HasDataForYearAsync(ApplicationDbContext db, string resolution, int year, CancellationToken ct)
        {
            var start = new DateTime(year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var end   = new DateTime(year + 1, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            return db.StoredElectricityPrices
                .AnyAsync(p => p.Resolution == resolution && p.DeliveryStart >= start && p.DeliveryStart < end, ct);
        }

        private static Task<bool> HasTodaysDailyAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var todayUtc = DateTime.UtcNow.Date;
            return db.StoredElectricityPrices
                .AnyAsync(p => p.Resolution == "DAILY" && p.DeliveryStart >= todayUtc && p.DeliveryStart < todayUtc.AddDays(1), ct);
        }

        private static Task<bool> HasThisMonthMonthlyAsync(ApplicationDbContext db, CancellationToken ct)
        {
            var now        = DateTime.UtcNow;
            var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
            var nextMonth  = monthStart.AddMonths(1);
            return db.StoredElectricityPrices
                .AnyAsync(p => p.Resolution == "MONTHLY" && p.DeliveryStart >= monthStart && p.DeliveryStart < nextMonth, ct);
        }

        /// <summary>
        /// Stores tomorrow's hourly prices, unless they are stored or another instance is fetching them. Returns whether
        /// tomorrow's are stored.
        /// </summary>
        internal async Task<bool> FetchHourlyRefreshAsync(CancellationToken stoppingToken)
        {
            var now = DateTime.UtcNow;
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await using var held = await JobLock.TryTakeAsync(db, JobLock.ElectricityPriceFetchKey, _logger, stoppingToken);
            if (held == null)
            {
                _logger.LogInformation("ElectricityPriceFetchService: daily hourly refresh skipped, another instance is fetching");
                return false;
            }

            if (await HasHourlyDayAsync(db, now.AddDays(1), stoppingToken))
                return true;

            await FetchAndStoreAsync("HOURLY", now.AddDays(1), stoppingToken);
            if (!await HasHourlyDayAsync(db, now, stoppingToken))
                await FetchAndStoreAsync("HOURLY", now, stoppingToken);
            return await HasHourlyDayAsync(db, now.AddDays(1), stoppingToken);
        }

        /// <summary>
        /// One daily refresh of this year's daily and monthly averages. Each call fetches the averages a failed call left
        /// out, unless another instance is fetching them, and returns whether all are refreshed.
        /// </summary>
        internal Func<CancellationToken, Task<bool>> AveragesRefresh()
        {
            var year = DateTime.UtcNow.Year;
            var pending = new List<string> { "DAILY", "MONTHLY" };
            return async stoppingToken =>
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await using var held = await JobLock.TryTakeAsync(db, JobLock.ElectricityAveragesFetchKey, _logger, stoppingToken);
                if (held == null)
                {
                    _logger.LogInformation("ElectricityPriceFetchService: daily averages refresh skipped, another instance is fetching");
                    return false;
                }

                Exception? failed = null;
                foreach (var resolution in pending.ToList())
                {
                    try
                    {
                        await FetchAndStoreAsync(resolution, new DateTime(year, 12, 31, 0, 0, 0, DateTimeKind.Utc), stoppingToken);
                        pending.Remove(resolution);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                    {
                        failed ??= ex;
                    }
                }
                if (failed != null)
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failed);
                return true;
            };
        }

        private async Task FetchAndStoreAsync(string resolution, DateTime date, CancellationToken stoppingToken)
        {
            _logger.LogInformation("ElectricityPriceFetchService: fetching {Resolution} prices for {Date:yyyy-MM-dd}", resolution, date);
            var httpClient = _httpClientFactory.CreateClient();
            // Use real logger so NordPool parse warnings (e.g. missing JSON keys) are visible.
            var nordPoolService = new NordPoolService(httpClient, _loggerFactory.CreateLogger<NordPoolService>());

            var priceResponse = await nordPoolService.FetchPricesAsync(resolution, date, Areas.ToList(), "NOK", stoppingToken);
            if (priceResponse == null)
            {
                _logger.LogWarning("ElectricityPriceFetchService: no {Resolution} data returned for {Date:yyyy-MM-dd}", resolution, date);
                return;
            }

            if (priceResponse.Areas.Count == 0)
            {
                _logger.LogWarning("ElectricityPriceFetchService: NordPool returned empty areas for {Resolution} on {Date:yyyy-MM-dd} — no entries stored.", resolution, date);
                return;
            }

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var fetchedAt = DateTime.UtcNow;
            var totalStored = 0;

            // Collect all delivery starts from the response so we can bulk-fetch existing rows
            // in a single query per area instead of one query per entry (N+1).
            foreach (var (area, areaPrices) in priceResponse.Areas)
            {
                if (!Areas.Contains(area)) continue;

                if (areaPrices.Values.Count == 0)
                {
                    _logger.LogWarning("ElectricityPriceFetchService: 0 entries for area {Area} {Resolution} on {Date:yyyy-MM-dd}.", area, resolution, date);
                    continue;
                }

                var incomingStarts = areaPrices.Values
                    .Select(e => e.Start)
                    .ToHashSet();

                var existing = await db.StoredElectricityPrices
                    .Where(p => p.Area == area && p.Resolution == resolution && incomingStarts.Contains(p.DeliveryStart))
                    .ToDictionaryAsync(p => p.DeliveryStart, stoppingToken);

                foreach (var entry in areaPrices.Values)
                {
                    var deliveryStart = entry.Start;
                    var deliveryEnd = entry.End;
                    var valueKwh = (double)(entry.Value / 1000m);

                    if (existing.TryGetValue(deliveryStart, out var row))
                    {
                        // Refetches return mostly unchanged prices. Rewriting those rows only leaves dead
                        // tuples behind, so FetchedAt marks when the stored value last changed.
                        if (row.Value != valueKwh)
                        {
                            row.Value = valueKwh;
                            row.FetchedAt = fetchedAt;
                        }
                    }
                    else
                    {
                        db.StoredElectricityPrices.Add(new StoredElectricityPrice
                        {
                            Area = area,
                            Resolution = resolution,
                            DeliveryStart = deliveryStart,
                            DeliveryEnd = deliveryEnd,
                            Value = valueKwh,
                            Currency = priceResponse.Currency,
                            FetchedAt = fetchedAt,
                        });
                    }
                    totalStored++;
                }
            }

            await db.SaveChangesAsync(stoppingToken);
            _logger.LogInformation("ElectricityPriceFetchService: stored {Count} {Resolution} entries for {Date:yyyy-MM-dd}", totalStored, resolution, date);
        }
    }
}
