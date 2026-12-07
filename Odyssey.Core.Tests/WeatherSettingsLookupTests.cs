using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Odyssey.Context;
using Odyssey.Core.SystemSettings;
using Odyssey.Dtos;
using Xunit;

namespace Odyssey.Core.Tests;

/// <summary>
/// Issue #665: the nearest weather point cutoff on the read path. Its conservative direction is smaller, so a fault
/// never widens which points a place may use: a degraded read resolves to min(last-known-good, default).
/// </summary>
public sealed class WeatherSettingsLookupTests : IDisposable
{
    private readonly OdysseyContext context = new(new DbContextOptionsBuilder<OdysseyContext>()
        .UseInMemoryDatabase($"weather-settings-{Guid.NewGuid():N}").Options);

    private readonly MemoryCache cache = new(new MemoryCacheOptions());

    public void Dispose()
    {
        context.Dispose();
        cache.Dispose();
    }

    private WeatherSettingsLookup Lookup() => new(context, cache, NullLogger<WeatherSettingsLookup>.Instance);

    private async Task SetAsync(string value)
    {
        var row = await context.SystemSettings.FirstOrDefaultAsync(r => r.Key == SystemSettingsKeys.WeatherNearestMaxDistanceKm);
        if (row is null)
        {
            context.SystemSettings.Add(new SystemSetting { Key = SystemSettingsKeys.WeatherNearestMaxDistanceKm, Value = value });
        }
        else
        {
            row.Value = value;
        }

        await context.SaveChangesAsync();
        cache.Remove(WeatherSettingsLookup.CacheKey); // what a settings save evicts
    }

    [Fact]
    public async Task An_unseeded_store_reads_the_shipped_cutoff_and_is_healthy()
    {
        var settings = await Lookup().GetAsync();

        Assert.Equal(SystemSettingsDefaults.WeatherNearestMaxDistanceKm, settings.NearestMaxDistanceKm);
        Assert.False(settings.IsDegraded);
    }

    [Theory]
    [InlineData(120, SystemSettingsDefaults.WeatherNearestMaxDistanceKm)]
    [InlineData(20, 20)]
    public async Task A_degraded_cutoff_is_the_smaller_of_last_known_good_and_the_default(int lastKnownGood, int expected)
    {
        await SetAsync($"{lastKnownGood}");
        var lookup = Lookup();
        Assert.Equal(lastKnownGood, (await lookup.GetAsync()).NearestMaxDistanceKm);

        await SetAsync("not a number");
        var degraded = await lookup.GetAsync();

        Assert.True(degraded.IsDegraded);
        Assert.Equal(expected, degraded.NearestMaxDistanceKm);
    }

    [Fact]
    public async Task A_cold_degraded_read_uses_the_default_and_a_degraded_read_is_not_cached()
    {
        await SetAsync("garbage");
        var lookup = Lookup();

        var degraded = await lookup.GetAsync();
        Assert.True(degraded.IsDegraded);
        Assert.Equal(SystemSettingsDefaults.WeatherNearestMaxDistanceKm, degraded.NearestMaxDistanceKm);

        // No eviction: the degraded answer was not cached, so the fix is read at once.
        var row = await context.SystemSettings.SingleAsync(r => r.Key == SystemSettingsKeys.WeatherNearestMaxDistanceKm);
        row.Value = "30";
        await context.SaveChangesAsync();
        var healed = await lookup.GetAsync();
        Assert.False(healed.IsDegraded);
        Assert.Equal(30, healed.NearestMaxDistanceKm);
    }

    [Theory]
    [InlineData("0", SystemSettingsBounds.WeatherNearestMaxDistanceKmMin)]
    [InlineData("9000", SystemSettingsBounds.WeatherNearestMaxDistanceKmMax)]
    public async Task An_out_of_range_cutoff_reads_the_nearer_bound_without_degrading(string stored, int expected)
    {
        await SetAsync(stored);

        var settings = await Lookup().GetAsync();

        Assert.Equal(expected, settings.NearestMaxDistanceKm);
        Assert.False(settings.IsDegraded);
    }
}
