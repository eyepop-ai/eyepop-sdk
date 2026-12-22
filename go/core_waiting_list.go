package eyepop

import (
	"slices"
	"time"
)

type arrival int

const (
	newcomer arrival = iota
	// The server had accepted it and refused its resend on this socket, so it stays ahead of the sources that waited before.
	returned
)

type patience int

const (
	waitsUntilBound patience = iota
	// A live source.
	waitsForever
)

type waiter struct {
	id       string
	since    time.Duration
	arrival  arrival
	patience patience
}

// waitingList holds the sources that the server had no room for, head first. Only the head is sent.
type waitingList struct {
	waiters []waiter
	// The id of the head while it is sent and not answered, or empty.
	probe string
	// Refusals of the head since the server last accepted one.
	attempt int
}

func (l waitingList) isEmpty() bool { return len(l.waiters) == 0 }

func (l waitingList) contains(id string) bool {
	return slices.ContainsFunc(l.waiters, func(w waiter) bool { return w.id == id })
}

// isHeldBack says that a source waits and is not on the wire.
func (l waitingList) isHeldBack(id string) bool { return l.contains(id) && l.probe != id }

// joined puts a newcomer at the tail, and a source that came back after the others that came back before it. The position counts from 1.
func (l waitingList) joined(w waiter) (list waitingList, position int) {
	index := len(l.waiters)
	if w.arrival == returned {
		index = 0
		for _, other := range l.waiters {
			if other.arrival == returned {
				index++
			}
		}
	}
	l.waiters = inserted(l.waiters, index, w)
	return l, index + 1
}

func (l waitingList) without(id string) waitingList {
	l.waiters = removed(l.waiters, func(w waiter) bool { return w.id == id })
	if l.probe == id {
		l.probe = ""
	}
	return l
}

func (l waitingList) probing(id string) waitingList {
	l.probe = id
	return l
}

func (l waitingList) withoutProbe() waitingList { return l.probing("") }

// accepted removes the head. That is progress, so the wait of every other source starts again.
func (l waitingList) accepted(id string, now time.Duration) waitingList {
	waiters := changed(l.without(id).waiters, func(w *waiter) { w.since = now })
	return waitingList{waiters: waiters}
}

func (l waitingList) reopened() waitingList {
	return waitingList{waiters: changed(l.waiters, func(w *waiter) { w.arrival = newcomer })}
}

func (l waitingList) refusalCounted() waitingList {
	l.attempt++
	return l
}

// expired returns the sources that waited for the whole bound. The head has an answer coming while it is sent.
func (l waitingList) expired(now, bound time.Duration) []string {
	var ids []string
	for _, w := range l.waiters {
		if w.patience == waitsUntilBound && w.id != l.probe && now-w.since >= bound {
			ids = append(ids, w.id)
		}
	}
	return ids
}

// nextTry is the shorter of the backoff and the time until the first source reaches the bound.
func (l waitingList) nextTry(now, bound, backoff time.Duration) time.Duration {
	next := backoff
	for _, w := range l.waiters {
		if w.patience == waitsUntilBound {
			next = min(next, bound-(now-w.since))
		}
	}
	return next
}
