package eyepop

import (
	"cmp"
	"encoding/json"
	"errors"
	"fmt"
	"slices"
	"testing"
	"time"
)

type scenario struct {
	caseHeader
	After    string            `json:"after"`
	Settings *scenarioSettings `json:"settings"`
	Steps    []scenarioStep    `json:"steps"`
}

type scenarioSettings struct {
	InitialMs    *int64 `json:"initialMs"`
	CapMs        *int64 `json:"capMs"`
	HealthyMs    *int64 `json:"healthyMs"`
	GiveUpMs     *int64 `json:"giveUpMs"`
	RefreshMs    *int64 `json:"refreshMs"`
	SilentMs     *int64 `json:"silentMs"`
	WaitingLimit *int   `json:"waitingLimit"`
	WaitBoundMs  *int64 `json:"waitBoundMs"`
}

type scenarioStep struct {
	AtMs       *int64           `json:"atMs"`
	WallJumpMs int64            `json:"wallJumpMs"`
	Random     *float64         `json:"random"`
	Row        string           `json:"row"`
	In         scenarioInput    `json:"in"`
	Out        []map[string]any `json:"out"`
	State      map[string]any   `json:"state"`
}

type scenarioInput struct {
	Kind string `json:"kind"`
	// Absent for an input from the latest socket.
	Epoch       *int            `json:"epoch"`
	Pop         any             `json:"pop"`
	URL         string          `json:"url"`
	Live        bool            `json:"live"`
	Preempt     bool            `json:"preempt"`
	Upload      *scenarioUpload `json:"upload"`
	Group       []scenarioMedia `json:"group"`
	ID          string          `json:"id"`
	Message     json.RawMessage `json:"message"`
	Failure     failureCase     `json:"failure"`
	ExpiresInMs int64           `json:"expiresInMs"`
	Timer       string          `json:"timer"`
	Stale       bool            `json:"stale"`
}

type scenarioMedia struct {
	URL    string          `json:"url"`
	Upload *scenarioUpload `json:"upload"`
}

type scenarioUpload struct {
	ContentType string `json:"contentType"`
	Length      *int64 `json:"length"`
}

func TestAScenarioHasItsStatedOutputsAndStateAtEveryStep(t *testing.T) {
	scenarios := map[string]scenario{}
	for _, s := range loadFixture[scenario](t, "scenarios.json") {
		scenarios[s.Name] = s
	}
	replayFixture(t, "scenarios.json", func(s scenario) string { return scenarioProblem(scenarios, s) })
}

func scenarioProblem(scenarios map[string]scenario, s scenario) string {
	chain := []scenario{s}
	for chain[0].After != "" {
		earlier, ok := scenarios[chain[0].After]
		if !ok || len(chain) > len(scenarios) {
			return "after names no earlier scenario: " + chain[0].After
		}
		chain = slices.Insert(chain, 0, earlier)
	}
	replay := newScenarioReplay(chain)
	for _, part := range chain {
		for i, step := range part.Steps {
			if problem := replay.step(step); problem != "" {
				return fmt.Sprintf("%s, step %d: %s", part.Name, i+1, problem)
			}
		}
	}
	return ""
}

type scenarioReplay struct {
	state      state
	elapsed    time.Duration
	wallAhead  time.Duration
	epoch      int
	timerNames map[int]string
	timerIDs   map[string]int
	reads      map[string]readUploadOutput
}

func newScenarioReplay(chain []scenario) *scenarioReplay {
	s := defaultSettings()
	for _, part := range chain {
		if given := part.Settings; given != nil {
			setMilliseconds(&s.initialDelay, given.InitialMs)
			setMilliseconds(&s.capDelay, given.CapMs)
			setMilliseconds(&s.healthyPeriod, given.HealthyMs)
			setMilliseconds(&s.giveUpAfter, given.GiveUpMs)
			setMilliseconds(&s.tokenMargin, given.RefreshMs)
			setMilliseconds(&s.livenessWindow, given.SilentMs)
			setMilliseconds(&s.waitBound, given.WaitBoundMs)
			if given.WaitingLimit != nil {
				s.waitingLimit = *given.WaitingLimit
			}
		}
	}
	return &scenarioReplay{state: initialState(s), timerNames: map[int]string{}, timerIDs: map[string]int{}, reads: map[string]readUploadOutput{}}
}

func (r *scenarioReplay) step(written scenarioStep) string {
	setMilliseconds(&r.elapsed, written.AtMs)
	r.wallAhead += milliseconds(written.WallJumpMs)
	now := moment{wall: testStart.Add(r.elapsed + r.wallAhead), elapsed: r.elapsed, random: 0.5}
	if written.Random != nil {
		now.random = *written.Random
	}
	in, err := r.input(written.In, now)
	if err != nil {
		return err.Error()
	}

	var outputs []output
	r.state, outputs = step(r.state, in, now)
	r.remember(outputs)

	var got []any
	for _, o := range outputs {
		got = append(got, plain(r.shownOutput(o)))
	}
	if !outputsMatch(written.Out, got) {
		return fmt.Sprintf("out is %s, want %s", jsonText(got), jsonText(written.Out))
	}
	if shown := plain(r.shownState()); written.State != nil && !matches(written.State, shown) {
		return fmt.Sprintf("state is %s, want %s", jsonText(shown), jsonText(written.State))
	}
	return ""
}

func (r *scenarioReplay) input(in scenarioInput, now moment) (input, error) {
	stamp := socketStamp{r.epoch}
	if in.Epoch != nil {
		stamp.epoch = *in.Epoch
	}
	switch in.Kind {
	case "setPop":
		command, err := setPopFromJSON(map[string]any{"type": "setPop", "id": unassignedID, "pop": in.Pop})
		if err != nil {
			return nil, err
		}
		return newSetPopInput(command.Pop)
	case "setSource":
		s, err := in.source()
		return setSourceInput{s}, err
	case "stopSource":
		return stopSourceInput{in.ID}, nil
	case "ping":
		return pingInput{}, nil
	case "getGraph":
		return getGraphInput{format: getGraphFormatDot}, nil
	case "quit":
		return quitInput{}, nil
	case "message":
		m, err := decode(textFrame(in.Message))
		return receivedInput{stamp, m}, err
	case "failed":
		return failedInput{stamp, in.Failure.failure()}, nil
	case "exchanged":
		return exchangedInput{stamp, now.wall.Add(milliseconds(in.ExpiresInMs))}, nil
	case "opened":
		return openedInput{stamp}, nil
	case "reading":
		return readingInput{stamp}, nil
	case "malformed":
		return malformedInput{stamp, "not JSON"}, nil
	case "elapsed":
		id, ok := r.timerIDs[in.Timer]
		if !ok {
			return nil, fmt.Errorf("no timer %s was armed", in.Timer)
		}
		return elapsedInput{id}, nil
	case "uploadFailed":
		read, ok := r.reads[in.ID]
		if !ok {
			return nil, fmt.Errorf("no read was asked for of source %s", in.ID)
		}
		return uploadFailedInput{read.socketStamp, read.sourceID, read.token, errors.New("the caller's stream failed")}, nil
	default:
		return nil, fmt.Errorf("unknown input kind %s", in.Kind)
	}
}

func (in scenarioInput) source() (source, error) {
	options := sourceOptions{live: in.Live}
	if in.Preempt {
		options.mode = setSourceModePreempt
	}
	if in.Group == nil {
		return newSource(scenarioMedia{in.URL, in.Upload}.media(), options)
	}
	var group groupMedia
	for _, member := range in.Group {
		group.members = append(group.members, member.media())
	}
	return newSource(group, options)
}

func (m scenarioMedia) media() memberMedia {
	if m.Upload != nil {
		return uploadMedia{m.Upload.ContentType, streamContent{length: m.Upload.Length}}
	}
	return urlMedia{cmp.Or(m.URL, "https://example.com/a.jpg")}
}

func (r *scenarioReplay) remember(outputs []output) {
	for _, o := range outputs {
		switch o := o.(type) {
		case connectOutput:
			r.epoch = o.epoch
		case readUploadOutput:
			r.reads[o.sourceID] = o
		case startTimerOutput:
			armed, ok := r.state.timers.find(func(a armedTimer) bool { return a.id == o.timerID })
			if !ok {
				// No scenario can elapse it, so it needs no name of its own.
				r.timerNames[o.timerID] = "a timer cancelled in the step that armed it"
				continue
			}
			r.timerNames[o.timerID] = timerName(armed.kind)
			r.timerIDs[timerName(armed.kind)] = o.timerID
		}
	}
}

func timerName(kind timerKind) string {
	switch kind := kind.(type) {
	case backoffTimer:
		return "backoff"
	case livenessTimer:
		return "liveness"
	case waitingTimer:
		return "waiting"
	case resendTimer:
		return "resend:" + kind.sourceID
	default:
		panic(fmt.Sprintf("no name for the timer %T", kind))
	}
}

func (r *scenarioReplay) shownOutput(o output) map[string]any {
	switch o := o.(type) {
	case issuedOutput:
		return map[string]any{"kind": "issued", "id": o.id}
	case sendOutput:
		text, ok := o.frame.(textFrame)
		if !ok {
			return map[string]any{"kind": "a binary frame, which no scenario can send"}
		}
		return map[string]any{"kind": "send", "command": json.RawMessage(text)}
	case readUploadOutput:
		return map[string]any{"kind": "readUpload", "id": o.sourceID, "whole": o.extent == readWhole}
	case deliverOutput:
		return map[string]any{"kind": "deliver", "run": o.runID, "message": o.message.ToJSON()}
	case closeRunOutput:
		err, fromCaller := shownOutcome(o.outcome)
		return map[string]any{"kind": "closeRun", "run": o.runID, "error": err, "fromCaller": fromCaller}
	case completedOutput:
		return map[string]any{"kind": "completed", "command": o.commandID}
	case commandFailedOutput:
		return map[string]any{"kind": "commandFailed", "command": o.commandID, "error": o.err.cause().ToJSON()}
	case connectOutput:
		return map[string]any{"kind": "connect", "epoch": o.epoch, "exchange": o.token == exchangeKey}
	case acceptOutput:
		return map[string]any{"kind": "accept", "epoch": o.epoch}
	case closeSocketOutput:
		return map[string]any{"kind": "closeSocket"}
	case goIdleOutput:
		return map[string]any{"kind": "goIdle", "socketFailed": o.socket == socketFailed, "cause": shownIdleCause(o.reason)}
	case startTimerOutput:
		return map[string]any{"kind": "startTimer", "timer": r.timerNames[o.timerID], "delayMs": o.delay.Milliseconds()}
	case cancelTimerOutput:
		return map[string]any{"kind": "cancelTimer", "timer": r.timerNames[o.timerID]}
	default:
		panic(fmt.Sprintf("no projection for the output %T", o))
	}
}

func shownOutcome(outcome runOutcome) (err any, fromCaller bool) {
	switch outcome := outcome.(type) {
	case runEnded:
		return nil, false
	case runFailed:
		return outcome.err.cause().ToJSON(), false
	case runStreamFailed:
		return nil, true
	default:
		panic(fmt.Sprintf("no projection for the outcome %T", outcome))
	}
}

func shownIdleCause(reason idleReason) any {
	switch reason := reason.(type) {
	case callerClosed, serverClosedIdleSocket:
		return nil
	case gaveUp:
		return reason.cause.cause().ToJSON()
	default:
		panic(fmt.Sprintf("no projection for the idle reason %T", reason))
	}
}

func (r *scenarioReplay) shownState() map[string]any {
	names := map[phase]string{
		phaseIdle: "idle", phaseConnecting: "connecting", phaseBackingOff: "backingOff", phaseOpen: "open", phaseClosed: "closed",
	}
	timers, waiting, sources := []any{}, []any{}, []any{}
	for _, armed := range r.state.timers.armed {
		timers = append(timers, timerName(armed.kind))
	}
	for _, w := range r.state.waiting.waiters {
		waiting = append(waiting, w.id)
	}
	for _, s := range r.state.sources {
		sources = append(sources, map[string]any{
			"id": s.id, "cancelled": s.isCancelled(), "stopping": s.isStopping(), "awaitingResend": s.send == awaitingResend,
		})
	}
	var lastError any
	if err := r.state.diagnostics.lastError; err != nil {
		lastError = err.cause().ToJSON()
	}
	return map[string]any{
		"phase": names[r.state.phase], "epoch": r.state.epoch, "reconnects": r.state.diagnostics.reconnects,
		"lastError": lastError, "timers": timers, "waiting": waiting, "sources": sources,
	}
}

func jsonText(value any) string {
	text, err := json.Marshal(value)
	if err != nil {
		panic(err)
	}
	return string(text)
}

// plain is a value as a reader of its JSON sees it.
func plain(value any) any {
	read, err := parseJSON(jsonText(value))
	if err != nil {
		panic(err)
	}
	return read
}
