package eyepop

type errorKind string

const (
	errorInvalidConfig    errorKind = "invalid_config"
	errorExchangeFailed   errorKind = "exchange_failed"
	errorConnectionFailed errorKind = "connection_failed"
	errorUpgradeRefused   errorKind = "upgrade_refused"
	errorCommandRejected  errorKind = "command_rejected"
	errorClosed           errorKind = "closed"
)

// sdkError is a failure that a retry would meet again. A zero status, closeCode or code means that the failure has none.
type sdkError struct {
	kind      errorKind
	message   string
	status    int
	closeCode int
	code      string
}

func (e *sdkError) Error() string { return e.message }

func (e *sdkError) cause() Cause {
	cause := Cause{Kind: string(e.kind)}
	if e.status != 0 {
		status := int64(e.status)
		cause.Status = &status
	}
	if e.closeCode != 0 {
		closeCode := int64(e.closeCode)
		cause.CloseCode = &closeCode
	}
	if e.code != "" {
		code := e.code
		cause.Error = &code
	}
	return cause
}

func invalidConfig(message string) *sdkError {
	return &sdkError{kind: errorInvalidConfig, message: message}
}

func pipelineClosed() *sdkError {
	return &sdkError{kind: errorClosed, message: "the pipeline was closed"}
}

func queueFull(message string) *sdkError {
	return &sdkError{kind: errorCommandRejected, message: message, code: "queue_full"}
}
