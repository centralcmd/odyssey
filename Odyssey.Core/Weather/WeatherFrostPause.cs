using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Odyssey.Dtos.Weather;
using Odyssey.Context;
using Odyssey.Dtos.Journal;

namespace Odyssey.Core.Weather;

/// <summary>
/// The instance-wide Frost pause (issue #724 §3 item 5): Frost limits per client id, not per point, so a <c>429</c> or
/// <c>Retry-After</c> from any Frost call holds every Frost call until it ends.
/// </summary>
/// <remarks>
/// Unlike the per-process <see cref="WeatherFeedProviderState"/>, the pause is persisted, so it holds across worker
/// replicas and across the daily and hourly steps; and its default is 15 minutes, because Frost names its own
/// <c>Retry-After</c> on a <c>429</c>. A hostile or broken header can stall fetching for at most a day.
/// </remarks>
public interface IWeatherFrostPause
{
    /// <summary>Raises the pause to now + the clamped wait; never shortens an active one. Saves on its own context.</summary>
    Task RaiseAsync(TimeSpan? retryAfter, DateTime nowUtc, CancellationToken cancellationToken);
}

public sealed class WeatherFrostPause(IServiceScopeFactory scopes) : IWeatherFrostPause
{
    public const string Provider = "frost";

    /// <summary>A missing, zero or negative <c>Retry-After</c>.</summary>
    public static readonly TimeSpan DefaultPause = TimeSpan.FromMinutes(15);

    /// <summary>The longest pause any header can ask for.</summary>
    public static readonly TimeSpan MaxPause = WeatherFeedProviderState.MaxPause;

    /// <summary>The pause a <c>Retry-After</c> asks for, clamped to <c>(0, 24 h]</c>.</summary>
    public static TimeSpan Clamp(TimeSpan? retryAfter) =>
        retryAfter is { } wait && wait > TimeSpan.Zero ? (wait > MaxPause ? MaxPause : wait) : DefaultPause;

    /// <summary>When the Frost pause ends, or null when none holds at <paramref name="nowUtc"/>.</summary>
    public static async Task<DateTime?> UntilAsync(OdysseyContext context, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var until = await context.WeatherProviderPauses.AsNoTracking()
            .Where(p => p.Provider == Provider)
            .Select(p => (DateTime?)p.PausedUntilUtc)
            .FirstOrDefaultAsync(cancellationToken);
        return until > nowUtc ? until : null;
    }

    public async Task RaiseAsync(TimeSpan? retryAfter, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var until = nowUtc + Clamp(retryAfter);

        // Its own scope, like the station catalogue: the caller's tracker holds a claimed schedule and staged rows,
        // and the pause must be stored whether or not that call's fenced save later goes through.
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        if (context.Database.IsRelational())
        {
            // One statement, so two first inserts racing both succeed, and GREATEST keeps it monotonic.
            await context.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO `WeatherProviderPauses` (`Provider`, `PausedUntilUtc`, `Reason`)
                VALUES ({Provider}, {until}, {(int)WeatherFetchFailureKind.RateLimited})
                ON DUPLICATE KEY UPDATE `PausedUntilUtc` = GREATEST(`PausedUntilUtc`, VALUES(`PausedUntilUtc`))
                """,
                cancellationToken);
            return;
        }

        for (var attempt = 0; ; attempt++)
        {
            var row = await context.WeatherProviderPauses.FirstOrDefaultAsync(p => p.Provider == Provider, cancellationToken);
            if (row is null)
            {
                context.WeatherProviderPauses.Add(new WeatherProviderPause
                {
                    Provider = Provider,
                    PausedUntilUtc = until,
                    Reason = WeatherFetchFailureKind.RateLimited,
                });
            }
            else if (row.PausedUntilUtc < until)
            {
                row.PausedUntilUtc = until;
            }

            try
            {
                await context.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateException) when (attempt == 0)
            {
                context.ChangeTracker.Clear();
            }
        }
    }
}
