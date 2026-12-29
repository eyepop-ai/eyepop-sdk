use std::fmt;

/// The known states of a run. EyePop may add states, and a new one arrives as `Other`.
#[derive(Debug, Clone, PartialEq, Eq)]
#[non_exhaustive]
pub enum StatusState {
    Retrying,
    Recording,
    Dropped,
    Warning,
    Queued,
    Scaling,
    Warming,
    Processing,
    Other(String),
}

impl From<&str> for StatusState {
    fn from(state: &str) -> Self {
        match state {
            "retrying" => Self::Retrying,
            "recording" => Self::Recording,
            "dropped" => Self::Dropped,
            "warning" => Self::Warning,
            "queued" => Self::Queued,
            "scaling" => Self::Scaling,
            "warming" => Self::Warming,
            "processing" => Self::Processing,
            other => {
                let new_state = other.to_owned();
                Self::Other(new_state)
            }
        }
    }
}

impl fmt::Display for StatusState {
    fn fmt(&self, formatter: &mut fmt::Formatter) -> fmt::Result {
        formatter.write_str(match self {
            Self::Retrying => "retrying",
            Self::Recording => "recording",
            Self::Dropped => "dropped",
            Self::Warning => "warning",
            Self::Queued => "queued",
            Self::Scaling => "scaling",
            Self::Warming => "warming",
            Self::Processing => "processing",
            Self::Other(state) => state,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::StatusState;

    #[test]
    fn a_known_state_reads_as_its_variant() {
        let state = StatusState::from("retrying");

        assert_eq!(state, StatusState::Retrying);
    }

    #[test]
    fn a_state_eyepop_adds_later_reads_as_other() {
        let wire_name = "melting".to_owned();

        let state = StatusState::from("melting");

        let other = StatusState::Other(wire_name);
        assert_eq!(state, other);
    }

    #[test]
    fn a_state_displays_as_its_wire_name() {
        let displayed = StatusState::Retrying.to_string();

        assert_eq!(displayed, "retrying");
    }
}
