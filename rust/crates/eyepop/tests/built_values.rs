//! The values a caller builds, written from outside the crate and without naming `raw`.

use eyepop::protocol::{
    Camera, CameraDistortion, CameraExtrinsics, CameraExtrinsicsRotation,
    CameraExtrinsicsTranslation, CameraIntrinsics, ComponentParams, Roi, RoiContour,
    RoiContourPoint, RoiRectangle, SourceDefaults,
};
use serde_json::{Map, json};

#[test]
fn a_rectangle_encodes_to_its_typed_members() {
    let roi = Roi::RoiRectangle(RoiRectangle::new(1.5, 2.0, 30.0, 40.0));

    let want = json!({"type": "rectangle", "x": 1.5, "y": 2, "width": 30, "height": 40});
    assert_eq!(roi.to_json(), want);
}

#[test]
fn a_contour_encodes_to_its_points() {
    let roi = Roi::RoiContour(RoiContour::new(vec![RoiContourPoint::new(1.5, 2.0)]));

    let want = json!({"type": "contour", "points": [{"x": 1.5, "y": 2}]});
    assert_eq!(roi.to_json(), want);
}

#[test]
fn a_camera_encodes_to_its_typed_members_at_every_level() {
    let camera = Camera {
        intrinsics: Some(CameraIntrinsics::new(0.75, 1.25, 0.5, 0.5)),
        distortion: Some(CameraDistortion {
            k1: Some(0.125),
            ..Default::default()
        }),
        extrinsics: Some(CameraExtrinsics {
            rotation: Some(CameraExtrinsicsRotation::new(1.0, 0.0, 0.0, 0.0)),
            translation: Some(CameraExtrinsicsTranslation::new(0.0, 0.0, 2.5)),
            ..Default::default()
        }),
        ..Default::default()
    };

    let want = json!({
        "intrinsics": {"fx": 0.75, "fy": 1.25, "cx": 0.5, "cy": 0.5},
        "distortion": {"k1": 0.125},
        "extrinsics": {
            "rotation": {"w": 1, "x": 0, "y": 0, "z": 0},
            "translation": {"x": 0, "y": 0, "z": 2.5},
        },
    });
    assert_eq!(camera.to_json(), want);
}

#[test]
fn source_defaults_encode_to_the_members_that_are_set() {
    let defaults = SourceDefaults {
        camera: Some(Camera {
            hfov_degrees: Some(90.0),
            ..Default::default()
        }),
        fps: Some("1/2".to_string()),
        roi: Some(Roi::RoiRectangle(RoiRectangle::new(0.0, 0.0, 30.0, 40.0))),
        ..Default::default()
    };

    let want = json!({
        "camera": {"hfovDegrees": 90},
        "fps": "1/2",
        "roi": {"type": "rectangle", "x": 0, "y": 0, "width": 30, "height": 40},
    });
    assert_eq!(defaults.to_json(), want);
}

#[test]
fn component_params_encode_to_their_id_and_values() {
    let values = Map::from_iter([("prompt".to_string(), json!("a dog"))]);

    let params = ComponentParams::new(1, values);

    let want = json!({"componentId": 1, "values": {"prompt": "a dog"}});
    assert_eq!(params.to_json(), want);
}
