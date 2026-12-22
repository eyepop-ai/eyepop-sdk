package eyepop

import (
	"errors"
	"math"
	"testing"
)

func TestTheOptionsOfASourceReachTheWire(t *testing.T) {
	s := openedSession(t)

	s.setSource(assetMedia{"uuid-1"}, sourceOptions{fps: "5", live: true, roi: RoiRectangle{Width: 1, Height: 1}, params: []ComponentParams{{ComponentID: 1, Values: map[string]any{"a": 1}}}})

	want := mustParse(t, `{"type":"setSource","id":"2","assetUuid":"uuid-1","fps":"5","live":true,
		"roi":{"type":"rectangle","x":0,"y":0,"width":1,"height":1},"params":[{"componentId":1,"values":{"a":1}}]}`)
	if got := s.sentCommands()[0]; !sameJSON(got, want) {
		t.Fatalf("sent %v, want %v", got, want)
	}
}

func TestASourceWithoutOptionsSendsNoKeyForThem(t *testing.T) {
	s := openedSession(t)

	s.setURL()

	if got := s.sentCommands()[0]; !sameJSON(got, mustParse(t, `{"type":"setSource","id":"2","url":"https://example.com/a.jpg"}`)) {
		t.Fatalf("sent %v", got)
	}
}

func TestAGroupSendsItsMembersInOrderAndNamesTheMemberOfAnUpload(t *testing.T) {
	s := openedSession(t)

	id := s.setSource(groupMedia{[]memberMedia{testURL, uploadMedia{"image/png", bytesOf(10)}}}, sourceOptions{})

	want := mustParse(t, `[{"url":"https://example.com/a.jpg"},{"upload":{"contentType":"image/png"}}]`)
	if got := s.sentCommands()[0]["group"]; !sameJSON(got, want) {
		t.Fatalf("sent the group %v, want %v", got, want)
	}
	member := int64(1)
	s.heard(send{ID: id, Member: &member, Credit: 100})
	read := only[readUploadOutput](s)
	expect(t, "the member to read", *read.member, member)
	s.uploadRead(read, make([]byte, 10))
	if got := s.sentCommands()[0]; !sameJSON(got, mustParse(t, `{"type":"uploaded","id":"2","member":1}`)) {
		t.Fatalf("sent %v", got)
	}
}

func TestASourceTheProtocolCannotCarryIsRefusedWhenItIsMade(t *testing.T) {
	negative := int64(-1)
	for name, make := range map[string]func() (source, error){
		"a blank address": func() (source, error) { return newSource(urlMedia{" "}, sourceOptions{}) },
		"a blank asset":   func() (source, error) { return newSource(assetMedia{""}, sourceOptions{}) },
		"no content type": func() (source, error) { return newSource(uploadMedia{"", bytesOf(1)}, sourceOptions{}) },
		"no content":      func() (source, error) { return newSource(uploadMedia{"image/png", nil}, sourceOptions{}) },
		"a negative length": func() (source, error) {
			return newSource(uploadMedia{"a/b", streamContent{length: &negative}}, sourceOptions{})
		},
		"an empty group":     func() (source, error) { return newSource(groupMedia{}, sourceOptions{}) },
		"a nil group member": func() (source, error) { return newSource(groupMedia{[]memberMedia{nil}}, sourceOptions{}) },
		"a blank group member": func() (source, error) {
			return newSource(groupMedia{[]memberMedia{urlMedia{""}}}, sourceOptions{})
		},
		"a number JSON cannot write": func() (source, error) {
			return newSource(testURL, sourceOptions{roi: RoiRectangle{Width: math.NaN()}})
		},
		"a parameter JSON cannot write": func() (source, error) {
			return newSource(testURL, sourceOptions{params: []ComponentParams{{Values: map[string]any{"a": func() {}}}}})
		},
	} {
		_, err := make()
		var refusal *sdkError
		if !errors.As(err, &refusal) || refusal.kind != errorInvalidConfig {
			t.Errorf("%s: the error is %v, want invalid_config", name, err)
		}
	}
}

func TestAPopTheProtocolCannotCarryIsRefusedWhenTheInputIsMade(t *testing.T) {
	for name, component := range map[string]PopComponent{
		"a nil component":           nil,
		"a nil pointer":             (*RawComponent)(nil),
		"a value JSON cannot write": RawComponent{Type: "source", Raw: map[string]any{"a": math.Inf(1)}},
	} {
		if _, err := newSetPopInput(Pop{Components: []PopComponent{component}}); err == nil {
			t.Errorf("%s is accepted", name)
		}
	}
}

func TestAWriteByTheCallerAfterACommandDoesNotChangeWhatAReconnectSends(t *testing.T) {
	s := newSession(t)
	popValues, params := map[string]any{"a": "original"}, map[string]any{"b": "original"}
	s.setPop(Pop{Components: []PopComponent{RawComponent{Type: "source", Raw: popValues}}})
	s.open()
	s.heard(result{ID: "1"})
	s.setSource(testURL, sourceOptions{params: []ComponentParams{{ComponentID: 1, Values: params}}})

	popValues["a"], params["b"] = "changed", "changed"
	s.drop()
	s.open()

	pop, source := s.sentCommands()[0], s.sentCommands()[1]
	if !matches(mustParse(t, `{"pop":{"components":[{"a":"original"}]}}`), pop) || !matches(mustParse(t, `{"params":[{"values":{"b":"original"}}]}`), source) {
		t.Fatalf("sent %v and %v", pop, source)
	}
}

func TestAWriteToTheStreamLengthAfterASourceIsMadeDoesNotChangeIt(t *testing.T) {
	for name, wrap := range map[string]func(uploadMedia) media{
		"an upload": func(m uploadMedia) media { return m },
		"a group":   func(m uploadMedia) media { return groupMedia{[]memberMedia{m}} },
	} {
		length := int64(10)
		made, err := newSource(wrap(uploadMedia{"image/png", streamContent{length: &length}}), sourceOptions{})
		if err != nil {
			t.Fatal(err)
		}

		length = 99

		got, _ := made.uploads[0].content.size()
		expect(t, "the length in "+name, got, 10)
	}
}
