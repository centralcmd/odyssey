using Bunit;
using Odyssey.Client.Pages.Weather;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// <see cref="WeatherSymbolIcon"/> and the <see cref="WeatherGlyph"/> around it: MET's own picture where the
/// code has one, a Material glyph otherwise, and the words always the accessible name (the picture's alt is
/// empty, so the host carries the name).
/// </summary>
public class WeatherSymbolIconTests : IDisposable
{
    private readonly BunitContext _ctx = new();

    public void Dispose() => _ctx.Dispose();

    [Fact]
    public void A_known_symbol_draws_mets_picture_with_an_empty_alt_at_the_given_size()
    {
        var cut = _ctx.Render<WeatherSymbolIcon>(p => p
            .Add(c => c.Symbol, WeatherVisuals.SymbolOf("heavysleet"))
            .Add(c => c.Size, 28));

        var img = cut.Find("img.wx-sym");
        Assert.Equal("images/weather/heavysleet.svg", img.GetAttribute("src"));
        Assert.Equal("", img.GetAttribute("alt"));
        Assert.Equal("28", img.GetAttribute("width"));
        Assert.Equal("28", img.GetAttribute("height"));
        Assert.Empty(cut.FindAll(".material-icons"));
    }

    [Fact]
    public void The_default_size_is_24()
    {
        var cut = _ctx.Render<WeatherSymbolIcon>(p => p.Add(c => c.Symbol, WeatherVisuals.SymbolOf("fog")));

        Assert.Equal("24", cut.Find("img.wx-sym").GetAttribute("width"));
    }

    [Fact]
    public void An_unknown_symbol_draws_the_neutral_material_cloud()
    {
        var cut = _ctx.Render<WeatherSymbolIcon>(p => p.Add(c => c.Symbol, WeatherVisuals.SymbolOf("tornado_day")));

        Assert.Empty(cut.FindAll("img"));
        Assert.Equal("cloud", cut.Find(".material-icons").TextContent.Trim());
    }

    [Fact]
    public void No_symbol_draws_the_fallback_glyph()
    {
        var cut = _ctx.Render<WeatherSymbolIcon>(p => p
            .Add(c => c.Symbol, (WeatherSymbolInfo?)null)
            .Add(c => c.Fallback, "thermostat"));

        Assert.Empty(cut.FindAll("img"));
        Assert.Equal("thermostat", cut.Find(".material-icons").TextContent.Trim());
    }

    [Fact]
    public void A_measured_dry_day_keeps_its_material_glyph()
    {
        var dry = WeatherVisuals.MeasuredConditions(new Odyssey.Dtos.Journal.WeatherDayObserved { PrecipitationMm = 0 });
        var cut = _ctx.Render<WeatherSymbolIcon>(p => p.Add(c => c.Symbol, dry));

        Assert.Empty(cut.FindAll("img"));
        Assert.Equal("format_color_reset", cut.Find(".material-icons").TextContent.Trim());
    }

    [Fact]
    public void An_unlabelled_glyph_is_an_image_named_by_its_words()
    {
        var cut = _ctx.Render<WeatherGlyph>(p => p.Add(c => c.Code, "lightrainshowers_night"));

        var named = cut.Find(".wx-glyph-ic");
        Assert.Equal("img", named.GetAttribute("role"));
        Assert.Equal("Light rain showers", named.GetAttribute("aria-label"));
        Assert.Equal("images/weather/lightrainshowers_night.svg", named.QuerySelector("img")!.GetAttribute("src"));
        Assert.Empty(cut.FindAll(".wx-glyph-label"));
    }

    [Fact]
    public void An_unlabelled_glyph_takes_the_hosts_name_when_given()
    {
        var cut = _ctx.Render<WeatherGlyph>(p => p
            .Add(c => c.Code, "partlycloudy_day")
            .Add(c => c.Name, "Weather: partly cloudy"));

        Assert.Equal("Weather: partly cloudy", cut.Find(".wx-glyph-ic").GetAttribute("aria-label"));
    }

    [Fact]
    public void A_labelled_glyph_hides_the_picture_and_shows_the_words()
    {
        var cut = _ctx.Render<WeatherGlyph>(p => p
            .Add(c => c.Code, "heavysnowshowersandthunder_polartwilight")
            .Add(c => c.Labelled, true));

        var ic = cut.Find(".wx-glyph-ic");
        Assert.Equal("true", ic.GetAttribute("aria-hidden"));
        Assert.Null(ic.GetAttribute("role"));
        Assert.Equal("Heavy snow showers and thunder", cut.Find(".wx-glyph-label").TextContent.Trim());
    }
}
