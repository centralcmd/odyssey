using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using MudBlazor.Services;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Weather;
using Odyssey.Client.Services;
using Odyssey.Dtos.Weather;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// The MET feed sections on a weather point (issue #699 §3.4): the remembered range is untrusted, a span over the cap is
/// refused before any request, and a 404 forgets the range.
/// </summary>
[Collection(nameof(WeatherWidgetSeam))]
public sealed class WeatherFeedSectionTests : IDisposable
{
    private static readonly DateOnly Today = new(2026, 10, 28);
    private static readonly Guid PointId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private readonly Mock<IWeatherApiClient> weather = new();
    private readonly Mock<IPageStateService> pageState = new();
    private readonly List<(string Key, WeatherFeedSavedRange Range)> saves = [];
    private WeatherFeedSavedRange? saved;

    public WeatherFeedSectionTests()
    {
        WeatherFeedSectionBase<WeatherAlertsResponse>.Today = static () => Today;
        WeatherFeedSectionBase<WeatherAirQualityResponse>.Today = static () => Today;
        WeatherFeedSectionBase<WeatherAstronomyResponse>.Today = static () => Today;
        pageState.Setup(p => p.LoadAsync<WeatherFeedSavedRange>(It.IsAny<string>())).ReturnsAsync(() => saved);
        pageState.Setup(p => p.QueueSave(It.IsAny<string>(), It.IsAny<WeatherFeedSavedRange>()))
            .Callback((string key, WeatherFeedSavedRange range) => saves.Add((key, range)));
    }

    public void Dispose()
    {
        WeatherFeedSectionBase<WeatherAlertsResponse>.Today = static () => DateOnly.FromDateTime(DateTime.Now);
        WeatherFeedSectionBase<WeatherAirQualityResponse>.Today = static () => DateOnly.FromDateTime(DateTime.Now);
        WeatherFeedSectionBase<WeatherAstronomyResponse>.Today = static () => DateOnly.FromDateTime(DateTime.Now);
    }

    [Fact]
    public void A_remembered_range_is_clamped_to_the_cap_or_dropped_when_out_of_bounds()
    {
        var air = new WeatherAirQualitySection();
        Assert.Equal((Today.AddDays(-7), Today.AddDays(1)), air.Restore(null, Today));
        Assert.Equal((Today.AddDays(-7), Today.AddDays(1)), air.Restore(new() { From = Today, To = Today.AddDays(-1) }, Today));
        Assert.Equal((Today.AddDays(-30), Today), air.Restore(new() { From = Today.AddDays(-200), To = Today }, Today));

        var astro = new WeatherAstronomySection();
        var beyond = new WeatherFeedSavedRange { From = Today, To = Today.AddDays(WeatherRules.AstronomyForwardDays + 1) };
        Assert.Equal(astro.Restore(null, Today), astro.Restore(beyond, Today));
        var floor = new WeatherFeedSavedRange { From = WeatherRules.HistoryFloor.AddDays(-1), To = Today };
        Assert.Equal(astro.Restore(null, Today), astro.Restore(floor, Today));
    }

    [Fact]
    public async Task A_span_over_the_cap_is_refused_before_any_request_and_says_the_cap()
    {
        weather.Setup(w => w.AlertsAsync(PointId, It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherAlertsResponse>.Success(new WeatherAlertsResponse { Status = WeatherFeedStatus.Ok, FeedEnabled = true }, HttpStatusCode.OK));
        await using var ctx = Context();
        var section = ctx.Render<WeatherAlertsSection>(p => p.Add(s => s.WeatherPointId, PointId).Add(s => s.PointName, "Oslo"));
        section.WaitForAssertion(() => weather.Verify(w => w.AlertsAsync(PointId, Today.AddDays(-89), Today, It.IsAny<CancellationToken>()), Times.Once));

        var from = section.FindComponents<OdsDatePicker>().Single(p => p.Instance.AriaLabel == "From");
        await section.InvokeAsync(() => from.Instance.ValueChanged.InvokeAsync(Today.AddDays(-WeatherRules.FeedRangeMaxDays).ToDateTime(TimeOnly.MinValue)));

        section.WaitForAssertion(() => Assert.Contains(WeatherFeedText.RangeTooLong(WeatherRules.FeedRangeMaxDays), section.Markup));
        weather.Verify(w => w.AlertsAsync(It.IsAny<Guid?>(), It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Empty(saves);
    }

    [Fact]
    public async Task A_valid_pick_is_remembered_and_a_404_forgets_it()
    {
        weather.SetupSequence(w => w.AlertsAsync(PointId, It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherAlertsResponse>.Success(new WeatherAlertsResponse { Status = WeatherFeedStatus.Ok, FeedEnabled = true }, HttpStatusCode.OK))
            .ReturnsAsync(ApiResult<WeatherAlertsResponse>.Failure(HttpStatusCode.NotFound, new ApiProblem { Status = 404 }));
        await using var ctx = Context();
        var section = ctx.Render<WeatherAlertsSection>(p => p.Add(s => s.WeatherPointId, PointId).Add(s => s.PointName, "Oslo"));
        section.WaitForAssertion(() => Assert.Single(section.FindComponents<OdsDatePicker>(), p => p.Instance.AriaLabel == "From"));

        var from = section.FindComponents<OdsDatePicker>().Single(p => p.Instance.AriaLabel == "From");
        await section.InvokeAsync(() => from.Instance.ValueChanged.InvokeAsync(Today.AddDays(-10).ToDateTime(TimeOnly.MinValue)));

        var key = WeatherFeedSections.StateKey(WeatherFeedSections.PointsPrefix, "alerts", PointId);
        section.WaitForAssertion(() => Assert.Equal(2, saves.Count));
        Assert.Equal((key, (DateOnly?)Today.AddDays(-10), (DateOnly?)Today), (saves[0].Key, saves[0].Range.From, saves[0].Range.To));
        Assert.Equal((key, (DateOnly?)null, (DateOnly?)null), (saves[1].Key, saves[1].Range.From, saves[1].Range.To));
    }

    [Fact]
    public async Task A_remembered_range_is_the_first_read()
    {
        saved = new WeatherFeedSavedRange { From = Today.AddDays(-3), To = Today.AddDays(-1) };
        weather.Setup(w => w.AirQualityAsync(PointId, It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherAirQualityResponse>.Success(new WeatherAirQualityResponse { Status = WeatherFeedStatus.Ok, FeedEnabled = true }, HttpStatusCode.OK));
        await using var ctx = Context();

        var section = ctx.Render<WeatherAirQualitySection>(p => p.Add(s => s.WeatherPointId, PointId).Add(s => s.PointName, "Oslo"));

        section.WaitForAssertion(() => weather.Verify(w => w.AirQualityAsync(PointId, It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), It.IsAny<CancellationToken>()), Times.Once));
        section.WaitForAssertion(() => Assert.Equal(
            [Today.AddDays(-3).ToDateTime(TimeOnly.MinValue), Today.AddDays(-1).ToDateTime(TimeOnly.MinValue)],
            section.FindComponents<OdsDatePicker>().Select(p => p.Instance.Value)));
    }

    [Fact]
    public void Deleting_a_point_forgets_every_feed_range_on_both_pages()
    {
        WeatherFeedSections.Forget(pageState.Object, PointId);

        Assert.Equal(6, saves.Count);
        Assert.All(saves, s => Assert.True(s.Range.From is null && s.Range.To is null));
        Assert.Contains(saves, s => s.Key == $"locations-page-feeds-air-quality-{PointId}");
    }

    private BunitContext Context()
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        ctx.Services.AddSingleton(weather.Object);
        ctx.Services.AddSingleton(pageState.Object);
        return ctx;
    }
}
