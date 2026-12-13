using Microsoft.EntityFrameworkCore;
using MySqlConnector;
using Odyssey.Context;

namespace Odyssey.Core.Weather;

/// <summary>
/// Serializes a cap check with its write (issue #724 §5): the caller's transaction locks one sentinel row in
/// <c>WeatherCapGates</c> before it counts, so two concurrent switch-ons cannot both pass a cap that only one fits.
/// A row lock, not <c>GET_LOCK</c>: it ends with the transaction however the request ends, and the lock wait is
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
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT IGNORE INTO `WeatherCapGates` (`Name`) VALUES ({gate})", cancellationToken);
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"SET STATEMENT innodb_lock_wait_timeout=5 FOR SELECT `Name` FROM `WeatherCapGates` WHERE `Name` = {gate} FOR UPDATE",
                cancellationToken);
        }
        catch (MySqlException ex) when (ex.Number == 1205)
        {
            throw new WeatherCapGateBusyException(ex);
        }
    }
}
