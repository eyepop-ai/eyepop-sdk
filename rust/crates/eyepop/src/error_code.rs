use std::fmt;

#[derive(Debug, Clone, PartialEq, Eq)]
#[non_exhaustive]
pub enum ErrorCode {
    MissingApiKey,
    Unauthorized,
    Forbidden,
    AccountRequired,
    RateLimited,
    ConnectionFailed,
    TimedOut,
    UnexpectedAnswer,
    Stopped,
    PipelineClosed,
    PathUnsupported,
    FileUnreadable,
    InvalidRequest,
    InvalidPop,
    UnsupportedPop,
    AbilityUnavailable,
    OriginNotAllowed,
    NoCaller,
    TooLarge,
    UnsupportedMediaType,
    NotASingleImage,
    SourceFailed,
    SourceTimeout,
    UploadStalled,
    AssetNotFound,
    AssetNotReady,
    AssetUnsupported,
    AssetUnavailable,
    DatasetRefused,
    DatasetUnavailable,
    InvalidMediaId,
    NoAccount,
    StreamNotFound,
    MediaExpired,
    MediaGap,
    MediaNotYetAvailable,
    InvalidBbox,
    ClipTooLong,
    MediaCacheUnreachable,
    MediaCacheNotConfigured,
    ExtractionFailed,
    SegmentBusy,
    DiskFull,
    DatasetRecordingNotFound,
    DatasetNotConfigured,
    LiveSourceOpen,
    QueueFull,
    Overloaded,
    ShuttingDown,
    PipelineStartFailed,
    PipelineStopped,
    InternalError,
    Other(String),
}

impl From<&str> for ErrorCode {
    fn from(code: &str) -> Self {
        match code {
            "missing_api_key" => Self::MissingApiKey,
            "unauthorized" => Self::Unauthorized,
            "forbidden" => Self::Forbidden,
            "account_required" => Self::AccountRequired,
            "rate_limited" => Self::RateLimited,
            "connection_failed" => Self::ConnectionFailed,
            "timed_out" => Self::TimedOut,
            "unexpected_answer" => Self::UnexpectedAnswer,
            "stopped" => Self::Stopped,
            "pipeline_closed" => Self::PipelineClosed,
            "path_unsupported" => Self::PathUnsupported,
            "file_unreadable" => Self::FileUnreadable,
            "invalid_request" => Self::InvalidRequest,
            "invalid_pop" => Self::InvalidPop,
            "unsupported_pop" => Self::UnsupportedPop,
            "ability_unavailable" => Self::AbilityUnavailable,
            "origin_not_allowed" => Self::OriginNotAllowed,
            "no_caller" => Self::NoCaller,
            "too_large" => Self::TooLarge,
            "unsupported_media_type" => Self::UnsupportedMediaType,
            "not_a_single_image" => Self::NotASingleImage,
            "source_failed" => Self::SourceFailed,
            "source_timeout" => Self::SourceTimeout,
            "upload_stalled" => Self::UploadStalled,
            "asset_not_found" => Self::AssetNotFound,
            "asset_not_ready" => Self::AssetNotReady,
            "asset_unsupported" => Self::AssetUnsupported,
            "asset_unavailable" => Self::AssetUnavailable,
            "dataset_refused" => Self::DatasetRefused,
            "dataset_unavailable" => Self::DatasetUnavailable,
            "invalid_media_id" => Self::InvalidMediaId,
            "no_account" => Self::NoAccount,
            "stream_not_found" => Self::StreamNotFound,
            "media_expired" => Self::MediaExpired,
            "media_gap" => Self::MediaGap,
            "media_not_yet_available" => Self::MediaNotYetAvailable,
            "invalid_bbox" => Self::InvalidBbox,
            "clip_too_long" => Self::ClipTooLong,
            "media_cache_unreachable" => Self::MediaCacheUnreachable,
            "media_cache_not_configured" => Self::MediaCacheNotConfigured,
            "extraction_failed" => Self::ExtractionFailed,
            "segment_busy" => Self::SegmentBusy,
            "disk_full" => Self::DiskFull,
            "dataset_recording_not_found" => Self::DatasetRecordingNotFound,
            "dataset_not_configured" => Self::DatasetNotConfigured,
            "live_source_open" => Self::LiveSourceOpen,
            "queue_full" => Self::QueueFull,
            "overloaded" => Self::Overloaded,
            "shutting_down" => Self::ShuttingDown,
            "pipeline_start_failed" => Self::PipelineStartFailed,
            "pipeline_stopped" => Self::PipelineStopped,
            "internal_error" => Self::InternalError,
            other => {
                let new_code = other.to_owned();
                Self::Other(new_code)
            }
        }
    }
}

impl fmt::Display for ErrorCode {
    fn fmt(&self, formatter: &mut fmt::Formatter) -> fmt::Result {
        formatter.write_str(match self {
            Self::MissingApiKey => "missing_api_key",
            Self::Unauthorized => "unauthorized",
            Self::Forbidden => "forbidden",
            Self::AccountRequired => "account_required",
            Self::RateLimited => "rate_limited",
            Self::ConnectionFailed => "connection_failed",
            Self::TimedOut => "timed_out",
            Self::UnexpectedAnswer => "unexpected_answer",
            Self::Stopped => "stopped",
            Self::PipelineClosed => "pipeline_closed",
            Self::PathUnsupported => "path_unsupported",
            Self::FileUnreadable => "file_unreadable",
            Self::InvalidRequest => "invalid_request",
            Self::InvalidPop => "invalid_pop",
            Self::UnsupportedPop => "unsupported_pop",
            Self::AbilityUnavailable => "ability_unavailable",
            Self::OriginNotAllowed => "origin_not_allowed",
            Self::NoCaller => "no_caller",
            Self::TooLarge => "too_large",
            Self::UnsupportedMediaType => "unsupported_media_type",
            Self::NotASingleImage => "not_a_single_image",
            Self::SourceFailed => "source_failed",
            Self::SourceTimeout => "source_timeout",
            Self::UploadStalled => "upload_stalled",
            Self::AssetNotFound => "asset_not_found",
            Self::AssetNotReady => "asset_not_ready",
            Self::AssetUnsupported => "asset_unsupported",
            Self::AssetUnavailable => "asset_unavailable",
            Self::DatasetRefused => "dataset_refused",
            Self::DatasetUnavailable => "dataset_unavailable",
            Self::InvalidMediaId => "invalid_media_id",
            Self::NoAccount => "no_account",
            Self::StreamNotFound => "stream_not_found",
            Self::MediaExpired => "media_expired",
            Self::MediaGap => "media_gap",
            Self::MediaNotYetAvailable => "media_not_yet_available",
            Self::InvalidBbox => "invalid_bbox",
            Self::ClipTooLong => "clip_too_long",
            Self::MediaCacheUnreachable => "media_cache_unreachable",
            Self::MediaCacheNotConfigured => "media_cache_not_configured",
            Self::ExtractionFailed => "extraction_failed",
            Self::SegmentBusy => "segment_busy",
            Self::DiskFull => "disk_full",
            Self::DatasetRecordingNotFound => "dataset_recording_not_found",
            Self::DatasetNotConfigured => "dataset_not_configured",
            Self::LiveSourceOpen => "live_source_open",
            Self::QueueFull => "queue_full",
            Self::Overloaded => "overloaded",
            Self::ShuttingDown => "shutting_down",
            Self::PipelineStartFailed => "pipeline_start_failed",
            Self::PipelineStopped => "pipeline_stopped",
            Self::InternalError => "internal_error",
            Self::Other(code) => code,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::ErrorCode;

    #[test]
    fn a_known_code_reads_as_its_variant() {
        let code = ErrorCode::from("rate_limited");

        assert_eq!(code, ErrorCode::RateLimited);
    }

    #[test]
    fn a_code_eyepop_adds_later_reads_as_other() {
        let wire_name = "on_fire".to_owned();

        let code = ErrorCode::from("on_fire");

        let other = ErrorCode::Other(wire_name);
        assert_eq!(code, other);
    }

    #[test]
    fn a_code_displays_as_its_wire_name() {
        let displayed = ErrorCode::RateLimited.to_string();

        assert_eq!(displayed, "rate_limited");
    }
}
