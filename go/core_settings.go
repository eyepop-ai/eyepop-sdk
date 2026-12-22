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
