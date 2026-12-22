package eyepop

import (
	"testing"
	"time"
)

var testStart = time.Date(2026, 1, 1, 0, 0, 0, 0, time.UTC)

// session drives the core as a shell would, and stamps each input with the epoch of the latest connect.
type session struct {
	t       *testing.T
	state   state
	elapsed time.Duration
	random  float64
	out     []output
}

func newSession(t *testing.T) *session {
	return newSessionWith(t, defaultSettings())
}

func newSessionWith(t *testing.T, s settings) *session {
	return &session{t: t, state: initialState(s), random: 0.5}
}

// openedSession has an open socket, a token that lasts an hour and an applied pop with no component. Its next id is "2".
func openedSession(t *testing.T) *session {
	s := newSession(t)
	s.setPop(Pop{})
	s.exchanged(time.Hour)
	s.open()
	s.heard(result{ID: "1"})
	s.out = nil
	return s
}

func (s *session) feed(in input) {
	s.state, s.out = step(s.state, in, s.now())
}

func (s *session) now() moment {
	return moment{wall: testStart.Add(s.elapsed), elapsed: s.elapsed, random: s.random}
}

func (s *session) wait(d time.Duration) { s.elapsed += d }

func (s *session) stamp() socketStamp { return socketStamp{s.state.epoch} }

func (s *session) setPop(p Pop) string {
	s.t.Helper()
	in, err := newSetPopInput(p)
	if err != nil {
		s.t.Fatal(err)
	}
	s.feed(in)
	return s.issued()
}

func (s *session) setSource(m media, options sourceOptions) string {
	s.t.Helper()
	made, err := newSource(m, options)
	if err != nil {
		s.t.Fatal(err)
	}
	s.feed(setSourceInput{made})
	return s.issued()
}

func (s *session) setURL() string { return s.setSource(testURL, sourceOptions{}) }

func (s *session) setLiveURL() string { return s.setSource(testURL, sourceOptions{live: true}) }

func (s *session) setUpload(content uploadContent) string {
	return s.setSource(uploadMedia{"image/jpeg", content}, sourceOptions{})
}

func (s *session) ping() string {
	s.feed(pingInput{})
	return s.issued()
}

func (s *session) heard(m message) { s.feed(receivedInput{s.stamp(), m}) }

func (s *session) refused(id, code string) {
	s.heard(errorMessage{ID: &id, Error: code, Message: "refused"})
}

func (s *session) exchanged(lifetime time.Duration) {
	s.feed(exchangedInput{s.stamp(), s.now().wall.Add(lifetime)})
}

// open opens the socket of the latest connect. A backoff ends first, because the connect comes after it.
func (s *session) open() {
	s.endBackoff()
	s.feed(openedInput{s.stamp()})
}

// fail reports a failure of the current socket or connect attempt. A backoff ends first.
func (s *session) fail(f failure) {
	s.endBackoff()
	s.feed(failedInput{s.stamp(), f})
}

func (s *session) drop() { s.fail(socketClosed{code: 1001}) }

func (s *session) endBackoff() {
	if s.state.phase == phaseBackingOff {
		s.elapse(backoffTimer{})
	}
}

func (s *session) reading() { s.feed(readingInput{s.stamp()}) }

func (s *session) elapse(kind timerKind) {
	s.t.Helper()
	s.feed(elapsedInput{s.timer(kind)})
}

func (s *session) timer(kind timerKind) int {
	s.t.Helper()
	armed, ok := s.state.timers.ofKind(kind)
	if !ok {
		s.t.Fatalf("no %T is armed", kind)
	}
	return armed.id
}

func (s *session) uploadRead(read readUploadOutput, data []byte) {
	s.feed(uploadReadInput{socketStamp: read.socketStamp, sourceID: read.sourceID, token: read.token, data: data})
}

func (s *session) uploadFailed(read readUploadOutput, cause error) {
	s.feed(uploadFailedInput{read.socketStamp, read.sourceID, read.token, cause})
}

func (s *session) issued() string {
	s.t.Helper()
	return only[issuedOutput](s).id
}

// sentCommands returns the JSON of each text frame of the last step.
func (s *session) sentCommands() []map[string]any {
	s.t.Helper()
	var commands []map[string]any
	for _, o := range outputsOf[sendOutput](s) {
		if text, ok := o.frame.(textFrame); ok {
			commands = append(commands, mustParse(s.t, string(text)).(map[string]any))
		}
	}
	return commands
}

// connectDelay is the wait before the connect that the last step asked for.
func (s *session) connectDelay() time.Duration {
	s.t.Helper()
	if len(outputsOf[connectOutput](s)) > 0 {
		return 0
	}
	return s.delayOf(backoffTimer{})
}

func (s *session) delayOf(kind timerKind) time.Duration {
	s.t.Helper()
	id := s.timer(kind)
	for _, started := range outputsOf[startTimerOutput](s) {
		if started.timerID == id {
			return started.delay
		}
	}
	s.t.Fatalf("the last step started no %T", kind)
	return 0
}

func (s *session) expectNoOutput() {
	s.t.Helper()
	if len(s.out) != 0 {
		s.t.Fatalf("the step has outputs: %#v", s.out)
	}
}

func outputsOf[O output](s *session) []O {
	var found []O
	for _, o := range s.out {
		if typed, ok := o.(O); ok {
			found = append(found, typed)
		}
	}
	return found
}

func only[O output](s *session) O {
	s.t.Helper()
	found := outputsOf[O](s)
	if len(found) != 1 {
		var zero O
		s.t.Fatalf("the last step has %d outputs of type %T, want 1: %#v", len(found), zero, s.out)
	}
	return found[0]
}

func expect[T comparable](t *testing.T, what string, got, want T) {
	t.Helper()
	if problem := different(what, got, want); problem != "" {
		t.Fatal(problem)
	}
}

var testURL = urlMedia{"https://example.com/a.jpg"}

func bytesOf(length int) bytesContent { return make(bytesContent, length) }

func streamOf(length int64) streamContent { return streamContent{length: &length} }
