using System.Text.Json;
using Microsoft.Playwright;
using Odyssey.TestData;
using Xunit;
using static Microsoft.Playwright.Assertions;

namespace Odyssey.E2ETests;

/// <summary>
/// Issue #371 in a real browser: the location map on the expanded <c>/locations</c> record.
/// </summary>
/// <remarks>
/// <para>
/// The tile host is never reached (AC 25): every request to it is intercepted and answered with a minimal
/// local style (a background layer and one vector source) and empty tiles, so this tier never depends on a
/// third-party service. The routes match the shipped default host; a stack configured for another one is
/// out of this tier's scope.
/// </para>
/// <para>
/// Chromium runs headless with SwiftShader, so WebGL is software-rendered and the map really draws. Service
/// workers are blocked so the routes apply on a production build too (see the context options).
/// </para>
/// </remarks>
[Collection(StackCollection.Name)]
public sealed class LocationMapRenderTests(StackFixture fixture) : IAsyncLifetime
{
    private const string TileHost = "https://tiles.openfreemap.org/**";
    private const string LocationName = "Cabin";

    // One signed-in session for the class: the sign-in surface is rate-limited by network (see E2ESignIn).
    private static readonly SemaphoreSlim SessionGate = new(1, 1);
    // On the collection's one browser (issue #725), which the fixture closes, and this context with it. The
    // fixture launches it with the SwiftShader WebGL flags this map needs.
    private static IBrowserContext? browserContext;

    private static readonly object TestStyle = new
    {
        version = 8,
        sources = new Dictionary<string, object>
        {
            ["t"] = new { type = "vector", tiles = new[] { "https://tiles.openfreemap.org/e2e/{z}/{x}/{y}.pbf" }, maxzoom = 14 },
        },
        layers = new object[]
        {
            new { id = "bg", type = "background", paint = new Dictionary<string, object> { ["background-color"] = "#d8e2dc" } },
            new { id = "water", type = "fill", source = "t", sourceLayer = "water", paint = new Dictionary<string, object> { ["fill-color"] = "#9ec5e8" } },
        },
    };

    /// <summary>
    /// The pin's offset inside the map frame, read in-page: the baseline and every check use the same coordinates,
    /// and a page scroll (a click scrolls its target into view) cannot pass for, or cancel, a pan.
    /// </summary>
    private const string PinInFrame = @"() => {
            const p = document.querySelector('.loc-map-pin').getBoundingClientRect();
            const f = document.querySelector('.loc-map-frame').getBoundingClientRect();
            return [p.x - f.x, p.y - f.y];
        }";

    private static readonly string[] ControlNames =
        ["Pan north", "Pan west", "Re-centre on pin", "Pan east", "Pan south", "Zoom in", "Zoom out"];

    public async Task InitializeAsync()
    {
        if (!fixture.Available)
        {
            return;
        }

        await SessionGate.WaitAsync();
        try
        {
            if (browserContext is not null)
            {
                return;
            }

            browserContext = await fixture.Browser.NewContextAsync(new BrowserNewContextOptions
            {
                BaseURL = fixture.BaseUrl,
                IgnoreHTTPSErrors = true,
                ViewportSize = new ViewportSize { Width = 1280, Height = 900 },
                // A production build's service worker re-issues every fetch itself, and Playwright cannot
                // route a request a service worker makes — so with it active the tile routes below would be
                // bypassed and the map would reach the real tile host. Blocking it keeps AC 25's promise.
                ServiceWorkers = ServiceWorkerPolicy.Block,
            });
            var page = await browserContext.NewPageAsync();
            await page.GotoAsync("/login", new PageGotoOptions { Timeout = 120_000 });
            var admin = DemoUsers.All.First(user => user.Role == "Admin");
            await E2ESignIn.SignInAsync(page, admin.Email, admin.Password);
            await page.CloseAsync();
        }
        finally
        {
            SessionGate.Release();
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ── AC 15, 1, 7, 23 ─────────────────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task Maplibre_loads_on_the_first_map_only_and_the_map_draws_with_its_caption()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var page = await NewPageAsync();
        var requested = new List<string>();
        page.Request += (_, r) => requested.Add(r.Url);

        await page.GotoAsync("/locations");
        var trigger = Trigger(page);
        await trigger.WaitForAsync(new LocatorWaitForOptions { Timeout = 60_000 });
        await CollapseAsync(page);

        Assert.DoesNotContain(requested, IsMapAsset);

        await ExpandAsync(page);
        await WaitReadyAsync(page);

        Assert.Contains(requested, u => u.Contains("/lib/maplibre-gl/", StringComparison.Ordinal));
        Assert.DoesNotContain(requested, u => u.Contains("unpkg", StringComparison.Ordinal) || u.Contains("jsdelivr", StringComparison.Ordinal));

        var surface = page.Locator(".loc-map canvas");
        await Expect(surface).ToHaveAttributeAsync("role", "group");
        await Expect(surface).ToHaveAttributeAsync("aria-roledescription", "map");
        await Expect(surface).ToHaveAttributeAsync("aria-label", LocationName);
        await Expect(page.Locator(".loc-map-pin")).ToHaveAttributeAsync("aria-label", $"{LocationName} pin");

        var link = page.Locator(".loc-map-caption a");
        await Expect(link).ToBeVisibleAsync();
        Assert.Contains("noopener", await link.GetAttributeAsync("rel"));
        Assert.Contains("noreferrer", await link.GetAttributeAsync("rel"));
        Assert.Equal("_blank", await link.GetAttributeAsync("target"));
        await Expect(page.Locator(".loc-map-caption")).ToContainTextAsync("OpenStreetMap");
        await page.CloseAsync();
    }

    // ── AC 3 ──────────────────────────────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task Keyboard_reaches_every_part_in_order_and_the_popup_returns_focus_to_the_pin()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var page = await OpenMapAsync();

        await page.Locator(".loc-map canvas").FocusAsync();
        var order = new List<string>();
        for (var i = 0; i < 10; i++)
        {
            order.Add(await FocusedNameAsync(page));
            await page.Keyboard.PressAsync("Tab");
        }

        Assert.Equal([LocationName, $"{LocationName} pin", .. ControlNames], order.Take(9));
        Assert.Contains("OpenStreetMap", order[9], StringComparison.Ordinal);

        var pin = page.Locator(".loc-map-pin");
        await pin.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(pin).ToHaveAttributeAsync("aria-expanded", "true");
        Assert.Equal("Close", await FocusedNameAsync(page));
        await Expect(page.Locator(".loc-map-popup[role=dialog] h3")).ToHaveTextAsync(LocationName);

        await page.Keyboard.PressAsync("Escape");
        await Expect(pin).ToHaveAttributeAsync("aria-expanded", "false");
        Assert.Equal($"{LocationName} pin", await FocusedNameAsync(page));
        await page.CloseAsync();
    }

    // ── AC 1, 22 ─────────────────────────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task The_controls_move_the_map_and_zoom_in_stops_at_24()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var page = await OpenMapAsync();
        var pin = page.Locator(".loc-map-pin");

        // Measured inside the frame once the map has settled: a pan eases over several frames, and the click that
        // starts it may scroll the page, which moves a viewport bounding box without the map moving at all.
        await page.Locator(".loc-map-frame").ScrollIntoViewIfNeededAsync();
        await WaitForMapToSettleAsync(page);
        var before = await page.EvaluateAsync<double[]>(PinInFrame);
        await Control(page, "Pan north").ClickAsync();
        try
        {
            await page.WaitForFunctionAsync(
                $"([y]) => ({PinInFrame})()[1] > y + 20", new object[] { before[1] }, new() { Timeout = 10_000 });
        }
        catch (TimeoutException)
        {
            var after = await page.EvaluateAsync<double[]>(PinInFrame);
            Assert.Fail($"Pan north should move the pin down the frame: it went from y {before[1]} to y {after[1]}.");
        }

        await Control(page, "Re-centre on pin").ClickAsync();
        await Expect(pin).ToHaveCountAsync(1);
        await WaitForMapToSettleAsync(page);
        var centred = await page.EvaluateAsync<double[]>(PinInFrame);
        Assert.InRange(centred[1], before[1] - 2, before[1] + 2);

        // From the start zoom of 14 to MapLibre's ceiling of 24: ten steps, and only the tenth disables it.
        // Each step is awaited: a step is rounded from the CURRENT zoom, so a click mid-animation lands short.
        var zoomIn = Control(page, "Zoom in");
        var host = page.Locator(".loc-map-host");
        for (var z = 15; z <= 24; z++)
        {
            await Expect(zoomIn).Not.ToHaveAttributeAsync("aria-disabled", "true");
            await zoomIn.ClickAsync();
            await Expect(host).ToHaveAttributeAsync("data-zoom", $"{z}.00");
        }
        await Expect(zoomIn).ToHaveAttributeAsync("aria-disabled", "true");
        // aria-disabled, not disabled: it keeps focus, and activating it does nothing. (Playwright will not
        // click an aria-disabled control, which is why this presses Enter on it instead.)
        await zoomIn.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        Assert.Equal("Zoom in", await FocusedNameAsync(page));
        await Expect(zoomIn).ToHaveAttributeAsync("aria-disabled", "true");
        await Expect(Control(page, "Zoom out")).Not.ToHaveAttributeAsync("aria-disabled", "true");

        await AssertFrameShapeAsync(page);
        await AssertTargetsAsync(page);
        await page.CloseAsync();
    }

    [SkippableFact]
    public async Task At_320_px_every_target_is_at_least_24_px_inside_the_frame_and_the_caption_shows()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var page = await OpenMapAsync(width: 320);

        await AssertFrameShapeAsync(page);
        await AssertTargetsAsync(page);
        await Expect(page.Locator(".loc-map-caption a")).ToBeVisibleAsync();
        await page.CloseAsync();
    }

    // ── AC 2 ──────────────────────────────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task A_plain_wheel_over_the_map_shows_the_apps_gesture_hint()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var page = await OpenMapAsync();
        var frame = page.Locator(".loc-map-frame");
        await frame.ScrollIntoViewIfNeededAsync();
        var box = await frame.BoundingBoxAsync();

        // A quarter in from the right, clear of the pin at the centre and the controls along the top.
        await page.Mouse.MoveAsync(box!.X + box.Width * 0.75f, box.Y + box.Height * 0.75f);
        await page.Mouse.WheelAsync(0, 200);

        // MapLibre flags the hint for 100 ms and the stylesheet holds it for a second before fading, so
        // the check is the opacity a person would see, not the transient class.
        await page.WaitForFunctionAsync(
            "() => { const h = document.querySelector('.loc-map .maplibregl-cooperative-gesture-screen'); return h && Number(getComputedStyle(h).opacity) > 0.9; }",
            null, new() { Timeout = 5_000 });
        await Expect(page.Locator(".loc-map .maplibregl-cooperative-gesture-screen")).ToContainTextAsync("scroll to zoom the map");
        await page.CloseAsync();
    }

    // ── AC 6 (S1) ─────────────────────────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task A_hostile_style_attribution_never_renders()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var dialogs = 0;
        var page = await NewPageAsync(styleAttribution: "<img src=x onerror=\"window.__pwned=1\">");
        page.Dialog += (_, d) => { dialogs++; _ = d.DismissAsync(); };

        await GoToLocationsAsync(page);
        await ExpandAsync(page);
        await WaitReadyAsync(page);

        Assert.Equal(0, await page.Locator(".loc-map img").CountAsync());
        Assert.Null(await page.EvaluateAsync<int?>("() => window.__pwned"));
        Assert.Equal(0, dialogs);
        await Expect(page.Locator(".loc-map-caption")).ToContainTextAsync("OpenStreetMap");
        await page.CloseAsync();
    }

    // ── AC 12, 23 ────────────────────────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task A_blocked_tile_host_fails_in_place_and_try_again_recovers_and_announces()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var blocked = true;
        var page = await NewPageAsync(isBlocked: () => blocked);

        await GoToLocationsAsync(page);
        await ExpandAsync(page);

        var state = page.Locator(".loc-map-state");
        await Expect(state).ToContainTextAsync($"The map for {LocationName} couldn't load.", new() { Timeout = 30_000 });
        await Expect(page.Locator(".loc-map-caption")).ToHaveCountAsync(0);

        blocked = false;
        await state.GetByRole(AriaRole.Button, new() { Name = "Try again" }).ClickAsync();
        await WaitReadyAsync(page);

        await Expect(page.Locator("[role=status][aria-live=polite]").Filter(new() { HasText = $"Map of {LocationName} loaded." }))
            .ToHaveCountAsync(1, new() { Timeout = 15_000 });
        Assert.Equal(LocationName, await FocusedNameAsync(page));
        await page.CloseAsync();
    }

    // ── AC 10 ─────────────────────────────────────────────────────────────────────────────────────

    [SkippableFact]
    public async Task Collapsing_the_card_removes_the_map()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var page = await OpenMapAsync();

        await CollapseAsync(page);

        await Expect(page.Locator(".maplibregl-map")).ToHaveCountAsync(0);
        await page.CloseAsync();
    }

    // ── AC 4 (S2): a hostile location name is text everywhere the map shows it ─────────────────────

    [SkippableFact]
    public async Task A_markup_location_name_is_shown_literally_and_runs_nothing()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        const string hostile = "<img src=x onerror=\"window.__pwned=1\">Cabin";
        var dialogs = 0;
        var page = await NewPageAsync(renameCabinTo: hostile);
        page.Dialog += (_, d) => { dialogs++; _ = d.DismissAsync(); };

        await GoToLocationsAsync(page);
        await ExpandAsync(page);
        await WaitReadyAsync(page);

        await Expect(page.Locator(".loc-map canvas")).ToHaveAttributeAsync("aria-label", hostile);
        await Expect(page.Locator(".loc-map-pin")).ToHaveAttributeAsync("aria-label", $"{hostile} pin");
        await page.Locator(".loc-map-pin").ClickAsync();
        Assert.Equal(hostile, await page.Locator(".loc-map-popup h3").TextContentAsync());

        Assert.Equal(0, await page.Locator(".loc-map img").CountAsync());
        Assert.Null(await page.EvaluateAsync<int?>("() => window.__pwned"));
        Assert.Equal(0, dialogs);
        await page.CloseAsync();
    }

    // ── AC 1: every input moves or zooms, from zoom 14, never past 24 ───────────────────────────

    [SkippableFact]
    public async Task Every_pan_and_zoom_input_moves_the_map()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var page = await OpenMapAsync();
        var host = page.Locator(".loc-map-host");
        await page.Locator(".loc-map-frame").ScrollIntoViewIfNeededAsync();
        await Expect(host).ToHaveAttributeAsync("data-zoom", "14.00");

        async Task AssertMovesAsync(Func<Task> act, string what, int dx, int dy)
        {
            await Control(page, "Re-centre on pin").ClickAsync();
            // A re-centre may ease; the baseline is taken once it has stopped, so its motion cannot pass for the input's.
            await WaitForMapToSettleAsync(page);
            var before = await page.EvaluateAsync<double[]>(PinInFrame);
            await page.EvaluateAsync("() => { window.__locMapPolls = 0; }");
            await act();
            // Wait for the pin itself to have moved the expected way, however long the browser takes to draw it.
            try
            {
                await page.WaitForFunctionAsync(
                    @"([x, y, dx, dy]) => {
                        window.__locMapPolls++;
                        const p = document.querySelector('.loc-map-pin').getBoundingClientRect();
                        const f = document.querySelector('.loc-map-frame').getBoundingClientRect();
                        return Math.sign(Math.round(p.x - f.x - x)) === dx && Math.sign(Math.round(p.y - f.y - y)) === dy;
                    }",
                    new object[] { before[0], before[1], dx, dy },
                    new() { Timeout = 10_000 });
            }
            catch (TimeoutException)
            {
                var after = await page.EvaluateAsync<double[]>(PinInFrame);
                var detail = await page.EvaluateAsync<string>(
                    "() => `${window.__locMapPolls} polls, scrollY ${window.scrollY}, ${document.visibilityState}`");
                Assert.Fail($"{what}: the pin moved from ({before[0]}, {before[1]}) to ({after[0]}, {after[1]}) in the frame ({detail}).");
            }
        }

        await AssertMovesAsync(() => Control(page, "Pan north").ClickAsync(), "Pan north", 0, 1);
        await AssertMovesAsync(() => Control(page, "Pan south").ClickAsync(), "Pan south", 0, -1);
        await AssertMovesAsync(() => Control(page, "Pan west").ClickAsync(), "Pan west", 1, 0);
        await AssertMovesAsync(() => Control(page, "Pan east").ClickAsync(), "Pan east", -1, 0);

        var canvas = page.Locator(".loc-map canvas");
        await AssertMovesAsync(async () => { await canvas.FocusAsync(); await page.Keyboard.PressAsync("ArrowUp"); }, "ArrowUp", 0, 1);
        await AssertMovesAsync(async () => { await canvas.FocusAsync(); await page.Keyboard.PressAsync("ArrowLeft"); }, "ArrowLeft", 1, 0);

        var frame = (await page.Locator(".loc-map-frame").BoundingBoxAsync())!;
        await AssertMovesAsync(async () =>
        {
            await page.Mouse.MoveAsync(frame.X + frame.Width * 0.7f, frame.Y + frame.Height * 0.7f);
            await page.Mouse.DownAsync();
            await page.Mouse.MoveAsync(frame.X + frame.Width * 0.7f - 80, frame.Y + frame.Height * 0.7f - 40, new() { Steps = 8 });
            await page.Mouse.UpAsync();
        }, "Drag", -1, -1);

        await Control(page, "Re-centre on pin").ClickAsync();
        await canvas.FocusAsync();
        await page.Keyboard.PressAsync("Equal");
        await Expect(host).ToHaveAttributeAsync("data-zoom", "15.00");
        await page.Keyboard.PressAsync("Minus");
        await Expect(host).ToHaveAttributeAsync("data-zoom", "14.00");

        await Control(page, "Zoom out").ClickAsync();
        await Expect(host).ToHaveAttributeAsync("data-zoom", "13.00");

        // Every zoom frame writes data-zoom, so an observer sees each value the wheel passes through, not only the last.
        await page.EvaluateAsync(@"() => {
            const host = document.querySelector('.loc-map-host');
            window.__locMapMaxZoom = parseFloat(host.dataset.zoom);
            new MutationObserver(() => {
                window.__locMapMaxZoom = Math.max(window.__locMapMaxZoom, parseFloat(host.dataset.zoom));
            }).observe(host, { attributes: true, attributeFilter: ['data-zoom'] });
        }");
        await page.Mouse.MoveAsync(frame.X + frame.Width * 0.7f, frame.Y + frame.Height * 0.7f);
        await page.Keyboard.DownAsync("Control");
        for (var i = 0; i < 12; i++)
        {
            await page.Mouse.WheelAsync(0, -300);
        }

        await page.Keyboard.UpAsync("Control");
        // The zoom has started once it leaves 13; it has finished once nothing moves for a run of frames.
        await page.WaitForFunctionAsync(
            "() => parseFloat(document.querySelector('.loc-map-host').dataset.zoom) > 13",
            null,
            new() { Timeout = 10_000 });
        await WaitForMapToSettleAsync(page);
        var zoomed = double.Parse((await host.GetAttributeAsync("data-zoom"))!, System.Globalization.CultureInfo.InvariantCulture);
        var highest = await page.EvaluateAsync<double>("() => window.__locMapMaxZoom");
        Assert.True(zoomed > 13.0, $"Ctrl + wheel should zoom in, zoom is {zoomed}.");
        Assert.True(highest <= 24.0, $"Zoom passed the cap: it reached {highest}.");
        await page.CloseAsync();
    }

    // ── AC 12, 13 and the context window: the thresholds in location-map.js, in a real browser ────

    [SkippableFact]
    public async Task Tile_errors_before_ready_fail_the_map_in_place()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var page = await NewPageAsync(tilesFail: () => true);

        await GoToLocationsAsync(page);
        await ExpandAsync(page);

        await Expect(page.Locator(".loc-map-state")).ToContainTextAsync($"The map for {LocationName} couldn't load.", new() { Timeout = 30_000 });
        await Expect(page.Locator(".maplibregl-map")).ToHaveCountAsync(0);
        await page.CloseAsync();
    }

    [SkippableFact]
    public async Task Tile_errors_after_ready_degrade_once_and_clear_after_30_seconds()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var failing = false;
        var page = await NewPageAsync(tilesFail: () => failing);
        await GoToLocationsAsync(page);
        await ExpandAsync(page);
        await WaitReadyAsync(page);

        failing = true;
        var alert = page.Locator(".loc-map-alert");
        for (var i = 0; i < 6 && await alert.CountAsync() == 0; i++)
        {
            await Control(page, i % 2 == 0 ? "Zoom out" : "Pan east").ClickAsync();
            // Moves on as soon as the alert is up; otherwise the next input asks for more (failing) tiles.
            try
            {
                await alert.WaitForAsync(new() { State = WaitForSelectorState.Attached, Timeout = 500 });
            }
            catch (TimeoutException)
            {
            }
        }

        await Expect(alert).ToContainTextAsync("Some map tiles didn't load.", new() { Timeout = 10_000 });
        Assert.Null(await alert.GetAttributeAsync("role"));
        await Expect(page.Locator(".loc-map canvas")).ToHaveCountAsync(1);
        await Expect(page.Locator("[role=status][aria-live=polite]").Filter(new() { HasText = $"Map of {LocationName}: some tiles didn't load." }))
            .ToHaveCountAsync(1);

        failing = false;
        await Expect(alert).ToHaveCountAsync(0, new() { Timeout = 40_000 });
        await Expect(page.Locator(".loc-map-caption")).ToBeVisibleAsync();
        await page.CloseAsync();
    }

    [SkippableFact]
    public async Task No_load_within_15_seconds_is_a_timeout_failure()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var page = await NewPageAsync(styleDelay: TimeSpan.FromSeconds(20));

        await GoToLocationsAsync(page);
        await ExpandAsync(page);

        await Expect(page.Locator(".loc-map-state")).ToContainTextAsync($"The map for {LocationName} couldn't load.", new() { Timeout = 19_000 });
        await page.CloseAsync();
    }

    [SkippableFact]
    public async Task A_lost_context_not_restored_within_3_seconds_shows_webgl_unavailable()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var page = await OpenMapAsync();

        await LoseContextAsync(page);

        await Expect(page.Locator(".loc-map-state")).ToContainTextAsync("This browser can't draw maps", new() { Timeout = 10_000 });
        await Expect(page.Locator(".maplibregl-map")).ToHaveCountAsync(0);
        await page.CloseAsync();
    }

    [SkippableFact]
    public async Task A_context_restored_in_time_recreates_the_map_and_keeps_focus_on_it()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var page = await OpenMapAsync();
        await page.Locator(".loc-map canvas").FocusAsync();

        await LoseContextAsync(page);
        // Restore only once the map has seen the loss: a restore that lands first finds no pending timer and is ignored.
        await page.WaitForFunctionAsync("() => window.__locMapContextLost === true", null, new() { Timeout = 2_000 });
        await page.EvaluateAsync("() => window.__locMapLoseContext.restoreContext()");

        await WaitReadyAsync(page);
        await Expect(page.Locator(".loc-map canvas")).ToHaveCountAsync(1);
        await Expect(page.Locator(".loc-map-state")).ToHaveCountAsync(0);
        await page.WaitForFunctionAsync("() => document.activeElement?.tagName === 'CANVAS'", null, new() { Timeout = 15_000 });
        await page.CloseAsync();
    }

    [SkippableFact]
    public async Task Try_again_that_fails_again_moves_focus_to_the_state_box()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        var page = await NewPageAsync(isBlocked: () => true);
        await GoToLocationsAsync(page);
        await ExpandAsync(page);
        var state = page.Locator(".loc-map-state");
        await Expect(state).ToContainTextAsync($"The map for {LocationName} couldn't load.", new() { Timeout = 30_000 });

        await state.GetByRole(AriaRole.Button, new() { Name = "Try again" }).ClickAsync();

        await Expect(state).ToContainTextAsync($"The map for {LocationName} couldn't load.", new() { Timeout = 30_000 });
        await page.WaitForFunctionAsync("() => document.activeElement?.classList.contains('loc-map-state')", null, new() { Timeout = 10_000 });
        await page.CloseAsync();
    }

    /// <summary>
    /// Waits until the pin's position and <c>data-zoom</c> have stayed the same for ten animation frames in a row —
    /// an easing re-centre or zoom changes one of them every frame, so a run of unchanged frames means it has ended.
    /// </summary>
    private static async Task WaitForMapToSettleAsync(IPage page)
    {
        await page.EvaluateAsync("() => { window.__locMapSettle = { key: null, frames: 0 }; }");
        await page.WaitForFunctionAsync(
            @"() => {
                const pin = document.querySelector('.loc-map-pin').getBoundingClientRect();
                const key = `${pin.x},${pin.y},${document.querySelector('.loc-map-host').dataset.zoom}`;
                const s = window.__locMapSettle;
                if (s.key === key) { s.frames++; } else { s.key = key; s.frames = 0; }
                return s.frames >= 10;
            }",
            null,
            new() { Timeout = 10_000 }); // with no PollingInterval, Playwright polls once per animation frame
    }

    /// <summary>
    /// Loses the map's WebGL context. <c>window.__locMapContextLost</c> turns true once the loss event has been
    /// dispatched; this listener is registered after the map's own, so the map has handled it by then.
    /// </summary>
    private static Task LoseContextAsync(IPage page) => page.EvaluateAsync(@"() => {
        const canvas = document.querySelector('.loc-map canvas');
        window.__locMapContextLost = false;
        canvas.addEventListener('webglcontextlost', () => { window.__locMapContextLost = true; }, { once: true });
        const gl = canvas.getContext('webgl2') || canvas.getContext('webgl');
        window.__locMapLoseContext = gl.getExtension('WEBGL_lose_context');
        window.__locMapLoseContext.loseContext();
    }");

    // ── Helpers ───────────────────────────────────────────────────────────────────────────────────

    private async Task<IPage> OpenMapAsync(int width = 1280)
    {
        var page = await NewPageAsync();
        await page.SetViewportSizeAsync(width, 900);
        await GoToLocationsAsync(page);
        await ExpandAsync(page);
        await WaitReadyAsync(page);
        return page;
    }

    private static async Task<IPage> NewPageAsync(
        Func<bool>? isBlocked = null,
        string? styleAttribution = null,
        Func<bool>? tilesFail = null,
        TimeSpan? styleDelay = null,
        string? renameCabinTo = null)
    {
        var page = await browserContext!.NewPageAsync();
        var style = styleAttribution is null
            ? JsonSerializer.Serialize(TestStyle)
            : JsonSerializer.Serialize(TestStyle).Replace(
                "\"type\":\"vector\"", $"\"type\":\"vector\",\"attribution\":{JsonSerializer.Serialize(styleAttribution)}",
                StringComparison.Ordinal);
        style = style.Replace("\"sourceLayer\"", "\"source-layer\"", StringComparison.Ordinal);

        await page.RouteAsync(TileHost, async route =>
        {
            if (isBlocked?.Invoke() == true)
            {
                await route.AbortAsync();
                return;
            }

            var cors = new Dictionary<string, string> { ["access-control-allow-origin"] = "*" };
            if (route.Request.Url.Contains("/styles/", StringComparison.Ordinal))
            {
                if (styleDelay is { } delay)
                {
                    await Task.Delay(delay);
                }

                await route.FulfillAsync(new() { Status = 200, ContentType = "application/json", Body = style, Headers = cors });
                return;
            }

            if (tilesFail?.Invoke() == true)
            {
                await route.FulfillAsync(new() { Status = 500, Body = "tile error", Headers = cors });
                return;
            }

            // An empty vector tile: valid, with no features.
            await route.FulfillAsync(new() { Status = 200, ContentType = "application/x-protobuf", BodyBytes = [], Headers = cors });
        });

        // The shipped dark basemap is a same-origin style file (/maps/odyssey-dark.json) whose sources still
        // point at the tile host; answer it with the same local style so a dark-mode run never reaches out.
        // It is blocked and delayed exactly like the remote style, so a test of either holds in both themes.
        await page.RouteAsync("**/maps/odyssey-dark.json", async route =>
        {
            if (isBlocked?.Invoke() == true)
            {
                await route.AbortAsync();
                return;
            }

            if (styleDelay is { } delay)
            {
                await Task.Delay(delay);
            }

            await route.FulfillAsync(new() { Status = 200, ContentType = "application/json", Body = style });
        });

        if (renameCabinTo is not null)
        {
            // The list the page renders, with the seeded Cabin renamed in flight — no stored row is touched.
            await page.RouteAsync(new System.Text.RegularExpressions.Regex(@"/api/locations(\?|$)"), async route =>
            {
                var response = await route.FetchAsync();
                var body = (await response.TextAsync()).Replace(
                    $"\"name\":\"{LocationName}\"", $"\"name\":{JsonSerializer.Serialize(renameCabinTo)}", StringComparison.Ordinal);
                await route.FulfillAsync(new() { Response = response, Body = body });
            });
        }

        return page;
    }

    private static async Task GoToLocationsAsync(IPage page)
    {
        await page.GotoAsync("/locations");
        await Trigger(page).WaitForAsync(new LocatorWaitForOptions { Timeout = 60_000 });
    }

    private static ILocator Trigger(IPage page) =>
        page.Locator(".odc-record-trigger", new PageLocatorOptions { HasText = LocationName }).First;

    private static async Task ExpandAsync(IPage page)
    {
        var trigger = Trigger(page);
        if (await trigger.GetAttributeAsync("aria-expanded") != "true")
        {
            await trigger.ClickAsync();
        }

        await Expect(trigger).ToHaveAttributeAsync("aria-expanded", "true");
    }

    private static async Task CollapseAsync(IPage page)
    {
        var trigger = Trigger(page);
        if (await trigger.GetAttributeAsync("aria-expanded") == "true")
        {
            await trigger.ClickAsync();
        }

        await Expect(trigger).ToHaveAttributeAsync("aria-expanded", "false");
    }

    private static async Task WaitReadyAsync(IPage page) =>
        await Expect(page.Locator(".loc-map-caption")).ToBeVisibleAsync(new() { Timeout = 30_000 });

    private static ILocator Control(IPage page, string name) =>
        page.Locator(".loc-map").GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

    private static Task<string> FocusedNameAsync(IPage page) =>
        page.EvaluateAsync<string>("() => { const a = document.activeElement; return (a.getAttribute('aria-label') || a.textContent || '').trim(); }");

    private static bool IsMapAsset(string url) =>
        url.Contains("/lib/maplibre-gl/", StringComparison.Ordinal)
        || url.Contains("/js/location-map", StringComparison.Ordinal)
        || url.Contains("/css/location-map", StringComparison.Ordinal);

    /// <summary>
    /// The frame is full width at 4:3, capped at 70vh, never below 256 px (design system · LocationMap →
    /// Frame). <c>LocationMapFrameCssTests</c> pins the declarations; this pins what the browser lays out.
    /// </summary>
    private static async Task AssertFrameShapeAsync(IPage page)
    {
        var shape = await page.EvaluateAsync<double[]>(
            "() => { const r = document.querySelector('.loc-map-frame').getBoundingClientRect(); return [r.width, r.height, window.innerHeight]; }");
        var expected = Math.Max(256, Math.Min(shape[0] * 3 / 4, shape[2] * 0.7));
        Assert.True(Math.Abs(shape[1] - expected) <= 2, $"The frame is {shape[0]}×{shape[1]}; expected a height of {expected} (4:3, at most 70vh, at least 256 px).");
    }

    /// <summary>The pin, the seven controls and Close are each at least 24 × 24 CSS px, inside the frame (AC 22).</summary>
    private static async Task AssertTargetsAsync(IPage page)
    {
        await page.Locator(".loc-map-pin").ClickAsync();
        await Expect(page.Locator(".loc-map-popup-close")).ToBeVisibleAsync();

        // One snapshot, after the click has scrolled the page, so every box shares one coordinate frame.
        var rects = await page.EvaluateAsync<Dictionary<string, double[]>>(@"names => {
            const map = document.querySelector('.loc-map');
            const box = el => { const r = el.getBoundingClientRect(); return [r.x, r.y, r.width, r.height]; };
            const out = { frame: box(map.querySelector('.loc-map-frame')), pin: box(map.querySelector('.loc-map-pin')),
                          Close: box(map.querySelector('.loc-map-popup-close')) };
            for (const n of names) out[n] = box([...map.querySelectorAll('button')].find(b => b.getAttribute('aria-label') === n));
            return out;
        }", ControlNames);

        var frame = rects["frame"];
        foreach (var (name, b) in rects.Where(r => r.Key != "frame"))
        {
            Assert.True(b[2] >= 24 && b[3] >= 24, $"{name} is {b[2]}×{b[3]}, under 24×24.");
            Assert.True(
                b[0] >= frame[0] - 0.5 && b[1] >= frame[1] - 0.5
                && b[0] + b[2] <= frame[0] + frame[2] + 0.5 && b[1] + b[3] <= frame[1] + frame[3] + 0.5,
                $"{name} [{string.Join(", ", b)}] lies outside the frame [{string.Join(", ", frame)}].");
        }

        var pad = rects["Pan east"];
        var zoom = rects["Zoom in"];
        Assert.True(pad[0] + pad[2] < zoom[0], "The pan pad and the zoom column overlap.");
        await page.Keyboard.PressAsync("Escape");
    }
}
