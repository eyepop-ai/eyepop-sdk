package eyepop

import "slices"

type sendState int

const (
	sent sendState = iota
	// Sent again after a reconnect and not answered. The head of the waiting list waits for that answer.
	sentAgain
	awaitingResend
)

type openSource struct {
	id     string
	source source
	send   sendState
	// The server answered or sent a message for it, so it has held a slot. Only such a source may go back ahead of the waiting list.
	accepted bool
	stop     stopCause
}

func (s openSource) isStopping() bool {
	_, ok := s.stop.(notStopping)
	return !ok
}

func (s openSource) isCancelled() bool {
	_, ok := s.stop.(cancelled)
	return ok
}

// stopCause is a closed union of why a source is stopping. It decides how the Run ends, over any other cause.
type stopCause interface {
	outcome(otherwise runOutcome) runOutcome
}

type notStopping struct{}

type cancelled struct{}

type streamFailed struct{ cause error }

func (notStopping) outcome(otherwise runOutcome) runOutcome { return otherwise }
func (cancelled) outcome(runOutcome) runOutcome             { return runEnded{} }
func (s streamFailed) outcome(runOutcome) runOutcome        { return runStreamFailed{s.cause} }

func (in setSourceInput) apply(t *transition) {
	opened := openSource{id: t.newID(), source: in.source, stop: notStopping{}}
	t.emit(issuedOutput{opened.id})
	switch {
	case t.state.phase == phaseClosed:
		t.closeRun(opened, runFailed{pipelineClosed()})
	case t.state.popError != nil:
		t.closeRun(opened, runFailed{t.state.popError})
	case opened.source.preempts():
		t.preemptWaiting()
		t.open(opened)
	case !t.state.waiting.isEmpty():
		t.joinWaiting(opened)
	default:
		t.open(opened)
	}
}

func (t *transition) open(s openSource) {
	t.state.sources = appended(t.state.sources, s)
	switch t.state.phase {
	case phaseOpen:
		t.start(s, sent)
	case phaseIdle:
		t.connect()
	}
}

func (t *transition) source(id string) (openSource, bool) {
	index := slices.IndexFunc(t.state.sources, func(s openSource) bool { return s.id == id })
	if index < 0 {
		return openSource{}, false
	}
	return t.state.sources[index], true
}

// sourceOnServer leaves out a source that waits to be sent again: a message for it is about its earlier send.
func (t *transition) sourceOnServer(id string) (openSource, bool) {
	s, ok := t.source(id)
	return s, ok && s.send != awaitingResend
}

func (t *transition) changeSource(id string, change func(*openSource)) {
	t.state.sources = changed(t.state.sources, func(s *openSource) {
		if s.id == id {
			change(s)
		}
	})
}

func (t *transition) markSent(id string, as sendState) {
	t.changeSource(id, func(s *openSource) { s.send = as })
}

// sourceTaken records an answer of the server about a source, which shows that the source has a slot.
func (t *transition) sourceTaken(id string) {
	s, ok := t.sourceOnServer(id)
	if !ok {
		return
	}
	// Every prediction comes here, and a write copies the whole list.
	if s.send != sent || !s.accepted {
		t.changeSource(id, func(s *openSource) {
			s.send = sent
			s.accepted = true
		})
	}
	if t.state.waiting.probe == id {
		t.state.waiting = t.state.waiting.accepted(id, t.now.elapsed)
		t.trySendHead()
	}
}

func (in stopSourceInput) apply(t *transition) {
	s, ok := t.source(in.id)
	if !ok || s.isCancelled() {
		return
	}
	t.changeSource(s.id, func(s *openSource) { s.stop = cancelled{} })
	// After a failed stream the stop is on its way already, and the cancel only changes how the Run ends.
	if !s.isStopping() {
		t.stopOnServer(s.id)
	}
}

func (t *transition) stopOnServer(id string) {
	s, _ := t.source(id)
	if t.state.phase == phaseOpen && s.send != awaitingResend && !t.state.uploads.holdsUnsentHeader(id) && !t.state.waiting.isHeldBack(id) {
		t.send(stopSource{ID: id})
		t.dropUploads(id)
		return
	}
	// The server does not know the source now, so it will never answer with an end.
	t.endStopped(s)
}

func (t *transition) ended(end EndMessage) {
	s, ok := t.sourceOnServer(end.ID)
	streamStopped := end.Reason == EndMessageReasonEos || end.Reason == EndMessageReasonError
	switch {
	// The server does not hold a source that the waiting list holds back, so an end for it ends nothing.
	case !ok, t.state.waiting.isHeldBack(s.id):
	case s.isStopping():
		t.endStopped(s)
	case s.source.isLive() && streamStopped:
		// The two reasons that stop a stream have the same names in both messages.
		t.scheduleResend(s.id, RetryingMessage{Reason: RetryingMessageReason(end.Reason), Message: end.Message})
	default:
		t.deliver(s.id, end)
		t.closeRun(s, runEnded{})
		t.forgetSource(s.id)
	}
}

func (t *transition) sourceRefused(s openSource, rejected *sdkError, text string) {
	switch {
	case s.isStopping():
		t.endStopped(s)
	case rejected.errorCode == "queue_full" && !s.source.preempts():
		t.waitForRoom(s)
	case rejected.errorCode == "overloaded":
		t.sourceOverloaded(s, rejected, text)
	default:
		t.failSource(s, rejected)
	}
}

func (t *transition) sourceOverloaded(s openSource, rejected *sdkError, text string) {
	// A source held back in the waiting list is not on the wire, so this answers none of its sends. A resend would send it twice.
	if t.state.waiting.isHeldBack(s.id) {
		return
	}
	if _, startedAt := t.currentSeries(); !s.source.isLive() && t.isPastGiveUp(startedAt) {
		t.failSource(s, rejected)
		return
	}
	t.scheduleResend(s.id, RetryingMessage{
		Reason:    RetryingMessageReasonOverloaded,
		ErrorCode: &rejected.errorCode,
		Message:   &text,
	})
}

// The caller fills in why the source is sent again.
func (t *transition) scheduleResend(id string, retrying RetryingMessage) {
	attempt, startedAt := t.currentSeries()
	t.state.series = t.state.series.counted(attempt, startedAt)
	delay := backoffDelay(attempt, t.now.random, t.state.settings)
	retrying.Attempt, retrying.Delay = int64(attempt)+1, delay.Milliseconds()
	t.deliver(id, retrying)
	t.arm(resendTimer{id}, delay)
	t.markSent(id, awaitingResend)
	t.dropUploads(id)
}

func (timer resendTimer) elapse(t *transition) {
	s, ok := t.source(timer.sourceID)
	if !ok || t.state.phase != phaseOpen {
		return
	}
	t.state.series = t.state.series.healthyFrom(t.now.elapsed)
	// The head of the waiting list must not wait for its own answer.
	if t.state.waiting.contains(s.id) {
		t.start(s, sent)
	} else {
		t.start(s, sentAgain)
	}
}

func (t *transition) failSource(s openSource, err *sdkError) {
	t.closeRun(s, runFailed{err})
	t.forgetSource(s.id)
}

func (t *transition) endStopped(s openSource) {
	t.endRun(s, runEnded{})
	t.forgetSource(s.id)
}

func (t *transition) endRun(s openSource, otherwise runOutcome) {
	if s.isStopping() {
		t.deliver(s.id, EndMessage{ID: s.id, Reason: EndMessageReasonStopped})
	}
	t.closeRun(s, otherwise)
}

func (t *transition) closeRun(s openSource, otherwise runOutcome) {
	outcome := s.stop.outcome(otherwise)
	t.emit(closeRunOutput{s.id, outcome})
	if failed, ok := outcome.(runFailed); ok {
		t.state.diagnostics = t.state.diagnostics.failed(failed.err)
	}
}

func (t *transition) forgetSource(id string) {
	// The wait before a resend stopped the healthy clock, and this source has no resend to start it again.
	if s, ok := t.source(id); ok && s.send == awaitingResend {
		t.state.series = t.state.series.healthyFrom(t.now.elapsed)
	}
	t.state.sources = removed(t.state.sources, func(s openSource) bool { return s.id == id })
	t.state.waiting = t.state.waiting.without(id)
	t.cancelTimer(resendTimer{id})
	if t.state.waiting.isEmpty() {
		t.state.waiting = waitingList{}
		t.cancelTimer(waitingTimer{})
	}
	t.dropUploads(id)
}
