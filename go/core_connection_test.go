package eyepop

import (
	"errors"
	"testing"
	"time"
)

func TestQuitGoesIdleBecauseTheCallerClosed(t *testing.T) {
	s := openedSession(t)

	s.feed(quitInput{})

	expect(t, "the output", only[goIdleOutput](s), goIdleOutput{socketUsable, callerClosed{}})
}

func TestAnIdleCloseGoesIdleBecauseTheServerClosedAnIdleSocket(t *testing.T) {
	s := openedSession(t)

	s.fail(socketClosed{1000, "idle"})

	expect(t, "the output", only[goIdleOutput](s), goIdleOutput{socketFailed, serverClosedIdleSocket{}})
	expect(t, "the number of reconnects", s.state.diagnostics.reconnects, 0)
}

func TestATerminalFailureGoesIdleWithItsCause(t *testing.T) {
	s := openedSession(t)
	s.setURL()

	s.fail(socketClosed{1008, "unexpected_bytes"})

	idle := only[goIdleOutput](s)
	expect(t, "the socket", idle.socket, socketFailed)
	expect(t, "the cause", causeOf(idle.reason.(gaveUp).cause), causeCase{Kind: "closed", CloseCode: 1008, ErrorCode: "unexpected_bytes"})
	expect(t, "the number of reconnects", s.state.diagnostics.reconnects, 0)
}

func TestTheGiveUpLimitGoesIdleWithTheCauseOfTheLastAttempt(t *testing.T) {
	s := openedSession(t)
	s.setURL()
	s.drop()
	s.endBackoff()
	s.wait(15 * time.Minute)

	s.fail(upgradeFailure{status: 503})

	expect(t, "the cause", causeOf(only[goIdleOutput](s).reason.(gaveUp).cause), causeCase{Kind: "upgrade_refused", Status: 503})
}

func TestARefusedSetPopOfAReconnectGoesIdleWithItsCauseOnAUsableSocket(t *testing.T) {
	s := openedSession(t)
	s.drop()
	s.open()

	s.refused(s.sentCommands()[0]["id"].(string), "pop_invalid")

	idle := only[goIdleOutput](s)
	expect(t, "the socket", idle.socket, socketUsable)
	expect(t, "the cause", causeOf(idle.reason.(gaveUp).cause), causeCase{Kind: "command_rejected", ErrorCode: "pop_invalid"})
}

func TestAnOpenSocketDropsWhatAnotherEpochReports(t *testing.T) {
	s := openedSession(t)
	run := s.setURL()
	id := s.setUpload(streamOf(10))
	read := only[readUploadOutput](s)
	inputs := func(stamp socketStamp) []input {
		return []input{
			receivedInput{stamp, DroppedMessage{ID: run, Count: 1}},
			failedInput{stamp, silentSocket{}},
			malformedInput{stamp, "not JSON"},
			readingInput{stamp},
			uploadReadInput{socketStamp: stamp, sourceID: id, token: read.token, data: make([]byte, 10)},
			uploadFailedInput{stamp, id, read.token, errors.New("the stream failed")},
		}
	}
	expectOnlyThisEpochCounts(t, s, inputs)
}

func TestAConnectingPipelineDropsWhatAnotherEpochReports(t *testing.T) {
	s := newSession(t)
	s.ping()
	expectOnlyThisEpochCounts(t, s, func(stamp socketStamp) []input {
		return []input{openedInput{stamp}, exchangedInput{stamp, testStart.Add(time.Hour)}, failedInput{stamp, upgradeFailure{}}}
	})
}

func expectOnlyThisEpochCounts(t *testing.T, s *session, inputs func(socketStamp) []input) {
	t.Helper()
	before := s.state
	for _, offset := range []int{-1, 1} {
		for _, in := range inputs(socketStamp{before.epoch + offset}) {
			after, outputs := step(before, in, s.now())
			if len(outputs) > 0 || contents(after) != contents(before) {
				t.Errorf("a %T from epoch %+d is not dropped", in, offset)
			}
		}
	}
	for _, in := range inputs(socketStamp{before.epoch}) {
		if after, _ := step(before, in, s.now()); contents(after) == contents(before) {
			t.Errorf("a %T of this epoch changes nothing, so this test does not show that the epoch drops it", in)
		}
	}
}

func TestAnInputThatItsPhaseDoesNotExpectChangesNothing(t *testing.T) {
	connecting := newSession(t)
	connecting.ping()
	backingOff := openedSession(t)
	backingOff.setLiveURL()
	backingOff.drop()
	closed := openedSession(t)
	closed.feed(quitInput{})
	for _, c := range []struct {
		name string
		s    *session
		in   input
	}{
		{"opened while open", openedSession(t), openedInput{}},
		{"exchanged while open", openedSession(t), exchangedInput{expiresAt: testStart}},
		{"reading while connecting", connecting, readingInput{}},
		{"malformed while connecting", connecting, malformedInput{}},
		{"received while connecting", connecting, receivedInput{message: result{ID: "1"}}},
		{"opened while backing off", backingOff, openedInput{}},
		{"failed while backing off", backingOff, failedInput{failure: upgradeFailure{}}},
		{"received while backing off", backingOff, receivedInput{message: DroppedMessage{ID: "2"}}},
		{"exchanged after quit", closed, exchangedInput{expiresAt: testStart}},
		{"failed after quit", closed, failedInput{failure: silentSocket{}}},
		{"a timer that is not armed", openedSession(t), elapsedInput{999}},
		{"a stop of a source that is not open", openedSession(t), stopSourceInput{"no-such-id"}},
	} {
		t.Run(c.name, func(t *testing.T) {
			// Every state here has epoch 1, so the phase alone drops the input.
			expect(t, "the epoch", c.s.state.epoch, 1)
			before := c.s.state

			c.s.feed(stamped(c.in, c.s.stamp()))

			c.s.expectNoOutput()
			expectSameState(t, c.s.state, before)
		})
	}
}

func stamped(in input, stamp socketStamp) input {
	switch in := in.(type) {
	case openedInput:
		return openedInput{stamp}
	case readingInput:
		return readingInput{stamp}
	case exchangedInput:
		in.socketStamp = stamp
		return in
	case malformedInput:
		in.socketStamp = stamp
		return in
	case receivedInput:
		in.socketStamp = stamp
		return in
	case failedInput:
		in.socketStamp = stamp
		return in
	default:
		return in
	}
}

func TestACommandWhileBackingOffWaitsForTheSocket(t *testing.T) {
	s := openedSession(t)
	s.drop()

	id := s.ping()

	expect(t, "the number of outputs", len(s.out), 1)
	expect(t, "the phase", s.state.phase, phaseBackingOff)
	s.open()
	expect(t, "the last command", s.sentCommands()[1]["id"], any(id))
}

func TestOnlyASocketOpenForTheHealthyPeriodStartsTheBackoffAgain(t *testing.T) {
	for open, want := range map[time.Duration]time.Duration{29 * time.Second: 4 * time.Second, 30 * time.Second: time.Second} {
		s := newSession(t)
		s.random = 1
		s.ping()
		s.fail(upgradeFailure{})
		s.fail(upgradeFailure{})
		s.open()
		s.wait(open)

		s.drop()

		expect(t, "the delay after "+open.String(), s.connectDelay(), want)
	}
}

func TestAConnectFromIdleGivesAnUpgradeRefusalItsRetryBack(t *testing.T) {
	s := newSession(t)
	s.ping()
	s.fail(upgradeFailure{status: 401})
	s.fail(upgradeFailure{status: 401})
	expect(t, "the phase", s.state.phase, phaseIdle)
	s.ping()

	s.fail(upgradeFailure{status: 401})

	expect(t, "the phase", s.state.phase, phaseConnecting)
}

func TestCancellingASourceThatIsOnTheWireDoesNotStartTheHealthyClock(t *testing.T) {
	s := openedSession(t)
	id := s.setURL()
	resent := s.setURL()
	s.refused(resent, "overloaded")
	expect(t, "the healthy clock runs", s.state.series.healthySince.known, false)

	s.feed(stopSourceInput{id})
	expect(t, "the healthy clock runs", s.state.series.healthySince.known, false)

	s.feed(stopSourceInput{resent})
	expect(t, "the healthy clock runs", s.state.series.healthySince.known, true)
}

func TestASourceCancelledWhileThePipelineReconnectsDoesNotStartTheHealthyClock(t *testing.T) {
	s := openedSession(t)
	s.random = 1
	id := s.setURL()
	s.setLiveURL()
	s.refused(id, "overloaded")
	s.drop()
	s.feed(stopSourceInput{id})
	s.wait(time.Minute)

	s.fail(upgradeFailure{})

	expect(t, "the delay", s.connectDelay(), 4*time.Second)
}

func TestATokenIsExchangedAgainWhenLessThanTheMarginIsLeft(t *testing.T) {
	for _, c := range []struct {
		margin, left time.Duration
		want         tokenUse
	}{
		{time.Minute, 60 * time.Second, useHeldToken},
		{time.Minute, 59 * time.Second, exchangeKey},
		{time.Minute, -5 * time.Second, exchangeKey},
		{10 * time.Second, 11 * time.Second, useHeldToken},
		{10 * time.Second, 9 * time.Second, exchangeKey},
	} {
		s := defaultSettings()
		s.tokenMargin = c.margin
		run := newSessionWith(t, s)
		run.random = 0
		run.setLiveURL()
		expect(t, "the token of the first connect", only[connectOutput](run).token, exchangeKey)
		run.exchanged(c.left)
		run.open()

		run.drop()

		expect(t, "the token with "+c.left.String()+" left", only[connectOutput](run).token, c.want)
	}
}

func TestTheTokenMarginIsJudgedWhenTheBackoffEnds(t *testing.T) {
	s := newSession(t)
	s.setLiveURL()
	s.exchanged(100 * time.Second)
	s.open()
	s.drop()
	s.wait(41 * time.Second)

	s.elapse(backoffTimer{})

	expect(t, "the token", only[connectOutput](s).token, exchangeKey)
}

func TestAnOwedExchangeStaysOwedUntilATokenArrives(t *testing.T) {
	s := openedSession(t)
	s.setLiveURL()
	s.fail(socketClosed{1008, "credential_expired"})
	expect(t, "the token of the connect at once", only[connectOutput](s).token, exchangeKey)

	s.fail(exchangeFailure{status: 503})
	s.elapse(backoffTimer{})
	expect(t, "the token after a failed exchange", only[connectOutput](s).token, exchangeKey)

	s.exchanged(time.Hour)
	s.open()
	s.random = 0
	s.drop()
	expect(t, "the token once one arrived", only[connectOutput](s).token, useHeldToken)
}

func TestTheLastErrorIsTheLatestFailureOfTheSDK(t *testing.T) {
	s := openedSession(t)
	refused, finished := s.setURL(), s.setURL()
	s.refused(refused, "invalid_request")
	s.heard(EndMessage{ID: finished, Reason: EndMessageReasonEos})
	expect(t, "the last error after a normal end", s.state.diagnostics.lastError.errorCode, "invalid_request")

	s.refused(s.ping(), "internal")
	expect(t, "the last error after a failed command", s.state.diagnostics.lastError.errorCode, "internal")

	s.drop()
	expect(t, "the last error after a drop", s.state.diagnostics.lastError.closeCode, 1001)

	s.feed(quitInput{})
	s.ping()
	expect(t, "the last error after close", s.state.diagnostics.lastError.kind, errorClosed)
}

func TestAMalformedFrameIsCountedWithItsReason(t *testing.T) {
	s := openedSession(t)

	s.feed(malformedInput{s.stamp(), "not JSON"})
	s.feed(malformedInput{s.stamp(), "missing id"})

	s.expectNoOutput()
	expect(t, "the count", s.state.diagnostics.malformed, 2)
	expect(t, "the reason", s.state.diagnostics.lastMalformed, "missing id")
}

func TestTheExpiryOfATokenHasNoMonotonicReading(t *testing.T) {
	s := newSession(t)
	s.ping()
	expires := time.Now().Add(time.Hour)

	s.feed(exchangedInput{s.stamp(), expires})

	// Only the monotonic reading makes two equal instants differ under ==.
	if got := s.state.credential.expiresAt; got == expires || !got.Equal(expires) {
		t.Fatalf("the expiry is %v, want %v without its monotonic reading", got, expires)
	}
}
