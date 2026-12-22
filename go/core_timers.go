package eyepop

import (
	"slices"
	"time"
)

// timerKind is a closed union of what a timer is for. Its values compare with ==.
type timerKind interface {
	elapse(t *transition)
}

type backoffTimer struct{}

type livenessTimer struct{}

// waitingTimer is the backoff before the head of the waiting list is sent again.
type waitingTimer struct{}

type resendTimer struct{ sourceID string }

type armedTimer struct {
	id   int
	kind timerKind
}

// timerTable holds the armed timers in the order they were armed. A run-out of a timer that is not in it is stale.
type timerTable struct {
	lastID int
	armed  []armedTimer
}

func (table timerTable) find(match func(armedTimer) bool) (armedTimer, bool) {
	index := slices.IndexFunc(table.armed, match)
	if index < 0 {
		return armedTimer{}, false
	}
	return table.armed[index], true
}

func (table timerTable) ofKind(kind timerKind) (armedTimer, bool) {
	return table.find(func(a armedTimer) bool { return a.kind == kind })
}

func (table timerTable) isArmed(kind timerKind) bool {
	_, ok := table.ofKind(kind)
	return ok
}

func (table timerTable) with(kind timerKind) timerTable {
	id := table.lastID + 1
	return timerTable{lastID: id, armed: appended(table.armed, armedTimer{id, kind})}
}

func (table timerTable) without(id int) timerTable {
	table.armed = removed(table.armed, func(a armedTimer) bool { return a.id == id })
	return table
}

func (t *transition) arm(kind timerKind, delay time.Duration) {
	t.state.timers = t.state.timers.with(kind)
	t.emit(startTimerOutput{t.state.timers.lastID, delay})
}

func (t *transition) cancelTimer(kind timerKind) {
	if timer, ok := t.state.timers.ofKind(kind); ok {
		t.cancel(timer)
	}
}

func (t *transition) cancelTimers() {
	for _, timer := range t.state.timers.armed {
		t.cancel(timer)
	}
}

func (t *transition) cancel(timer armedTimer) {
	t.state.timers = t.state.timers.without(timer.id)
	t.emit(cancelTimerOutput{timer.id})
}

func (in elapsedInput) apply(t *transition) {
	timer, ok := t.state.timers.find(func(a armedTimer) bool { return a.id == in.timerID })
	if !ok {
		return
	}
	t.state.timers = t.state.timers.without(timer.id)
	timer.kind.elapse(t)
}
