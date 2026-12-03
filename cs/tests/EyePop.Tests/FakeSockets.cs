using EyePop.Core;
using EyePop.Protocol;
using EyePop.Shell;

namespace EyePop.Tests;

/// <summary>The socket factory the Pipeline connects through. Every connect succeeds with a <see cref="FakeSocket"/> unless the test scripts otherwise.</summary>
internal sealed class FakeSockets : ISocketFactory
{
    private readonly object _sync = new();
    private readonly Queue<Failure.Upgrade> _failures = new();
    private readonly Queue<Func<CancellationToken, Task<ISocket>>> _scripted = new();
    private readonly List<FakeSocket> _opened = new();
    private int _attempts;
    private CancellationToken _lastToken;
    private bool _nextIgnoresToken;
    private Task? _hold;
    private Action? _onConnected;

    public IReadOnlyList<FakeSocket> Opened { get { lock (_sync) return _opened.ToArray(); } }

    public int Attempts => Volatile.Read(ref _attempts);

    public CancellationToken LastToken { get { lock (_sync) return _lastToken; } }

    public bool NextIgnoresToken { set { lock (_sync) _nextIgnoresToken = value; } }

    /// <summary>When set, a connect waits for it and ignores cancellation, as a real socket that was nearly open might.</summary>
    public Task? Hold { set { lock (_sync) _hold = value; } }

    /// <summary>Runs when a connect is about to hand its socket back.</summary>
    public Action? OnConnected { set { lock (_sync) _onConnected = value; } }

    /// <summary>The next connect never answers, but honours cancellation.</summary>
    public void HangNext() => Script(NeverConnect);

    /// <summary>The next connect throws something the factory contract does not allow.</summary>
    public void BreakNext() => Script(_ => throw new InvalidOperationException("a bug in the transport"));

    public void FailNext(int? status, TimeSpan? retryAfter = null)
    {
        lock (_sync) _failures.Enqueue(new Failure.Upgrade(status, retryAfter));
    }

    public async Task<Outcome<ISocket>> ConnectAsync(Uri pipelineUrl, string? jwt, CancellationToken ct)
    {
        Task? hold;
        lock (_sync)
        {
            _attempts++;
            _lastToken = ct;
            hold = _hold;
        }
        if (hold is not null) await hold;

        Func<CancellationToken, Task<ISocket>>? script;
        Failure.Upgrade? failure = null;
        lock (_sync)
        {
            _scripted.TryDequeue(out script);
            if (script is null) _failures.TryDequeue(out failure);
        }
        if (script is not null) return new Outcome<ISocket>.Ok(await script(ct));
        if (failure is not null) return new Outcome<ISocket>.Failed(failure);

        FakeSocket socket;
        Action? onConnected;
        lock (_sync)
        {
            socket = new FakeSocket { Jwt = jwt, IgnoreToken = _nextIgnoresToken };
            _nextIgnoresToken = false;
            _opened.Add(socket);
            onConnected = _onConnected;
        }
        onConnected?.Invoke();
        return new Outcome<ISocket>.Ok(socket);
    }

    public async Task<FakeSocket> Socket(int index)
    {
        await Eventually.True(() => Opened.Count > index);
        return Opened[index];
    }

    private void Script(Func<CancellationToken, Task<ISocket>> connect)
    {
        lock (_sync) _scripted.Enqueue(connect);
    }

    private static async Task<ISocket> NeverConnect(CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        throw new InvalidOperationException("a connect that never answers cannot return");
    }
}
