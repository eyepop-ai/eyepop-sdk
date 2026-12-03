using EyePop.Core;

namespace EyePop.Shell;

/// <summary>
/// Opens a socket for each Connect the core asks for: exchanges the key when told to, upgrades with a timeout and
/// hands the socket to <see cref="Links"/>. It keeps the token and the attempt in flight. Thread-safe: both have
/// their own guard.
/// </summary>
internal sealed class SocketConnector(Uri pipelineUrl, Dependencies deps, BackgroundTasks tasks, Links links, Post post, Func<State> current)
{
    private readonly object _gate = new();
    private Token? _token;
    private CancellationTokenSource? _attempt;

    /// <summary>Abandons the attempt in flight, if any, and starts the one the core asked for.</summary>
    public void Start(Output.Connect connect)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(tasks.Lifetime);
        lock (_gate)
        {
            _attempt?.Cancel();
            _attempt = cts;
        }
        tasks.Spawn(() => Run(connect, cts), connect.Epoch);
    }

    public void Cancel()
    {
        lock (_gate)
        {
            _attempt?.Cancel();
        }
    }

    private async Task Run(Output.Connect connect, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        try
        {
            if (await CurrentJwt(connect, ct).ConfigureAwait(false) is not Outcome<string?>.Ok jwt)
            {
                return;
            }
            var socket = await OpenSocket(connect.Epoch, jwt.Value, ct).ConfigureAwait(false);
            if (socket is not null)
            {
                await links.Attach(new Link(socket, connect.Epoch)).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Something the transport should not throw: the attempt failed, and a retry may work.
            Fail(connect.Epoch, new Failure.Unexpected());
        }
        finally
        {
            // Forget it before disposing, so a later cancel never meets a disposed source.
            lock (_gate)
            {
                if (_attempt == cts)
                {
                    _attempt = null;
                }
            }
            cts.Dispose();
        }
    }

    // Null: the attempt failed and was reported.
    private async Task<ISocket?> OpenSocket(int epoch, string? jwt, CancellationToken ct)
    {
        using var timeout = new CancellationTokenSource(deps.UpgradeTimeout, deps.Time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            switch (await deps.Sockets.ConnectAsync(pipelineUrl, jwt, linked.Token).ConfigureAwait(false))
            {
                case Outcome<ISocket>.Ok opened:
                    return opened.Value;
                case Outcome<ISocket>.Failed failed:
                    Fail(epoch, failed.Failure);
                    break;
                default:
                    throw new InvalidOperationException("Outcome is a closed hierarchy");
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Fail(epoch, new Failure.Upgrade(null));
        }
        return null;
    }

    // Failed: the exchange failed and was reported. The core says whether to exchange; the token itself stays here.
    private async Task<Outcome<string?>> CurrentJwt(Output.Connect connect, CancellationToken ct)
    {
        if (deps.Exchange is not { } exchange)
        {
            return new Outcome<string?>.Ok(null);
        }
        if (!connect.Exchange && HeldToken() is { } held)
        {
            return new Outcome<string?>.Ok(held.Jwt);
        }
        switch (await exchange.ExchangeAsync(ct).ConfigureAwait(false))
        {
            case Outcome<Token>.Failed failed:
                Fail(connect.Epoch, failed.Failure);
                return new Outcome<string?>.Failed(failed.Failure);
            case Outcome<Token>.Ok exchanged:
                var state = post(new Input.Exchanged(connect.Epoch, exchanged.Value.ExpiresAt));
                // Only a token the core took is the one its expiry describes.
                if (state.Credential.ExpiresAt == exchanged.Value.ExpiresAt && state.Epoch == connect.Epoch)
                {
                    lock (_gate)
                    {
                        _token = exchanged.Value;
                    }
                }
                return new Outcome<string?>.Ok(exchanged.Value.Jwt);
            default:
                throw new InvalidOperationException("Outcome is a closed hierarchy");
        }
    }

    // The core decided not to exchange because the token whose expiry it holds has time left. A token stored after
    // that step (the exchange that took it is still storing it) does not match yet, so the attempt exchanges again.
    private Token? HeldToken()
    {
        var expiresAt = current().Credential.ExpiresAt;
        lock (_gate)
        {
            return _token is { } token && token.ExpiresAt == expiresAt ? token : null;
        }
    }

    // The core drops a failure from an epoch that was replaced, so a late report from an old socket is harmless.
    private void Fail(int epoch, Failure failure) => post(new Input.Failed(epoch, failure));
}
