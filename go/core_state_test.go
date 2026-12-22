package eyepop

import (
	"fmt"
	"reflect"
	"sort"
	"strings"
	"testing"
)

func TestAStepLeavesEveryEarlierStateUnchanged(t *testing.T) {
	for seed := range uint64(150) {
		type kept struct {
			state state
			shown string
		}
		var earlier []kept
		run := newRandomRun(t, seed, legalServer)
		live := run.source(testURL, sourceOptions{live: true})
		previous := run.state
		run.check = func(run *randomRun) string {
			earlier = append(earlier, kept{run.state, contents(run.state)})
			// Other steps from the state before show a list that shares its spare room with the state this step made.
			for _, from := range []state{previous, run.state} {
				stamp := socketStamp{from.epoch}
				for _, in := range []input{setSourceInput{live}, pingInput{}, readingInput{stamp}, failedInput{stamp, silentSocket{}}, quitInput{}} {
					step(from, in, run.now())
				}
			}
			previous = run.state
			return ""
		}
		run.play()
		for i, k := range earlier {
			if contents(k.state) != k.shown {
				t.Fatalf("seed %d: a later step changed the state after step %d\n%s", seed, i, run.log.String())
			}
		}
	}
}

func TestTheContentsOfAStateShowAWriteBehindAPointerASliceAndAMap(t *testing.T) {
	message := map[string]any{"list": []any{"a"}}
	value := struct {
		pointer *sdkError
		slice   []waiter
		free    map[string]any
	}{&sdkError{message: "a"}, []waiter{{id: "a"}}, message}
	for name, write := range map[string]func(){
		"pointer": func() { value.pointer.message += "b" },
		"slice":   func() { value.slice[0].id += "b" },
		"map":     func() { message["list"].([]any)[0] = "b" },
	} {
		before := contents(value)
		write()
		if contents(value) == before {
			t.Errorf("a write behind the %s does not show", name)
		}
	}
}

// contents writes out a value with everything it points to.
func contents(value any) string {
	var out strings.Builder
	writeContents(&out, reflect.ValueOf(value))
	return out.String()
}

func writeContents(out *strings.Builder, v reflect.Value) {
	switch v.Kind() {
	case reflect.Pointer, reflect.Interface:
		if v.IsNil() {
			out.WriteString("nil")
			return
		}
		fmt.Fprintf(out, "%s ", v.Elem().Type())
		writeContents(out, v.Elem())
	case reflect.Struct:
		out.WriteString("{")
		for i := range v.NumField() {
			writeContents(out, v.Field(i))
			out.WriteString(" ")
		}
		out.WriteString("}")
	case reflect.Slice:
		out.WriteString("[")
		for i := range v.Len() {
			writeContents(out, v.Index(i))
			out.WriteString(" ")
		}
		out.WriteString("]")
	case reflect.Map:
		var entries []string
		for _, key := range v.MapKeys() {
			var entry strings.Builder
			writeContents(&entry, key)
			entry.WriteString(":")
			writeContents(&entry, v.MapIndex(key))
			entries = append(entries, entry.String())
		}
		sort.Strings(entries)
		fmt.Fprintf(out, "map%v", entries)
	default:
		// fmt reads an unexported field that Interface may not return.
		fmt.Fprintf(out, "%v", v)
	}
}

func expectSameState(t *testing.T, got, want state) {
	t.Helper()
	if contents(got) != contents(want) {
		t.Fatalf("the state is %s, want %s", contents(got), contents(want))
	}
}

func TestTheDefaultSettings(t *testing.T) {
	want := settings{
		initialDelay: milliseconds(1000), capDelay: milliseconds(60_000), healthyPeriod: milliseconds(30_000), giveUpAfter: milliseconds(900_000),
		tokenMargin: milliseconds(60_000), livenessWindow: milliseconds(60_000), waitingLimit: 256, waitBound: milliseconds(900_000),
	}
	expect(t, "the default", defaultSettings(), want)
}
