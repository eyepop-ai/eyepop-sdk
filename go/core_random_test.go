package eyepop

import (
	"encoding/binary"
	"errors"
	"flag"
	"fmt"
	"math/rand/v2"
	"slices"
	"strings"
	"testing"
	"time"
)

type serverHabit int

const (
	// Answers only a setSource that is out on the socket, and ends only a source it accepted.
	legalServer serverHabit = iota
	// Also repeats answers it gave, and sends overloaded for a source that is not on the wire, which no server does.
	repeatingServer
)

// randomRun feeds random inputs to the core and stands in for the shell and the server. After each step it asks check what the
// core got wrong, and fails with the seed and the log of the run.
type randomRun struct {
	t          *testing.T
	seed       uint64
	habit      serverHabit
	check      func(*randomRun) string
	random     *rand.Rand
	log        strings.Builder
	urlSource  source
	state      state
	elapsed    time.Duration
	joinOrder  map[string]int
	joins      int
	doubleSend string

	// What the server and the shell know of the current socket.
	socket      int
	outstanding []string
	accepted    []string
	answers     []message
	reads       []readUploadOutput
}

const randomSteps = 150

var randomSeeds = flag.Uint64("seeds", 300, "how many random runs each waiting-list test plays")

func newRandomRun(t *testing.T, seed uint64, habit serverHabit) *randomRun {
	s := defaultSettings()
	s.waitingLimit = 4
	s.waitBound = 90 * time.Second
	r := &randomRun{
		t: t, seed: seed, habit: habit, random: rand.New(rand.NewPCG(seed, 0)), state: initialState(s), joinOrder: map[string]int{},
	}
	r.urlSource = r.source(testURL, sourceOptions{})
	return r
}

func (r *randomRun) source(m media, options sourceOptions) source {
	made, err := newSource(m, options)
	if err != nil {
		r.t.Fatal(err)
	}
	return made
}

func (r *randomRun) now() moment {
	return moment{wall: testStart.Add(r.elapsed), elapsed: r.elapsed, random: float64(r.random.IntN(9)) / 8}
}

func (r *randomRun) play() {
	pop, err := newSetPopInput(pop{})
	if err != nil {
		r.t.Fatal(err)
	}
	r.feed("setPop", pop)
	r.feed("exchanged", exchangedInput{r.stamp(), testStart.Add(24 * time.Hour)})
	r.feed("opened", openedInput{r.stamp()})
	for range randomSteps {
		r.feed(r.next())
	}
}

func (r *randomRun) stamp() socketStamp { return socketStamp{r.state.epoch} }

func (r *randomRun) feed(name string, in input) {
	r.doubleSend = ""
	r.elapsed += milliseconds(r.random.Int64N(20_000))
	fmt.Fprintf(&r.log, "%9d %s\n", r.elapsed.Milliseconds(), name)
	var outputs []output
	r.state, outputs = step(r.state, in, r.now())
	if r.state.epoch != r.socket {
		r.socket = r.state.epoch
		r.outstanding, r.accepted, r.answers = nil, nil, nil
	}
	if heard, ok := in.(receivedInput); ok {
		r.answered(heard.message)
	}
	for _, o := range outputs {
		r.observe(o)
	}
	r.reads = slices.DeleteFunc(r.reads, func(read readUploadOutput) bool {
		_, wanted := r.state.uploads.find(read.sourceID, read.token)
		return !wanted
	})
	if wrong := r.check(r); wrong != "" {
		r.t.Fatalf("seed %d: %s\n%s", r.seed, wrong, r.log.String())
	}
}

func (r *randomRun) answered(m message) {
	settle := func(ids []string, id string) []string {
		return slices.DeleteFunc(ids, func(other string) bool { return other == id })
	}
	switch m := m.(type) {
	case result:
		r.outstanding = settle(r.outstanding, m.ID)
		r.accepted = append(settle(r.accepted, m.ID), m.ID)
		r.answers = append(r.answers, m)
	case errorMessage:
		r.outstanding = settle(r.outstanding, *m.ID)
		r.answers = append(r.answers, m)
	case EndMessage:
		r.outstanding = settle(r.outstanding, m.ID)
		r.accepted = settle(r.accepted, m.ID)
	}
}

func (r *randomRun) observe(o output) {
	switch o := o.(type) {
	case deliverOutput:
		if _, ok := o.message.(QueuedMessage); ok {
			r.joins++
			r.joinOrder[o.runID] = r.joins
		}
	case readUploadOutput:
		r.reads = append(r.reads, o)
	case sendOutput:
		id, ok := r.sentSource(o.frame)
		if !ok {
			return
		}
		fmt.Fprintf(&r.log, "          sent setSource %s\n", id)
		if slices.Contains(r.outstanding, id) {
			r.doubleSend = fmt.Sprintf("setSource %s is sent twice on one socket with no answer between", id)
		}
		r.outstanding = append(r.outstanding, id)
	}
}

func (r *randomRun) sentSource(f frame) (id string, ok bool) {
	var text string
	switch f := f.(type) {
	case textFrame:
		text = string(f)
	case binaryFrame:
		if f[0] != combinedKind {
			return "", false
		}
		text = string(f[5 : 5+binary.BigEndian.Uint32(f[1:5])])
	}
	header, ok := decodeCommand(mustParse(r.t, text)).(setSource)
	return header.ID, ok
}

func (r *randomRun) isBeingSent(id string) bool {
	return slices.Contains(r.outstanding, id) || slices.ContainsFunc(r.reads, func(read readUploadOutput) bool {
		return read.extent == readWhole && read.sourceID == id
	})
}

func (r *randomRun) pick(ids []string) string { return ids[r.random.IntN(len(ids))] }

func (r *randomRun) heard(what, id string, m message) (string, input) {
	return what + " " + id, receivedInput{r.stamp(), m}
}

func (r *randomRun) refusal(code, id string) (string, input) {
	return r.heard(code, id, errorMessage{ID: &id, Error: code, Message: "refused"})
}

func (r *randomRun) next() (string, input) {
	if r.state.phase != phaseOpen && r.random.IntN(10) < 7 {
		return r.progress()
	}
	if r.habit == repeatingServer {
		if len(r.answers) > 0 && r.random.IntN(4) == 0 {
			return "an answer again", receivedInput{r.stamp(), r.answers[r.random.IntN(len(r.answers))]}
		}
		if waiters := r.state.waiting.waiters; len(waiters) > 0 && r.random.IntN(6) == 0 {
			return r.refusal("overloaded", waiters[r.random.IntN(len(waiters))].id)
		}
	}
	return r.event()
}

func (r *randomRun) event() (string, input) {
	var refusable, open []string
	for _, s := range r.state.sources {
		open = append(open, s.id)
		if slices.Contains(r.outstanding, s.id) && !s.source.preempts() {
			refusable = append(refusable, s.id)
		}
	}
	switch kind := r.random.IntN(21); {
	case kind <= 2:
		live := r.random.IntN(5) == 0
		return fmt.Sprintf("setSource live=%v", live), setSourceInput{r.source(testURL, sourceOptions{live: live})}
	case kind == 3:
		return "setSource of bytes", setSourceInput{r.source(uploadMedia{"image/jpeg", bytesOf(10)}, sourceOptions{})}
	case kind == 4:
		return "setSource read whole", setSourceInput{r.source(uploadMedia{"image/jpeg", streamOf(10)}, sourceOptions{})}
	case kind == 5:
		return "setSource in chunks", setSourceInput{r.source(uploadMedia{"image/jpeg", streamContent{}}, sourceOptions{})}
	case kind <= 8 && len(refusable) > 0:
		return r.refusal("queue_full", r.pick(refusable))
	case kind >= 9 && kind <= 10 && len(r.outstanding) > 0:
		id := r.pick(r.outstanding)
		return r.heard("result", id, result{ID: id})
	case kind == 11 && len(r.outstanding) > 0:
		return r.refusal("overloaded", r.pick(r.outstanding))
	case kind == 12 && len(r.outstanding) > 0:
		return r.refusal("invalid_request", r.pick(r.outstanding))
	case kind == 13 && len(open) > 0:
		id := r.pick(open)
		return "cancel " + id, stopSourceInput{id}
	case kind == 14 && len(r.accepted) > 0:
		id, reason := r.pick(r.accepted), EndMessageReasonEos
		if r.random.IntN(2) == 0 {
			reason = EndMessageReasonStopped
		}
		return r.heard("end", id, EndMessage{ID: id, Reason: reason})
	case kind == 16:
		return "setSource preempt", setSourceInput{r.source(testURL, sourceOptions{mode: setSourceModePreempt})}
	case kind == 17 && len(r.reads) > 0:
		return r.readAnswer()
	case kind == 18 && len(r.accepted) > 0:
		id := r.pick(r.accepted)
		return r.heard("credit", id, credit{ID: id, Bytes: 64})
	case kind != 15 && len(r.state.timers.armed) > 0:
		timer := r.state.timers.armed[r.random.IntN(len(r.state.timers.armed))]
		return "run-out of " + timerName(timer.kind), elapsedInput{timer.id}
	default:
		return "socket closes", failedInput{r.stamp(), socketClosed{code: 1001}}
	}
}

func (r *randomRun) readAnswer() (string, input) {
	index := r.random.IntN(len(r.reads))
	read := r.reads[index]
	r.reads = slices.Delete(r.reads, index, index+1)
	if r.random.IntN(5) == 0 {
		return "upload failed " + read.sourceID, uploadFailedInput{read.socketStamp, read.sourceID, read.token, errors.New("read failed")}
	}
	return "upload read " + read.sourceID, uploadReadInput{
		read.socketStamp, read.sourceID, read.token, make([]byte, min(read.count, 10)), r.random.IntN(3) == 0,
	}
}

func (r *randomRun) progress() (string, input) {
	switch r.state.phase {
	case phaseBackingOff:
		timer, _ := r.state.timers.ofKind(backoffTimer{})
		return "backoff runs out", elapsedInput{timer.id}
	case phaseConnecting:
		return "opened", openedInput{r.stamp()}
	default:
		return "setSource", setSourceInput{r.urlSource}
	}
}

func playSeeds(t *testing.T, habit serverHabit, check func(*randomRun) string) {
	t.Parallel()
	for seed := range *randomSeeds {
		run := newRandomRun(t, seed, habit)
		run.check = check
		run.play()
	}
}

func TestTheWaitingListIsNeverStranded(t *testing.T) {
	playSeeds(t, legalServer, func(r *randomRun) string {
		waiting := r.state.waiting
		sources := map[string]openSource{}
		for _, s := range r.state.sources {
			sources[s.id] = s
		}
		seen := map[string]bool{}
		for _, w := range waiting.waiters {
			s, open := sources[w.id]
			switch {
			case seen[w.id]:
				return w.id + " is in the waiting list twice"
			case !open:
				return w.id + " waits and is not an open source"
			case s.send == sentAgain:
				return w.id + " waits and is marked as sent again, so the head would wait for its own answer"
			case s.isStopping() && r.state.phase == phaseOpen && w.id != waiting.probe:
				return w.id + " is stopping and still waits to be sent"
			}
			seen[w.id] = true
		}
		if waiting.probe != "" && !seen[waiting.probe] {
			return "the head that is out is not in the list"
		}
		if r.state.phase != phaseOpen || waiting.isEmpty() || somethingMovesTheList(r) {
			return ""
		}
		return fmt.Sprintf("sources wait on an open socket and nothing will send the head (probe %q)", waiting.probe)
	})
}

func somethingMovesTheList(r *randomRun) bool {
	if head := r.state.waiting.probe; head != "" {
		return r.isBeingSent(head) || r.state.timers.isArmed(resendTimer{head})
	}
	return r.state.timers.isArmed(waitingTimer{}) || slices.ContainsFunc(r.state.sources, func(s openSource) bool {
		return s.send == sentAgain && r.isBeingSent(s.id)
	})
}

func TestSourcesTheServerNeverAcceptedKeepTheOrderTheyJoinedTheWaitingList(t *testing.T) {
	playSeeds(t, legalServer, func(r *randomRun) string {
		last := 0
		for _, w := range r.state.waiting.waiters {
			index := slices.IndexFunc(r.state.sources, func(s openSource) bool { return s.id == w.id })
			if r.state.sources[index].accepted {
				continue
			}
			if r.joinOrder[w.id] < last {
				return w.id + " waits behind a source that joined after it"
			}
			last = r.joinOrder[w.id]
		}
		return ""
	})
}

func TestNoSetSourceIsSentTwiceOnASocket(t *testing.T) {
	playSeeds(t, legalServer, func(r *randomRun) string { return r.doubleSend })
}

func TestNoSetSourceIsSentTwiceOnASocketWhenTheServerRepeatsAnswers(t *testing.T) {
	playSeeds(t, repeatingServer, func(r *randomRun) string { return r.doubleSend })
}
