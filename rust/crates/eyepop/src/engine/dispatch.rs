#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum MessageType {
    Start,
    Prediction,
    Dropped,
    Usage,
    End,
    Queued,
    Retrying,
    Reconnecting,
    Reconnected,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum EventType {
    Opened,
    Closed,
    Failed,
}

/// What a handler is registered for.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Topic {
    Message(MessageType),
    Event(EventType),
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct Registration {
    pub handler_id: String,
    pub topic: Topic,
}

/// A Message a reader pulled from one Run, or an Event of the Pipeline, which has no Run.
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) enum Notice {
    Message {
        message: MessageType,
        run_id: String,
    },
    Event(EventType),
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct Call {
    pub handler_id: String,
    pub run_id: Option<String>,
}

/// The calls for the notice, in registration order.
pub(crate) fn calls(registrations: &[Registration], notice: &Notice) -> Vec<Call> {
    let (topic, run_id) = match notice {
        Notice::Message { message, run_id } => (Topic::Message(*message), Some(run_id)),
        Notice::Event(event) => (Topic::Event(*event), None),
    };
    registrations
        .iter()
        .filter(|registration| registration.topic == topic)
        .map(|registration| Call {
            handler_id: registration.handler_id.clone(),
            run_id: run_id.cloned(),
        })
        .collect()
}
