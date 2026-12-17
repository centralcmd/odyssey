using System.Net;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;
using MudBlazor;
using MudBlazor.Services;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Components;
using Odyssey.Client.Pages.Dashboards;
using Odyssey.Client.Pages.Finance;
using Odyssey.Client.Services;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Journal;
using Odyssey.Dtos.Weather;
using Xunit;

namespace Odyssey.Client.Tests;

/// <summary>
/// What a weather point's record borrows from the Journal dashboard (design system · WeatherPoints.jsx): the Weather
/// history widget fixed to the point, five of them on their own slots; the chart settings dialog's disabled subject;
/// and the basemap credit as an icon beside the Map heading.
/// </summary>
public class WeatherPointRecordWidgetsTests
{
    static WeatherPointRecordWidgetsTests() => BunitContext.DefaultWaitTimeout = TimeSpan.FromSeconds(10);

    private static readonly DateOnly Today = new(2026, 11, 9);
    private static readonly Guid Oslo = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid Bergen = Guid.Parse("00000000-0000-0000-0000-00000000000b");

    // ── Weather history, fixed to the point ─────────────────────────────────────────────────────

    private static (BunitContext Ctx, Mock<IWeatherApiClient> Api) HistoryContext()
    {
        var ctx = PageTestContext.Create(PermissionClaims.WeatherRead);
        var api = new Mock<IWeatherApiClient>();
        api.Setup(a => a.HistoryAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(), It.IsAny<WeatherHistoryResolution>(),
                It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherHistoryResponse>.Success(new WeatherHistoryResponse
            {
                Point = new WeatherPointRef { WeatherPointId = Oslo, Name = "Oslo" },
                Status = WeatherStatus.Ok,
                Resolution = WeatherHistoryResolution.Week,
                From = Today.AddMonths(-12),
                To = Today,
                Periods = [new WeatherHistoryPeriod { Start = Today.AddDays(-7), End = Today.AddDays(-1), ObservedDays = 7, MeanTempC = 2.1m }],
                History = new WeatherHistoryBounds(),
            }, HttpStatusCode.OK));
        // The reader prefers Bergen: a fixed card must ignore that.
        api.Setup(a => a.PreferencesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherPreferences>.Success(new WeatherPreferences
            {
                DefaultPoint = new WeatherPointRef { WeatherPointId = Bergen },
            }, HttpStatusCode.OK));
        var cache = new Mock<IWeatherPointOptionsCache>();
        cache.Setup(c => c.GetAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResult<WeatherPointOptions>.Success(new WeatherPointOptions
            {
                Points =
                [
                    new WeatherPointOption { WeatherPointId = Oslo, Name = "Oslo", HistoryFrom = new DateOnly(2020, 1, 1) },
                    new WeatherPointOption { WeatherPointId = Bergen, Name = "Bergen", HistoryFrom = new DateOnly(2024, 3, 1) },
                ],
                HouseholdDefaultPointId = Bergen,
            }, HttpStatusCode.OK));
        ctx.Services.AddSingleton(api.Object);
        ctx.Services.AddSingleton(cache.Object);
        ctx.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero)));
        return (ctx, api);
    }

    [Fact]
    public async Task A_fixed_card_asks_for_its_point_whatever_the_reader_prefers_and_names_itself()
    {
        var (ctx, api) = HistoryContext();
        await using var _ = ctx;

        var cut = ctx.Render<WeatherHistoryCard>(p => p
            .Add(c => c.Dashboard, DashboardKind.WeatherPoints)
            .Add(c => c.FixedPointId, Oslo)
            .Add(c => c.Slot, 2)
            .Add(c => c.Title, "Weather history 3"));

        cut.WaitForAssertion(() => api.Verify(a => a.HistoryAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(),
            It.IsAny<WeatherHistoryResolution>(), Oslo, It.IsAny<CancellationToken>()), Times.Once));
        api.Verify(a => a.HistoryAsync(It.IsAny<DateOnly>(), It.IsAny<DateOnly>(),
            It.IsAny<WeatherHistoryResolution>(), Bergen, It.IsAny<CancellationToken>()), Times.Never);
        Assert.Contains("Weather history 3", cut.Markup);
        Assert.Contains("Weather history 3 chart settings", cut.Markup);
        Assert.True(cut.FindComponent<OdsHistoryChartCard>().Instance.SubjectDisabled);
        // Each slot keeps its own settings on the Weather points dashboard.
        Assert.Equal("weather-points-dashboard-weather-history-3-page", cut.Instance.PageStateKey);
    }

    [Fact]
    public async Task An_unfixed_card_keeps_the_subject_select_enabled()
    {
        var (ctx, _) = HistoryContext();
        await using var __ = ctx;

        var cut = ctx.Render<WeatherHistoryCard>();

        cut.WaitForAssertion(() => Assert.False(cut.FindComponent<OdsHistoryChartCard>().Instance.SubjectDisabled));
        // The Journal dashboard's single card keeps the key it always had.
        Assert.Equal("journal-dashboard-weather-history-page", cut.Instance.PageStateKey);
    }

    [Fact]
    public void Each_slot_starts_on_different_measures()
    {
        var firstVisit = Enumerable.Range(0, 5).Select(s => string.Join(",", WeatherHistoryCard.DefaultMeasuresFor(s))).ToList();
        Assert.Equal(5, firstVisit.Distinct().Count());
        Assert.Equal(2, WeatherHistoryCard.DefaultMeasuresFor(2).Count);
    }

    // ── The chart settings dialog's fixed subject ───────────────────────────────────────────────

    public sealed class FixedSubjectHost : ComponentBase
    {
        [Parameter] public bool SubjectDisabled { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudDialogProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<MudPopoverProvider>(1);
            builder.CloseComponent();
            builder.OpenComponent<OdsChartSettingsDialog>(2);
            builder.AddComponentParameter(3, nameof(OdsChartSettingsDialog.Open), true);
            builder.AddComponentParameter(4, nameof(OdsChartSettingsDialog.Value), NetWorthRange.Default);
            builder.AddComponentParameter(5, nameof(OdsChartSettingsDialog.MaxDate), new DateTime(2026, 11, 9));
            builder.AddComponentParameter(6, nameof(OdsChartSettingsDialog.Title), "Weather history 1 chart");
            builder.AddComponentParameter(7, nameof(OdsChartSettingsDialog.Subject), Oslo.ToString());
            builder.AddComponentParameter(8, nameof(OdsChartSettingsDialog.SubjectLabel), "Weather point");
            builder.AddComponentParameter(9, nameof(OdsChartSettingsDialog.SubjectNoun), "weather point");
            builder.AddComponentParameter(10, nameof(OdsChartSettingsDialog.SubjectOptions),
                (IReadOnlyList<OdsOption>)[new OdsOption(Oslo.ToString(), "Oslo")]);
            builder.AddComponentParameter(11, nameof(OdsChartSettingsDialog.SubjectDisabled), SubjectDisabled);
            builder.CloseComponent();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_fixed_subject_still_shows_but_is_disabled_and_left_out_of_the_subtitle(bool disabled)
    {
        var ctx = new BunitContext();
        await using var _ = ctx;
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();

        var cut = ctx.Render<FixedSubjectHost>(p => p.Add(h => h.SubjectDisabled, disabled));

        var dialog = cut.FindComponent<OdsChartSettingsDialog>();
        // The dialog's body renders in the MudDialogProvider, so the select is found from the host.
        cut.WaitForAssertion(() => Assert.Equal(disabled, cut.FindComponents<OdsSelect>().Single(s => s.Instance.Label == "Weather point").Instance.Disabled));
        Assert.Equal(!disabled, dialog.Instance.Subtitle.Contains("the weather point", StringComparison.Ordinal));
    }

    // ── The basemap credit icon ─────────────────────────────────────────────────────────────────

    private static BunitContext CreditContext(MapStyles? styles)
    {
        var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddMudServices();
        var cache = new Mock<IMapStylesCache>();
        cache.Setup(c => c.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(styles);
        ctx.Services.AddSingleton(cache.Object);
        return ctx;
    }

    [Fact]
    public async Task The_credit_is_an_icon_link_to_the_servers_attribution_described_by_its_text()
    {
        await using var ctx = CreditContext(new MapStyles
        {
            Attribution = "© OpenStreetMap contributors",
            AttributionUrl = "https://www.openstreetmap.org/copyright",
        });

        var cut = ctx.Render<OdsLocationMapCredit>();

        var link = cut.Find(".loc-map-credit a");
        Assert.Equal("https://www.openstreetmap.org/copyright", link.GetAttribute("href"));
        Assert.Equal("_blank", link.GetAttribute("target"));
        Assert.Contains("noopener", link.GetAttribute("rel"));
        Assert.Equal("Basemap credits (opens in a new tab)", link.GetAttribute("aria-label"));
        var described = cut.Find("#" + link.GetAttribute("aria-describedby"));
        Assert.Equal("Basemap © OpenStreetMap contributors", described.TextContent.Trim());
    }

    [Fact]
    public async Task Without_usable_styles_no_credit_renders()
    {
        await using var ctx = CreditContext(null);

        var cut = ctx.Render<OdsLocationMapCredit>();

        Assert.Equal("", cut.Markup.Trim());
    }

    [Fact]
    public async Task A_markup_attribution_is_text()
    {
        await using var ctx = CreditContext(new MapStyles
        {
            Attribution = "<img src=x onerror=alert(1)>",
            AttributionUrl = "https://example.test/",
        });

        var cut = ctx.Render<OdsLocationMapCredit>();

        Assert.Empty(cut.FindAll("img"));
        Assert.Contains("<img src=x onerror=alert(1)>", cut.Find(".sr-only").TextContent);
    }
}
