package eyepop

import "slices"

func (t *transition) joinWaiting(s openSource) {
	if len(t.state.waiting.waiters) >= t.state.settings.waitingLimit {
		t.closeRun(s, runFailed{queueFull("the waiting list is full")})
		return
	}
	t.state.sources = appended(t.state.sources, s)
	t.enqueue(s, newcomer)
}

func (t *transition) enqueue(s openSource, as arrival) {
	joining := waiter{id: s.id, since: t.now.elapsed, arrival: as}
	if s.source.isLive() {
		joining.patience = waitsForever
	}
	waiting, position := t.state.waiting.joined(joining)
	t.state.waiting = waiting
	t.deliver(s.id, QueuedMessage{Position: int64(position), Waiting: int64(len(waiting.waiters))})
}

// waitForRoom takes a queue_full refusal of a source.
func (t *transition) waitForRoom(s openSource) {
	if t.state.waiting.isHeldBack(s.id) {
		return
	}
	isHead := t.state.waiting.probe == s.id
	// The limit is for sources that never held a slot.
	if !isHead && !s.accepted && len(t.state.waiting.waiters) >= t.state.settings.waitingLimit {
		t.failSource(s, queueFull("the waiting list is full"))
		return
	}
	t.markSent(s.id, sent)
	t.dropUploads(s.id)
	switch {
	case isHead:
		t.state.waiting = t.state.waiting.withoutProbe()
	case s.accepted:
		t.enqueue(s, returned)
	default:
		t.enqueue(s, newcomer)
	}
	t.armWaiting()
}

func (t *transition) armWaiting() {
	if t.state.waiting.probe != "" || t.state.timers.isArmed(waitingTimer{}) {
		return
	}
	t.expireWaiting()
	if t.state.waiting.isEmpty() {
		return
	}
	backoff := backoffDelay(t.state.waiting.attempt, t.now.random, t.state.settings)
	t.arm(waitingTimer{}, t.state.waiting.nextTry(t.now.elapsed, t.state.settings.waitBound, backoff))
	t.state.waiting = t.state.waiting.refusalCounted()
}

func (waitingTimer) elapse(t *transition) {
	if t.state.phase == phaseOpen {
		t.expireWaiting()
		t.trySendHead()
	}
}

func (t *transition) expireWaiting() {
	for _, id := range t.state.waiting.expired(t.now.elapsed, t.state.settings.waitBound) {
		s, _ := t.source(id)
		t.failSource(s, queueFull("the source waited too long for room"))
	}
}

// trySendHead sends the head, unless a head is out already or a source sent again has no answer yet.
func (t *transition) trySendHead() {
	if !t.canSendHead() {
		return
	}
	head, _ := t.source(t.state.waiting.waiters[0].id)
	t.state.waiting = t.state.waiting.probing(head.id)
	t.cancelTimer(waitingTimer{})
	t.start(head, sent)
}

func (t *transition) canSendHead() bool {
	return t.state.phase == phaseOpen && !t.state.waiting.isEmpty() && t.state.waiting.probe == "" &&
		!slices.ContainsFunc(t.state.sources, func(s openSource) bool { return s.send == sentAgain })
}

// serveWaitingList runs after every step, so that no input can strand the list. With the socket open and sources waiting, the head
// is out, a source sent again has no answer, the timer is armed, or the head goes now.
func (t *transition) serveWaitingList(before state) {
	if t.state.phase != phaseOpen || t.state.waiting.isEmpty() {
		return
	}
	freed := t.freedSlot(before)
	t.expireWaiting()
	if freed || !t.state.timers.isArmed(waitingTimer{}) {
		t.trySendHead()
	}
}

// freedSlot says that a Run ended whose source the server had accepted. A source that was waiting held no slot.
func (t *transition) freedSlot(before state) bool {
	return slices.ContainsFunc(t.outputs, func(o output) bool {
		closed, ok := o.(closeRunOutput)
		return ok && !before.waiting.contains(closed.runID) && slices.ContainsFunc(before.sources, func(s openSource) bool {
			return s.id == closed.runID && s.accepted
		})
	})
}

// The server drops its own queue for a preempting source. The sources that wait here were never in that queue, so they end here.
func (t *transition) preemptWaiting() {
	for _, w := range t.state.waiting.waiters {
		s, _ := t.source(w.id)
		if s.isStopping() {
			t.endStopped(s)
			continue
		}
		t.deliver(s.id, EndMessage{ID: s.id, Reason: EndMessageReasonPreempted})
		t.closeRun(s, runEnded{})
		t.forgetSource(s.id)
	}
}
