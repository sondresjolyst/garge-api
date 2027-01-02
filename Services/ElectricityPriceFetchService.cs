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

        internal TimeSpan RetryDelay { get; init; } = TimeSpan.FromMinutes(1);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                await FetchUntilDoneAsync(FetchAllOnStartupAsync, stoppingToken);

                while (!stoppingToken.IsCancellationRequested)
                {
                    var now = DateTime.UtcNow;
                    var next14 = new DateTime(now.Year, now.Month, now.Day, 14, 0, 0, DateTimeKind.Utc);
                    if (now >= next14)
                        next14 = next14.AddDays(1);

                    _logger.LogInformation("ElectricityPriceFetchService: next fetch at {Next14} UTC", next14);

                    await Task.Delay(next14 - now, stoppingToken);
                    await FetchUntilDoneAsync(FetchDailyRefreshAsync, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        }

        private async Task FetchUntilDoneAsync(Func<CancellationToken, Task<bool>> fetch, CancellationToken stoppingToken)
        {
            while (true)
            {
                try
                {
                    await fetch(stoppingToken);
                    return;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "ElectricityPriceFetchService: fetch failed, retrying in {RetryDelay}", RetryDelay);
                }
                await Task.Delay(RetryDelay, stoppingToken);
            }
        }

        /// <summary>Fetches the prices the database lacks, unless another instance is fetching. Returns whether it ran.</summary>
        internal async Task<bool> FetchAllOnStartupAsync(CancellationToken stoppingToken)
        {
            var now = DateTime.UtcNow;
            var prevYear = now.Year - 1;
            var currYear = now.Year;

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await using var held = await JobLock.TryTakeAsync(db, JobLock.ElectricityPriceFetchKey, _logger, stoppingToken);
            if (held == null)
            {
                _logger.LogInformation("ElectricityPriceFetchService: startup fetch skipped, another instance is fetching");
                return false;
            }

            var tasks = new List<Task>
            {
                // HOURLY: always refresh — intraday prices update throughout the day
                FetchAndStoreAsync("HOURLY", now, stoppingToken),
                FetchAndStoreAsync("HOURLY", now.AddDays(1), stoppingToken),
            };

            if (!await HasDataForYearAsync(db, "DAILY", prevYear, stoppingToken))
                tasks.Add(FetchAndStoreAsync("DAILY", new DateTime(prevYear, 12, 31, 0, 0, 0, DateTimeKind.Utc), stoppingToken));
            else
                _logger.LogInformation("ElectricityPriceFetchService: skipping DAILY {Year} — already in DB", prevYear);

            if (!await HasTodaysDailyAsync(db, stoppingToken))
                tasks.Add(FetchAndStoreAsync("DAILY", new DateTime(currYear, 12, 31, 0, 0, 0, DateTimeKind.Utc), stoppingToken));
            else
                _logger.LogInformation("ElectricityPriceFetchService: skipping DAILY {Year} — already in DB", currYear);

            if (!await HasDataForYearAsync(db, "MONTHLY", prevYear, stoppingToken))
                tasks.Add(FetchAndStoreAsync("MONTHLY", new DateTime(prevYear, 12, 31, 0, 0, 0, DateTimeKind.Utc), stoppingToken));
            else
                _logger.LogInformation("ElectricityPriceFetchService: skipping MONTHLY {Year} — already in DB", prevYear);

            if (!await HasThisMonthMonthlyAsync(db, stoppingToken))
                tasks.Add(FetchAndStoreAsync("MONTHLY", new DateTime(currYear, 12, 31, 0, 0, 0, DateTimeKind.Utc), stoppingToken));
            else
                _logger.LogInformation("ElectricityPriceFetchService: skipping MONTHLY {Year} — already in DB", currYear);

            await Task.WhenAll(tasks);
            return true;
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

        /// <summary>Refreshes this year's prices, unless another instance is fetching. Returns whether it ran.</summary>
        internal async Task<bool> FetchDailyRefreshAsync(CancellationToken stoppingToken)
        {
            var now = DateTime.UtcNow;
            var currYear = now.Year;

            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await using var held = await JobLock.TryTakeAsync(db, JobLock.ElectricityPriceFetchKey, _logger, stoppingToken);
            if (held == null)
            {
                _logger.LogInformation("ElectricityPriceFetchService: daily refresh skipped, another instance is fetching");
                return false;
            }

            // HOURLY: today (refreshes any slots published after startup) + next day
            await FetchAndStoreAsync("HOURLY", now, stoppingToken);
            await FetchAndStoreAsync("HOURLY", now.AddDays(1), stoppingToken);
            // DAILY + MONTHLY: refresh current year
            await FetchAndStoreAsync("DAILY", new DateTime(currYear, 12, 31, 0, 0, 0, DateTimeKind.Utc), stoppingToken);
            await FetchAndStoreAsync("MONTHLY", new DateTime(currYear, 12, 31, 0, 0, 0, DateTimeKind.Utc), stoppingToken);
            return true;
        }

        private async Task FetchAndStoreAsync(string resolution, DateTime date, CancellationToken stoppingToken)
        {
            _logger.LogInformation("ElectricityPriceFetchService: fetching {Resolution} prices for {Date:yyyy-MM-dd}", resolution, date);
            try
            {
                var httpClient = _httpClientFactory.CreateClient();
                // Use real logger so NordPool parse warnings (e.g. missing JSON keys) are visible.
                var nordPoolService = new NordPoolService(httpClient, _loggerFactory.CreateLogger<NordPoolService>());

                var priceResponse = await nordPoolService.FetchPricesAsync(resolution, date, Areas.ToList(), "NOK");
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
            catch (Exception ex)
            {
                _logger.LogError(ex, "ElectricityPriceFetchService: error fetching {Resolution} prices for {Date:yyyy-MM-dd}", resolution, date);
            }
        }
    }
}
