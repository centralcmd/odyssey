using Odyssey.Core.Jobs;
using Odyssey.Dtos.Application;
using Xunit;

namespace Odyssey.Core.Tests.Jobs;

/// <summary>
/// A burst reads as working while its last work is within two ticks, never less than a minute, and the exclusive
/// passes are the three jobs whose scheduled run is not a burst.
/// </summary>
public class JobCatalogueActiveWindowTests
{
    private static JobCatalogueEntry WithTick(TimeSpan tick) =>
        JobCatalogue.Get(JobType.Weather) with { Tick = tick };

    [Theory]
    [InlineData(2, 60)]
    [InlineData(30, 60)]
    [InlineData(31, 62)]
    [InlineData(60, 120)]
    [InlineData(300, 600)]
    public void The_active_window_is_two_ticks_with_a_one_minute_floor(int tickSeconds, int windowSeconds) =>
        Assert.Equal(TimeSpan.FromSeconds(windowSeconds), WithTick(TimeSpan.FromSeconds(tickSeconds)).ActiveWindow);

    [Fact]
    public void Only_the_exclusive_passes_run_outside_bursts()
    {
        Assert.Equal(
            [JobType.ExchangeRateSync, JobType.FileStorageMaintenance, JobType.InstrumentPriceSync],
            JobCatalogue.Entries.Where(e => !e.RunsInBursts).Select(e => e.JobType).Order());
    }
}
