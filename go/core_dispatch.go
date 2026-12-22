package eyepop

// registration is a handler as the core knows it: its identity and the wire type of the Message or Event it is called for.
type registration struct {
	handlerID string
	noticeOf  string
}

// notice is a Message a reader pulled from a Run, or an Event of the Pipeline, which has no Run.
type notice struct {
	wireType string
	runID    string
}

type handlerCall struct {
	handlerID string
	runID     string
}

// dispatch returns the calls that a notice makes, in registration order.
func dispatch(registrations []registration, n notice) []handlerCall {
	var calls []handlerCall
	for _, r := range registrations {
		if r.noticeOf == n.wireType {
			calls = append(calls, handlerCall{r.handlerID, n.runID})
		}
	}
	return calls
}
