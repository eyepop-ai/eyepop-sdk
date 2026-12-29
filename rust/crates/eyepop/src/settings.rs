use std::time::Duration;

use reqwest::Url;

use crate::{Config, Error, ErrorCode};

const PRODUCTION_PIPELINE_URL: &str = "https://pipeline.eyepop.ai";
const PRODUCTION_AUTH_URL: &str = "https://compute.eyepop.ai";
const STAGING_AUTH_URL: &str = "https://compute.staging.eyepop.xyz";
const LONGEST_REQUEST: Duration = Duration::from_secs(180);

pub(crate) struct Settings {
    pub(crate) credential: String,
    pub(crate) account_uuid: Option<String>,
    pub(crate) pipeline_url: Url,
    pub(crate) auth_url: Url,
    pub(crate) request_timeout: Duration,
}

pub(crate) fn settings_from(
    config: Config,
    environment: impl Fn(&str) -> Option<String>,
) -> Result<Settings, Error> {
    let written_pipeline_url = first_set([config.pipeline_url, environment("EYEPOP_URL")])
        .unwrap_or_else(|| PRODUCTION_PIPELINE_URL.to_owned());
    let pipeline_url = web_address("pipeline_url", &written_pipeline_url)?;
    let written_auth_url = first_set([config.auth_url, environment("EYEPOP_AUTH_URL")])
        .unwrap_or_else(|| auth_url_matching(&pipeline_url).to_owned());
    let auth_url = web_address("auth_url", &written_auth_url)?;
    let credentials = [
        config.jwt,
        config.api_key,
        environment("EYEPOP_JWT"),
        environment("EYEPOP_API_KEY"),
    ];
    let credential = first_set(credentials).ok_or_else(|| Error::own(ErrorCode::MissingApiKey))?;
    let account_uuid = first_set([config.account_uuid, environment("EYEPOP_ACCOUNT_UUID")]);
    let request_timeout = config
        .timeout
        .map_or(LONGEST_REQUEST, |timeout| timeout.min(LONGEST_REQUEST));
    Ok(Settings {
        credential,
        account_uuid,
        pipeline_url,
        auth_url,
        request_timeout,
    })
}

fn first_set<const COUNT: usize>(values: [Option<String>; COUNT]) -> Option<String> {
    values
        .into_iter()
        .flatten()
        .map(|value| value.trim().to_owned())
        .find(|value| !value.is_empty())
}

fn web_address(name: &str, written: &str) -> Result<Url, Error> {
    let web_url = Url::parse(written)
        .ok()
        .filter(|url| matches!(url.scheme(), "http" | "https"));
    web_url.ok_or_else(|| {
        let message = format!("{name} is not an http or https URL: {written}");
        Error::new(ErrorCode::InvalidRequest, message)
    })
}

fn auth_url_matching(pipeline_url: &Url) -> &'static str {
    let is_staging = pipeline_url
        .host_str()
        .is_some_and(|host| host.ends_with(".eyepop.xyz"));
    if is_staging {
        STAGING_AUTH_URL
    } else {
        PRODUCTION_AUTH_URL
    }
}

#[cfg(test)]
mod tests {
    use super::settings_from;
    use crate::Config;

    #[test]
    fn a_config_wins_over_the_environment_and_a_jwt_over_an_api_key() {
        let environment = |name: &str| Some(format!("environment {name}"));
        let both = Config {
            api_key: Some("config key".to_owned()),
            jwt: Some("config jwt".to_owned()),
            ..Config::default()
        };
        let key_only = Config {
            api_key: Some("config key".to_owned()),
            ..Config::default()
        };
        let credentials_only = |name: &str| environment(name).filter(|_| !name.ends_with("_URL"));

        let credential_of = |config| {
            let settings = settings_from(config, credentials_only);
            settings.map(|settings| settings.credential)
        };

        assert_eq!(credential_of(both).unwrap(), "config jwt");
        assert_eq!(credential_of(key_only).unwrap(), "config key");
        assert_eq!(
            credential_of(Config::default()).unwrap(),
            "environment EYEPOP_JWT"
        );
    }

    #[test]
    fn a_pipeline_on_eyepop_xyz_signs_in_on_staging() {
        let config = Config {
            api_key: Some("key".to_owned()),
            pipeline_url: Some("https://pipeline.staging.eyepop.xyz".to_owned()),
            ..Config::default()
        };

        let settings = settings_from(config, |_| None).ok().unwrap();

        assert_eq!(
            settings.auth_url.as_str(),
            "https://compute.staging.eyepop.xyz/"
        );
    }
}
