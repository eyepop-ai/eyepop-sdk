package eyepop

import (
	"bytes"
	"encoding/binary"
	"encoding/hex"
	"encoding/json"
	"math/rand/v2"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

type uploadFrameCase struct {
	caseHeader
	Kind   string `json:"kind"`
	Header any    `json:"header"`
	Media  string `json:"media"`
	Frame  string `json:"frame"`
}

func TestAnUploadFrameHasTheLayoutOfItsCase(t *testing.T) {
	replayFixture(t, "uploadFrames.json", func(c uploadFrameCase) string {
		media, err := hex.DecodeString(c.Media)
		if err != nil {
			return err.Error()
		}
		if c.Kind == "chunk" {
			return different("the frame", hex.EncodeToString(chunkFrame(media).(binaryFrame)), c.Frame)
		}
		header, err := setSourceFromJSON(c.Header)
		if err != nil {
			return err.Error()
		}
		frame := combinedFrame(header, media).(binaryFrame)
		size := len(frame) - 5 - len(media)
		if frame[0] != 0x02 || int(binary.BigEndian.Uint32(frame[1:5])) != size {
			return "the frame starts with " + hex.EncodeToString(frame[:5])
		}
		// The order of keys and the spacing belong to each JSON writer.
		if got, err := parseJSON(string(frame[5 : 5+size])); err != nil || !sameJSON(got, c.Header) {
			return "the header is " + string(frame[5:5+size])
		}
		return different("the media", hex.EncodeToString(frame[5+size:]), c.Media)
	})
}

func TestAFrameDoesNotShareTheBytesItWasMadeOf(t *testing.T) {
	media := []byte{1, 2, 3}
	chunk := chunkFrame(media).(binaryFrame)
	combined := combinedFrame(setSource{ID: "1"}, media).(binaryFrame)

	media[0] = 9

	if chunk[1] != 1 || combined[len(combined)-3] != 1 {
		t.Fatal("a write to the media changed a frame")
	}
}

func TestEveryExampleCommandEncodesToATextFrameWithTheSameJSON(t *testing.T) {
	for path, text := range exampleFiles(t, "valid/command-*.json") {
		want := mustParse(t, text)
		if got := mustParse(t, string(encode(decodeCommand(want)).(textFrame))); !sameJSON(got, want) {
			t.Errorf("%s encodes to %v", path, got)
		}
	}
}

func TestTheKnownTagsAreTheTagsOfTheMessageUnion(t *testing.T) {
	var union struct {
		OneOf []struct {
			Ref string `json:"$ref"`
		} `json:"oneOf"`
	}
	readSchema(t, "message.json", &union)
	if len(union.OneOf) == 0 {
		t.Fatal("the message schema has no variant")
	}
	for _, variant := range union.OneOf {
		var schema struct {
			Properties struct {
				Type struct {
					Const string `json:"const"`
				} `json:"type"`
			} `json:"properties"`
		}
		readSchema(t, variant.Ref, &schema)
		if tag := schema.Properties.Type.Const; tag == "" || !isKnownTag(tag) {
			t.Errorf("the tag %q of %s is not known", tag, variant.Ref)
		}
	}
	for _, tag := range []string{"", "from-the-future", "queued", "retrying", "reconnecting", "reconnected", "opened"} {
		if isKnownTag(tag) {
			t.Errorf("%q is known, but no server sends it", tag)
		}
	}
}

func readSchema(t *testing.T, name string, into any) {
	t.Helper()
	text, err := os.ReadFile(filepath.Join("../protocol/schema", name))
	if err != nil {
		t.Fatal(err)
	}
	if err := json.Unmarshal(text, into); err != nil {
		t.Fatal(err)
	}
}

func TestAMessageOfATypeTheSDKDoesNotKnowIsUnknown(t *testing.T) {
	texts := exampleFiles(t, "invalid/message-reconnect*.json")
	texts["a later server"] = `{"type":"from-the-future","id":"s1"}`
	texts["deep nesting"] = `{"type":"from-the-future","extra":` + strings.Repeat("[", 500) + strings.Repeat("]", 500) + `}`
	for name, text := range texts {
		got, err := decode(textFrame(text))
		if _, unknown := got.(unknownMessage); !unknown {
			t.Errorf("%s decodes to %T, %v", name, got, err)
		}
	}
}

func TestAFrameThatIsNotAWholeMessageIsMalformed(t *testing.T) {
	for _, f := range []frame{
		textFrame("not json"),
		textFrame(""),
		textFrame("[1,2]"),
		textFrame("42"),
		textFrame("null"),
		textFrame(`{"id":"s1"}`),
		textFrame(`{"type":7}`),
		textFrame(`{"type":"end","id":"s1"}`),
		textFrame(`{"type":"send","id":"s1","credit":"many"}`),
		textFrame(`{"type":"error","id":"s1"}`),
		textFrame(`{"type":"done"} {"type":"done"}`),
		textFrame(`{"type":"done"}]`),
		textFrame(strings.Repeat("[", 100_000) + strings.Repeat("]", 100_000)),
		binaryFrame{1, 2, 3},
		binaryFrame(nil),
	} {
		if got, err := decode(f); err == nil {
			t.Errorf("%.40v decodes to %T", f, got)
		}
	}
}

func TestDecodeReturnsAMessageOrAnErrorForMutatedAndTruncatedFrames(t *testing.T) {
	random := rand.New(rand.NewPCG(20241125, 0))
	for path, text := range exampleFiles(t, "valid/message-*.json") {
		frames := []string{}
		for cut := 0; cut < len(text); cut += 3 {
			frames = append(frames, text[:cut])
		}
		for range 200 {
			mutated := bytes.Clone([]byte(text))
			mutated[random.IntN(len(mutated))] = byte(random.IntN(256))
			frames = append(frames, string(mutated))
		}
		for _, frame := range frames {
			if got, err := decode(textFrame(frame)); (got == nil) == (err == nil) {
				t.Fatalf("%s: decode(%q) = %v, %v", path, frame, got, err)
			}
		}
	}
}

func exampleFiles(t *testing.T, pattern string) map[string]string {
	t.Helper()
	paths, err := filepath.Glob("../protocol/examples/" + pattern)
	if err != nil || len(paths) == 0 {
		t.Fatalf("%s matches %d files, %v", pattern, len(paths), err)
	}
	files := map[string]string{}
	for _, path := range paths {
		text, err := os.ReadFile(path)
		if err != nil {
			t.Fatal(err)
		}
		files[path] = string(text)
	}
	return files
}
