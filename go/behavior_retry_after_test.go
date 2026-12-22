package eyepop

import (
	"testing"
	"time"
)

type retryAfterCase struct {
	caseHeader
	Value   *string   `json:"value"`
	Now     time.Time `json:"now"`
	DelayMs *int64    `json:"delayMs"`
}

func TestARetryAfterCaseHasItsStatedDelay(t *testing.T) {
	replayFixture(t, "retryAfter.json", func(c retryAfterCase) string {
		// Go reads a missing header as an empty one.
		value := ""
		if c.Value != nil {
			value = *c.Value
		}
		delay, isHint := parseRetryAfter(value, c.Now)
		if !isHint || c.DelayMs == nil {
			return different("being a hint", isHint, c.DelayMs != nil)
		}
		return different("the delay in ms", delay.Milliseconds(), *c.DelayMs)
	})
}

func TestARetryAfterLongerThanADurationHoldsIsClamped(t *testing.T) {
	now := time.Date(2026, 1, 1, 0, 0, 0, 0, time.UTC)
	for _, value := range []string{"99999999999", "9223372036854775807", "123456789012345678901234567890", "Fri, 31 Dec 9999 23:59:59 GMT"} {
		if got, ok := parseRetryAfter(value, now); !ok || got != longestRetryAfter {
			t.Errorf("parseRetryAfter(%q) = %v, %v, want %v", value, got, ok, longestRetryAfter)
		}
	}
}

func TestARetryAfterDateWithAFractionOfASecondIsNoHint(t *testing.T) {
	if got, ok := parseRetryAfter("Thu, 01 Jan 2026 00:01:30.5 GMT", time.Date(2026, 1, 1, 0, 0, 0, 0, time.UTC)); ok {
		t.Fatalf("parsed to %v, want no hint", got)
	}
}
