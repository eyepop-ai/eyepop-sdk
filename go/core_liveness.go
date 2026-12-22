package eyepop

import "time"

const livenessPingID = "liveness"

// listening measures how long the shell has waited for a frame. Time it spends not reading does not count.
type listening struct {
	since  instant
	pinged bool
}

func (l listening) untilNextLook(quiet, window time.Duration) time.Duration {
	if l.pinged {
		return window - quiet
	}
	return window/2 - quiet
}

// One timer covers a quiet socket and looks again when it runs out, so a frame costs no timer.
func (in readingInput) apply(t *transition) {
	if t.state.phase != phaseOpen || t.state.listening.since.known {
		return
	}
	t.state.listening = listening{since: instantAt(t.now.elapsed)}
	if !t.state.timers.isArmed(livenessTimer{}) {
		t.arm(livenessTimer{}, t.state.settings.livenessWindow/2)
	}
}

func (livenessTimer) elapse(t *transition) {
	if t.state.phase != phaseOpen || !t.state.listening.since.known {
		return
	}
	window := t.state.settings.livenessWindow
	quiet := t.now.elapsed - t.state.listening.since.at
	if quiet >= window {
		t.fail(silentSocket{})
		return
	}
	if quiet >= window/2 && !t.state.listening.pinged {
		t.send(ping{ID: livenessPingID})
		t.state.listening.pinged = true
	}
	t.arm(livenessTimer{}, t.state.listening.untilNextLook(quiet, window))
}
