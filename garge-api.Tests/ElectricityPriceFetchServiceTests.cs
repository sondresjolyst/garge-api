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

    [Fact]
    public async Task StartupFetch_RetriesAfterTheDatabaseFails()
    {
        var databaseName = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase(databaseName));
        await using var provider = services.BuildServiceProvider();
        var handler = new NordPoolHandler(DateTime.UtcNow.Date);
        var httpClients = new Mock<IHttpClientFactory>();
        httpClients.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handler, disposeHandler: false));
        var logger = new RecordingLogger<ElectricityPriceFetchService>();
        var service = new ElectricityPriceFetchService(new FailingOnceScopeFactory(provider.GetRequiredService<IServiceScopeFactory>()),
            httpClients.Object, logger, NullLoggerFactory.Instance) { RetryDelay = TimeSpan.FromMilliseconds(10) };

        await service.StartAsync(Ct);
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (await db.StoredElectricityPrices.CountAsync(Ct) < NordPoolHandler.HoursPerDay * 5)
            {
                Assert.False(service.ExecuteTask!.IsCompleted, "The service stopped after the failed fetch.");
                Assert.True(DateTime.UtcNow < deadline, "The service never fetched again after the failed fetch. " + string.Join(Environment.NewLine, logger.Errors));
                await Task.Delay(20, Ct);
            }
        }

        Assert.Contains(logger.Errors, e => e.Contains("database down"));
        await service.StopAsync(Ct);
        Assert.True(service.ExecuteTask!.IsCompletedSuccessfully);
    }

    private sealed class FailingOnceScopeFactory(IServiceScopeFactory inner) : IServiceScopeFactory
    {
        private int _calls;

        public IServiceScope CreateScope() =>
            Interlocked.Increment(ref _calls) == 1 ? throw new InvalidOperationException("database down") : inner.CreateScope();
    }
}

// NordPool with hourly prices for one day and nothing for the other requests.
internal sealed class NordPoolHandler(DateTime day) : HttpMessageHandler
{
    public const int HoursPerDay = 4;
    private int _requests;

    public int Requests => _requests;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _requests);
        var json = "{}";
        if (request.RequestUri!.Query.Contains("date=" + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)))
        {
            var entries = Enumerable.Range(0, HoursPerDay).Select(h =>
                $$$"""{"deliveryStart":"{{{day.AddHours(h):yyyy-MM-ddTHH:mm:ssZ}}}","deliveryEnd":"{{{day.AddHours(h + 1):yyyy-MM-ddTHH:mm:ssZ}}}","entryPerArea":{"NO1":500,"NO2":510,"NO3":520,"NO4":530,"NO5":540}}""");
            json = $$"""{"currency":"NOK","multiAreaEntries":[{{string.Join(",", entries)}}],"updatedAt":"{{day:yyyy-MM-ddTHH:mm:ssZ}}"}""";
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    }
}

internal sealed class RecordingLogger<T> : ILogger<T>
{
    public ConcurrentQueue<string> Errors { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (logLevel >= LogLevel.Error)
            Errors.Enqueue($"{formatter(state, exception)} {exception?.GetBaseException().Message}");
    }
}
