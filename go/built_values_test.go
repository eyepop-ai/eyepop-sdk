package eyepop

import (
	"encoding/json"
	"testing"
)

// The values a caller builds, written without naming Raw.

func expectJSON(t *testing.T, encoded any, want string) {
	t.Helper()
	got, err := json.Marshal(encoded)
	if err != nil {
		t.Fatal(err)
	}
	if !sameJSON(mustParse(t, string(got)), mustParse(t, want)) {
		t.Fatalf("encoded %s, want %s", got, want)
	}
}

func TestARectangleEncodesToItsTypedMembers(t *testing.T) {
	roi := RoiRectangle{X: 1.5, Y: 2, Width: 30, Height: 40}

	expectJSON(t, roi.ToJSON(), `{"type":"rectangle","x":1.5,"y":2,"width":30,"height":40}`)
}

func TestAContourEncodesToItsPoints(t *testing.T) {
	roi := RoiContour{Points: []RoiContourPoint{{X: 1.5, Y: 2}}}

	expectJSON(t, roi.ToJSON(), `{"type":"contour","points":[{"x":1.5,"y":2}]}`)
}

func TestACameraEncodesToItsTypedMembersAtEveryLevel(t *testing.T) {
	k1 := 0.125
	camera := Camera{
		Intrinsics: &CameraIntrinsics{Fx: 0.75, Fy: 1.25, Cx: 0.5, Cy: 0.5},
		Distortion: &CameraDistortion{K1: &k1},
		Extrinsics: &CameraExtrinsics{Rotation: &CameraExtrinsicsRotation{W: 1}, Translation: &CameraExtrinsicsTranslation{Z: 2.5}},
	}

	expectJSON(t, camera.ToJSON(), `{
		"intrinsics":{"fx":0.75,"fy":1.25,"cx":0.5,"cy":0.5},
		"distortion":{"k1":0.125},
		"extrinsics":{"rotation":{"w":1,"x":0,"y":0,"z":0},"translation":{"x":0,"y":0,"z":2.5}}}`)
}

func TestSourceDefaultsEncodeToTheMembersThatAreSet(t *testing.T) {
	degrees, fps := 90.0, "1/2"
	var roi Roi = RoiRectangle{Width: 30, Height: 40}
	defaults := SourceDefaults{Camera: &Camera{HfovDegrees: &degrees}, Fps: &fps, Roi: &roi}

	expectJSON(t, defaults.ToJSON(), `{"camera":{"hfovDegrees":90},"fps":"1/2","roi":{"type":"rectangle","x":0,"y":0,"width":30,"height":40}}`)
}

func TestComponentParamsEncodeToTheirIDAndValues(t *testing.T) {
	params := ComponentParams{ComponentID: 1, Values: map[string]any{"prompt": "a dog"}}

	expectJSON(t, params.ToJSON(), `{"componentId":1,"values":{"prompt":"a dog"}}`)
}
