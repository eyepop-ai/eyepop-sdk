namespace EyePop;

/// <summary>The known values of <see cref="EyePopException.Code"/>. EyePop may send others.</summary>
public static class ErrorCode
{
    /// <summary>Neither an API key nor a JWT was set.</summary>
    public const string MissingApiKey = "missing_api_key";

    /// <summary>EyePop does not accept the API key or JWT.</summary>
    public const string Unauthorized = "unauthorized";

    /// <summary>The caller is not allowed to do this.</summary>
    public const string Forbidden = "forbidden";

    /// <summary>EyePop needs to be told which account to use.</summary>
    public const string AccountRequired = "account_required";

    /// <summary>Too many requests in a short time.</summary>
    public const string RateLimited = "rate_limited";

    /// <summary>EyePop could not be reached, or the connection was lost.</summary>
    public const string ConnectionFailed = "connection_failed";

    /// <summary>No answer came in time.</summary>
    public const string TimedOut = "timed_out";

    /// <summary>The SDK cannot read what EyePop sent.</summary>
    public const string UnexpectedAnswer = "unexpected_answer";

    /// <summary>The source was stopped before it finished.</summary>
    public const string Stopped = "stopped";

    /// <summary>The pipeline takes no more runs.</summary>
    public const string PipelineClosed = "pipeline_closed";

    /// <summary>Files cannot be read by path here.</summary>
    public const string PathUnsupported = "path_unsupported";

    /// <summary>The file at a path could not be read.</summary>
    public const string FileUnreadable = "file_unreadable";

    /// <summary>EyePop cannot accept the request as written.</summary>
    public const string InvalidRequest = "invalid_request";

    /// <summary>The Pop is not valid.</summary>
    public const string InvalidPop = "invalid_pop";

    /// <summary>The Pop asks for something the pipeline API does not run, such as <c>postTransform</c>.</summary>
    public const string UnsupportedPop = "unsupported_pop";

    /// <summary>The account cannot use an ability of the Pop.</summary>
    public const string AbilityUnavailable = "ability_unavailable";

    /// <summary>EyePop does not allow the web origin of the request.</summary>
    public const string OriginNotAllowed = "origin_not_allowed";

    /// <summary>The token names no user.</summary>
    public const string NoCaller = "no_caller";

    /// <summary>The upload is larger than EyePop takes.</summary>
    public const string TooLarge = "too_large";

    /// <summary>EyePop does not take the request's content type.</summary>
    public const string UnsupportedMediaType = "unsupported_media_type";

    /// <summary>A photo turned out to have more than one frame.</summary>
    public const string NotASingleImage = "not_a_single_image";

    /// <summary>EyePop could not process the source.</summary>
    public const string SourceFailed = "source_failed";

    /// <summary>EyePop did not finish the photo in time.</summary>
    public const string SourceTimeout = "source_timeout";

    /// <summary>The upload stopped moving for too long.</summary>
    public const string UploadStalled = "upload_stalled";

    /// <summary>There is no such asset.</summary>
    public const string AssetNotFound = "asset_not_found";

    /// <summary>The asset cannot be run yet.</summary>
    public const string AssetNotReady = "asset_not_ready";

    /// <summary>The asset is neither an image nor a video.</summary>
    public const string AssetUnsupported = "asset_unsupported";

    /// <summary>The asset could not be fetched.</summary>
    public const string AssetUnavailable = "asset_unavailable";

    /// <summary>The dataset did not accept the request.</summary>
    public const string DatasetRefused = "dataset_refused";

    /// <summary>The dataset could not be reached.</summary>
    public const string DatasetUnavailable = "dataset_unavailable";

    /// <summary>A livestream is already open on the connection.</summary>
    public const string LiveSourceOpen = "live_source_open";

    /// <summary>The connection has as many sources open as it may.</summary>
    public const string QueueFull = "queue_full";

    /// <summary>EyePop is too busy to take the work now.</summary>
    public const string Overloaded = "overloaded";

    /// <summary>The EyePop server is shutting down.</summary>
    public const string ShuttingDown = "shutting_down";

    /// <summary>The pipeline did not start.</summary>
    public const string PipelineStartFailed = "pipeline_start_failed";

    /// <summary>The pipeline stopped while in use.</summary>
    public const string PipelineStopped = "pipeline_stopped";

    /// <summary>EyePop failed.</summary>
    public const string InternalError = "internal_error";
}
