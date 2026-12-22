use crate::engine::config::{ConfigArgs, ResolvedConfig, from_environment};
use crate::engine::error::Error;
use crate::engine::settings::Settings;
use std::collections::HashMap;
use std::time::Duration;

fn with_key(url: &str) -> Result<ResolvedConfig, Error> {
    let args = ConfigArgs {
        pipeline_url: Some(url.to_string()),
        api_key: Some("secret-key".to_string()),
        ..ConfigArgs::default()
    };
    from_environment(&HashMap::new(), &args)
}

#[test]
fn plain_http_to_a_loopback_host_is_accepted() {
    for url in [
        "http://localhost:9002",
        "HTTP://LocalHost",
        "http://127.0.0.1:9002/path",
        "http://127.4.5.6",
        "http://[::1]:9002",
        "http://[::1]",
    ] {
        assert_eq!(
            with_key(url).map(|config| config.pipeline_url),
            Ok(url.to_string())
        );
    }
}

#[test]
fn plain_http_to_a_host_that_only_looks_like_loopback_is_refused() {
    for url in [
        "http://127.0.0.1.example.com",
        "http://localhost.example.com",
        "http://example.com?localhost",
        "http://example.com#@localhost",
        "http://localhost@example.com",
        "http://example.com\\@localhost",
        "http://[::2]",
    ] {
        assert!(with_key(url).is_err(), "{url}");
    }
}

#[test]
fn a_url_without_a_usable_scheme_host_or_port_is_refused() {
    for url in [
        "ftp://pipeline.example.com",
        "https:pipeline.example.com",
        "https://",
        "https:///path",
        "https://:443",
        "https://example.com:port",
        "https://example.com:99999",
        "https://exam ple.com",
        "https://example.com/a b",
        "https://[::1",
        "https://user@example.com",
    ] {
        assert!(with_key(url).is_err(), "{url}");
    }
}

#[test]
fn the_api_key_is_not_printed() {
    let printed = format!("{:?}", with_key("https://pipeline.example.com").unwrap());

    assert!(printed.contains("compute.eyepop.ai"));
    assert!(!printed.contains("secret-key"));
}

#[test]
fn a_missing_key_is_refused_with_the_name_of_its_variable() {
    let error = from_environment(&HashMap::new(), &ConfigArgs::default()).unwrap_err();

    assert!(error.message.contains("EYEPOP_API_KEY"));
}

#[test]
fn an_account_uuid_with_misplaced_hyphens_or_other_characters_is_refused() {
    for uuid in [
        "0b9a4a7c5d1e-4c3a-9f2b-6e8d-1a2c3b4d",
        "0b9a4a7c-5d1e-4c3a-9f2b-6e8d1a2c3b4g",
        "0b9a4a7c5d1e4c3a9f2b6e8d1a2c3b4",
    ] {
        let args = ConfigArgs {
            api_key: Some("k".to_string()),
            account_uuid: Some(uuid.to_string()),
            ..ConfigArgs::default()
        };
        assert!(from_environment(&HashMap::new(), &args).is_err(), "{uuid}");
    }
}

#[test]
fn the_give_up_limit_of_a_config_is_both_the_give_up_limit_and_the_wait_bound() {
    let args = ConfigArgs {
        give_up_after: Some(Duration::from_secs(30 * 60)),
        ..ConfigArgs::default()
    };
    let environment = HashMap::from([("EYEPOP_ENV".to_string(), "local".to_string())]);

    let settings = Settings::from_config(&from_environment(&environment, &args).unwrap());

    assert_eq!(
        (settings.give_up_duration, settings.wait_bound),
        (Duration::from_secs(30 * 60), Duration::from_secs(30 * 60))
    );
}
