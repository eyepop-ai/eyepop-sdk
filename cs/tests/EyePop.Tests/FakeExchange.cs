using EyePop.Core;
using EyePop.Protocol;
using EyePop.Shell;

namespace EyePop.Tests;

/// <summary>The token exchange. Every call succeeds with a numbered JWT unless the test scripts otherwise.</summary>
internal sealed class FakeExchange(FakeTime time) : IExchange
{
    private readonly object _sync = new();
    private readonly Queue<Failure.Exchange> _failures = new();
    private bool _breakNext;
    private Task? _hold;
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    public void FailNext(int? status, TimeSpan? retryAfter = null)
    {
        lock (_sync) _failures.Enqueue(new Failure.Exchange(status, retryAfter));
    }

    public void BreakNext() { lock (_sync) _breakNext = true; }

    /// <summary>Exchanges that start from now on answer only once this task ends.</summary>
    public Task? Hold { set { lock (_sync) _hold = value; } }

    public Task<Outcome<Token>> ExchangeAsync(CancellationToken ct)
    {
        Task? hold;
        lock (_sync) hold = _hold;
        return hold is null ? Exchange() : After(hold);
    }

    private async Task<Outcome<Token>> After(Task hold)
    {
        await hold;
        return await Exchange();
    }

    private Task<Outcome<Token>> Exchange()
    {
        var call = Interlocked.Increment(ref _calls);
        Failure.Exchange? failure;
        bool broken;
        lock (_sync)
        {
            broken = _breakNext;
            _breakNext = false;
            failure = null;
            if (!broken) _failures.TryDequeue(out failure);
        }
        if (broken) throw new InvalidOperationException("a bug in the transport");
        if (failure is not null) return Task.FromResult<Outcome<Token>>(new Outcome<Token>.Failed(failure));
        return Task.FromResult<Outcome<Token>>(new Outcome<Token>.Ok(new Token($"jwt-{call}", time.GetUtcNow() + TimeSpan.FromHours(1))));
    }
}
