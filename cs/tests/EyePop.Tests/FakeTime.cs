namespace EyePop.Tests;

/// <summary>A clock the test moves. Timers and Task.Delay fire only when time is advanced.</summary>
internal sealed class FakeTime : TimeProvider
{
    public static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly object _sync = new();
    private readonly List<FakeTimer> _timers = new();
    private DateTimeOffset _now = Start;
    private TimeSpan _wallOffset;
    private bool _throwOnNow;

    /// <summary>The next read of the clock throws, as a bug in code the Pipeline runs under its lock would.</summary>
    public void ThrowOnNextNow() { lock (_sync) _throwOnNow = true; }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_sync)
        {
            if (_throwOnNow)
            {
                _throwOnNow = false;
                throw new InvalidOperationException("the clock broke");
            }
            return _now + _wallOffset;
        }
    }

    /// <summary>The wall clock jumps while the monotonic clock, and every timer, stand still.</summary>
    public void JumpWallClock(TimeSpan by) { lock (_sync) _wallOffset += by; }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() { lock (_sync) return (_now - Start).Ticks; }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new FakeTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>Whether a timer is waiting that <see cref="Advance"/> by this much would fire. Tests wait for it instead of sleeping.</summary>
    public bool HasTimerWithin(TimeSpan by)
    {
        lock (_sync) return _timers.Any(t => t.Due <= _now + by);
    }

    /// <summary>Moves the clock in steps so a timer set by a fired timer still fires in order.</summary>
    public void Advance(TimeSpan by)
    {
        DateTimeOffset target;
        lock (_sync) target = _now + by;
        while (true)
        {
            FakeTimer? due;
            lock (_sync)
            {
                due = _timers.Where(t => t.Due <= target).OrderBy(t => t.Due).FirstOrDefault();
                if (due is null) { _now = target; return; }
                _now = due.Due > _now ? due.Due : _now;
                _timers.Remove(due);
            }
            due.Fire();
        }
    }

    private sealed class FakeTimer(FakeTime owner, TimerCallback callback, object? state) : ITimer
    {
        public DateTimeOffset Due { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._sync)
            {
                owner._timers.Remove(this);
                if (dueTime == Timeout.InfiniteTimeSpan) return true;
                Due = owner._now + dueTime;
                owner._timers.Add(this);
            }
            return true;
        }

        public void Fire() => callback(state);

        public void Dispose() { lock (owner._sync) owner._timers.Remove(this); }

        public ValueTask DisposeAsync() { Dispose(); return default; }
    }
}
