using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Odyssey.Dtos.Journal;

namespace Odyssey.Client.Pages.Weather;

public partial class WeatherStepTable
{
    [Inject] private IJSRuntime JS { get; set; } = default!;

    [Parameter, EditorRequired] public IReadOnlyList<WeatherStep> Steps { get; set; } = [];

    /// <summary>The day the rows are listed under (the hours panel); null in the event dialog.</summary>
    [Parameter] public WeatherHourlyDay? Day { get; set; }

    /// <summary>The visually hidden caption that names the table, when no host heading does.</summary>
    [Parameter] public string? Caption { get; set; }

    /// <summary>The id of the host heading that names the table, when it has one.</summary>
    [Parameter] public string? LabelledBy { get; set; }

    [Parameter] public string TimeHeader { get; set; } = "Time";

    /// <summary>The wrapper's name while it is a scroll region.</summary>
    [Parameter] public string RegionLabel { get; set; } = "Hourly weather table, scrolls sideways";

    /// <summary>
    /// Where focus goes if the wrapper holds it when it stops overflowing (it loses its tabindex then): the host's
    /// panel or section label, never <c>&lt;body&gt;</c>.
    /// </summary>
    [Parameter, EditorRequired] public string FocusFallbackId { get; set; } = string.Empty;

    /// <summary>The day's sun and moon (the dashboard card's hours panel); their rises and sets go in the Time cells.</summary>
    [Parameter] public WeatherAstronomyDayDto? Astro { get; set; }

    /// <summary>The day's hourly air-quality steps (the dashboard card's hours panel); none leaves the five columns out.</summary>
    [Parameter] public IReadOnlyList<WeatherAirQualityStepDto> AirQuality { get; set; } = [];

    /// <summary>The four pollutants, one column each after Air quality.</summary>
    internal static readonly AirQualityPollutant[] Pollutants = [AirQualityPollutant.No2, AirQualityPollutant.Pm10, AirQualityPollutant.Pm25, AirQualityPollutant.O3];

    private bool HasAirQuality => AirQuality.Count > 0;

    private int Columns => HasAirQuality ? 5 + 1 + Pollutants.Length : 5;

    /// <summary>A sunrise, sunset, moonrise or moonset of the day.</summary>
    internal sealed record HourEvent(string Label, string Icon, string Arrow, DateTimeOffset At);

    /// <summary>A table line: a row (step or gap) with the events its Time cell holds, or a marker row of its own.</summary>
    internal sealed record Line(WeatherDayHours.Row? Row, IReadOnlyList<HourEvent>? Held, HourEvent? Event);

    private IEnumerable<Line> Lines => LinesOf(Steps, Day, Astro);

    /// <summary>
    /// The rows with the day's rises and sets placed: each in the Time cell of the step whose start–end covers it,
    /// side by side in time order; one no row holds (before the first row, in a gap) gets a marker row of its own, in
    /// time order, so it is never lost. On today an event before the first row (already past) is not drawn.
    /// </summary>
    internal static IEnumerable<Line> LinesOf(IReadOnlyList<WeatherStep> steps, WeatherHourlyDay? day, WeatherAstronomyDayDto? astro)
    {
        var rows = WeatherDayHours.Rows(steps, day).ToList();
        var events = EventsOf(steps, day, astro);
        var held = new Dictionary<WeatherStep, List<HourEvent>>(ReferenceEqualityComparer.Instance);
        var loose = new List<HourEvent>();
        foreach (var e in events)
        {
            var at = e.At.UtcDateTime;
            var holder = steps.FirstOrDefault(s => at >= Utc(s.TimeUtc) && at < Utc(s.TimeUtc).AddHours(s.PeriodHours));
            if (holder is null)
            {
                loose.Add(e);
            }
            else
            {
                (held.TryGetValue(holder, out var list) ? list : held[holder] = []).Add(e);
            }
        }

        var next = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            // The leading gap row comes first; an inner gap is preceded by the events before the step after it.
            var before = row.Step ?? (i == 0 ? null : rows.Skip(i + 1).FirstOrDefault(r => r.Step is not null)?.Step);
            if (before is not null)
            {
                while (next < loose.Count && loose[next].At.UtcDateTime < Utc(before.TimeUtc))
                {
                    yield return new Line(null, null, loose[next++]);
                }
            }

            yield return new Line(row, row.Step is { } s && held.TryGetValue(s, out var mine) ? mine : null, null);
        }

        while (next < loose.Count)
        {
            yield return new Line(null, null, loose[next++]);
        }
    }

    private static List<HourEvent> EventsOf(IReadOnlyList<WeatherStep> steps, WeatherHourlyDay? day, WeatherAstronomyDayDto? astro)
    {
        if (astro is null || day is not { FromUtc: { } from, ToUtc: { } to } || steps.Count == 0)
        {
            return [];
        }

        var first = Utc(steps[0].TimeUtc);
        var all = new (string Label, string Icon, string Arrow, DateTimeOffset? At)[]
        {
            ("Sunrise", "wb_twilight", "north", astro.Sun?.Sunrise),
            ("Sunset", "wb_twilight", "south", astro.Sun?.Sunset),
            ("Moonrise", "nightlight", "north", astro.Moon?.Moonrise),
            ("Moonset", "nightlight", "south", astro.Moon?.Moonset),
        };
        return [.. all
            .Where(e => e.At is { } at && at.UtcDateTime >= Utc(from) && at.UtcDateTime < Utc(to) && (!day.IsToday || at.UtcDateTime >= first))
            .Select(e => new HourEvent(e.Label, e.Icon, e.Arrow, e.At!.Value))
            .OrderBy(e => e.At.UtcDateTime)];
    }

    /// <summary>The row's air quality: its highest-AQI hour with a band (a 6-hour block shows its highest hour).</summary>
    private WeatherAirQualityStepDto? AirQualityOf(WeatherStep step) => AirQualityOf(AirQuality, step);

    internal static WeatherAirQualityStepDto? AirQualityOf(IEnumerable<WeatherAirQualityStepDto> steps, WeatherStep step)
    {
        var start = Utc(step.TimeUtc);
        var end = start.AddHours(step.PeriodHours);
        return steps
            .Where(q => Utc(q.TimeUtc) >= start && Utc(q.TimeUtc) < end && q.Band is not null && q.Aqi is not null)
            .OrderByDescending(q => q.Aqi)
            .ThenBy(q => q.TimeUtc)
            .FirstOrDefault();
    }

    internal static decimal? PollutantAqi(WeatherAirQualityStepDto step, AirQualityPollutant pollutant) => pollutant switch
    {
        AirQualityPollutant.No2 => step.AqiNo2,
        AirQualityPollutant.Pm10 => step.AqiPm10,
        AirQualityPollutant.Pm25 => step.AqiPm25,
        AirQualityPollutant.O3 => step.AqiO3,
        _ => null,
    };

    /// <summary>"19 µg/m³", or "concentration not given".</summary>
    internal static string Concentration(WeatherAirQualityStepDto step, AirQualityPollutant pollutant)
    {
        decimal? value = pollutant switch
        {
            AirQualityPollutant.No2 => step.No2,
            AirQualityPollutant.Pm10 => step.Pm10,
            AirQualityPollutant.Pm25 => step.Pm25,
            AirQualityPollutant.O3 => step.O3,
            _ => null,
        };
        return value is { } v ? $"{v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)} µg/m³" : "concentration not given";
    }

    internal static string Aqi(decimal value) => value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

    private static DateTime Utc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
    };

    private ElementReference _wrapper;
    private bool _overflows;
    private bool _observing;
    private IJSObjectReference? _module;
    private DotNetObjectReference<WeatherStepTable>? _self;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        try
        {
            _module = await JS.InvokeAsync<IJSObjectReference>("import", "./js/weather-hours.js");
            _self = DotNetObjectReference.Create(this);
            await _module.InvokeVoidAsync("observeOverflow", _wrapper, FocusFallbackId, _self);
            _observing = true;
        }
        catch (JSDisconnectedException)
        {
        }
        catch (InvalidOperationException)
        {
            // Prerendering or a test host without the module: the wrapper stays a plain div.
        }
    }

    [JSInvokable]
    public Task OnOverflowChanged(bool overflows)
    {
        if (_overflows == overflows)
        {
            return Task.CompletedTask;
        }

        _overflows = overflows;
        return InvokeAsync(StateHasChanged);
    }

    public async ValueTask DisposeAsync()
    {
        if (_module is not null)
        {
            try
            {
                if (_observing)
                {
                    await _module.InvokeVoidAsync("unobserveOverflow", _wrapper);
                }

                await _module.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
            }
        }

        _self?.Dispose();
    }
}
