use super::fixtures::{self, text};
use crate::engine::frame_codec::{Frame, chunk, combined};
use crate::protocol::SetSource;
use serde_json::Value;

#[test]
fn every_upload_frame_has_the_layout_of_its_case() {
    fixtures::replay(&fixtures::load("uploadFrames.json"), outcome);
}

fn outcome(case: &Value) -> Result<(), String> {
    let media = bytes(&case["media"]);
    if case["kind"] == "chunk" {
        let want = Frame::Binary(bytes(&case["frame"]));
        let got = chunk(&media);
        return if got == want {
            Ok(())
        } else {
            Err(format!("frame is {got:?}, want {want:?}"))
        };
    }
    let Frame::Binary(frame) = combined(&SetSource::from_json(&case["header"]).unwrap(), &media)
    else {
        return Err("a combined frame is text".to_string());
    };
    let (kind, rest) = frame.split_first().unwrap();
    let (length, rest) = rest.split_first_chunk::<4>().unwrap();
    let (header, sent) = rest.split_at(u32::from_be_bytes(*length) as usize);
    // Key order and spacing belong to each JSON writer.
    let header: Value = serde_json::from_slice(header).map_err(|error| error.to_string())?;
    if (*kind, &header, sent) == (0x02, &case["header"], media.as_slice()) {
        Ok(())
    } else {
        Err(format!(
            "the frame splits into {kind}, {header} and {sent:?}"
        ))
    }
}

fn bytes(hex: &Value) -> Vec<u8> {
    let hex = text(hex);
    (0..hex.len())
        .step_by(2)
        .map(|at| u8::from_str_radix(&hex[at..at + 2], 16).unwrap())
        .collect()
}
