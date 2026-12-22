package eyepop

import "time"

type settings struct {
	initialDelay   time.Duration
	capDelay       time.Duration
	healthyPeriod  time.Duration
	giveUpAfter    time.Duration
	tokenMargin    time.Duration
	livenessWindow time.Duration
	waitingLimit   int
	waitBound      time.Duration
}

func defaultSettings() settings {
	return settings{
		initialDelay:   time.Second,
		capDelay:       time.Minute,
		healthyPeriod:  30 * time.Second,
		giveUpAfter:    15 * time.Minute,
		tokenMargin:    time.Minute,
		livenessWindow: time.Minute,
		waitingLimit:   256,
		waitBound:      15 * time.Minute,
	}
}

// settingsFrom makes the one limit both values: time spent reconnecting counts towards the wait bound, so a shorter bound
// would cut the limit short.
func settingsFrom(c config) settings {
	s := defaultSettings()
	s.giveUpAfter, s.waitBound = c.giveUpAfter, c.giveUpAfter
	return s
}
