using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Odyssey.Dtos.Weather;
using Odyssey.Api;
using Odyssey.Core.Weather;
using Odyssey.Dtos.Journal;
using Xunit;

namespace Odyssey.Api.Tests;

/// <summary>
/// The streamed <c>Hour</c> body past its first byte (issue #724 §3.3 step 5): a failure can only truncate the body
/// and is logged; a client that goes away stops the read without an error log.
/// </summary>
public class WeatherHistoryStreamResponseTests
{
    // A tiny buffer flushes each period as it is written, as the response body does once it outgrows its buffer.
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { DefaultBufferSize = 16 };

    [Fact]
    public async Task A_failure_after_the_first_period_truncates_the_body_and_logs_an_error()
    {
        var logger = new ListLogger();
        var response = new WeatherHistoryStreamResponse(Read(OneThenFail()), logger);
        using var body = new MemoryStream();

        await Assert.ThrowsAsync<InvalidOperationException>(() => JsonSerializer.SerializeAsync(body, response, Web));

        var text = Encoding.UTF8.GetString(body.ToArray());
        Assert.StartsWith("{\"periods\":[{", text, StringComparison.Ordinal);
        // Not a complete document: the client's parse fails, so a truncated 200 reads as a failed read.
        Assert.ThrowsAny<JsonException>(() => JsonDocument.Parse(text));
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.IsType<InvalidOperationException>(entry.Exception);
    }

    [Fact]
    public async Task A_cancelled_request_stops_the_read_and_logs_nothing()
    {
        var logger = new ListLogger();
        var pulled = 0;
        using var aborted = new CancellationTokenSource();
        var response = new WeatherHistoryStreamResponse(Read(Endless(() => pulled++, aborted)), logger);
        using var body = new MemoryStream();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => JsonSerializer.SerializeAsync(body, response, Web, aborted.Token));

        // The serializer's token reaches the reader: it stops at the period that saw the abort.
        Assert.Equal(3, pulled);
        Assert.Empty(logger.Entries);
    }

    private static WeatherHourlyHistoryRead Read(IAsyncEnumerable<WeatherHistoryPeriod> periods) => new()
    {
        Envelope = new WeatherHistoryResponse
        {
            Status = WeatherStatus.NoData,
            Resolution = WeatherHistoryResolution.Hour,
            From = new DateOnly(2026, 11, 9),
            To = new DateOnly(2026, 11, 9),
        },
        Periods = periods,
    };

    private static WeatherHistoryPeriod Period(int hour) => new()
    {
        Start = new DateOnly(2026, 11, 9),
        End = new DateOnly(2026, 11, 9),
        At = new DateTimeOffset(2026, 11, 9, hour, 0, 0, TimeSpan.FromHours(1)),
        ObservedHours = 1,
        MeanTempC = 4.2m,
    };

    private static async IAsyncEnumerable<WeatherHistoryPeriod> OneThenFail()
    {
        await Task.Yield();
        yield return Period(0);
        throw new InvalidOperationException("reader failed");
    }

    private static async IAsyncEnumerable<WeatherHistoryPeriod> Endless(Action pulledOne, CancellationTokenSource abort,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        for (var hour = 0; ; hour++)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            pulledOne();
            if (hour == 2)
            {
                abort.Cancel();
            }

            yield return Period(hour % 24);
        }
    }

    private sealed class ListLogger : ILogger
    {
        public List<(LogLevel Level, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, exception));
    }
}
