use std::time::Duration;

#[derive(Clone, Default)]
pub struct Config {
    pub api_key: Option<String>,
    pub jwt: Option<String>,
    pub account_uuid: Option<String>,
    pub pipeline_url: Option<String>,
    pub auth_url: Option<String>,
    pub timeout: Option<Duration>,
    pub user_agent: Option<String>,
}
