package eyepop

import (
	"math"
	"strconv"
	"strings"
	"time"
)

const (
	imfFixdate = "Mon, 02 Jan 2006 15:04:05 GMT"
	// Half of what a time.Duration holds, so that a caller can still add to it.
	longestRetryAfter = time.Duration(math.MaxInt64 / 2)
)

// parseRetryAfter reads a Retry-After header: seconds, or a date exactly as RFC 9110 writes it. Anything else is no hint.
func parseRetryAfter(value string, now time.Time) (delay time.Duration, ok bool) {
	text := strings.Trim(value, " \t")
	if text == "" {
		return 0, false
	}
	if strings.Trim(text, "0123456789") == "" {
		seconds, err := strconv.ParseInt(text, 10, 64)
		if err != nil || seconds > int64(longestRetryAfter/time.Second) {
			return longestRetryAfter, true
		}
		return time.Duration(seconds) * time.Second, true
	}
	date, err := time.Parse(imfFixdate, text)
	// time.Parse accepts any letter case, a wrong weekday and a fraction of a second. Writing the date back shows them.
	if err != nil || date.Format(imfFixdate) != text {
		return 0, false
	}
	return min(max(date.Sub(now), 0), longestRetryAfter), true
}
