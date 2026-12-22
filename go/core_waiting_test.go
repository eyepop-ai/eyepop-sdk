package eyepop

import (
	"testing"
	"time"
)

func headOutWithOneBehind(t *testing.T) (s *session, head, behind string) {
	s = openedSession(t)
	head = s.setURL()
	s.refused(head, "queue_full")
	behind = s.setURL()
	s.wait(10 * time.Second)
	s.elapse(waitingTimer{})
	expect(t, "the head that is out", s.state.waiting.probe, head)
	return s, head, behind
}

func TestARefusalOfASourceBehindTheHeadThatIsOutChangesNothing(t *testing.T) {
	s, _, behind := headOutWithOneBehind(t)
	before := s.state

	s.refused(behind, "queue_full")

	s.expectNoOutput()
	expectSameState(t, s.state, before)
}

func TestAPreemptingSourceEndsACancelledHeadStoppedAndTheOthersPreempted(t *testing.T) {
	s, head, behind := headOutWithOneBehind(t)
	s.feed(stopSourceInput{head})

	s.setSource(testURL, sourceOptions{mode: setSourceModePreempt})

	reasons := map[string]EndMessageReason{}
	for _, delivered := range outputsOf[deliverOutput](s) {
		reasons[delivered.runID] = delivered.message.(EndMessage).Reason
	}
	expect(t, "the reason for the head", reasons[head], EndMessageReasonStopped)
	expect(t, "the reason for the other", reasons[behind], EndMessageReasonPreempted)
	expect(t, "the number of Runs that end", len(outputsOf[closeRunOutput](s)), 2)
}

func TestASourceSentAgainThatIsCancelledAndEndsUnansweredLetsTheHeadGo(t *testing.T) {
	s := openedSession(t)
	resent := s.setURL()
	waiting := s.setURL()
	s.refused(waiting, "queue_full")
	s.drop()
	s.open()
	s.feed(stopSourceInput{resent})

	s.heard(EndMessage{ID: resent, Reason: EndMessageReasonStopped})

	expect(t, "the source sent", s.sentCommands()[0]["id"], any(waiting))
}

func TestTheHeadThatIsOutDoesNotExpireAtTheWaitBound(t *testing.T) {
	s, head, _ := headOutWithOneBehind(t)
	s.wait(15 * time.Minute)

	s.ping()

	for _, closed := range outputsOf[closeRunOutput](s) {
		if closed.runID == head {
			t.Fatal("the head expired while its answer was due")
		}
	}
	expect(t, "the head that is out", s.state.waiting.probe, head)
}

func TestTheWaitBoundIsCheckedAfterAStepThatIsNotTheWaitingTimer(t *testing.T) {
	s := openedSession(t)
	id := s.setURL()
	s.refused(id, "queue_full")
	s.wait(15 * time.Minute)

	s.ping()

	closed := only[closeRunOutput](s)
	expect(t, "the Run that ends", closed.runID, id)
	expect(t, "the error", closed.outcome.(runFailed).err.errorCode, "queue_full")
}

func TestASourceSetAfterThePipelineWentIdleDoesNotJoinTheOldWaitingList(t *testing.T) {
	s, _, _ := headOutWithOneBehind(t)
	s.fail(socketClosed{code: 1009})

	s.setURL()

	only[connectOutput](s)
	expect(t, "the number of messages", len(outputsOf[deliverOutput](s)), 0)
}

func TestASourceThatComesBackGoesAheadOfOneThatCameBackOnAnEarlierSocket(t *testing.T) {
	s := openedSession(t)
	earlier, later := s.setURL(), s.setURL()
	s.heard(result{ID: earlier})
	s.heard(result{ID: later})
	s.drop()
	s.open()
	s.refused(earlier, "queue_full")
	s.drop()
	s.open()

	s.refused(later, "queue_full")

	expect(t, "the head", s.state.waiting.waiters[0].id, later)
}

func TestAMessageForAnAcceptedSourceDoesNotCopyTheSources(t *testing.T) {
	s := openedSession(t)
	id := s.setURL()
	s.heard(result{ID: id})
	before := s.state

	s.heard(PredictionMessage{ID: id})

	if &s.state.sources[0] != &before.sources[0] {
		t.Fatal("the list of sources was copied")
	}
}
