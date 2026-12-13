using System.Collections.Concurrent;
using Microsoft.Extensions.Time.Testing;

namespace Odyssey.Core.Tests;

// The library's FakeTimeProvider fires its timers only when a test advances the clock. That suits a test that drives
// time step by step; the two below serve tests that await a whole run while code under test waits on a timer, and
// differ from the library type only in when those timers fire. Prefer a plain FakeTimeProvider everywhere else.

/// <summary>
/// A <see cref="FakeTimeProvider"/> whose timers run on the system clock: "now" stays where the test puts it, while
/// a short wait in the code under test (a request spacing, a retry delay) elapses in real time.
/// </summary>
internal sealed class SystemTimerClock(DateTimeOffset start) : FakeTimeProvider(start)
{
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        System.CreateTimer(callback, state, dueTime, period);
}

/// <summary>
/// A <see cref="FakeTimeProvider"/> whose timers fire at once and record what they were asked to wait, so the price
/// transport's retry back-off and pacing are asserted by their requested length rather than slept through. The
/// library's own timers fire only when a test advances the clock, which a test awaiting the whole run cannot do.
/// When <see cref="Jumping"/> is set (issue #447 A7), each timer also moves the clock forward by its due time, so a
/// paced run takes no wall time and the spacing it kept can be read off the clock.
/// </summary>
internal sealed class ImmediateTimerClock(DateTimeOffset start) : FakeTimeProvider(start)
{
    private readonly ConcurrentQueue<TimeSpan> requestedDelays = new();

    public ImmediateTimerClock(DateTime startUtc)
        : this(new DateTimeOffset(startUtc, TimeSpan.Zero))
    {
    }

    public bool Jumping { get; set; }

    public IReadOnlyList<TimeSpan> RequestedDelays => [.. requestedDelays];

    /// <summary>The current time as a UTC <see cref="DateTime"/>, the shape the stored columns use.</summary>
    public DateTime UtcNow => GetUtcNow().UtcDateTime;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        requestedDelays.Enqueue(dueTime);
        if (dueTime == Timeout.InfiniteTimeSpan)
        {
            return System.CreateTimer(callback, state, dueTime, period);
        }

        if (!Jumping)
        {
            return System.CreateTimer(callback, state, TimeSpan.Zero, period);
        }

        Advance(dueTime);
        ThreadPool.QueueUserWorkItem(_ => callback(state));
        return new FiredTimer();
    }

    private sealed class FiredTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => false;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
