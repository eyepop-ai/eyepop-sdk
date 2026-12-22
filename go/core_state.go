package eyepop

type phase int

const (
	phaseIdle phase = iota
	phaseConnecting
	phaseBackingOff
	phaseOpen
	phaseClosed
)

// state is everything the core knows between steps. Copying it is cheap and safe, because nothing it points to is ever written.
type state struct {
	settings settings
	phase    phase
	// The setPop that last applied. A reconnect sends it again under a new id.
	appliedPop *setPop
	// Set while no pop can work: every command but a setPop fails with it.
	popError *sdkError
	sources  []openSource
	pending  []pendingCommand
	waiting  waitingList
	uploads  uploadQueue
	// Commands and Runs share this counter, so no id repeats.
	lastID int
	// Counts the requests to open a socket. An input from another epoch is stale.
	epoch       int
	timers      timerTable
	credential  credential
	listening   listening
	series      reconnectSeries
	diagnostics diagnostics
}

func initialState(s settings) state { return state{settings: s} }

type commandOrigin int

const (
	fromCaller commandOrigin = iota
	// Sent by the core itself after a reconnect, so nobody waits for its answer.
	fromReconnect
)

type pendingCommand struct {
	id      string
	command command
	origin  commandOrigin
}

func (p pendingCommand) setsPop() bool {
	_, ok := p.command.(setPop)
	return ok
}
