"""The values a caller builds, written without naming `raw`."""

from eyepop.protocol import (
    Camera,
    CameraDistortion,
    CameraExtrinsics,
    CameraExtrinsicsRotation,
    CameraExtrinsicsTranslation,
    CameraIntrinsics,
    ComponentParams,
    RoiContour,
    RoiContourPoint,
    RoiRectangle,
    SourceDefaults,
)


def test_a_rectangle_encodes_to_its_typed_members():
    roi = RoiRectangle(x=1.5, y=2, width=30, height=40)

    assert roi.to_json() == {"type": "rectangle", "x": 1.5, "y": 2, "width": 30, "height": 40}


def test_a_contour_encodes_to_its_points():
    roi = RoiContour(points=[RoiContourPoint(x=1.5, y=2)])

    assert roi.to_json() == {"type": "contour", "points": [{"x": 1.5, "y": 2}]}


def test_a_camera_encodes_to_its_typed_members_at_every_level():
    camera = Camera(
        intrinsics=CameraIntrinsics(fx=0.75, fy=1.25, cx=0.5, cy=0.5),
        distortion=CameraDistortion(k1=0.125),
        extrinsics=CameraExtrinsics(
            rotation=CameraExtrinsicsRotation(w=1, x=0, y=0, z=0),
            translation=CameraExtrinsicsTranslation(x=0, y=0, z=2.5),
        ),
    )

    assert camera.to_json() == {
        "intrinsics": {"fx": 0.75, "fy": 1.25, "cx": 0.5, "cy": 0.5},
        "distortion": {"k1": 0.125},
        "extrinsics": {
            "rotation": {"w": 1, "x": 0, "y": 0, "z": 0},
            "translation": {"x": 0, "y": 0, "z": 2.5},
        },
    }


def test_source_defaults_encode_to_the_members_that_are_set():
    defaults = SourceDefaults(
        camera=Camera(hfov_degrees=90),
        fps="1/2",
        roi=RoiRectangle(x=0, y=0, width=30, height=40),
    )

    assert defaults.to_json() == {
        "camera": {"hfovDegrees": 90},
        "fps": "1/2",
        "roi": {"type": "rectangle", "x": 0, "y": 0, "width": 30, "height": 40},
    }


def test_component_params_encode_to_their_id_and_values():
    params = ComponentParams(component_id=1, values={"prompt": "a dog"})

    assert params.to_json() == {"componentId": 1, "values": {"prompt": "a dog"}}
