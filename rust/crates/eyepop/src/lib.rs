#[cfg_attr(
    not(test),
    expect(dead_code, reason = "the shell that calls it is not written yet")
)]
mod engine;
#[rustfmt::skip]
pub mod protocol;

// The decoding cases reach the generated `Command` and `Message`, which are `pub(crate)`, so the replay lives in the crate.
#[cfg(test)]
mod protocol_examples;

/// Version of this SDK, stamped from the release tag.
pub fn version() -> &'static str {
    env!("CARGO_PKG_VERSION")
}

#[cfg(test)]
mod tests {
    #[test]
    fn a_string_length_counts_code_points() {
        let lengths = [
            crate::protocol::length(&"\u{1F600}".to_string()),
            crate::protocol::length(&"e\u{301}".to_string()),
        ];
        assert_eq!(lengths, [1.0, 2.0]);
    }
}
