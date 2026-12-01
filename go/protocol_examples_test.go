package eyepop

import (
	"encoding/json"
	"fmt"
	"math/big"
	"os"
	"reflect"
	"strings"
	"testing"
)

type decodingCase struct {
	Name      string            `json:"name"`
	File      string            `json:"file"`
	Union     string            `json:"union"`
	Text      string            `json:"text"`
	Variant   string            `json:"variant"`
	Unchanged bool              `json:"unchanged"`
	Keeps     string            `json:"keeps"`
	Diverges  map[string]string `json:"diverges"`
	Rule      string            `json:"rule"`
}

func TestEveryDecodingCaseHasItsStatedOutcome(t *testing.T) {
	raw, err := os.ReadFile("../protocol/examples/decoding.json")
	if err != nil {
		t.Fatal(err)
	}
	var cases []decodingCase
	if err := json.Unmarshal(raw, &cases); err != nil {
		t.Fatal(err)
	}
	// An independent count catches a case the struct dropped; the floor catches cases deleted from the file.
	if want := strings.Count(string(raw), `"union"`); len(cases) != want || len(cases) < 100 {
		t.Fatalf("found %d cases, want %d", len(cases), want)
	}
	for _, c := range cases {
		name, text := c.Name, c.Text
		if c.File != "" {
			bytes, err := os.ReadFile("../protocol/examples/" + c.File)
			if err != nil {
				t.Fatal(err)
			}
			name, text = c.File, string(bytes)
		}
		t.Run(name, func(t *testing.T) {
			problem := decodingProblem(c, text, exactJSON)
			rule := ""
			if c.Rule != "" {
				rule = "wire rule " + c.Rule + ": "
			}
			reason, diverges := c.Diverges["go"]
			if diverges && problem == "" {
				t.Fatalf("%spasses but is marked as a known Go divergence (%s); remove the marker", rule, reason)
			}
			if !diverges && problem != "" {
				t.Fatal(rule + problem)
			}
			// Callers often hand the decoders what json.Unmarshal made, with float64
			// numbers; wherever float64 can hold the input, that must decode the same.
			if c.Keeps == "" && len(c.Diverges) == 0 && float64Holds(text) {
				if problem := decodingProblem(c, text, plainJSON); problem != "" {
					t.Fatal(rule + "float64 input: " + problem)
				}
			}
		})
	}
}

func decodingProblem(c decodingCase, text string, read func(string) (any, error)) string {
	data, err := read(text)
	if err != nil {
		return err.Error()
	}
	variant, encoded := decodedVariant(c, data)
	if variant != c.Variant {
		return fmt.Sprintf("decoded to %s, want %s", variant, c.Variant)
	}
	bytes, err := json.Marshal(encoded)
	if err != nil {
		return err.Error()
	}
	again, err := exactJSON(string(bytes))
	if err != nil {
		return err.Error()
	}
	want, err := exactJSON(text)
	if err != nil {
		return err.Error()
	}
	if sameJSON(again, want) != c.Unchanged {
		return fmt.Sprintf("encoded %s, want unchanged = %v", bytes, c.Unchanged)
	}
	if !strings.Contains(string(bytes), c.Keeps) {
		return fmt.Sprintf("encoded %s, want it to contain %s", bytes, c.Keeps)
	}
	return ""
}

func decodedVariant(c decodingCase, data any) (string, any) {
	variant := "Unknown"
	var encoded any
	if c.Union == "command" {
		command := decodeCommand(data)
		encoded = command.ToJSON()
		if _, unknown := command.(unknownCommand); !unknown {
			variant = fmt.Sprint(encoded.(map[string]any)["type"])
		}
	} else {
		message := decodeMessage(data)
		encoded = message.ToJSON()
		if _, unknown := message.(unknownMessage); !unknown {
			variant = fmt.Sprint(encoded.(map[string]any)["type"])
		}
	}
	return variant, encoded
}

func exactJSON(text string) (any, error) {
	decoder := json.NewDecoder(strings.NewReader(text))
	decoder.UseNumber()
	var value any
	err := decoder.Decode(&value)
	return value, err
}

func float64Holds(text string) bool {
	plain, err := plainJSON(text)
	if err != nil {
		return false
	}
	bytes, err := json.Marshal(plain)
	if err != nil {
		return false
	}
	again, errAgain := exactJSON(string(bytes))
	want, errWant := exactJSON(text)
	return errAgain == nil && errWant == nil && sameJSON(again, want)
}

func plainJSON(text string) (any, error) {
	var value any
	err := json.Unmarshal([]byte(text), &value)
	return value, err
}

func sameJSON(a, b any) bool {
	switch x := a.(type) {
	case json.Number:
		y, ok := b.(json.Number)
		if !ok {
			return false
		}
		p, okP := new(big.Rat).SetString(string(x))
		q, okQ := new(big.Rat).SetString(string(y))
		return okP && okQ && p.Cmp(q) == 0
	case []any:
		y, ok := b.([]any)
		if !ok || len(x) != len(y) {
			return false
		}
		for i := range x {
			if !sameJSON(x[i], y[i]) {
				return false
			}
		}
		return true
	case map[string]any:
		y, ok := b.(map[string]any)
		if !ok || len(x) != len(y) {
			return false
		}
		for key, value := range x {
			other, has := y[key]
			if !has || !sameJSON(value, other) {
				return false
			}
		}
		return true
	default:
		return reflect.DeepEqual(a, b)
	}
}

func TestEncodedValuesDecodeWithoutATextRoundTrip(t *testing.T) {
	if _, unknown := decodeMessage(credit{ID: "c1", Bytes: 1}.ToJSON()).(unknownMessage); unknown {
		t.Fatal("credit decoded to unknownMessage")
	}
	command := setPop{ID: "p1", Pop: Pop{Components: []PopComponent{RawComponent{Type: "other"}}}}
	if _, unknown := decodeCommand(command.ToJSON()).(unknownCommand); unknown {
		t.Fatal("SetPop decoded to unknownCommand")
	}
}

func TestAFieldSetToNilIsRemovedFromTheRetainedJSON(t *testing.T) {
	command := decodeCommand(map[string]any{"type": "setSource", "id": "s1", "url": "u"}).(setSource)
	command.URL = nil
	assetUUID := "a"
	command.AssetUUID = &assetUUID

	out := command.ToJSON().(map[string]any)

	if _, has := out["url"]; has || out["assetUuid"] != "a" {
		t.Fatalf("got %v", out)
	}
}

func TestDecodedJSONIsASnapshotOfTheInput(t *testing.T) {
	input := map[string]any{"type": "result", "id": "r1", "extra": map[string]any{"status": "original"}}
	message := decodeMessage(input)

	input["extra"].(map[string]any)["status"] = "changed"

	if got := message.ToJSON().(map[string]any)["extra"].(map[string]any)["status"]; got != "original" {
		t.Fatalf("status = %v", got)
	}
}

func TestAStringLengthCountsCodePoints(t *testing.T) {
	if got := []int{length("\U0001F600"), length("e\u0301")}; !reflect.DeepEqual(got, []int{1, 2}) {
		t.Fatalf("lengths = %v, want [1 2]", got)
	}
}
