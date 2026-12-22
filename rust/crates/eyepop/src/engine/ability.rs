use super::config::is_uuid;
use super::error::{Error, ErrorKind};

/// The one name a caller gives an ability, unchanged. The server keeps an alias and a UUID in separate fields.
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) enum AbilityName {
    Alias(String),
    Uuid(String),
}

pub(crate) fn parse(name: &str) -> Result<AbilityName, Error> {
    if name.contains(':') {
        Ok(AbilityName::Alias(name.to_string()))
    } else if is_uuid(name) {
        Ok(AbilityName::Uuid(name.to_string()))
    } else {
        Err(Error::new(
            ErrorKind::InvalidConfig,
            "an ability that is not a UUID needs a tag: add one, such as eyepop.person:latest",
        ))
    }
}
