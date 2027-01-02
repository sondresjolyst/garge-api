using garge_api.Models;
using garge_api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text;
using Xunit;

namespace garge_api.Tests;

public class ElectricityPriceFetchServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ServiceProvider InMemoryServices()
    {
        var databaseName = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase(databaseName));
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task StartupFetch_RetriesAfterTheDatabaseFails()
    {
        await using var provider = InMemoryServices();
        var handler = new NordPoolHandler();
        var logger = new RecordingLogger<ElectricityPriceFetchService>();
        var service = new ElectricityPriceFetchService(new FailingOnceScopeFactory(provider.GetRequiredService<IServiceScopeFactory>()),
            handler.Clients(), logger, NullLoggerFactory.Instance) { RetryDelay = TimeSpan.FromMilliseconds(10) };

        await service.StartAsync(Ct);
        await WaitUntilAsync(service, logger, provider, db => db.StoredElectricityPrices.CountAsync(p => p.Resolution == "HOURLY", Ct),
            NordPoolHandler.HoursPerDay * 5 * 2);

        Assert.Contains(logger.Errors, e => e.Contains("database down"));
        await service.StopAsync(Ct);
        Assert.True(service.ExecuteTask!.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task StartupFetch_RetriesAfterNordPoolFails()
    {
        await using var provider = InMemoryServices();
        var handler = new NordPoolHandler { AggregateFailures = 1 };
        var logger = new RecordingLogger<ElectricityPriceFetchService>();
        var service = new ElectricityPriceFetchService(provider.GetRequiredService<IServiceScopeFactory>(),
            handler.Clients(), logger, NullLoggerFactory.Instance) { RetryDelay = TimeSpan.FromMilliseconds(10) };

        await service.StartAsync(Ct);
        var years = new[] { DateTime.UtcNow.Year - 1, DateTime.UtcNow.Year };
        await WaitUntilAsync(service, logger, provider, async db => (await db.StoredElectricityPrices
            .Where(p => p.Resolution != "HOURLY")
            .Select(p => new { p.Resolution, p.DeliveryStart.Year })
            .Distinct()
            .ToListAsync(Ct)).Count(p => years.Contains(p.Year)), 4);

        Assert.Contains(logger.Errors, e => e.Contains("503"));
        await service.StopAsync(Ct);
    }

    [Fact]
    public async Task StartupFetch_StoresHourlyPricesWhileTheAveragesFail()
    {
        await using var provider = InMemoryServices();
        var handler = new NordPoolHandler { AggregateFailures = int.MaxValue };
        var logger = new RecordingLogger<ElectricityPriceFetchService>();
        var service = new ElectricityPriceFetchService(provider.GetRequiredService<IServiceScopeFactory>(),
            handler.Clients(), logger, NullLoggerFactory.Instance) { RetryDelay = TimeSpan.FromMilliseconds(10) };

        await service.StartAsync(Ct);
        await WaitUntilAsync(service, logger, provider, db => db.StoredElectricityPrices.CountAsync(p => p.Resolution == "HOURLY", Ct),
            NordPoolHandler.HoursPerDay * 5 * 2);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!logger.Infos.Any(i => i.Contains("next hourly fetch at")))
        {
            Assert.True(DateTime.UtcNow < deadline, "The hourly prices never waited for the daily refresh.");
            await Task.Delay(20, Ct);
        }

        Assert.False(service.ExecuteTask!.IsCompleted);
        var errors = logger.Errors.Count;
        await service.StopAsync(Ct);
        Assert.True(service.ExecuteTask.IsCompletedSuccessfully);
        Assert.Equal(errors, logger.Errors.Count);
    }

    [Fact]
    public async Task HourlyRefresh_IsNotDoneUntilTomorrowsPricesAreStored()
    {
        await using var provider = InMemoryServices();
        var handler = new NordPoolHandler { Published = d => d <= DateTime.UtcNow.Date, AggregateFailures = int.MaxValue };
        var service = new ElectricityPriceFetchService(provider.GetRequiredService<IServiceScopeFactory>(),
            handler.Clients(), NullLogger<ElectricityPriceFetchService>.Instance, NullLoggerFactory.Instance);

        Assert.False(await service.FetchHourlyRefreshAsync(Ct));

        handler.Published = _ => true;
        Assert.True(await service.FetchHourlyRefreshAsync(Ct));
        var requests = handler.HourlyRequests;

        Assert.True(await service.FetchHourlyRefreshAsync(Ct));
        Assert.Equal(requests, handler.HourlyRequests);
    }

    [Fact]
    public async Task AveragesRefresh_RunsWhenTomorrowsHourlyPricesAreStored()
    {
        await using var provider = InMemoryServices();
        var handler = new NordPoolHandler();
        var service = new ElectricityPriceFetchService(provider.GetRequiredService<IServiceScopeFactory>(),
            handler.Clients(), NullLogger<ElectricityPriceFetchService>.Instance, NullLoggerFactory.Instance);
        Assert.True(await service.FetchHourlyRefreshAsync(Ct));
        Assert.True(await service.AveragesRefresh()(Ct));

        handler.AverageValue = 900;
        Assert.True(await service.AveragesRefresh()(Ct));

        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var averages = await db.StoredElectricityPrices.Where(p => p.Resolution != "HOURLY").ToListAsync(Ct);
        Assert.NotEmpty(averages);
        Assert.All(averages, p => Assert.Equal(0.9, p.Value));
    }

    [Fact]
    public async Task AveragesRefresh_RetriesOnlyTheAveragesThatFailed()
    {
        await using var provider = InMemoryServices();
        var handler = new NordPoolHandler { AggregateFailures = 1 };
        var logger = new RecordingLogger<ElectricityPriceFetchService>();
        var service = new ElectricityPriceFetchService(provider.GetRequiredService<IServiceScopeFactory>(),
            handler.Clients(), logger, NullLoggerFactory.Instance);
        var refresh = service.AveragesRefresh();

        Assert.False(await refresh(Ct));
        Assert.Contains(logger.Errors, e => e.Contains("DAILY averages") && e.Contains("503"));
        var requests = handler.AggregateRequests;

        Assert.True(await refresh(Ct));
        Assert.Equal(requests + 1, handler.AggregateRequests);
    }

    private static async Task WaitUntilAsync(ElectricityPriceFetchService service, RecordingLogger<ElectricityPriceFetchService> logger,
        ServiceProvider provider, Func<ApplicationDbContext, Task<int>> count, int expected)
    {
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (await count(db) < expected)
        {
            Assert.False(service.ExecuteTask!.IsCompleted, "The service stopped after the failed fetch.");
            Assert.True(DateTime.UtcNow < deadline, "The prices were never stored. " + string.Join(Environment.NewLine, logger.Errors));
            await Task.Delay(20, Ct);
        }
    }

    private sealed class FailingOnceScopeFactory(IServiceScopeFactory inner) : IServiceScopeFactory
    {
        private int _calls;

        public IServiceScope CreateScope() =>
            Interlocked.Increment(ref _calls) == 1 ? throw new InvalidOperationException("database down") : inner.CreateScope();
    }
}

// NordPool with prices for the days it has published and averages for every year.
internal sealed class NordPoolHandler : HttpMessageHandler
{
    public const int HoursPerDay = 4;
    private const string PerArea = """{"NO1":500,"NO2":510,"NO3":520,"NO4":530,"NO5":540}""";
    private int _hourlyRequests;
    private int _aggregateRequests;
    private int _aggregateFailures;

    public Func<DateTime, bool> Published { get; set; } = _ => true;
    public int AggregateFailures { init => _aggregateFailures = value; }
    public int AverageValue { get; set; } = 500;
    public int HourlyRequests => _hourlyRequests;
    public int AggregateRequests => _aggregateRequests;

    public IHttpClientFactory Clients()
    {
        var clients = new Mock<IHttpClientFactory>();
        clients.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(this, disposeHandler: false));
        return clients.Object;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
        if (query["date"] is { } date)
        {
            Interlocked.Increment(ref _hourlyRequests);
            var day = DateTime.SpecifyKind(DateTime.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture), DateTimeKind.Utc);
            if (!Published(day))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            var entries = Enumerable.Range(0, HoursPerDay).Select(h =>
                $$$"""{"deliveryStart":"{{{day.AddHours(h):yyyy-MM-ddTHH:mm:ssZ}}}","deliveryEnd":"{{{day.AddHours(h + 1):yyyy-MM-ddTHH:mm:ssZ}}}","entryPerArea":{{{PerArea}}}}""");
            return Json($$"""{"currency":"NOK","multiAreaEntries":[{{string.Join(",", entries)}}],"updatedAt":"{{day:yyyy-MM-ddTHH:mm:ssZ}}"}""");
        }

        Interlocked.Increment(ref _aggregateRequests);
        if (Interlocked.Decrement(ref _aggregateFailures) >= 0)
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var year = int.Parse(query["year"]!, CultureInfo.InvariantCulture);
        var today = DateTime.UtcNow.Date;
        var days = new[] { new DateTime(year, 1, 1), today, today.AddDays(1) }.Where(d => d.Year == year && Published(d)).Distinct();
        var months = new[] { new DateTime(year, 1, 1), new DateTime(today.Year, today.Month, 1) }.Where(d => d.Year == year).Distinct();
        var perArea = $$"""{"NO1":{{AverageValue}},"NO2":{{AverageValue}},"NO3":{{AverageValue}},"NO4":{{AverageValue}},"NO5":{{AverageValue}}}""";
        string Aggregate(DateTime d) => $$"""{"deliveryStart":"{{d:yyyy-MM-dd}}","deliveryEnd":"{{d:yyyy-MM-dd}}","averagePerArea":{{perArea}}}""";
        return Json($$"""{"currency":"NOK","multiAreaDailyAggregates":[{{string.Join(",", days.Select(Aggregate))}}],"multiAreaMonthlyAggregates":[{{string.Join(",", months.Select(Aggregate))}}],"updatedAt":"{{today:yyyy-MM-ddTHH:mm:ssZ}}"}""");
    }

    private static Task<HttpResponseMessage> Json(string json) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
}

internal sealed class RecordingLogger<T> : ILogger<T>
{
    public ConcurrentQueue<string> Errors { get; } = new();
    public ConcurrentQueue<string> Infos { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (logLevel >= LogLevel.Error)
            Errors.Enqueue($"{formatter(state, exception)} {exception?.GetBaseException().Message}");
        else if (logLevel == LogLevel.Information)
            Infos.Enqueue(formatter(state, exception));
    }
}
