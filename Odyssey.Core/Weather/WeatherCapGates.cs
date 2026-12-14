using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Odyssey.Context;

namespace Odyssey.Core.Weather;

/// <summary>
/// Serializes a cap check with its write (issue #724 §5): the caller's transaction locks one sentinel row in
/// <c>WeatherCapGates</c> before it counts, so two concurrent switch-ons cannot both pass a cap that only one fits.
/// A row lock, not a named advisory lock: it ends with the transaction however the request ends, and the lock wait is
/// bounded per statement so a stuck holder turns into a <c>503</c>, never a hung request.
/// </summary>
public static class WeatherCapGates
{
    public const string HourlyHistory = "hourly-history";

    /// <summary>Must run inside the caller's transaction. A no-op on the in-memory provider, which has no locks.</summary>
    public static async Task EnterAsync(OdysseyContext context, string gate, CancellationToken cancellationToken)
    {
        if (!context.Database.IsRelational())
        {
            return;
        }

        try
        {
            // The insert waits on a held row too (a duplicate key takes a shared lock), so it is bounded as well.
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"SET STATEMENT innodb_lock_wait_timeout=5 FOR INSERT IGNORE INTO `WeatherCapGates` (`Name`) VALUES ({gate})", cancellationToken);
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"SET STATEMENT innodb_lock_wait_timeout=5 FOR SELECT `Name` FROM `WeatherCapGates` WHERE `Name` = {gate} FOR UPDATE",
                cancellationToken);
        }
        catch (MySqlException ex) when (ex.Number == 1205)
        {
            throw new WeatherCapGateBusyException(ex);
        }
    }

    /// <summary>
    /// The points with hourly history in effect, other than <paramref name="pointId"/>, read under the gate. On MariaDB
    /// a locking read: the transaction's snapshot predates the gate, so a plain read would miss a switch-on that
    /// committed while this one waited. The read scans <c>WeatherPoints</c> (no index serves the predicate) and share-locks
    /// those rows until the transaction ends: the table holds the points an Admin created, and the transaction is one
    /// point save, so only another point write waits, briefly.
    /// </summary>
    public static async Task<int> CountHourlyAsync(OdysseyContext context, Guid? pointId, CancellationToken cancellationToken)
    {
        if (!context.Database.IsRelational())
        {
            return await WeatherHourlyQueue.Effective(context.WeatherPoints.AsNoTracking())
                .CountAsync(p => p.WeatherPointId != pointId, cancellationToken);
        }

        return await context.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS `Value` FROM `WeatherPoints`
            WHERE `HourlyHistoryEnabled` AND `HistoryEnabled` AND `PurgeStartedAt` IS NULL
              AND ({pointId} IS NULL OR `WeatherPointId` <> {pointId})
            LOCK IN SHARE MODE
            """).SingleAsync(cancellationToken);
    }
}
