package eyepop

import (
	"maps"
	"testing"
)

// outputsMatch says whether each written item can take an output of its own that it matches, with none left over. The sends and
// the items written as ordered must take outputs in the order written.
func outputsMatch(want []map[string]any, got []any) bool {
	return len(want) == len(got) && assign(want, got, make([]bool, len(got)), 0)
}

// assign tries every output for an item, because the first that fits may be the only one that a later item can take.
func assign(want []map[string]any, got []any, used []bool, afterLastOrdered int) bool {
	if len(want) == 0 {
		return true
	}
	item := maps.Clone(want[0])
	_, ordered := item["ordered"]
	ordered = ordered || item["kind"] == "send"
	delete(item, "ordered")
	first := 0
	if ordered {
		first = afterLastOrdered
	}
	for i := first; i < len(got); i++ {
		if used[i] || !matches(item, got[i]) {
			continue
		}
		next := afterLastOrdered
		if ordered {
			next = i + 1
		}
		used[i] = true
		if assign(want[1:], got, used, next) {
			return true
		}
		used[i] = false
	}
	return false
}

// matches compares only the keys that want writes. A null matches a null or an absent key, and an array matches one of its length.
func matches(want, got any) bool {
	switch want := want.(type) {
	case map[string]any:
		object, ok := got.(map[string]any)
		if !ok {
			return false
		}
		for key, value := range want {
			if !matches(value, object[key]) {
				return false
			}
		}
		return true
	case []any:
		array, ok := got.([]any)
		if !ok || len(array) != len(want) {
			return false
		}
		for i := range want {
			if !matches(want[i], array[i]) {
				return false
			}
		}
		return true
	default:
		return sameJSON(want, got)
	}
}

func TestTheScenarioMatcherAcceptsAndRejectsWhatItsRulesSay(t *testing.T) {
	for _, c := range []struct {
		name, want, got string
		matches         bool
	}{
		{"unordered items match in any position", `[{"kind":"a"},{"kind":"b"}]`, `[{"kind":"b"},{"kind":"a"}]`, true},
		{"ordered items match only in the order written", `[{"kind":"a","ordered":true},{"kind":"b","ordered":true}]`, `[{"kind":"b"},{"kind":"a"}]`, false},
		{"a send is ordered without a flag", `[{"kind":"send","command":1},{"kind":"send","command":2}]`, `[{"kind":"send","command":2},{"kind":"send","command":1}]`, false},
		{"an item gives up the output that a later item needs", `[{"kind":"a"},{"kind":"a","id":"1"}]`, `[{"kind":"a","id":"1"},{"kind":"a","id":"2"}]`, true},
		{"two items cannot take one output", `[{"kind":"a"},{"kind":"a"}]`, `[{"kind":"a"},{"kind":"b"}]`, false},
		{"an output that is not written fails", `[{"kind":"a"}]`, `[{"kind":"a"},{"kind":"b"}]`, false},
		{"a written item with no output fails", `[{"kind":"a"}]`, `[]`, false},
		{"a key that is not written is not compared", `[{"kind":"a"}]`, `[{"kind":"a","id":"1"}]`, true},
		{"a null matches an absent key", `[{"kind":"a","id":null}]`, `[{"kind":"a"}]`, true},
		{"a null does not match a value", `[{"kind":"a","id":null}]`, `[{"kind":"a","id":"1"}]`, false},
		{"an absent key does not match a value", `[{"kind":"a","id":"1"}]`, `[{"kind":"a"}]`, false},
		{"arrays match only with equal lengths", `[{"kind":"a","ids":["1"]}]`, `[{"kind":"a","ids":["1","2"]}]`, false},
		{"false does not match an absent key", `[{"kind":"a","flag":false}]`, `[{"kind":"a"}]`, false},
	} {
		t.Run(c.name, func(t *testing.T) {
			var want []map[string]any
			for _, item := range mustParse(t, c.want).([]any) {
				want = append(want, item.(map[string]any))
			}
			if got := outputsMatch(want, mustParse(t, c.got).([]any)); got != c.matches {
				t.Fatalf("outputsMatch = %v, want %v", got, c.matches)
			}
		})
	}
}

func mustParse(t *testing.T, text string) any {
	t.Helper()
	value, err := parseJSON(text)
	if err != nil {
		t.Fatal(err)
	}
	return value
}
