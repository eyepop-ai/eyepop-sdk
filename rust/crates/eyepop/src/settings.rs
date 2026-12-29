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
    let environment_pipeline_url = environment("EYEPOP_URL");
    let set_pipeline_url = first_set([config.pipeline_url, environment_pipeline_url]);
    let production_pipeline_url = || PRODUCTION_PIPELINE_URL.to_owned();
    let written_pipeline_url = set_pipeline_url.unwrap_or_else(production_pipeline_url);
    let pipeline_url = web_address("pipeline_url", &written_pipeline_url)?;
    let environment_auth_url = environment("EYEPOP_AUTH_URL");
    let set_auth_url = first_set([config.auth_url, environment_auth_url]);
    let matching_auth_url = || auth_url_matching(&pipeline_url).to_owned();
    let written_auth_url = set_auth_url.unwrap_or_else(matching_auth_url);
    let auth_url = web_address("auth_url", &written_auth_url)?;
    let environment_jwt = environment("EYEPOP_JWT");
    let environment_api_key = environment("EYEPOP_API_KEY");
    let credentials = [
        config.jwt,
        config.api_key,
        environment_jwt,
        environment_api_key,
    ];
    let set_credential = first_set(credentials);
    let missing_api_key = || Error::own(ErrorCode::MissingApiKey);
    let credential = set_credential.ok_or_else(missing_api_key)?;
    let environment_account_uuid = environment("EYEPOP_ACCOUNT_UUID");
    let account_uuid = first_set([config.account_uuid, environment_account_uuid]);
    let capped = |timeout: Duration| timeout.min(LONGEST_REQUEST);
    let request_timeout = config.timeout.map_or(LONGEST_REQUEST, capped);
    Ok(Settings {
        credential,
        account_uuid,
        pipeline_url,
        auth_url,
        request_timeout,
    })
}

fn first_set<const COUNT: usize>(values: [Option<String>; COUNT]) -> Option<String> {
    let trimmed = |value: String| value.trim().to_owned();
    let is_filled = |value: &String| !value.is_empty();
    values.into_iter().flatten().map(trimmed).find(is_filled)
}

fn web_address(name: &str, written: &str) -> Result<Url, Error> {
    let parsed_url = Url::parse(written).ok();
    let is_web = |url: &Url| {
        let scheme = url.scheme();
        matches!(scheme, "http" | "https")
    };
    let web_url = parsed_url.filter(is_web);
    let not_a_web_address = || {
        let message = format!("{name} is not an http or https URL: {written}");
        Error::new(ErrorCode::InvalidRequest, message)
    };
    web_url.ok_or_else(not_a_web_address)
}

fn auth_url_matching(pipeline_url: &Url) -> &'static str {
    let is_staging_host = |host: &str| host.ends_with(".eyepop.xyz");
    let is_staging = pipeline_url.host_str().is_some_and(is_staging_host);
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

    fn credential_of(config: Config, environment: impl Fn(&str) -> Option<String>) -> String {
        let settings = settings_from(config, environment).ok();
        settings.unwrap().credential
    }

    fn environment_credential(name: &str) -> Option<String> {
        let is_credential = !name.ends_with("_URL");
        let value = format!("environment {name}");
        is_credential.then_some(value)
    }

    #[test]
    fn a_config_wins_over_the_environment() {
        let api_key = "config key".to_owned();
        let config = Config {
            api_key: Some(api_key),
            ..Config::default()
        };

        let credential = credential_of(config, environment_credential);

        assert_eq!(credential, "config key");
    }

    #[test]
    fn a_jwt_wins_over_an_api_key_from_the_same_place() {
        let api_key = "config key".to_owned();
        let jwt = "config jwt".to_owned();
        let config = Config {
            api_key: Some(api_key),
            jwt: Some(jwt),
            ..Config::default()
        };
        let nothing_set = Config::default();

        let from_config = credential_of(config, environment_credential);
        let from_environment = credential_of(nothing_set, environment_credential);

        assert_eq!(from_config, "config jwt");
        assert_eq!(from_environment, "environment EYEPOP_JWT");
    }

    #[test]
    fn a_pipeline_on_eyepop_xyz_signs_in_on_staging() {
        let api_key = "key".to_owned();
        let pipeline_url = "https://pipeline.staging.eyepop.xyz".to_owned();
        let config = Config {
            api_key: Some(api_key),
            pipeline_url: Some(pipeline_url),
            ..Config::default()
        };

        let settings = settings_from(config, |_| None).ok().unwrap();

        let auth_url = settings.auth_url.as_str();
        assert_eq!(auth_url, "https://compute.staging.eyepop.xyz/");
    }
}
