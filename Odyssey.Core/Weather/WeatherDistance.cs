namespace Odyssey.Core.Weather;

/// <summary>
/// The one place↔point distance rule (issue #387 §8): great-circle (haversine) between a place's own coordinates
/// and a point's <b>current</b> site, rounded to the nearest whole kilometre away from zero — the station-distance
/// rounding. Computed at read time and never stored, since both ends move independently. Whole kilometres
/// everywhere is deliberate: it bounds what a distance discloses about a point's exact position.
/// </summary>
public static class WeatherDistance
{
    private const double EarthRadiusKm = 6371.0088;

    /// <summary>The mean Earth radius the haversine uses; the nearest-point bounding box derives its degree length from it.</summary>
    public const double EarthRadiusKmValue = EarthRadiusKm;

    public static int Km(decimal fromLatitude, decimal fromLongitude, decimal toLatitude, decimal toLongitude) =>
        (int)Math.Round(Exact(fromLatitude, fromLongitude, toLatitude, toLongitude), MidpointRounding.AwayFromZero);

    /// <summary>
    /// The same distance as a whole number of METRES (issue #665 §3.5): the nearest-point ranking compares integers, so
    /// a near-tie can never rank differently across architectures. Rounded half away from zero.
    /// </summary>
    public static int Metres(decimal fromLatitude, decimal fromLongitude, decimal toLatitude, decimal toLongitude) =>
        (int)Math.Round(Exact(fromLatitude, fromLongitude, toLatitude, toLongitude) * 1000, MidpointRounding.AwayFromZero);

    private static double Exact(decimal fromLatitude, decimal fromLongitude, decimal toLatitude, decimal toLongitude)
    {
        var phi1 = Radians((double)fromLatitude);
        var phi2 = Radians((double)toLatitude);
        var dPhi = phi2 - phi1;
        var dLambda = Radians((double)toLongitude - (double)fromLongitude);
        var a = Math.Sin(dPhi / 2) * Math.Sin(dPhi / 2)
            + Math.Cos(phi1) * Math.Cos(phi2) * Math.Sin(dLambda / 2) * Math.Sin(dLambda / 2);
        var c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
        return EarthRadiusKm * c;
    }

    /// <summary>The distance, or null when either end has no position.</summary>
    public static int? KmOrNull(decimal? fromLatitude, decimal? fromLongitude, decimal? toLatitude, decimal? toLongitude) =>
        fromLatitude is { } a && fromLongitude is { } b && toLatitude is { } c && toLongitude is { } d ? Km(a, b, c, d) : null;

    private static double Radians(double degrees) => degrees * Math.PI / 180;
}
