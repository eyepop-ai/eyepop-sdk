package eyepop

import "time"

type tokenUse int

const (
	useHeldToken tokenUse = iota
	exchangeKey
)

type credential struct {
	expiresAt time.Time
	// A failure asked for a new token, so every connect exchanges the key until one arrives.
	exchangeOwed bool
}

func (c credential) tokenUse(now time.Time, margin time.Duration) tokenUse {
	if c.exchangeOwed || c.expiresAt.IsZero() || c.expiresAt.Sub(now) < margin {
		return exchangeKey
	}
	return useHeldToken
}

func (c credential) owingExchange() credential {
	c.exchangeOwed = true
	return c
}

func (in exchangedInput) apply(t *transition) {
	if t.state.phase == phaseConnecting {
		t.state.credential = credential{expiresAt: in.expiresAt}
	}
}
