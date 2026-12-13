namespace Odyssey.Core.Tests;

/// <summary>
/// A clock that reads the time from <paramref name="inner"/> but fires every timer at once, so a
/// <c>Task.Delay(span, time)</c> in the code under test returns without waiting in real time.
/// </summary>
/// <remarks>
/// <see cref="ManualTime"/> overrides only <see cref="TimeProvider.GetUtcNow"/>, so its timers are the system's:
/// <c>WeatherScheduleJob</c>'s one-second <c>RequestSpacing</c> between MET requests was a real second, which made
/// <see cref="WeatherFeedServiceTests"/> about three minutes of sleeping (issue #725). The clock the job reads
/// does not move during the delay either way, so a test sees the same times and the same requests.
/// </remarks>
internal sealed class NoWaitTimeProvider(TimeProvider inner) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

    public override TimeZoneInfo LocalTimeZone => inner.LocalTimeZone;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        System.CreateTimer(callback, state, dueTime == Timeout.InfiniteTimeSpan ? dueTime : TimeSpan.Zero, period);
}
