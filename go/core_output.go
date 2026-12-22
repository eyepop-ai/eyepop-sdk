package eyepop

import "time"

// output is a closed union of what the shell must do, in order.
type output interface {
	isOutput()
}

type issuedOutput struct{ id string }

type sendOutput struct{ frame frame }

// readUploadOutput asks for up to count bytes of an upload, or for all of them when extent is readWhole.
// The token tells this send of the source from an earlier one.
type readUploadOutput struct {
	socketStamp
	sourceID string
	token    int
	member   *int64
	content  uploadContent
	count    int64
	extent   readExtent
}

type deliverOutput struct {
	runID   string
	message RunMessage
}

type closeRunOutput struct {
	runID   string
	outcome runOutcome
}

type completedOutput struct {
	commandID string
	answer    message
}

type commandFailedOutput struct {
	commandID string
	err       *sdkError
}

type connectOutput struct {
	epoch int
	token tokenUse
}

// acceptOutput keeps the socket that opened. The shell closes a socket that gets none.
type acceptOutput struct{ epoch int }

type closeSocketOutput struct{}

// goIdleOutput lets go of the socket, or of the connect in flight, until the next command. The shell flushes a quit frame first.
type goIdleOutput struct {
	socket socketCondition
	reason idleReason
}

type startTimerOutput struct {
	timerID int
	delay   time.Duration
}

type cancelTimerOutput struct{ timerID int }

func (issuedOutput) isOutput()        {}
func (sendOutput) isOutput()          {}
func (readUploadOutput) isOutput()    {}
func (deliverOutput) isOutput()       {}
func (closeRunOutput) isOutput()      {}
func (completedOutput) isOutput()     {}
func (commandFailedOutput) isOutput() {}
func (connectOutput) isOutput()       {}
func (acceptOutput) isOutput()        {}
func (closeSocketOutput) isOutput()   {}
func (goIdleOutput) isOutput()        {}
func (startTimerOutput) isOutput()    {}
func (cancelTimerOutput) isOutput()   {}

type socketCondition int

const (
	socketUsable socketCondition = iota
	// The socket failed or the server closed it, so the shell does not drain it.
	socketFailed
)

// idleReason is a closed union of why the Pipeline goes idle.
type idleReason interface {
	isIdleReason()
}

type callerClosed struct{}

type serverClosedIdleSocket struct{}

type gaveUp struct{ cause *sdkError }

func (callerClosed) isIdleReason()           {}
func (serverClosedIdleSocket) isIdleReason() {}
func (gaveUp) isIdleReason()                 {}

// runOutcome is a closed union of how a Run ends.
type runOutcome interface {
	isRunOutcome()
}

type runEnded struct{}

type runFailed struct{ err *sdkError }

// runStreamFailed is a failure of the caller's own upload stream, which is not an error of the SDK.
type runStreamFailed struct{ err error }

func (runEnded) isRunOutcome()        {}
func (runFailed) isRunOutcome()       {}
func (runStreamFailed) isRunOutcome() {}
