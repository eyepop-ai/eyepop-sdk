package eyepop

import "strconv"

// step decides everything a Pipeline does, as a function of its arguments alone. It leaves the state it was given unchanged.
func step(before state, in input, now moment) (state, []output) {
	if stamped, ok := in.(stampedInput); ok && stamped.stampedEpoch() != before.epoch {
		return before, nil
	}
	t := &transition{state: before, now: now}
	in.apply(t)
	t.serveWaitingList(before)
	return t.state, t.outputs
}

// transition is one step in progress: its own copy of the state, and the outputs so far.
type transition struct {
	state   state
	now     moment
	outputs []output
}

func (t *transition) emit(o output) {
	t.outputs = append(t.outputs, o)
}

func (t *transition) send(c command) {
	t.emit(sendOutput{encode(c)})
}

func (t *transition) deliver(runID string, m RunMessage) {
	t.emit(deliverOutput{runID, m})
}

func (t *transition) newID() string {
	t.state.lastID++
	return strconv.Itoa(t.state.lastID)
}
