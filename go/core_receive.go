package eyepop

import "fmt"

func (in receivedInput) apply(t *transition) {
	if t.state.phase != phaseOpen {
		return
	}
	t.state.listening = listening{}
	switch m := in.message.(type) {
	case result:
		t.answered(m.ID, m)
	case pong:
		t.answered(m.ID, m)
	case send:
		t.creditUpload(m.ID, m.Member, m.Credit)
	case credit:
		t.creditUpload(m.ID, m.Member, m.Bytes)
	case StartMessage:
		t.deliverFromServer(m.ID, m)
	case PredictionMessage:
		t.deliverFromServer(m.ID, m)
	case DroppedMessage:
		t.deliverFromServer(m.ID, m)
	case UsageMessage:
		t.deliverFromServer(m.ID, m)
	case EndMessage:
		t.ended(m)
	case errorMessage:
		t.refused(m)
	case done, unknownMessage:
	default:
		// Reached only by a message added to the schema and not handled above. It shows in the status, and a test fails on it.
		t.state.diagnostics = t.state.diagnostics.frameSkipped(fmt.Sprintf("the core does not handle a %T", m))
	}
}

func (in malformedInput) apply(t *transition) {
	if t.state.phase != phaseOpen {
		return
	}
	t.state.listening = listening{}
	t.state.diagnostics = t.state.diagnostics.frameSkipped(in.reason)
}

func (t *transition) deliverFromServer(runID string, m RunMessage) {
	if _, ok := t.sourceOnServer(runID); ok {
		t.deliver(runID, m)
		t.sourceTaken(runID)
	}
}

func (t *transition) refused(refusal errorMessage) {
	rejected := &sdkError{
		kind:      errorCommandRejected,
		message:   "the server refused the command: " + refusal.Message,
		errorCode: refusal.Error,
	}
	if refusal.ID != nil {
		if pending, ok := t.pendingCommand(*refusal.ID); ok {
			t.commandRefused(pending, rejected)
			return
		}
		if refused, ok := t.sourceOnServer(*refusal.ID); ok {
			t.sourceRefused(refused, rejected, refusal.Message)
			return
		}
	}
	t.state.diagnostics = t.state.diagnostics.failed(rejected)
}
