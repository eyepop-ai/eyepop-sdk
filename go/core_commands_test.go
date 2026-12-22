package eyepop

import "testing"

func firstPopRefused(t *testing.T) *session {
	s := newSession(t)
	id := s.setPop(pop{})
	s.open()
	s.refused(id, "pop_invalid")
	return s
}

func TestAnAnswerCarriesWhatTheServerSent(t *testing.T) {
	s := openedSession(t)
	s.feed(getGraphInput{format: getGraphFormatDot})

	s.heard(result{ID: s.issued(), Raw: map[string]any{"graph": "digraph {}"}})

	expect(t, "the graph", only[completedOutput](s).answer.(result).Raw["graph"], any("digraph {}"))
}

func TestCommandsGoOutAsSoonAsANewSetPopIsIssuedAfterARefusal(t *testing.T) {
	s := firstPopRefused(t)
	s.setPop(pop{})
	expect(t, "the command", s.sentCommands()[0]["type"], any("setPop"))

	s.ping()

	expect(t, "the command", s.sentCommands()[0]["type"], any("ping"))
}

func TestASourceSetAfterTheFirstPopWasRefusedEndsWithThatError(t *testing.T) {
	s := firstPopRefused(t)

	s.setURL()

	failed := only[closeRunOutput](s).outcome.(runFailed)
	expect(t, "the error", failed.err.errorCode, "pop_invalid")
	expect(t, "the number of open sources", len(s.state.sources), 0)
}

func TestARefusedPingWhileNoPopIsHeldDoesNotBlockLaterCommands(t *testing.T) {
	s := newSession(t)
	id := s.ping()
	s.open()
	s.refused(id, "unsupported")

	s.ping()

	expect(t, "the command", s.sentCommands()[0]["type"], any("ping"))
}

func TestPipelineStoppedFailsThePendingSetPopAndKeepsAPendingPing(t *testing.T) {
	s := openedSession(t)
	pinged := s.ping()
	set := s.setPop(pop{})

	s.fail(socketClosed{1011, "pipeline_stopped"})

	expect(t, "the failed command", only[commandFailedOutput](s).commandID, set)
	expect(t, "the pending command", s.state.pending[0].id, pinged)
}

func TestTheAnswerToTheSetPopAReconnectSentCompletesNothing(t *testing.T) {
	s := openedSession(t)
	s.drop()
	s.open()

	s.heard(result{ID: s.sentCommands()[0]["id"].(string)})

	s.expectNoOutput()
	expect(t, "the number of pending commands", len(s.state.pending), 0)
}

func TestASecondReconnectSendsOneSetPop(t *testing.T) {
	s := openedSession(t)
	s.drop()
	s.open()
	s.drop()

	s.open()

	expect(t, "the number of commands", len(s.sentCommands()), 1)
}

func TestQuitDoesNotReportTheSetPopAReconnectSent(t *testing.T) {
	s := openedSession(t)
	s.drop()
	s.open()
	pinged := s.ping()

	s.feed(quitInput{})

	expect(t, "the failed command", only[commandFailedOutput](s).commandID, pinged)
}

func TestASecondQuitDoesNothing(t *testing.T) {
	s := openedSession(t)
	s.feed(quitInput{})
	before := s.state

	s.feed(quitInput{})

	s.expectNoOutput()
	expectSameState(t, s.state, before)
}

func TestALaterRefusedSetPopKeepsTheLastPopAndDoesNotBlockCommands(t *testing.T) {
	s := openedSession(t)
	s.refused(s.setPop(pop{Components: []popComponent{rawComponent{Type: "source"}}}), "pop_invalid")

	s.ping()
	expect(t, "the command", s.sentCommands()[0]["type"], any("ping"))

	s.drop()
	s.open()
	if pop := s.sentCommands()[0]["pop"]; !sameJSON(pop, mustParse(t, `{"components":[]}`)) {
		t.Fatalf("the reconnect sent the pop %v", pop)
	}
}
