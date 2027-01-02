using System.Reflection;

namespace EyePop;

/// <summary>The EyePop SDK. Make one, share it between threads and keep it for as long as the app runs.</summary>
public class EyePopClient
{
    private readonly Dependencies dependencies;
    private readonly TokenStore tokenStore;
    private readonly PipelineApi pipelineApi;
    private readonly RecordingApi recordingApi;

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
        recordingApi = null!;
        Settings = null!;
    }

    internal EyePopClient(EyePopOptions? options, Dependencies dependencies)
    {
        this.dependencies = dependencies;
        Settings = Settings.From(options ?? new EyePopOptions(), dependencies.ReadEnvironment);
        tokenStore = new TokenStore(Settings, dependencies.HttpClient, dependencies.TimeProvider);
        pipelineApi = new PipelineApi(Settings.PipelineUrl, dependencies.HttpClient, tokenStore);
        recordingApi = new RecordingApi(Settings, dependencies, tokenStore);
    }

    /// <summary>Keeps a Pop to run many sources on.</summary>
    /// <param name="pop">An ability name, such as <c>eyepop.person:latest</c>, or a whole Pop.</param>
    public virtual Pipeline Connect(Pop pop) => new(this, pop);

    /// <summary>Reads back what a source with <see cref="SourceOptions.MediaCacheSeconds"/> or <see cref="SourceOptions.Dataset"/> recorded, during its run or later. Sends nothing by itself.</summary>
    /// <param name="mediaId">The <see cref="Result.MediaId"/> of a result, or the <see cref="Status.MediaId"/> of a status.</param>
    public virtual Recording Recording(string mediaId) => new(recordingApi, mediaId);

    /// <summary>Finds what the Pop asks for in one photo.</summary>
    /// <param name="pop">An ability name, such as <c>eyepop.person:latest</c>, or a whole Pop.</param>
    /// <param name="photo">The bytes of the photo, such as a JPEG.</param>
    /// <param name="progress">Told what the run waits for.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <exception cref="EyePopException">EyePop or the network failed.</exception>
    public virtual Task<Result> RunAsync(Pop pop, byte[] photo, IProgress<Status>? progress = null, CancellationToken cancellationToken = default)
    {
        var photoInMemory = Photo.FromBytes(photo);
        var reportStatusAsync = ReportTo(progress);
        return SendPhotoAsync(pop, photoInMemory, photo, reportStatusAsync, cancellationToken);
    }

    /// <summary>Finds what the Pop asks for in one photo.</summary>
    /// <param name="pop">An ability name, such as <c>eyepop.person:latest</c>, or a whole Pop.</param>
    /// <param name="photo">Read to its end before the photo is sent. It stays yours to dispose.</param>
    /// <param name="progress">Told what the run waits for.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <exception cref="EyePopException">EyePop or the network failed.</exception>
    public virtual async Task<Result> RunAsync(Pop pop, Stream photo, IProgress<Status>? progress = null, CancellationToken cancellationToken = default)
    {
        var bytes = await LocalFile.ReadToEndAsync(photo, cancellationToken).ConfigureAwait(false);
        var photoInMemory = Photo.FromBytes(bytes);
        var reportStatusAsync = ReportTo(progress);
        return await SendPhotoAsync(pop, photoInMemory, photo, reportStatusAsync, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Finds what the Pop asks for in one photo.</summary>
    /// <param name="pop">An ability name, such as <c>eyepop.person:latest</c>, or a whole Pop.</param>
    /// <param name="photo">The photo and its options.</param>
    /// <param name="progress">Told what the run waits for.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <exception cref="EyePopException">EyePop or the network failed, or the file could not be read.</exception>
    public virtual Task<Result> RunAsync(Pop pop, Photo photo, IProgress<Status>? progress = null, CancellationToken cancellationToken = default)
    {
        var reportStatusAsync = ReportTo(progress);
        return SendPhotoAsync(pop, photo, photo, reportStatusAsync, cancellationToken);
    }

    /// <summary>Finds what the Pop asks for in each of many photos.</summary>
    /// <param name="pop">An ability name, such as <c>eyepop.person:latest</c>, or a whole Pop.</param>
    /// <param name="photos">The photos and their options.</param>
    /// <param name="progress">Told what the run waits for.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <returns>One result for each photo, in the order of <paramref name="photos"/>. A photo that failed has an <see cref="Result.Error"/>.</returns>
    /// <exception cref="EyePopException">No photo could work, such as with a refused key or a bad Pop.</exception>
    public virtual async Task<IReadOnlyList<Result>> RunAsync(
        Pop pop, IEnumerable<Photo> photos, IProgress<Status>? progress = null, CancellationToken cancellationToken = default)
    {
        var connection = new Connection(Settings, dependencies, tokenStore, pop);
        var listRun = new ListRun();
        var photoSender = new PhotoSender(connection, Settings, dependencies, listRun);
        var reportStatusAsync = ReportTo(progress);
        var items = photos.Select(photo => (Func<CancellationToken, Task<Result>>)(itemCancellation =>
            listRun.PhotoItemAsync(
                photo,
                reportItemAsync => photoSender.SendAsync(photo, reportItemAsync, itemCancellation),
                reportStatusAsync)));
        try
        {
            return await ListRun.RunAllAsync(items, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _ = connection.CloseAsync();
        }
    }

    /// <summary>Plays a video or a livestream while the loop over it runs.</summary>
    /// <param name="pop">An ability name, such as <c>eyepop.person:latest</c>, or a whole Pop.</param>
    /// <param name="source">The address of a video or a livestream, such as <c>rtsp://front-door</c>, or the path of a video file.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <exception cref="EyePopException">Thrown by the loop: EyePop or the network failed, or the file could not be read.</exception>
    public virtual IAsyncEnumerable<RunEvent> RunStreamingAsync(Pop pop, string source, CancellationToken cancellationToken = default)
    {
        var media = Media.FromUrl(source);
        return PlayMedia(pop, media, source, cancellationToken);
    }

    /// <summary>Plays a video or a livestream while the loop over it runs.</summary>
    /// <param name="pop">An ability name, such as <c>eyepop.person:latest</c>, or a whole Pop.</param>
    /// <param name="media">The video or livestream and its options.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <exception cref="EyePopException">Thrown by the loop: EyePop or the network failed, or the file could not be read.</exception>
    public virtual IAsyncEnumerable<RunEvent> RunStreamingAsync(Pop pop, Media media, CancellationToken cancellationToken = default) =>
        PlayMedia(pop, media, media, cancellationToken);

    /// <summary>Runs one photo while the loop over it runs.</summary>
    /// <param name="pop">An ability name, such as <c>eyepop.person:latest</c>, or a whole Pop.</param>
    /// <param name="photo">The photo and its options.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <exception cref="EyePopException">Thrown by the loop: EyePop or the network failed, or the file could not be read.</exception>
    public virtual IAsyncEnumerable<RunEvent> RunStreamingAsync(Pop pop, Photo photo, CancellationToken cancellationToken = default)
    {
        var runStream = new RunStream(async (reportAsync, stop) =>
        {
            var result = await SendPhotoAsync(pop, photo, photo, reportAsync, stop).ConfigureAwait(false);
            await reportAsync(result, stop).ConfigureAwait(false);
            return new RunEnd { ComputeUnits = result.ComputeUnits, Reason = RunEndReason.Eos };
        });
        return runStream.PlayAsync(cancellationToken);
    }

    /// <summary>Runs many sources at once while the loop over them runs. Each <see cref="Result.Source"/> tells them apart.</summary>
    /// <param name="pop">An ability name, such as <c>eyepop.person:latest</c>, or a whole Pop.</param>
    /// <param name="sources">Any mix of photos, videos and livestreams. A source that failed gives a result with an <see cref="Result.Error"/>.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    /// <exception cref="EyePopException">Thrown by the loop: no source could work, such as with a refused key or a bad Pop.</exception>
    public virtual IAsyncEnumerable<RunEvent> RunStreamingAsync(Pop pop, IEnumerable<Source> sources, CancellationToken cancellationToken = default)
    {
        Source[] listedSources = [.. sources];
        var runStream = new RunStream((reportAsync, stop) => PlayListAsync(pop, listedSources, reportAsync, stop));
        return runStream.PlayAsync(cancellationToken);
    }

    private IAsyncEnumerable<RunEvent> PlayMedia(Pop pop, Media media, object source, CancellationToken cancellationToken)
    {
        var runStream = new RunStream((reportAsync, stop) =>
        {
            var mediaRun = NewMediaRun(pop, media, source, reportAsync);
            return mediaRun.PlayToEndAsync(stop);
        });
        return runStream.PlayAsync(cancellationToken);
    }

    private MediaRun NewMediaRun(Pop pop, Media media, object source, Func<RunEvent, CancellationToken, ValueTask> reportAsync)
    {
        var connection = new Connection(Settings, dependencies, tokenStore, pop);
        return new MediaRun(media, source, connection, Settings, dependencies, reportAsync);
    }

    private async Task<RunEnd> PlayListAsync(
        Pop pop,
        Source[] sources,
        Func<RunEvent, CancellationToken, ValueTask> reportAsync,
        CancellationToken cancellationToken)
    {
        var photoConnection = new Connection(Settings, dependencies, tokenStore, pop);
        var listRun = new ListRun();
        var photoSender = new PhotoSender(photoConnection, Settings, dependencies, listRun);

        async Task<ItemTotals> PlayPhotoAsync(Photo photo, CancellationToken itemCancellation)
        {
            var result = await listRun.PhotoItemAsync(
                photo,
                reportItemAsync => photoSender.SendAsync(photo, reportItemAsync, itemCancellation),
                reportAsync).ConfigureAwait(false);
            await reportAsync(result, itemCancellation).ConfigureAwait(false);
            return new ItemTotals(result.ComputeUnits);
        }

        Task<ItemTotals> PlayMediaItemAsync(Media media, CancellationToken itemCancellation) =>
            listRun.MediaItemAsync(
                media,
                reportItemAsync => NewMediaRun(pop, media, media, reportItemAsync),
                reportAsync,
                itemCancellation);

        var items = sources.Select(source => (Func<CancellationToken, Task<ItemTotals>>)(itemCancellation =>
            source is Photo photo
                ? PlayPhotoAsync(photo, itemCancellation)
                : PlayMediaItemAsync((Media)source, itemCancellation)));
        try
        {
            var totalsOfItems = await ListRun.RunAllAsync(items, cancellationToken).ConfigureAwait(false);
            return new RunEnd
            {
                ComputeUnits = totalsOfItems.Sum(totals => totals.ComputeUnits),
                Reason = RunEndReason.Eos,
                DroppedFrames = Playback.SumOfReported([.. totalsOfItems.Select(totals => totals.DroppedFrames)]),
            };
        }
        finally
        {
            _ = photoConnection.CloseAsync();
        }
    }

    private static Func<Status, CancellationToken, ValueTask> ReportTo(IProgress<Status>? progress) =>
        (status, _) =>
        {
            progress?.Report(status);
            return ValueTask.CompletedTask;
        };

    private async Task<Result> SendPhotoAsync(
        Pop pop,
        Photo photo,
        object source,
        Func<Status, CancellationToken, ValueTask> reportStatusAsync,
        CancellationToken cancellationToken)
    {
        if (!photo.IsOnePlainRequest)
            return await SendOverOwnSocketAsync(pop, photo, reportStatusAsync, cancellationToken).ConfigureAwait(false);

        var image = photo.Bytes
            ?? await LocalFile.ReadAsync(photo.Path!, dependencies.OpenFile, cancellationToken).ConfigureAwait(false);
        var request = PhotoRequest.Json(pop, photo);
        var answer = await Retry.RunAsync(
            tryCancellation => pipelineApi.PostPhotoAsync(request, image, tryCancellation),
            Settings.Timeout,
            dependencies,
            reportStatusAsync,
            cancellationToken).ConfigureAwait(false);
        return answer.ToResult(source);
    }

    private async Task<Result> SendOverOwnSocketAsync(
        Pop pop, Photo photo, Func<Status, CancellationToken, ValueTask> reportStatusAsync, CancellationToken cancellationToken)
    {
        var connection = new Connection(Settings, dependencies, tokenStore, pop);
        var photoSender = new PhotoSender(connection, Settings, dependencies);
        try
        {
            var result = await photoSender.SendAsync(photo, reportStatusAsync, cancellationToken).ConfigureAwait(false);
            return result.Error is { } failure ? throw failure : result;
        }
        finally
        {
            _ = connection.CloseAsync();
        }
    }
}
