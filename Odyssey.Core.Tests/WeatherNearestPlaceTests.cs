using Microsoft.EntityFrameworkCore;
using Odyssey.Core.Journal;
using Odyssey.Core.Locations;
using Odyssey.Core.Weather;
using Odyssey.Dtos.Weather;
using Odyssey.Dtos.Locations;
using Xunit;

namespace Odyssey.Core.Tests;

/// <summary>
/// Issue #665 — a place uses its NEAREST weather point within the admin cutoff, per data kind, computed at read time.
/// Nothing links a place to a point; a place with coordinates and no point in range shows no weather and never falls
/// back; a place without coordinates (or no place) falls through to the preference, then the household default.
/// </summary>
public class WeatherNearestPlaceTests
{
    private static readonly DateTime Noon = new(2026, 10, 23, 12, 0, 0, DateTimeKind.Utc);

    // ── ResolvedFrom on the hourly and daily reads (unchanged by #665) ────────────────────────────

    [Fact]
    public async Task Hourly_and_daily_say_Explicit_for_a_named_point_and_Household_for_the_default()
    {
        using var h = new WeatherTestHarness();
        var named = await h.EnableAsync("Cabin");
        var household = await h.EnableAsync("Home", latitude: 61m);
        h.Settings.Value = h.Settings.Value with { HouseholdDefaultPointId = household.Id };

        var hourlyNamed = await h.Read(h.NewContext()).HourlyAsync(Hourly(named.Id), "u1", CancellationToken.None);
        var hourlyDefault = await h.Read(h.NewContext()).HourlyAsync(Hourly(null), "u1", CancellationToken.None);
        var dailyNamed = await h.Read(h.NewContext()).DailyAsync(Daily(named.Id), "u1", CancellationToken.None);
        var dailyDefault = await h.Read(h.NewContext()).DailyAsync(Daily(null), "u1", CancellationToken.None);

        Assert.Equal((WeatherResolvedFrom.Explicit, named.Id), (hourlyNamed.ResolvedFrom!.Value, hourlyNamed.Point!.WeatherPointId));
        Assert.Equal((WeatherResolvedFrom.Household, household.Id), (hourlyDefault.ResolvedFrom!.Value, hourlyDefault.Point!.WeatherPointId));
        Assert.Equal((WeatherResolvedFrom.Explicit, named.Id), (dailyNamed.ResolvedFrom!.Value, dailyNamed.Point!.WeatherPointId));
        Assert.Equal((WeatherResolvedFrom.Household, household.Id), (dailyDefault.ResolvedFrom!.Value, dailyDefault.Point!.WeatherPointId));
    }

    [Fact]
    public async Task Hourly_and_daily_with_nothing_to_resolve_are_NoPlace_with_no_ResolvedFrom()
    {
        using var h = new WeatherTestHarness();

        var hourly = await h.Read().HourlyAsync(Hourly(null), "u1", CancellationToken.None);
        var daily = await h.Read().DailyAsync(Daily(null), "u1", CancellationToken.None);

        Assert.Equal((WeatherStatus.NoPlace, (WeatherResolvedFrom?)null), (hourly.Status, hourly.ResolvedFrom));
        Assert.Equal((WeatherStatus.NoPlace, (WeatherResolvedFrom?)null), (daily.Status, daily.ResolvedFrom));
    }

    // ── Event and entry resolution (AC 1–6) ──────────────────────────────────────────────────────

    [Fact]
    public async Task An_event_at_a_place_near_a_point_resolves_Nearest_with_the_place_and_the_distance()
    {
        using var h = new WeatherTestHarness();
        var oslo = await h.EnableAsync("Oslo", tracked: false);
        var street = await h.AddLocationAsync("Storgata 1", latitude: 59.91900m, longitude: 10.75027m);
        var eventId = await AddEventAsync(h, street.LocationId, Noon.AddDays(-2));

        var weather = (await h.Read(h.NewContext()).CalendarEventAsync(eventId, null, "u1", CancellationToken.None))!;

        Assert.Equal(WeatherResolvedFrom.Nearest, weather.ResolvedFrom);
        Assert.Equal(WeatherPlaceMatch.Nearest, weather.PlaceMatch);
        Assert.Equal(oslo.Id, weather.Point!.WeatherPointId);
        Assert.Equal((street.LocationId, "Storgata 1"), (weather.Place!.LocationId, weather.Place.Name));
        Assert.Equal(1, weather.DistanceKm);
    }

    [Fact]
    public async Task A_place_with_no_point_in_range_is_NoNearbyPoint_and_never_falls_back()
    {
        using var h = new WeatherTestHarness();
        var home = await h.EnableAsync("Home");
        h.Settings.Value = h.Settings.Value with { HouseholdDefaultPointId = home.Id };
        await h.Read().SetPreferenceAsync("u1", new UpdateWeatherPreferences { DefaultPointId = home.Id }, CancellationToken.None);
        var far = await h.AddLocationAsync("Far away", latitude: 62m);
        var eventId = await AddEventAsync(h, far.LocationId, Noon.AddDays(-2));
        var entryId = await AddEntryAsync(h, far.LocationId, Noon.AddDays(1));

        var weather = (await h.Read(h.NewContext()).CalendarEventAsync(eventId, null, "u1", CancellationToken.None))!;
        var entry = (await h.Read(h.NewContext()).JournalEntryAsync(entryId, null, "u1", CancellationToken.None))!;

        Assert.Equal(WeatherStatus.NoNearbyPoint, weather.Status);
        Assert.Null(weather.Point);
        Assert.Null(weather.ResolvedFrom);
        Assert.Equal(WeatherPlaceMatch.NoneWithinRange, weather.PlaceMatch);
        Assert.Equal(50, weather.MaxDistanceKm);
        Assert.Equal(far.LocationId, weather.Place!.LocationId);
        Assert.Equal((WeatherStatus.NoNearbyPoint, WeatherPlaceMatch.NoneWithinRange), (entry.Status, entry.PlaceMatch));
    }

    [Fact]
    public async Task The_cutoff_is_the_admin_setting_and_compares_the_displayed_whole_kilometres()
    {
        using var h = new WeatherTestHarness();
        var home = await h.EnableAsync("Home");
        // 2.087° of latitude on WeatherDistance's sphere is 232 whole kilometres.
        var far = await h.AddLocationAsync("Far away", latitude: 62m);
        var eventId = await AddEventAsync(h, far.LocationId, Noon.AddDays(-2));
        var km = WeatherDistance.Km(62m, 10.75027m, 59.91273m, 10.75027m);

        h.Settings.Value = h.Settings.Value with { NearestMaxDistanceKm = km - 1 };
        var outside = (await h.Read(h.NewContext()).CalendarEventAsync(eventId, null, "u1", CancellationToken.None))!;
        h.Settings.Value = h.Settings.Value with { NearestMaxDistanceKm = km };
        var inside = (await h.Read(h.NewContext()).CalendarEventAsync(eventId, null, "u1", CancellationToken.None))!;

        Assert.Equal((WeatherStatus.NoNearbyPoint, km - 1), (outside.Status, outside.MaxDistanceKm));
        Assert.Equal((home.Id, km), (inside.Point!.WeatherPointId, inside.DistanceKm));
    }

    [Fact]
    public async Task A_place_without_coordinates_falls_through_to_the_preference_then_the_household_default()
    {
        using var h = new WeatherTestHarness();
        var home = await h.EnableAsync("Home");
        var cabin = await h.EnableAsync("Cabin", latitude: 61m);
        h.Settings.Value = h.Settings.Value with { HouseholdDefaultPointId = home.Id };
        var bare = await BarePlaceAsync(h, "No coordinates");
        var eventId = await AddEventAsync(h, bare, Noon.AddDays(-2));

        var household = (await h.Read(h.NewContext()).CalendarEventAsync(eventId, null, "u1", CancellationToken.None))!;
        Assert.Equal((WeatherResolvedFrom.Household, home.Id), (household.ResolvedFrom!.Value, household.Point!.WeatherPointId));
        Assert.Equal(WeatherPlaceMatch.NoCoordinates, household.PlaceMatch);
        Assert.Equal(bare, household.Place!.LocationId);
        Assert.Null(household.DistanceKm);

        await h.Read().SetPreferenceAsync("u1", new UpdateWeatherPreferences { DefaultPointId = cabin.Id }, CancellationToken.None);
        var preferred = (await h.Read(h.NewContext()).CalendarEventAsync(eventId, null, "u1", CancellationToken.None))!;
        Assert.Equal((WeatherResolvedFrom.Preferred, cabin.Id), (preferred.ResolvedFrom!.Value, preferred.Point!.WeatherPointId));
    }

    [Fact]
    public async Task A_past_record_matches_the_nearest_history_point_and_an_upcoming_one_the_nearest_forecast_point()
    {
        using var h = new WeatherTestHarness();
        // Nearest is forecast-only; four kilometres further is a history-only point.
        var forecastOnly = await h.EnableAsync("Forecast", history: false);
        var historyOnly = await h.EnableAsync("History", forecast: false, latitude: 59.95m);
        var place = await h.AddLocationAsync("Place");
        var past = await AddEventAsync(h, place.LocationId, Noon.AddDays(-2));
        var upcoming = await AddEventAsync(h, place.LocationId, Noon.AddDays(2));
        var pastEntry = await AddEntryAsync(h, place.LocationId, Noon.AddDays(-1));

        var events = await h.Batch().CalendarEventsAsync([past, upcoming], "u1", CancellationToken.None);
        var entries = await h.Batch().JournalEntriesAsync([pastEntry], "u1", CancellationToken.None);

        Assert.Equal(historyOnly.Id, events.Items.Single(i => i.CalendarEventId == past).Point!.WeatherPointId);
        Assert.Equal(forecastOnly.Id, events.Items.Single(i => i.CalendarEventId == upcoming).Point!.WeatherPointId);
        Assert.Equal(historyOnly.Id, Assert.Single(entries.Items).Point!.WeatherPointId);
        Assert.All(events.Items, i => Assert.Equal((WeatherResolvedFrom.Nearest, WeatherPlaceMatch.Nearest), (i.ResolvedFrom!.Value, i.PlaceMatch!.Value)));
    }

    [Fact]
    public async Task A_history_off_point_serves_history_only_while_a_measured_day_is_stored()
    {
        using var h = new WeatherTestHarness();
        var stored = await h.EnableAsync("Stored", forecast: false, history: false);
        var place = await h.AddLocationAsync("Place");
        var past = await AddEventAsync(h, place.LocationId, Noon.AddDays(-2));

        // A day with only its forecast half does not count.
        await AddDayAsync(h, stored.Id, observed: false);
        var forecastHalf = await h.Batch().CalendarEventsAsync([past], "u1", CancellationToken.None);
        Assert.Equal(WeatherStatus.NoNearbyPoint, Assert.Single(forecastHalf.Items).Status);

        await AddDayAsync(h, stored.Id, observed: true, date: new DateOnly(2026, 9, 2));
        var measured = await h.Batch().CalendarEventsAsync([past], "u1", CancellationToken.None);
        Assert.Equal(stored.Id, Assert.Single(measured.Items).Point!.WeatherPointId);
    }

    [Fact]
    public async Task A_point_being_purged_is_never_matched()
    {
        using var h = new WeatherTestHarness();
        var purging = await h.EnableAsync("Purging");
        var next = await h.EnableAsync("Next", latitude: 59.95m);
        await using (var context = h.NewContext())
        {
            var row = await context.WeatherPoints.SingleAsync(p => p.WeatherPointId == purging.Id);
            row.PurgeStartedAt = Noon;
            row.PurgeMode = WeatherPurgeMode.Full;
            await context.SaveChangesAsync();
        }

        var eventId = await AddEventAsync(h, purging.LocationId, Noon.AddDays(2));
        var weather = await h.Batch().CalendarEventsAsync([eventId], "u1", CancellationToken.None);

        Assert.Equal(next.Id, Assert.Single(weather.Items).Point!.WeatherPointId);
    }

    [Fact]
    public void Equal_distances_break_on_the_ids_ordinal_string_whatever_the_candidate_order()
    {
        var low = new WeatherCandidate(Guid.Parse("0aaaaaaa-0000-0000-0000-000000000000"), "Low", 60m, 10m, "Europe/Oslo", true, true, false, false);
        var high = low with { WeatherPointId = Guid.Parse("f0000000-0000-0000-0000-000000000000"), Name = "High" };

        Assert.Equal(low, NearestWeatherPoint.Nearest(60m, 10m, [high, low], 50, WeatherDataKind.Forecast)!.Point);
        Assert.Equal(low, NearestWeatherPoint.Nearest(60m, 10m, [low, high], 50, WeatherDataKind.Forecast)!.Point);
    }

    [Fact]
    public void The_kind_is_decided_in_the_places_zone()
    {
        // 23:30 UTC on the 22nd is already the 23rd in Oslo (UTC+2 in October), so it is today there, not the past.
        var now = new DateTime(2026, 10, 23, 8, 0, 0, DateTimeKind.Utc);
        var lateEvening = new DateTime(2026, 10, 22, 23, 30, 0, DateTimeKind.Utc);

        Assert.Equal(WeatherDataKind.Forecast, NearestWeatherPoint.KindForInstant(lateEvening, "Europe/Oslo", now));
        Assert.Equal(WeatherDataKind.History, NearestWeatherPoint.KindForInstant(lateEvening, "UTC", now));
        Assert.Equal(WeatherDataKind.History, NearestWeatherPoint.KindForInstant(lateEvening, null, now));
        Assert.Equal(WeatherDataKind.Forecast, NearestWeatherPoint.KindForLastDate(new DateOnly(2026, 10, 23), "Europe/Oslo", now));
        Assert.Equal(WeatherDataKind.History, NearestWeatherPoint.KindForLastDate(new DateOnly(2026, 10, 22), "Europe/Oslo", now));
    }

    [Fact]
    public async Task A_past_event_at_a_forecast_off_points_place_returns_its_stored_history_and_does_not_fall_back()
    {
        using var h = new WeatherTestHarness();
        var home = await h.EnableAsync("Home", latitude: 61m);
        h.Settings.Value = h.Settings.Value with { HouseholdDefaultPointId = home.Id };
        var boat = await h.EnableAsync("Boat", forecast: false);
        var eventId = await AddEventAsync(h, boat.LocationId, Noon.AddDays(-2));

        var weather = (await h.Read(h.NewContext()).CalendarEventAsync(eventId, null, "u1", CancellationToken.None))!;

        Assert.Equal((WeatherResolvedFrom.Nearest, boat.Id), (weather.ResolvedFrom!.Value, weather.Point!.WeatherPointId));
        Assert.Equal(WeatherStatus.NoData, weather.Status);
        Assert.Equal(0, h.Forecasts.Calls);
    }

    [Fact]
    public async Task A_dangling_preference_resolves_as_absent()
    {
        using var h = new WeatherTestHarness();
        var home = await h.EnableAsync("Home");
        var cabin = await h.EnableAsync("Cabin", forecast: false, history: false, latitude: 61m);
        h.Settings.Value = h.Settings.Value with { HouseholdDefaultPointId = home.Id };
        // A stored preference naming a point that is later deleted (the write path would refuse it now).
        await new Odyssey.Core.Preferences.UserPreferencesService(h.Context, h.Time).UpsertServerOwnedAsync(
            "u1", Odyssey.Core.Preferences.UserPreferencesService.WeatherKey, $$"""{"defaultPointId":"{{cabin.Id}}"}""", CancellationToken.None);
        Assert.True(await h.Admin(h.NewContext()).DeleteAsync(cabin.Id, WeatherTestHarness.AdminId, CancellationToken.None));

        Assert.Null((await h.Read(h.NewContext()).PreferencesAsync("u1", CancellationToken.None)).DefaultPoint);
        Assert.Equal(home.Id, (await h.Read(h.NewContext()).ResolveAsync(null, "u1", CancellationToken.None)).Point!.WeatherPointId);
    }

    // ── ExistingLocation.weather (AC 7–10) ───────────────────────────────────────────────────────

    [Fact]
    public async Task The_location_read_carries_the_nearest_points_per_kind_only_with_weather_read()
    {
        using var h = new WeatherTestHarness();
        var point = await h.EnableAsync("Stockholm", forecast: false, zone: "Europe/Stockholm");
        var far = await h.AddLocationAsync("Far", latitude: 62m);
        var bare = await BarePlaceAsync(h, "Bare");
        await AddDayAsync(h, point.Id, observed: true);
        var service = new LocationService(h.NewContext(), h.Time, weatherSettings: h.Settings);

        var withWeather = await service.ListAsync(new LocationsQueryParams(), CancellationToken.None, new LocationClaims { LocationsRead = true, WeatherRead = true });
        var near = withWeather.Items.Single(l => l.LocationId == point.LocationId).Weather!;
        Assert.Equal(WeatherPlaceMatch.Nearest, near.PlaceMatch);
        Assert.Equal(50, near.MaxDistanceKm);
        Assert.Null(near.Forecast);
        Assert.Equal(new MatchedWeatherPoint
        {
            WeatherPointId = point.Id,
            Name = "Stockholm",
            DistanceKm = 0,
            ForecastEnabled = false,
            HistoryEnabled = true,
            HasStoredHistory = true,
            TimeZoneMismatch = false,
        }, near.History);
        Assert.Equal(
            new LocationWeather { PlaceMatch = WeatherPlaceMatch.NoneWithinRange, MaxDistanceKm = 50 },
            withWeather.Items.Single(l => l.LocationId == far.LocationId).Weather);
        Assert.Equal(
            new LocationWeather { PlaceMatch = WeatherPlaceMatch.NoCoordinates, MaxDistanceKm = 50 },
            withWeather.Items.Single(l => l.LocationId == bare).Weather);

        var without = await service.Get(point.LocationId, CancellationToken.None, new LocationClaims { LocationsRead = true });
        Assert.Null(without!.Weather);
        Assert.NotNull(without.WeatherFingerprint);
    }

    [Fact]
    public async Task The_location_read_flags_a_point_kept_in_another_time_zone()
    {
        using var h = new WeatherTestHarness();
        await h.EnableAsync("Stockholm", zone: "Europe/Stockholm");
        var oslo = await h.AddLocationAsync("Oslo place");
        var service = new LocationService(h.NewContext(), h.Time, weatherSettings: h.Settings);

        var read = (await service.Get(oslo.LocationId, CancellationToken.None, LocationClaims.Trusted))!.Weather!;

        Assert.True(read.Forecast!.TimeZoneMismatch);
        Assert.True(read.History!.TimeZoneMismatch);
    }

    [Fact]
    public async Task Merging_and_clearing_coordinates_know_nothing_of_weather()
    {
        using var h = new WeatherTestHarness();
        var source = await h.EnableAsync("Source");
        var target = await h.AddLocationAsync("Target", latitude: 60m, longitude: 11m);
        var service = new LocationService(h.NewContext(), h.Time, weatherSettings: h.Settings);

        var cleared = await service.Update(source.LocationId, new UpdateLocation
        {
            Name = "Source",
            Source = LocationSource.Manual,
        }, WeatherTestHarness.AdminId, CancellationToken.None, LocationClaims.Trusted);
        Assert.False(cleared!.HasCoordinates);
        Assert.Equal(WeatherPlaceMatch.NoCoordinates, (await service.Get(source.LocationId, CancellationToken.None, LocationClaims.Trusted))!.Weather!.PlaceMatch);

        Assert.NotNull(await new LocationService(h.NewContext(), h.Time).MergeAsync(
            source.LocationId, target.LocationId, LocationClaims.Trusted, WeatherTestHarness.AdminId, CancellationToken.None));
    }

    // ── Merge forwarding (issue #665 §8, one hop) ────────────────────────────────────────────────

    [Fact]
    public async Task An_event_and_an_entry_at_a_merged_away_place_resolve_through_the_survivor_single_and_batch()
    {
        using var h = new WeatherTestHarness();
        var oslo = await h.EnableAsync("Oslo");
        // The merged-away place lies far outside the cutoff; only its survivor is near the point.
        var away = await h.AddLocationAsync("Merged away", latitude: 62m);
        var survivor = await h.AddLocationAsync("Survivor", latitude: 59.92m);
        await MergeAsync(h, away.LocationId, survivor.LocationId);
        var eventId = await AddEventAsync(h, away.LocationId, Noon.AddDays(2));
        var entryId = await AddEntryAsync(h, away.LocationId, Noon.AddDays(2));

        var single = (await h.Read(h.NewContext()).CalendarEventAsync(eventId, null, "u1", CancellationToken.None))!;
        var entry = (await h.Read(h.NewContext()).JournalEntryAsync(entryId, null, "u1", CancellationToken.None))!;
        var events = await h.Batch(h.NewContext()).CalendarEventsAsync([eventId], "u1", CancellationToken.None);
        var entries = await h.Batch(h.NewContext()).JournalEntriesAsync([entryId], "u1", CancellationToken.None);
        var batchEvent = Assert.Single(events.Items);
        var batchEntry = Assert.Single(entries.Items);

        Assert.Equal((WeatherPlaceMatch.Nearest, oslo.Id, survivor.LocationId), (single.PlaceMatch!.Value, single.Point!.WeatherPointId, single.Place!.LocationId));
        Assert.Equal((WeatherPlaceMatch.Nearest, oslo.Id, survivor.LocationId), (entry.PlaceMatch!.Value, entry.Point!.WeatherPointId, entry.Place!.LocationId));
        Assert.Equal((WeatherPlaceMatch.Nearest, oslo.Id, survivor.LocationId), (batchEvent.PlaceMatch!.Value, batchEvent.Point!.WeatherPointId, batchEvent.Place!.LocationId));
        Assert.Equal((WeatherPlaceMatch.Nearest, oslo.Id, survivor.LocationId), (batchEntry.PlaceMatch!.Value, batchEntry.Point!.WeatherPointId, batchEntry.Place!.LocationId));
        Assert.Equal("Survivor", single.Place.Name);
    }

    [Fact]
    public async Task A_survivor_without_coordinates_falls_through_to_the_household_default_single_and_batch()
    {
        using var h = new WeatherTestHarness();
        var home = await h.EnableAsync("Home");
        h.Settings.Value = h.Settings.Value with { HouseholdDefaultPointId = home.Id };
        // The merged-away place keeps coordinates near Home; the survivor's (none) decide.
        var away = await h.AddLocationAsync("Merged away", latitude: 59.92m);
        var survivor = await BarePlaceAsync(h, "Bare survivor");
        await MergeAsync(h, away.LocationId, survivor);
        var eventId = await AddEventAsync(h, away.LocationId, Noon.AddDays(2));

        var single = (await h.Read(h.NewContext()).CalendarEventAsync(eventId, null, "u1", CancellationToken.None))!;
        var batch = Assert.Single((await h.Batch(h.NewContext()).CalendarEventsAsync([eventId], "u1", CancellationToken.None)).Items);

        Assert.Equal((WeatherPlaceMatch.NoCoordinates, WeatherResolvedFrom.Household, survivor), (single.PlaceMatch!.Value, single.ResolvedFrom!.Value, single.Place!.LocationId));
        Assert.Equal((WeatherPlaceMatch.NoCoordinates, WeatherResolvedFrom.Household, survivor), (batch.PlaceMatch!.Value, batch.ResolvedFrom!.Value, batch.Place!.LocationId));
        Assert.Null(single.DistanceKm);
    }

    [Fact]
    public async Task Forwarding_is_one_hop_so_a_chain_stops_at_the_first_survivor()
    {
        using var h = new WeatherTestHarness();
        await h.EnableAsync("Oslo");
        // A → B → C: A reads B's position (far away), never C's (near the point). Merge keeps forwarders one hop deep,
        // so a chain is not a shape the app writes; this pins what the read does if one exists.
        var a = await h.AddLocationAsync("A", latitude: 59.92m);
        var b = await h.AddLocationAsync("B", latitude: 62m);
        var c = await h.AddLocationAsync("C", latitude: 59.93m);
        await MergeAsync(h, a.LocationId, b.LocationId);
        await MergeAsync(h, b.LocationId, c.LocationId);
        var eventId = await AddEventAsync(h, a.LocationId, Noon.AddDays(2));

        var single = (await h.Read(h.NewContext()).CalendarEventAsync(eventId, null, "u1", CancellationToken.None))!;
        var batch = Assert.Single((await h.Batch(h.NewContext()).CalendarEventsAsync([eventId], "u1", CancellationToken.None)).Items);

        Assert.Equal((WeatherPlaceMatch.NoneWithinRange, b.LocationId), (single.PlaceMatch!.Value, single.Place!.LocationId));
        Assert.Equal((WeatherPlaceMatch.NoneWithinRange, b.LocationId), (batch.PlaceMatch!.Value, batch.Place!.LocationId));
    }

    // ── Matcher edge cases ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_nearer_point_that_cannot_serve_the_kind_or_lies_beyond_the_cutoff_never_blocks_an_eligible_one_in_range()
    {
        var inRange = new WeatherCandidate(Guid.NewGuid(), "In range", 60.2m, 10m, "Europe/Oslo", true, true, false, false);
        var nearerForecastOff = inRange with { WeatherPointId = Guid.NewGuid(), Name = "Nearer, forecast off", Latitude = 60.01m, ForecastEnabled = false };
        var nearerHistoryOff = inRange with { WeatherPointId = Guid.NewGuid(), Name = "Nearer, history off", Latitude = 60.01m, HistoryEnabled = false };
        var beyond = inRange with { WeatherPointId = Guid.NewGuid(), Name = "Beyond", Latitude = 61m };

        // A 25 km cutoff: In range (22 km) is inside, Beyond (111 km) outside.
        var forecast = NearestWeatherPoint.Nearest(60m, 10m, [beyond, nearerForecastOff, inRange], 25, WeatherDataKind.Forecast);
        var history = NearestWeatherPoint.Nearest(60m, 10m, [beyond, nearerHistoryOff, inRange], 25, WeatherDataKind.History);

        Assert.Equal(inRange, forecast!.Point);
        Assert.Equal(inRange, history!.Point);
        Assert.Null(NearestWeatherPoint.Nearest(60m, 10m, [beyond], 25, WeatherDataKind.Forecast));
    }

    [Fact]
    public async Task A_point_being_purged_is_skipped_for_a_place_on_the_single_read_too()
    {
        using var h = new WeatherTestHarness();
        var purging = await h.EnableAsync("Purging");
        await using (var context = h.NewContext())
        {
            var row = await context.WeatherPoints.SingleAsync(p => p.WeatherPointId == purging.Id);
            row.PurgeStartedAt = Noon;
            row.PurgeMode = WeatherPurgeMode.Full;
            await context.SaveChangesAsync();
        }

        var eventId = await AddEventAsync(h, purging.LocationId, Noon.AddDays(2));
        var weather = (await h.Read(h.NewContext()).CalendarEventAsync(eventId, null, "u1", CancellationToken.None))!;

        Assert.Equal((WeatherStatus.NoNearbyPoint, WeatherPlaceMatch.NoneWithinRange), (weather.Status, weather.PlaceMatch!.Value));
        Assert.Null(weather.Point);
    }

    [Fact]
    public async Task A_place_with_coordinates_but_no_time_zone_counts_as_without_coordinates()
    {
        using var h = new WeatherTestHarness();
        var home = await h.EnableAsync("Home");
        h.Settings.Value = h.Settings.Value with { HouseholdDefaultPointId = home.Id };
        var place = new Odyssey.Context.Location
        {
            LocationId = Guid.NewGuid(),
            Name = "No zone",
            Latitude = 59.92m,
            Longitude = 10.75m,
            CreatedAt = Noon,
            UpdatedAt = Noon,
        };
        h.Context.Locations.Add(place);
        await h.Context.SaveChangesAsync();
        h.Context.ChangeTracker.Clear();
        var eventId = await AddEventAsync(h, place.LocationId, Noon.AddDays(2));

        var single = (await h.Read(h.NewContext()).CalendarEventAsync(eventId, null, "u1", CancellationToken.None))!;
        var batch = Assert.Single((await h.Batch(h.NewContext()).CalendarEventsAsync([eventId], "u1", CancellationToken.None)).Items);

        Assert.Equal((WeatherPlaceMatch.NoCoordinates, WeatherResolvedFrom.Household), (single.PlaceMatch!.Value, single.ResolvedFrom!.Value));
        Assert.Equal((WeatherPlaceMatch.NoCoordinates, WeatherResolvedFrom.Household), (batch.PlaceMatch!.Value, batch.ResolvedFrom!.Value));
    }

    // ── nearby-locations (AC 20) ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Nearby_locations_lists_the_places_whose_nearest_point_is_this_one()
    {
        using var h = new WeatherTestHarness();
        var oslo = await h.EnableAsync("Oslo", history: false);
        var other = await h.EnableAsync("Other", latitude: 60.2m);
        var close = await h.AddLocationAsync("Close", latitude: 59.92m);
        var archived = await h.AddLocationAsync("Archived", latitude: 59.93m, archived: true);
        var nearerOther = await h.AddLocationAsync("Nearer other", latitude: 60.15m);
        var merged = await h.AddLocationAsync("Merged", latitude: 59.92m);
        await using (var context = h.NewContext())
        {
            (await context.Locations.SingleAsync(l => l.LocationId == merged.LocationId)).MergedIntoLocationId = close.LocationId;
            await context.SaveChangesAsync();
        }

        var nearby = (await h.Admin(h.NewContext()).NearbyLocationsAsync(oslo.Id, CancellationToken.None))!;

        Assert.Equal([oslo.LocationId, close.LocationId, archived.LocationId], nearby.Items.Select(i => i.LocationId));
        Assert.All(nearby.Items, i => Assert.Equal((true, false), (i.ServesForecast, i.ServesHistory)));
        Assert.True(nearby.Items.Single(i => i.LocationId == archived.LocationId).Archived);
        Assert.Equal((false, 200, 50), (nearby.Truncated, nearby.Limit, nearby.MaxDistanceKm));
        Assert.DoesNotContain(nearby.Items, i => i.LocationId == nearerOther.LocationId);
        Assert.Contains(nearerOther.LocationId, (await h.Admin(h.NewContext()).NearbyLocationsAsync(other.Id, CancellationToken.None))!.Items.Select(i => i.LocationId));
        Assert.Null(await h.Admin(h.NewContext()).NearbyLocationsAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task Nearby_locations_caps_after_ordering_and_says_it_truncated()
    {
        using var h = new WeatherTestHarness();
        var point = await h.EnableAsync("Point");
        // The point's own place is at distance 0; these follow it at 111 m steps, one more than the cap holds.
        for (var i = 1; i <= WeatherPointService.NearbyLocationsLimit; i++)
        {
            h.Context.Locations.Add(Place($"Place {i:D3}", 59.91273m + (i * 0.001m), 10.75027m));
        }

        await h.Context.SaveChangesAsync();
        h.Context.ChangeTracker.Clear();

        var nearby = (await h.Admin(h.NewContext()).NearbyLocationsAsync(point.Id, CancellationToken.None))!;

        Assert.True(nearby.Truncated);
        Assert.Equal(WeatherPointService.NearbyLocationsLimit, nearby.Items.Count);
        Assert.Equal(point.LocationId, nearby.Items[0].LocationId);
        Assert.DoesNotContain(nearby.Items, i => i.Name == $"Place {WeatherPointService.NearbyLocationsLimit:D3}");
    }

    [Fact]
    public async Task Nearby_locations_finds_a_place_across_the_antimeridian()
    {
        using var h = new WeatherTestHarness();
        var point = await h.EnableAsync("Date line", zone: "Pacific/Fiji", latitude: -17m, longitude: 179.9m);
        var across = await h.AddLocationAsync("Across", latitude: -17m, longitude: -179.9m, zone: "Pacific/Fiji");

        var nearby = (await h.Admin(h.NewContext()).NearbyLocationsAsync(point.Id, CancellationToken.None))!;

        Assert.Contains(across.LocationId, nearby.Items.Select(i => i.LocationId));
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────

    private static Odyssey.Context.Location Place(string name, decimal latitude, decimal longitude) => new()
    {
        LocationId = Guid.NewGuid(),
        Name = name,
        Latitude = latitude,
        Longitude = longitude,
        TimeZoneId = "Europe/Oslo",
        CreatedAt = Noon,
        UpdatedAt = Noon,
    };

    private static async Task MergeAsync(WeatherTestHarness h, Guid from, Guid into)
    {
        await using var context = h.NewContext();
        (await context.Locations.SingleAsync(l => l.LocationId == from)).MergedIntoLocationId = into;
        await context.SaveChangesAsync();
    }

    private static async Task<Guid> BarePlaceAsync(WeatherTestHarness h, string name)
    {
        var bare = new Odyssey.Context.Location { LocationId = Guid.NewGuid(), Name = name, CreatedAt = Noon, UpdatedAt = Noon };
        h.Context.Locations.Add(bare);
        await h.Context.SaveChangesAsync();
        h.Context.ChangeTracker.Clear();
        return bare.LocationId;
    }

    private static async Task AddDayAsync(WeatherTestHarness h, Guid pointId, bool observed, DateOnly? date = null)
    {
        h.Context.WeatherDays.Add(new Odyssey.Context.WeatherDay
        {
            WeatherPointId = pointId,
            LocalDate = date ?? new DateOnly(2026, 9, 1),
            ObservedMeanTempC = observed ? 4 : null,
            ObservedFetchedAtUtc = observed ? Noon : null,
            UpdatedAtUtc = Noon,
        });
        await h.Context.SaveChangesAsync();
        h.Context.ChangeTracker.Clear();
    }

    private static async Task<Guid> AddEventAsync(WeatherTestHarness h, Guid locationId, DateTime start)
    {
        var id = Guid.NewGuid();
        var calendarId = Guid.NewGuid();
        h.Context.Calendars.Add(new Odyssey.Context.Calendar { CalendarId = calendarId, Name = $"Calendar {id:N}" });
        h.Context.CalendarEvents.Add(new Odyssey.Context.CalendarEvent
        {
            CalendarEventId = id,
            CalendarId = calendarId,
            Title = "Walk",
            LocationId = locationId,
            StartDateTime = start,
            EndDateTime = start.AddHours(1),
        });
        await h.Context.SaveChangesAsync();
        h.Context.ChangeTracker.Clear();
        return id;
    }

    private static async Task<Guid> AddEntryAsync(WeatherTestHarness h, Guid locationId, DateTime entryDate)
    {
        var id = Guid.NewGuid();
        h.Context.JournalEntries.Add(new Odyssey.Context.JournalEntry
        {
            JournalEntryId = id,
            ExternalUid = $"urn:uuid:{id}",
            Title = "Entry",
            Content = "Text",
            EntryDate = entryDate,
            LocationId = locationId,
        });
        await h.Context.SaveChangesAsync();
        h.Context.ChangeTracker.Clear();
        return id;
    }

    private static WeatherHourlyQuery Hourly(Guid? pointId) =>
        new() { WeatherPointId = pointId, FromUtc = Noon.AddHours(-6), ToUtc = Noon.AddHours(-1) };

    private static WeatherDailyQuery Daily(Guid? pointId) =>
        new() { WeatherPointId = pointId, From = new DateOnly(2026, 10, 1), To = new DateOnly(2026, 10, 10) };
}
