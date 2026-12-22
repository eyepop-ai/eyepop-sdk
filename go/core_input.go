package eyepop

import "time"

// input is a closed union. Each variant says what it does to a transition, so the compiler rejects a variant that no step handles.
type input interface {
	apply(t *transition)
}

// socketStamp is the epoch of the socket or connect attempt that an input reports on, taken from the object that produced the input.
type socketStamp struct {
	epoch int
}

func (s socketStamp) stampedEpoch() int { return s.epoch }

type stampedInput interface {
	input
	stampedEpoch() int
}

// setPopInput is made by newSetPopInput.
type setPopInput struct{ command setPop }

type setSourceInput struct{ source source }

type stopSourceInput struct{ id string }

type getGraphInput struct {
	format  getGraphFormat
	verbose *bool
}

type pingInput struct{}

type quitInput struct{}

type receivedInput struct {
	socketStamp
	message message
}

type malformedInput struct {
	socketStamp
	reason string
}

type failedInput struct {
	socketStamp
	failure failure
}

type exchangedInput struct {
	socketStamp
	expiresAt time.Time
}

type openedInput struct{ socketStamp }

// readingInput says that the shell starts to wait for a frame.
type readingInput struct{ socketStamp }

type elapsedInput struct{ timerID int }

// uploadReadInput answers a readUploadOutput and echoes its token.
type uploadReadInput struct {
	socketStamp
	sourceID string
	token    int
	data     []byte
	atEnd    bool
}

type uploadFailedInput struct {
	socketStamp
	sourceID string
	token    int
	cause    error
}
