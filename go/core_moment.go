package eyepop

import "time"

// moment is when a step happens. Every measured duration uses elapsed, a monotonic reading, so a jump of the wall clock cannot end a window.
type moment struct {
	wall    time.Time
	elapsed time.Duration
	random  float64
}

// instant is a monotonic reading that may be absent.
type instant struct {
	at    time.Duration
	known bool
}

func instantAt(at time.Duration) instant { return instant{at: at, known: true} }
