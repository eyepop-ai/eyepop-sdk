using System.Reflection;

namespace EyePop;

/// <summary>The EyePop SDK. Make one, share it between threads and keep it for as long as the app runs.</summary>
public class EyePopClient
{
    private readonly Dependencies dependencies;
    private readonly TokenStore tokenStore;
    private readonly PipelineApi pipelineApi;

    /// <summary>The package's release version, such as <c>5.0.0-dev.3</c>, without the commit suffix the build appends.</summary>
    public static string Version =>
        typeof(EyePopClient).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
            .InformationalVersion.Split('+')[0];

    internal Settings Settings { get; }

    /// <summary>Takes what <paramref name="options"/> leaves unset from the environment, such as <c>EYEPOP_API_KEY</c>, then from the defaults.</summary>
    /// <param name="options">The settings.</param>
    /// <param name="httpClient">Sends the requests. It stays yours to dispose. Without one, all clients share one.</param>
    public EyePopClient(EyePopOptions? options = null, HttpClient? httpClient = null)
        : this(options, Dependencies.Real(httpClient))
    {
    }

    /// <summary>For a mock in tests, such as one from Moq or NSubstitute. A client made this way cannot run anything.</summary>
    protected EyePopClient()
    {
        dependencies = null!;
        tokenStore = null!;
        pipelineApi = null!;
        Settings = null!;
    }

    internal EyePopClient(EyePopOptions? options, Dependencies dependencies)
    {
        this.dependencies = dependencies;
        Settings = Settings.From(options ?? new EyePopOptions(), dependencies.ReadEnvironment);
        tokenStore = new TokenStore(Settings, dependencies.HttpClient, dependencies.TimeProvider);
        pipelineApi = new PipelineApi(Settings.PipelineUrl, dependencies.HttpClient, tokenStore);
    }

    /// <summary>Finds what the Pop asks for in one photo.</summary>
    /// <param name="pop">An ability name, such as <c>eyepop.person:latest</c>, or a whole Pop.</param>
    /// <param name="photo">The bytes of the photo, such as a JPEG.</param>
    /// <param name="progress">Told what the run waits for.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <exception cref="EyePopException">EyePop or the network failed.</exception>
    public virtual Task<Result> RunAsync(Pop pop, byte[] photo, IProgress<Status>? progress = null, CancellationToken cancellationToken = default)
    {
        var photoInMemory = Photo.FromBytes(photo);
        return SendPhotoAsync(pop, photoInMemory, photo, progress, cancellationToken);
    }

    /// <summary>Finds what the Pop asks for in one photo.</summary>
    /// <param name="pop">An ability name, such as <c>eyepop.person:latest</c>, or a whole Pop.</param>
    /// <param name="photo">Read to its end before the photo is sent. It stays yours to dispose.</param>
    /// <param name="progress">Told what the run waits for.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <exception cref="EyePopException">EyePop or the network failed.</exception>
    public virtual async Task<Result> RunAsync(Pop pop, Stream photo, IProgress<Status>? progress = null, CancellationToken cancellationToken = default)
    {
        var bytes = await ReadToEndAsync(photo, cancellationToken).ConfigureAwait(false);
        var photoInMemory = Photo.FromBytes(bytes);
        return await SendPhotoAsync(pop, photoInMemory, photo, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Finds what the Pop asks for in one photo.</summary>
    /// <param name="pop">An ability name, such as <c>eyepop.person:latest</c>, or a whole Pop.</param>
    /// <param name="photo">The photo and its options.</param>
    /// <param name="progress">Told what the run waits for.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <exception cref="EyePopException">EyePop or the network failed, or the file could not be read.</exception>
    public virtual Task<Result> RunAsync(Pop pop, Photo photo, IProgress<Status>? progress = null, CancellationToken cancellationToken = default) =>
        SendPhotoAsync(pop, photo, photo, progress, cancellationToken);

    /// <summary>Plays a video or a livestream while the loop over it runs.</summary>
    /// <param name="pop">An ability name, such as <c>eyepop.person:latest</c>, or a whole Pop.</param>
    /// <param name="source">The address of a video or a livestream, such as <c>rtsp://front-door</c>.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <exception cref="EyePopException">Thrown by the loop: EyePop or the network failed, or the source is a path.</exception>
    public virtual IAsyncEnumerable<RunEvent> RunStreamingAsync(Pop pop, string source, CancellationToken cancellationToken = default)
    {
        var media = Media.FromUrl(source);
        return PlayMediaAsync(pop, media, source, cancellationToken);
    }

    /// <summary>Plays a video or a livestream while the loop over it runs.</summary>
    /// <param name="pop">An ability name, such as <c>eyepop.person:latest</c>, or a whole Pop.</param>
    /// <param name="media">The video or livestream and its options.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <exception cref="EyePopException">Thrown by the loop: EyePop or the network failed, or the address is a path.</exception>
    public virtual IAsyncEnumerable<RunEvent> RunStreamingAsync(Pop pop, Media media, CancellationToken cancellationToken = default) =>
        PlayMediaAsync(pop, media, media, cancellationToken);

    private IAsyncEnumerable<RunEvent> PlayMediaAsync(Pop pop, Media media, object source, CancellationToken cancellationToken)
    {
        var connection = new Connection(Settings, dependencies, tokenStore, pop);
        var mediaRun = new MediaRun(media, source, connection, Settings, dependencies);
        return mediaRun.PlayAsync(cancellationToken);
    }

    private async Task<Result> SendPhotoAsync(
        Pop pop, Photo photo, object source, IProgress<Status>? progress, CancellationToken cancellationToken)
    {
        var image = photo.Bytes ?? await ReadFileAsync(photo.Path!, cancellationToken).ConfigureAwait(false);
        var request = PhotoRequest.Json(pop, photo);
        var reportRetryingAsync = (Status retrying, CancellationToken _) =>
        {
            progress?.Report(retrying);
            return ValueTask.CompletedTask;
        };
        var answer = await Retry.RunAsync(
            tryCancellation => pipelineApi.PostPhotoAsync(request, image, tryCancellation),
            Settings.Timeout,
            dependencies,
            reportRetryingAsync,
            cancellationToken).ConfigureAwait(false);
        return answer.ToResult(source);
    }

    private async Task<byte[]> ReadFileAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            using var file = dependencies.OpenFile(path);
            return await ReadToEndAsync(file, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new EyePopException(ErrorCode.FileUnreadable, innerException: failure);
        }
    }

    private static async Task<byte[]> ReadToEndAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        return buffer.ToArray();
    }
}
