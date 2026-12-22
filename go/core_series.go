package eyepop

import "time"

// reconnectSeries counts the failures that belong together. A series ends only when a socket stays healthy for a while, not when one opens.
type reconnectSeries struct {
	attempt int
	// When the series began, for the give-up limit. Absent on an open socket that follows no failure.
	startedAt instant
	// Absent while no socket is open, and while a source waits to be sent again.
	healthySince   instant
	afterFailure   bool
	upgradeRetried bool
}

func beginSeries(now time.Duration) reconnectSeries {
	return reconnectSeries{startedAt: instantAt(now)}
}

// current returns the attempts so far and the start of the series that a failure now belongs to.
func (s reconnectSeries) current(now, healthyPeriod time.Duration) (attempt int, startedAt time.Duration) {
	healthy := s.healthySince.known && now-s.healthySince.at >= healthyPeriod
	switch {
	case healthy:
		return 0, now
	case s.startedAt.known:
		return s.attempt, s.startedAt.at
	default:
		return s.attempt, now
	}
}

func (s reconnectSeries) opened(now time.Duration) reconnectSeries {
	if s.attempt == 0 {
		s.startedAt = instant{}
	}
	s.healthySince = instantAt(now)
	s.upgradeRetried = false
	return s
}

func (s reconnectSeries) healthyFrom(now time.Duration) reconnectSeries {
	s.healthySince = instantAt(now)
	return s
}

// counted adds an attempt. The healthy time starts again when the attempt succeeds, not while it waits.
func (s reconnectSeries) counted(attempt int, startedAt time.Duration) reconnectSeries {
	s.attempt = attempt + 1
	s.startedAt = instantAt(startedAt)
	s.healthySince = instant{}
	return s
}

func (s reconnectSeries) socketLost() reconnectSeries {
	s.afterFailure = true
	return s
}

func (s reconnectSeries) recovered() reconnectSeries {
	s.afterFailure = false
	return s
}

func (s reconnectSeries) retryingUpgrade() reconnectSeries {
	s.upgradeRetried = true
	return s
}

func (t *transition) currentSeries() (attempt int, startedAt time.Duration) {
	return t.state.series.current(t.now.elapsed, t.state.settings.healthyPeriod)
}

func (t *transition) isPastGiveUp(startedAt time.Duration) bool {
	return t.now.elapsed-startedAt >= t.state.settings.giveUpAfter
}
