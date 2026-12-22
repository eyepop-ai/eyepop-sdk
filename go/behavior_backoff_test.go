package eyepop

import (
	"math"
	"testing"
	"time"
)

type backoffCase struct {
	caseHeader
	Attempt   int     `json:"attempt"`
	Random    float64 `json:"random"`
	FloorMs   int64   `json:"floorMs"`
	Immediate bool    `json:"immediate"`
	Settings  struct {
		InitialMs *int64 `json:"initialMs"`
		CapMs     *int64 `json:"capMs"`
	} `json:"settings"`
	DelayMs int64 `json:"delayMs"`
}

func TestABackoffCaseHasItsStatedDelay(t *testing.T) {
	replayFixture(t, "backoff.json", func(c backoffCase) string {
		s := defaultSettings()
		setMilliseconds(&s.initialDelay, c.Settings.InitialMs)
		setMilliseconds(&s.capDelay, c.Settings.CapMs)
		delayAfter := reconnectDelay
		if c.Immediate {
			delayAfter = reconnectDelayFirstAtOnce
		}
		return different("the delay", delayAfter(c.Attempt, c.Random, milliseconds(c.FloorMs), s), milliseconds(c.DelayMs))
	})
}

func setMilliseconds(target *time.Duration, ms *int64) {
	if ms != nil {
		*target = milliseconds(*ms)
	}
}

func TestABackoffWithExtremeSettingsStaysWithinItsCap(t *testing.T) {
	longest := time.Duration(math.MaxInt64)
	for _, s := range []settings{
		{initialDelay: 1, capDelay: longest},
		{initialDelay: longest, capDelay: longest},
		{initialDelay: longest/2 + 1, capDelay: longest},
	} {
		for _, random := range []float64{0.999999999999, math.Nextafter(1, 0), 1, math.Inf(1)} {
			if got := backoffDelay(math.MaxInt, random, s); got <= longest/2 {
				t.Errorf("backoffDelay(random %v, %+v) = %d, want nearly the cap", random, s, got)
			}
		}
	}
}

func TestABackoffWithARandomThatIsNotANumberDoesNotWait(t *testing.T) {
	if got := backoffDelay(3, math.NaN(), defaultSettings()); got != 0 {
		t.Fatalf("the delay is %v, want 0", got)
	}
}
