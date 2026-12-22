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
