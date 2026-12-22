package eyepop

import "time"

// backoffDelay is a random part of a ceiling that doubles with each attempt, up to the cap.
func backoffDelay(attempt int, random float64, s settings) time.Duration {
	ceiling := backoffCeiling(attempt, s)
	switch {
	case random >= 1:
		return ceiling
	case random > 0:
		return time.Duration(float64(ceiling) * random)
	default:
		return 0
	}
}

func backoffCeiling(attempt int, s settings) time.Duration {
	ceiling := min(s.initialDelay, s.capDelay)
	for ; attempt > 0 && ceiling > 0 && ceiling < s.capDelay; attempt-- {
		// Doubling only below half the cap cannot overflow.
		if ceiling > s.capDelay/2 {
			return s.capDelay
		}
		ceiling *= 2
	}
	return ceiling
}

// reconnectDelay raises the backoff to the floor a Retry-After gives. The cap also holds for the floor, so a bad header cannot stall a Pipeline.
func reconnectDelay(attempt int, random float64, floor time.Duration, s settings) time.Duration {
	return max(backoffDelay(attempt, random, s), min(floor, s.capDelay))
}

// reconnectDelayFirstAtOnce waits only after the first failure of a series, so repeated failures do not hammer the server.
func reconnectDelayFirstAtOnce(attempt int, random float64, floor time.Duration, s settings) time.Duration {
	if attempt == 0 {
		return 0
	}
	return reconnectDelay(attempt, random, floor, s)
}
