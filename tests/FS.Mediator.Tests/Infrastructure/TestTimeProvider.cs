using System.Diagnostics;
using Microsoft.Extensions.Time.Testing;

namespace FS.Mediator.Tests.Infrastructure;

/// <summary>
/// <see cref="FakeTimeProvider"/> that also tracks how many timers are currently scheduled.
/// Tests use it to advance virtual time only after the code under test has actually started
/// waiting (Task.Delay, CancellationTokenSource timeouts), so every run follows the same
/// sequence regardless of thread-pool scheduling and no test ever waits on the real clock.
/// </summary>
public sealed class TestTimeProvider : FakeTimeProvider
{
    // Safety net only: a test that never reaches the expected state fails instead of hanging.
    private static readonly TimeSpan StateWaitLimit = TimeSpan.FromSeconds(10);

    private int _pendingTimers;

    public TestTimeProvider() : base(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)) { }

    /// <summary>
    /// Number of timers that are armed and have not fired yet (a fired one-shot timer, such as the one
    /// behind a timed-out CancellationTokenSource, no longer counts even before it is disposed).
    /// </summary>
    public int ActiveTimers => Volatile.Read(ref _pendingTimers);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        // Register the underlying fake timer first and only then count it as pending. Counting first would let a
        // test observe the timer and Advance() before it is registered, so it would be scheduled relative to the
        // already-advanced clock and never fire at the expected point.
        var tracked = new TrackedTimer(this);
        var firesBefore = tracked.FireCount;
        tracked.Inner = base.CreateTimer(_ =>
        {
            tracked.OnFired();
            callback(state);
        }, null, dueTime, period);
        tracked.Arm(dueTime, period, firesBefore);
        return tracked;
    }

    /// <summary>Waits (without advancing time) until at least <paramref name="count"/> timers are scheduled.</summary>
    public Task WaitForTimersAsync(int count = 1) => WaitUntilAsync(() => ActiveTimers >= count, $"{count} active timer(s)");

    /// <summary>
    /// Waits until the code under test schedules a timer, then advances time by <paramref name="amount"/>.
    /// </summary>
    public async Task AdvanceWhenWaitingAsync(TimeSpan amount)
    {
        await WaitForTimersAsync();
        Advance(amount);
    }

    /// <summary>
    /// Repeatedly advances time by <paramref name="step"/> each time the code under test is waiting on a timer,
    /// until <paramref name="task"/> completes. Never advances while no timer is pending.
    /// </summary>
    public async Task<T> RunAsync<T>(Task<T> task, TimeSpan step)
    {
        await DriveAsync(task, step);
        return await task;
    }

    /// <inheritdoc cref="RunAsync{T}(Task{T}, TimeSpan)"/>
    public async Task RunAsync(Task task, TimeSpan step)
    {
        await DriveAsync(task, step);
        await task;
    }

    private async Task DriveAsync(Task task, TimeSpan step)
    {
        while (!task.IsCompleted)
        {
            await WaitUntilAsync(() => task.IsCompleted || ActiveTimers > 0, "task completion or a pending timer");
            if (!task.IsCompleted) Advance(step);
        }
    }

    /// <summary>Yields (no real delay) until <paramref name="condition"/> holds.</summary>
    public static async Task WaitUntilAsync(Func<bool> condition, string description)
    {
        var started = Stopwatch.GetTimestamp();
        while (!condition())
        {
            if (Stopwatch.GetElapsedTime(started) > StateWaitLimit)
                throw new TimeoutException($"Test state not reached: {description}.");
            await Task.Yield();
        }
    }

    private sealed class TrackedTimer(TestTimeProvider owner) : ITimer
    {
        private readonly object _gate = new();
        private bool _pending;
        private bool _periodic;
        private bool _disposed;
        private int _fireCount;

        public ITimer Inner { get; set; } = null!;

        public int FireCount
        {
            get { lock (_gate) return _fireCount; }
        }

        /// <summary>
        /// Marks the timer pending after the inner timer was (re)scheduled. If a one-shot timer already fired
        /// in between (e.g. due time zero), it is not pending.
        /// </summary>
        public void Arm(TimeSpan dueTime, TimeSpan period, int firesBefore)
        {
            lock (_gate)
            {
                if (_disposed) return;
                _periodic = period != Timeout.InfiniteTimeSpan && period > TimeSpan.Zero;
                var firedMeanwhile = _fireCount != firesBefore;
                SetPending(dueTime != Timeout.InfiniteTimeSpan && (_periodic || !firedMeanwhile));
            }
        }

        public void OnFired()
        {
            lock (_gate)
            {
                _fireCount++;
                if (!_periodic) SetPending(false);
            }
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            var firesBefore = FireCount;
            var changed = Inner.Change(dueTime, period);
            Arm(dueTime, period, firesBefore);
            return changed;
        }

        public void Dispose()
        {
            Disarm();
            Inner.Dispose();
        }

        public ValueTask DisposeAsync()
        {
            Disarm();
            return Inner.DisposeAsync();
        }

        private void Disarm()
        {
            lock (_gate)
            {
                SetPending(false);
                _disposed = true;
            }
        }

        private void SetPending(bool pending)
        {
            if (pending == _pending) return;
            _pending = pending;
            if (pending) Interlocked.Increment(ref owner._pendingTimers);
            else Interlocked.Decrement(ref owner._pendingTimers);
        }
    }
}
