using Odyssey.Dtos.Journal;
using M = Odyssey.Dtos.Journal.WeatherHistoryMeasures;

namespace Odyssey.Core.Weather;

/// <summary>
/// The calendar arithmetic of the history read (issue #710 §8.3), pure and free of the database. Every bound is
/// computed from a stored day by comparing day numbers, never by stepping past <see cref="DateOnly.MaxValue"/> or
/// before <see cref="DateOnly.MinValue"/>; the requested range is only ever compared against.
/// </summary>
internal static class WeatherHistoryPeriods
{
    private static readonly int MinDay = DateOnly.MinValue.DayNumber;
    private static readonly int MaxDay = DateOnly.MaxValue.DayNumber;

    /// <summary>The calendar period <paramref name="day"/> falls in, clamped to the calendar's ends.</summary>
    public static (DateOnly Start, DateOnly End) PeriodOf(DateOnly day, WeatherHistoryResolution resolution)
    {
        switch (resolution)
        {
            case WeatherHistoryResolution.Week:
                var sinceMonday = ((int)day.DayOfWeek + 6) % 7;
                var start = day.DayNumber - sinceMonday;
                var end = start + 6;
                return (DateOnly.FromDayNumber(Math.Max(start, MinDay)), DateOnly.FromDayNumber(Math.Min(end, MaxDay)));
            case WeatherHistoryResolution.Month:
                return (new DateOnly(day.Year, day.Month, 1), new DateOnly(day.Year, day.Month, DateTime.DaysInMonth(day.Year, day.Month)));
            case WeatherHistoryResolution.Year:
                return (new DateOnly(day.Year, 1, 1), new DateOnly(day.Year, 12, 31));
            default:
                return (day, day);
        }
    }

    /// <summary>
    /// The air-quality <c>TimeUtc</c> span that can hold a point-local day of <c>[from, to]</c>: a day of margin on
    /// each side (a zone offset is under a day), as <c>[FromUtc, ToUtc)</c>, each end clamped to
    /// <see cref="DateTime.MinValue"/> / <see cref="DateTime.MaxValue"/> by comparison before any arithmetic. Each step
    /// is then kept or dropped by its exact point-local date.
    /// </summary>
    public static (DateTime FromUtc, DateTime ToUtc) AirQualitySpanUtc(DateOnly from, DateOnly to)
    {
        var fromUtc = from.DayNumber - 1 < MinDay
            ? DateTime.MinValue
            : DateOnly.FromDayNumber(from.DayNumber - 1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var toUtc = to.DayNumber + 2 > MaxDay
            ? DateTime.MaxValue
            : DateOnly.FromDayNumber(to.DayNumber + 2).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        return (DateTime.SpecifyKind(fromUtc, DateTimeKind.Utc), DateTime.SpecifyKind(toUtc, DateTimeKind.Utc));
    }

    /// <summary>
    /// Whether the range cuts a period: its start is before <paramref name="from"/>, or its end is after
    /// <paramref name="to"/> while <paramref name="to"/> is before the point's today — so the current, still-running
    /// week, month or year of a range ending today is not partial. Never at <c>Day</c>.
    /// </summary>
    public static bool IsPartial(DateOnly start, DateOnly end, DateOnly from, DateOnly to, DateOnly today, WeatherHistoryResolution resolution) =>
        resolution != WeatherHistoryResolution.Day && (start < from || (end > to && to < today));
}

/// <summary>
/// One point-local day of air-quality hours (issue #710 §8.4) turned into that day's values: the highest hour of each
/// AQI column, the mean hour of each concentration, nulls skipped. Reused across days by <see cref="Reset"/>, so at
/// most one day's hours are ever held.
/// </summary>
internal sealed class WeatherHistoryAirQualityDay
{
    private const int Columns = M.Count - M.AirQualityFirst;
    private readonly decimal[] sum = new decimal[Columns];
    private readonly int[] count = new int[Columns];
    private readonly decimal?[] max = new decimal?[Columns];

    public DateOnly Date { get; private set; }

    public int Hours { get; private set; }

    public void Reset(DateOnly date)
    {
        Date = date;
        Hours = 0;
        Array.Clear(sum);
        Array.Clear(count);
        Array.Clear(max);
    }

    /// <summary>One counted hour; <paramref name="values"/> in measure order from <see cref="M.Aqi"/>.</summary>
    public void AddHour(ReadOnlySpan<decimal?> values)
    {
        Hours++;
        for (var i = 0; i < Columns; i++)
        {
            if (values[i] is { } v)
            {
                sum[i] += v;
                count[i]++;
                max[i] = max[i] is { } m && m >= v ? m : v;
            }
        }
    }

    /// <summary>The day's values by each measure's hour rule, unrounded.</summary>
    public void Values(Span<decimal?> into)
    {
        for (var i = 0; i < Columns; i++)
        {
            into[i] = M.All[M.AirQualityFirst + i].HourRule == WeatherHistoryAggregate.Max
                ? max[i]
                : count[i] == 0 ? null : sum[i] / count[i];
        }
    }
}

/// <summary>
/// Folds stored days into periods (issue #710 §3 step 6, §8.4). A period exists only once a stored day of some store
/// lands in it, so state grows with the non-empty periods and never with the requested span. Every aggregate is kept
/// in <see cref="decimal"/> from unrounded inputs and rounded once, in <see cref="Result"/>.
/// </summary>
internal sealed class WeatherHistoryFold
{
    private readonly WeatherHistoryResolution resolution;
    private readonly DateOnly from;
    private readonly DateOnly to;
    private readonly DateOnly today;
    private readonly SortedDictionary<DateOnly, State> periods = [];

    public WeatherHistoryFold(WeatherHistoryResolution resolution, DateOnly from, DateOnly to, DateOnly today)
    {
        this.resolution = resolution;
        this.from = from;
        this.to = to;
        this.today = today;
    }

    /// <summary>The periods created so far: proportional to the stored days, never to the span.</summary>
    public int PeriodCount => periods.Count;

    public void AddObserved(DateOnly day, ReadOnlySpan<decimal?> values)
    {
        var state = StateFor(day);
        state.ObservedDays++;
        state.Add(M.ObservedFirst, values);
    }

    public void AddSun(DateOnly day, ReadOnlySpan<decimal?> values)
    {
        var state = StateFor(day);
        state.SunDays++;
        state.Add(M.SunFirst, values);
    }

    public void AddMoon(DateOnly day, ReadOnlySpan<decimal?> values)
    {
        var state = StateFor(day);
        state.MoonDays++;
        state.Add(M.MoonFirst, values);
    }

    public void AddAirQuality(WeatherHistoryAirQualityDay day)
    {
        if (day.Hours == 0)
        {
            return;
        }

        Span<decimal?> values = stackalloc decimal?[M.Count - M.AirQualityFirst];
        day.Values(values);
        var state = StateFor(day.Date);
        state.AirQualityDays++;
        state.AirQualityHours += day.Hours;
        state.Add(M.AirQualityFirst, values);
    }

    public List<WeatherHistoryPeriod> Result()
    {
        var result = new List<WeatherHistoryPeriod>(periods.Count);
        foreach (var (start, state) in periods)
        {
            var period = new WeatherHistoryPeriod
            {
                Start = start,
                End = state.End,
                Partial = WeatherHistoryPeriods.IsPartial(start, state.End, from, to, today, resolution),
                ObservedDays = state.ObservedDays,
                SunDays = state.SunDays,
                MoonDays = state.MoonDays,
                AirQualityDays = state.AirQualityDays,
                AirQualityHours = state.AirQualityHours,
            };
            for (var i = 0; i < M.Count; i++)
            {
                Set(period, i, state.Value(i, resolution));
            }

            result.Add(period);
        }

        return result;
    }

    private State StateFor(DateOnly day)
    {
        var (start, end) = WeatherHistoryPeriods.PeriodOf(day, resolution);
        if (!periods.TryGetValue(start, out var state))
        {
            state = new State(end);
            periods.Add(start, state);
        }

        return state;
    }

    private static void Set(WeatherHistoryPeriod p, int measure, decimal? v)
    {
        var minutes = v is { } m ? (int?)(int)m : null;
        switch (measure)
        {
            case M.MeanTempC:
                p.MeanTempC = v;
                break;
            case M.MaxTempC:
                p.MaxTempC = v;
                break;
            case M.MinTempC:
                p.MinTempC = v;
                break;
            case M.PrecipitationMm:
                p.PrecipitationMm = v;
                break;
            case M.MeanWindSpeedMps:
                p.MeanWindSpeedMps = v;
                break;
            case M.MaxWindGustMps:
                p.MaxWindGustMps = v;
                break;
            case M.SunriseMinutes:
                p.SunriseMinutes = minutes;
                break;
            case M.SunsetMinutes:
                p.SunsetMinutes = minutes;
                break;
            case M.SolarNoonMinutes:
                p.SolarNoonMinutes = minutes;
                break;
            case M.DaylightMinutes:
                p.DaylightMinutes = minutes;
                break;
            case M.MoonriseMinutes:
                p.MoonriseMinutes = minutes;
                break;
            case M.MoonsetMinutes:
                p.MoonsetMinutes = minutes;
                break;
            case M.MoonIlluminationPct:
                p.MoonIlluminationPct = v;
                break;
            case M.Aqi:
                p.Aqi = v;
                break;
            case M.AqiNo2:
                p.AqiNo2 = v;
                break;
            case M.AqiPm10:
                p.AqiPm10 = v;
                break;
            case M.AqiPm25:
                p.AqiPm25 = v;
                break;
            case M.AqiO3:
                p.AqiO3 = v;
                break;
            case M.No2UgM3:
                p.No2UgM3 = v;
                break;
            case M.Pm10UgM3:
                p.Pm10UgM3 = v;
                break;
            case M.Pm25UgM3:
                p.Pm25UgM3 = v;
                break;
            case M.O3UgM3:
                p.O3UgM3 = v;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(measure), measure, "No such history measure.");
        }
    }

    private sealed class State(DateOnly end)
    {
        private readonly decimal[] sum = new decimal[M.Count];
        private readonly int[] count = new int[M.Count];
        private readonly decimal?[] max = new decimal?[M.Count];
        private readonly decimal?[] min = new decimal?[M.Count];

        public DateOnly End { get; } = end;
        public int ObservedDays { get; set; }
        public int SunDays { get; set; }
        public int MoonDays { get; set; }
        public int AirQualityDays { get; set; }
        public int AirQualityHours { get; set; }

        public void Add(int first, ReadOnlySpan<decimal?> values)
        {
            for (var i = 0; i < values.Length; i++)
            {
                if (values[i] is not { } v)
                {
                    continue;
                }

                var k = first + i;
                sum[k] += v;
                count[k]++;
                max[k] = max[k] is { } hi && hi >= v ? hi : v;
                min[k] = min[k] is { } lo && lo <= v ? lo : v;
            }
        }

        public decimal? Value(int measure, WeatherHistoryResolution resolution)
        {
            if (count[measure] == 0)
            {
                return null;
            }

            var rule = M.All[measure];
            decimal? raw = rule.PeriodRule switch
            {
                WeatherHistoryAggregate.Max => max[measure],
                WeatherHistoryAggregate.Min => min[measure],
                WeatherHistoryAggregate.Sum => sum[measure],
                WeatherHistoryAggregate.DayOnly => resolution == WeatherHistoryResolution.Day ? sum[measure] / count[measure] : null,
                _ => sum[measure] / count[measure],
            };
            return raw is { } r ? Math.Round(r, rule.Decimals, MidpointRounding.AwayFromZero) : null;
        }
    }
}
