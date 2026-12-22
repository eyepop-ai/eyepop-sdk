package eyepop

import "slices"

func (in setPopInput) apply(t *transition) {
	t.issue(func(id string) command {
		in.command.ID = id
		return in.command
	})
}

func (in getGraphInput) apply(t *transition) {
	t.issue(func(id string) command { return getGraph{ID: id, Format: in.format, Verbose: in.verbose} })
}

func (pingInput) apply(t *transition) {
	t.issue(func(id string) command { return ping{ID: id} })
}

func (t *transition) issue(build func(id string) command) {
	id := t.newID()
	t.emit(issuedOutput{id})
	if t.state.phase == phaseClosed {
		t.failCommand(id, pipelineClosed())
		return
	}
	issued := pendingCommand{id: id, command: build(id), origin: fromCaller}
	if issued.setsPop() {
		t.state.popError = nil
	}
	if t.state.popError != nil {
		t.failCommand(id, t.state.popError)
		return
	}
	t.state.pending = appended(t.state.pending, issued)
	switch t.state.phase {
	case phaseOpen:
		t.send(issued.command)
	case phaseIdle:
		t.connect()
	}
}

func (t *transition) pendingCommand(id string) (pendingCommand, bool) {
	return t.findPending(func(p pendingCommand) bool { return p.id == id })
}

func (t *transition) findPending(match func(pendingCommand) bool) (pendingCommand, bool) {
	index := slices.IndexFunc(t.state.pending, match)
	if index < 0 {
		return pendingCommand{}, false
	}
	return t.state.pending[index], true
}

func (t *transition) forgetCommand(id string) {
	t.state.pending = removed(t.state.pending, func(p pendingCommand) bool { return p.id == id })
}

func (t *transition) answered(id string, answer message) {
	pending, ok := t.pendingCommand(id)
	if !ok {
		t.sourceTaken(id)
		return
	}
	t.forgetCommand(id)
	if applied, ok := pending.command.(setPop); ok {
		t.state.appliedPop = &applied
		t.state.popError = nil
	}
	if pending.origin == fromCaller {
		t.emit(completedOutput{id, answer})
	}
}

func (t *transition) commandRefused(pending pendingCommand, rejected *sdkError) {
	t.forgetCommand(pending.id)
	if pending.origin == fromReconnect {
		t.stopForPop(rejected, socketUsable)
		return
	}
	t.failCommand(pending.id, rejected)
	if pending.setsPop() {
		t.popNotApplied(rejected)
	}
}

func (t *transition) failCommand(id string, err *sdkError) {
	t.emit(commandFailedOutput{id, err})
	t.state.diagnostics = t.state.diagnostics.failed(err)
}

func (t *transition) failPendingCommands(err *sdkError) {
	for _, pending := range t.state.pending {
		if pending.origin == fromCaller {
			t.failCommand(pending.id, err)
		}
	}
}

// With no pop ever applied there is nothing to fall back on, so other commands fail until a setPop works.
func (t *transition) popNotApplied(cause *sdkError) {
	if t.state.appliedPop == nil {
		t.state.popError = cause
	}
}

// The pop a reconnect sent failed, and sending it again would fail the same way.
func (t *transition) stopForPop(cause *sdkError, socket socketCondition) {
	t.state.appliedPop = nil
	t.state.popError = cause
	t.giveUp(cause, socket)
}
