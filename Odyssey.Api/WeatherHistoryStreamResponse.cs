using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using Odyssey.Dtos.Weather;
using Odyssey.Core.Weather;
using Odyssey.Dtos.Journal;

namespace Odyssey.Api;

/// <summary>
/// The streamed <c>resolution=Hour</c> body of <c>GET /api/weather/history</c> (issue #724 §3.3): the same JSON as
/// <see cref="WeatherHistoryResponse"/>, which stays the shared contract, but with <c>periods</c> written first and
/// produced as it is serialized. <c>status</c> follows it, because it depends on whether any period came out.
/// Server-only: the typed client reads the body as <see cref="WeatherHistoryResponse"/>.
/// </summary>
public sealed class WeatherHistoryStreamResponse(WeatherHourlyHistoryRead read, ILogger logger)
{
    private bool anyPeriod;

    [JsonPropertyOrder(-1)]
    public IAsyncEnumerable<WeatherHistoryPeriod> Periods => Stream(CancellationToken.None);

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherPointRef? Point => read.Envelope.Point;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WeatherResolvedFrom? ResolvedFrom => read.Envelope.ResolvedFrom;

    public WeatherStatus Status => read.StatusAfter(anyPeriod);

    public WeatherHistoryResolution Resolution => read.Envelope.Resolution;

    public DateOnly From => read.Envelope.From;

    public DateOnly To => read.Envelope.To;

    public WeatherHistoryBasis AirQualityBasis => read.Envelope.AirQualityBasis;

    public WeatherHistoryBounds? History => read.Envelope.History;

    private async IAsyncEnumerable<WeatherHistoryPeriod> Stream([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var periods = read.Periods.GetAsyncEnumerator(cancellationToken);
        while (true)
        {
            WeatherHistoryPeriod period;
            try
            {
                if (!await periods.MoveNextAsync())
                {
                    yield break;
                }

                period = periods.Current;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Past the first byte a failure can only end the connection: the client sees a truncated 200 and
                // treats the parse error as a failed read (issue #724 §3.3 step 5).
                logger.LogError(ex, "The hourly weather history stream for point {WeatherPointId} failed after the first byte.",
                    read.Envelope.Point?.WeatherPointId);
                throw;
            }

            anyPeriod = true;
            yield return period;
        }
    }
}
