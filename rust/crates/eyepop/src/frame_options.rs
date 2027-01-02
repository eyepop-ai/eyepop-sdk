use crate::protocol::PredictedObject;
use crate::{Error, ErrorCode};

#[derive(Debug, Clone, Copy, Default, PartialEq)]
pub struct FrameOptions {
    pub bbox: Option<FrameBox>,
    pub max_width: Option<u32>,
    pub max_height: Option<u32>,
}

/// A part of a frame, in pixels from its top left. It is widened to whole pixels.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct FrameBox {
    pub x: f64,
    pub y: f64,
    pub width: f64,
    pub height: f64,
}

impl FrameBox {
    pub fn around(object: &PredictedObject) -> Result<Self, Error> {
        match (object.x, object.y, object.width, object.height) {
            (Some(x), Some(y), Some(width), Some(height)) => Ok(Self {
                x,
                y,
                width,
                height,
            }),
            _ => {
                let message = "The object has no box.".to_owned();
                Err(Error::new(ErrorCode::InvalidRequest, message))
            }
        }
    }
}

pub(crate) fn frame_query(timestamp: i64, options: FrameOptions) -> String {
    let moment = Some(format!("timestamp={timestamp}"));
    let bbox = options.bbox.map(whole_pixels_around);
    let max_width = options.max_width.map(|width| format!("maxWidth={width}"));
    let max_height = options
        .max_height
        .map(|height| format!("maxHeight={height}"));
    let parameters = [moment, bbox, max_width, max_height];
    let set_parameters: Vec<String> = parameters.into_iter().flatten().collect();
    set_parameters.join("&")
}

fn whole_pixels_around(bbox: FrameBox) -> String {
    let left = bbox.x.floor();
    let top = bbox.y.floor();
    let width = (bbox.x + bbox.width).ceil() - left;
    let height = (bbox.y + bbox.height).ceil() - top;
    format!("bbox={left},{top},{width},{height}")
}
