using System.Runtime.CompilerServices;

namespace EyePop;

/// <summary>A Pop to run as many sources on as you want. Get one from <see cref="EyePopClient.Connect"/> and dispose it to cancel its runs.</summary>
public class Pipeline : IAsyncDisposable
{
    private readonly EyePopClient client;
    private readonly Pop pop;
    private readonly CancellationTokenSource disposal = new();

    /// <summary>For a mock in tests, such as one from Moq or NSubstitute. A pipeline made this way cannot run anything.</summary>
    protected Pipeline()
    {
        client = null!;
        pop = null!;
    }

    internal Pipeline(EyePopClient client, Pop pop)
    {
        this.client = client;
        this.pop = pop;
    }

    /// <summary>Finds what the Pop asks for in one photo.</summary>
    /// <param name="photo">The bytes of the photo, such as a JPEG.</param>
    /// <param name="progress">Told what the run waits for.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <exception cref="EyePopException">EyePop or the network failed.</exception>
    /// <exception cref="ObjectDisposedException">The pipeline is disposed.</exception>
    public virtual Task<Result> RunAsync(byte[] photo, IProgress<Status>? progress = null, CancellationToken cancellationToken = default) =>
        RunUntilDisposedAsync(stop => client.RunAsync(pop, photo, progress, stop), cancellationToken);

    /// <summary>Finds what the Pop asks for in one photo.</summary>
    /// <param name="photo">Read to its end before the photo is sent. It stays yours to dispose.</param>
    /// <param name="progress">Told what the run waits for.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <exception cref="EyePopException">EyePop or the network failed.</exception>
    /// <exception cref="ObjectDisposedException">The pipeline is disposed.</exception>
    public virtual Task<Result> RunAsync(Stream photo, IProgress<Status>? progress = null, CancellationToken cancellationToken = default) =>
        RunUntilDisposedAsync(stop => client.RunAsync(pop, photo, progress, stop), cancellationToken);

    /// <summary>Finds what the Pop asks for in one photo.</summary>
    /// <param name="photo">The photo and its options.</param>
    /// <param name="progress">Told what the run waits for.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <exception cref="EyePopException">EyePop or the network failed, or the file could not be read.</exception>
    /// <exception cref="ObjectDisposedException">The pipeline is disposed.</exception>
    public virtual Task<Result> RunAsync(Photo photo, IProgress<Status>? progress = null, CancellationToken cancellationToken = default) =>
        RunUntilDisposedAsync(stop => client.RunAsync(pop, photo, progress, stop), cancellationToken);

    /// <summary>Finds what the Pop asks for in each of many photos.</summary>
    /// <param name="photos">The photos and their options.</param>
    /// <param name="progress">Told what the run waits for.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <returns>One result for each photo, in the order of <paramref name="photos"/>. A photo that failed has an <see cref="Result.Error"/>.</returns>
    /// <exception cref="EyePopException">No photo could work, such as with a refused key or a bad Pop.</exception>
    /// <exception cref="ObjectDisposedException">The pipeline is disposed.</exception>
    public virtual Task<IReadOnlyList<Result>> RunAsync(
        IEnumerable<Photo> photos, IProgress<Status>? progress = null, CancellationToken cancellationToken = default) =>
        RunUntilDisposedAsync(stop => client.RunAsync(pop, photos, progress, stop), cancellationToken);

    /// <summary>Plays a video or a livestream while the loop over it runs.</summary>
    /// <param name="source">The address of a video or a livestream, such as <c>rtsp://front-door</c>, or the path of a video file.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <exception cref="EyePopException">Thrown by the loop: EyePop or the network failed, or the file could not be read.</exception>
    /// <exception cref="ObjectDisposedException">The pipeline is disposed, at the call or before the loop started.</exception>
    public virtual IAsyncEnumerable<RunEvent> RunStreamingAsync(string source, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposal.IsCancellationRequested, this);
        var run = client.RunStreamingAsync(pop, source, CancellationToken.None);
        return PlayUntilDisposedAsync(run, cancellationToken);
    }

    /// <summary>Plays a video or a livestream while the loop over it runs.</summary>
    /// <param name="media">The video or livestream and its options.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <exception cref="EyePopException">Thrown by the loop: EyePop or the network failed, or the file could not be read.</exception>
    /// <exception cref="ObjectDisposedException">The pipeline is disposed, at the call or before the loop started.</exception>
    public virtual IAsyncEnumerable<RunEvent> RunStreamingAsync(Media media, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposal.IsCancellationRequested, this);
        var run = client.RunStreamingAsync(pop, media, CancellationToken.None);
        return PlayUntilDisposedAsync(run, cancellationToken);
    }

    /// <summary>Runs one photo while the loop over it runs.</summary>
    /// <param name="photo">The photo and its options.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <exception cref="EyePopException">Thrown by the loop: EyePop or the network failed, or the file could not be read.</exception>
    /// <exception cref="ObjectDisposedException">The pipeline is disposed, at the call or before the loop started.</exception>
    public virtual IAsyncEnumerable<RunEvent> RunStreamingAsync(Photo photo, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposal.IsCancellationRequested, this);
        var run = client.RunStreamingAsync(pop, photo, CancellationToken.None);
        return PlayUntilDisposedAsync(run, cancellationToken);
    }

    /// <summary>Runs many sources at once while the loop over them runs. Each <see cref="Result.Source"/> tells them apart.</summary>
    /// <param name="sources">Any mix of photos, videos and livestreams. A source that failed gives a result with an <see cref="Result.Error"/>.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <exception cref="EyePopException">Thrown by the loop: no source could work, such as with a refused key or a bad Pop.</exception>
    /// <exception cref="ObjectDisposedException">The pipeline is disposed, at the call or before the loop started.</exception>
    public virtual IAsyncEnumerable<RunEvent> RunStreamingAsync(IEnumerable<Source> sources, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposal.IsCancellationRequested, this);
        var run = client.RunStreamingAsync(pop, sources, CancellationToken.None);
        return PlayUntilDisposedAsync(run, cancellationToken);
    }

    /// <summary>Cancels the pipeline's runs, without waiting for them to finish.</summary>
    public virtual ValueTask DisposeAsync()
    {
        var cancelling = disposal.CancelAsync();
        return new ValueTask(cancelling);
    }

    private async Task<T> RunUntilDisposedAsync<T>(Func<CancellationToken, Task<T>> startRun, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposal.IsCancellationRequested, this);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, disposal.Token);
        return await startRun(stopping.Token).ConfigureAwait(false);
    }

    private async IAsyncEnumerable<RunEvent> PlayUntilDisposedAsync(
        IAsyncEnumerable<RunEvent> run, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposal.IsCancellationRequested, this);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, disposal.Token);
        await foreach (var runEvent in run.WithCancellation(stopping.Token).ConfigureAwait(false))
            yield return runEvent;
    }
}
