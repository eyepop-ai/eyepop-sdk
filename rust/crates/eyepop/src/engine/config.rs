use super::error::{Error, ErrorKind};
use super::settings::Settings;
use std::collections::HashMap;
use std::fmt;
use std::net::{Ipv4Addr, Ipv6Addr};
use std::time::Duration;

/// What a Pipeline needs, checked: nothing downstream checks it again.
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct ResolvedConfig {
    pub pipeline_url: String,
    pub auth: Auth,
    /// 32 lowercase hex digits.
    pub account_uuid: Option<String>,
    pub give_up_after: Duration,
}

#[derive(Clone, PartialEq, Eq)]
pub(crate) enum Auth {
    Anonymous,
    Exchange { auth_url: String, api_key: String },
}

// A derived print would write the key into logs.
impl fmt::Debug for Auth {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Auth::Anonymous => f.write_str("Anonymous"),
            Auth::Exchange { auth_url, .. } => f
                .debug_struct("Exchange")
                .field("auth_url", auth_url)
                .field("api_key", &"***")
                .finish(),
        }
    }
}

/// Values the caller gives, which win over the environment. Not printable, because it holds the key.
#[derive(Clone, Default)]
pub(crate) struct ConfigArgs {
    pub pipeline_url: Option<String>,
    pub auth_url: Option<String>,
    pub api_key: Option<String>,
    pub account_uuid: Option<String>,
    /// Not read from the environment.
    pub give_up_after: Option<Duration>,
}

/// A named row of URLs. No auth URL means no exchange: the pipeline takes anonymous sockets.
struct Environment {
    pipeline_url: &'static str,
    auth_url: Option<&'static str>,
}

const PRODUCTION: Environment = Environment {
    pipeline_url: "https://pipeline.eyepop.ai",
    auth_url: Some("https://compute.eyepop.ai"),
};
const LOCAL: Environment = Environment {
    pipeline_url: "http://127.0.0.1:9002",
    auth_url: None,
};

/// Reads only the map it is given. A blank value counts as unset; any other is used as it is.
pub(crate) fn from_environment(
    environment: &HashMap<String, String>,
    args: &ConfigArgs,
) -> Result<ResolvedConfig, Error> {
    let variable = |name: &str| {
        environment
            .get(name)
            .map(String::as_str)
            .filter(|v| !is_blank(v))
    };
    let given = |arg: &Option<String>, name: &str| {
        arg.as_deref()
            .filter(|v| !is_blank(v))
            .or_else(|| variable(name))
            .map(str::to_string)
    };

    let row = match variable("EYEPOP_ENV") {
        None | Some("production") => PRODUCTION,
        Some("local") => LOCAL,
        Some(_) => return Err(invalid("unknown environment")),
    };
    let pipeline_url =
        given(&args.pipeline_url, "EYEPOP_URL").unwrap_or_else(|| row.pipeline_url.to_string());
    let auth_url =
        given(&args.auth_url, "EYEPOP_AUTH_URL").or_else(|| row.auth_url.map(str::to_string));
    let auth = match (auth_url, given(&args.api_key, "EYEPOP_API_KEY")) {
        (None, None) => Auth::Anonymous,
        (None, Some(_)) => return Err(invalid("an API key needs an auth URL")),
        (Some(_), None) => return Err(invalid("an auth URL needs an API key: set EYEPOP_API_KEY")),
        (Some(auth_url), Some(api_key)) => Auth::Exchange {
            auth_url: checked_url(auth_url)?,
            api_key,
        },
    };
    let give_up_after = args
        .give_up_after
        .unwrap_or_else(|| Settings::default().give_up_duration);
    if give_up_after.is_zero() {
        return Err(invalid("the give-up limit must be more than zero"));
    }
    Ok(ResolvedConfig {
        give_up_after,
        pipeline_url: checked_url(pipeline_url)?,
        auth,
        account_uuid: given(&args.account_uuid, "EYEPOP_ACCOUNT_UUID")
            .map(|text| account_uuid(&text))
            .transpose()?,
    })
}

fn is_blank(text: &str) -> bool {
    text.trim().is_empty()
}

fn invalid(message: &str) -> Error {
    Error::new(ErrorKind::InvalidConfig, message)
}

// Plain http would send the API key or the token in the clear, so only a loopback host may use it. A password in a URL would be
// printed wherever the URL is.
fn checked_url(url: String) -> Result<String, Error> {
    let refused = || {
        invalid("a URL must be absolute, https or http to a loopback host, and hold no user info")
    };
    let (scheme, rest) = url.split_once("://").ok_or_else(refused)?;
    let host = rest
        .split(['/', '?', '#'])
        .next()
        .and_then(host_of)
        .ok_or_else(refused)?;
    let secure = scheme.eq_ignore_ascii_case("https")
        || (scheme.eq_ignore_ascii_case("http") && is_loopback(host));
    if secure && !url.contains(|c: char| c.is_whitespace() || c.is_control()) {
        Ok(url)
    } else {
        Err(refused())
    }
}

/// The host of an authority, or none when either part is badly formed or there is user info.
fn host_of(authority: &str) -> Option<&str> {
    let (host, port) = match authority.rfind(':') {
        Some(colon) if !authority.ends_with(']') => {
            let (host, port) = authority.split_at_checked(colon)?;
            (host, port.strip_prefix(':')?)
        }
        _ => (authority, ""),
    };
    let named = !host.is_empty()
        && host
            .chars()
            .all(|c| c.is_alphanumeric() || matches!(c, '-' | '.' | '_'));
    let port_fits = port.is_empty()
        || (port.bytes().all(|b| b.is_ascii_digit()) && port.parse::<u16>().is_ok());
    (port_fits && (named || ipv6_of(host).is_some())).then_some(host)
}

fn ipv6_of(host: &str) -> Option<Ipv6Addr> {
    host.strip_prefix('[')?.strip_suffix(']')?.parse().ok()
}

fn is_loopback(host: &str) -> bool {
    host.eq_ignore_ascii_case("localhost")
        || host.parse().is_ok_and(|ip: Ipv4Addr| ip.is_loopback())
        || ipv6_of(host).is_some_and(|ip| ip.is_loopback())
}

fn account_uuid(text: &str) -> Result<String, Error> {
    if is_uuid(text) {
        Ok(text.replace('-', "").to_ascii_lowercase())
    } else {
        Err(invalid("the account UUID is not a UUID"))
    }
}

/// 32 hex digits in either case, bare or in the 8-4-4-4-12 form.
pub(super) fn is_uuid(text: &str) -> bool {
    let groups: Vec<usize> = text.split('-').map(str::len).collect();
    matches!(groups.as_slice(), [32] | [8, 4, 4, 4, 12])
        && text.bytes().all(|b| b == b'-' || b.is_ascii_hexdigit())
}
