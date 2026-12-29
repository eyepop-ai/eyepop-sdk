use std::time::Duration;

/// Settings for a [`Client`](crate::Client). What is left out comes from the environment, then
/// from the defaults.
#[derive(Clone, Default)]
pub struct Config {
    /// Defaults to `EYEPOP_API_KEY`.
    pub api_key: Option<String>,
    /// Any EyePop JWT, such as a login's. Used instead of the API key. Defaults to `EYEPOP_JWT`.
    pub jwt: Option<String>,
    /// The account to use, when the key can use several. Defaults to `EYEPOP_ACCOUNT_UUID`.
    pub account_uuid: Option<String>,
    /// Defaults to `EYEPOP_URL`, then to production.
    pub pipeline_url: Option<String>,
    /// Defaults to `EYEPOP_AUTH_URL`, then to the one that matches the pipeline URL.
    pub auth_url: Option<String>,
    /// The longest one request to EyePop may take. 3 minutes when not set, and never longer.
    pub timeout: Option<Duration>,
}
