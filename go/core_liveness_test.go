package eyepop

import (
	"testing"
	"time"
)

func TestReadingAgainBeforeAFrameChangesNothing(t *testing.T) {
	s := openedSession(t)
	s.reading()
	before := s.state
	s.wait(5 * time.Second)

	s.reading()

	s.expectNoOutput()
	expectSameState(t, s.state, before)
}

func TestATimerThatFindsNobodyWaitingArmsNothing(t *testing.T) {
	s := openedSession(t)
	s.reading()
	s.heard(done{})

	s.elapse(livenessTimer{})

	s.expectNoOutput()
	expect(t, "the number of timers", len(s.state.timers.armed), 0)
}

func TestTheLivenessWindowIsASetting(t *testing.T) {
	custom := defaultSettings()
	custom.livenessWindow = 10 * time.Second
	s := newSessionWith(t, custom)
	s.ping()
	s.open()

	s.reading()

	expect(t, "the delay", s.delayOf(livenessTimer{}), 5*time.Second)
}

func TestANewSocketStartsWithACleanLivenessClock(t *testing.T) {
	s := openedSession(t)
	s.reading()
	s.wait(30 * time.Second)
	s.elapse(livenessTimer{})
	s.drop()

	s.open()

	expect(t, "the clock", s.state.listening, listening{})
	expect(t, "the number of timers", len(s.state.timers.armed), 0)
}
