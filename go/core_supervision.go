package eyepop

import "time"

// failure is a closed union of what the shell observed go wrong. The server does not mark its failures as retryable, so classify decides.
type failure interface {
	classify(facts circumstances) verdict
}

// exchangeFailure has a zero status when no answer came, and a zero retryAfter when the answer held no hint.
type exchangeFailure struct {
	status     int
	retryAfter time.Duration
}

// upgradeFailure has the same zero values as exchangeFailure.
type upgradeFailure struct {
	status     int
	retryAfter time.Duration
}

// socketClosed has a zero code when the socket dropped without a close frame.
type socketClosed struct {
	code   int
	reason string
}

type silentSocket struct{}

type unexpectedFailure struct{}

type circumstances struct {
	popPending     bool
	upgradeRetried bool
	hasWork        bool
}

// verdict is a closed union of what a failure leads to.
type verdict interface {
	carryOut(t *transition)
}

type retry struct {
	cause *sdkError
	floor time.Duration
}

// retryWithNewToken reconnects at once after the first failure of a series.
type retryWithNewToken struct {
	cause  *sdkError
	reason newTokenReason
}

type newTokenReason int

const (
	credentialExpired newTokenReason = iota
	// Allowed once before a socket opens.
	upgradeRefused
)

type terminal struct{ cause *sdkError }

type idleClose struct{}

type popStopped struct{ cause *sdkError }

func (f exchangeFailure) classify(circumstances) verdict {
	switch {
	case f.status == 0:
		return retry{cause: connectionFailed("the token exchange could not connect")}
	case isRetryable(f.status):
		return retry{&sdkError{kind: errorExchangeFailed, message: "the token exchange failed", status: f.status}, f.retryAfter}
	default:
		return terminal{&sdkError{kind: errorExchangeFailed, message: "the token exchange was refused", status: f.status}}
	}
}

func (f upgradeFailure) classify(facts circumstances) verdict {
	refused := &sdkError{kind: errorUpgradeRefused, message: "the socket upgrade was refused", status: f.status}
	switch {
	case f.status == 0:
		return retry{cause: connectionFailed("the socket could not connect")}
	case (f.status == 401 || f.status == 403) && !facts.upgradeRetried:
		return retryWithNewToken{refused, upgradeRefused}
	case isRetryable(f.status):
		return retry{refused, f.retryAfter}
	default:
		return terminal{refused}
	}
}

func (f socketClosed) classify(facts circumstances) verdict {
	closed := &sdkError{kind: errorClosed, message: "the socket closed", closeCode: f.code, errorCode: f.reason}
	switch {
	case f.code == 0:
		return retry{cause: connectionFailed("the socket dropped")}
	case f.code == 1011 && f.reason == "pipeline_stopped" && facts.popPending:
		return popStopped{closed}
	case f.code == 1008 && f.reason == "credential_expired":
		return retryWithNewToken{closed, credentialExpired}
	// The SDK broke the upload protocol, and sending the upload again would break it again.
	case f.code == 1008 && (f.reason == "unexpected_bytes" || f.reason == "credit_exceeded"):
		return terminal{closed}
	case f.code == 1009:
		return terminal{closed}
	case f.code == 1000 && f.reason == "idle" && !facts.hasWork:
		return idleClose{}
	default:
		return retry{cause: closed}
	}
}

func (silentSocket) classify(circumstances) verdict {
	return retry{cause: connectionFailed("the socket went silent")}
}

func (unexpectedFailure) classify(circumstances) verdict {
	return retry{cause: connectionFailed("the transport failed unexpectedly")}
}

func isRetryable(status int) bool { return status == 429 || status >= 500 }

func connectionFailed(message string) *sdkError {
	return &sdkError{kind: errorConnectionFailed, message: message}
}
