package eyepop

type diagnostics struct {
	reconnects    int
	malformed     int
	lastMalformed string
	lastError     *sdkError
}

func (d diagnostics) frameSkipped(reason string) diagnostics {
	d.malformed++
	d.lastMalformed = reason
	return d
}

func (d diagnostics) reconnecting(cause *sdkError) diagnostics {
	d.reconnects++
	d.lastError = cause
	return d
}

func (d diagnostics) failed(err *sdkError) diagnostics {
	d.lastError = err
	return d
}
