package eyepop

import (
	"errors"
	"math"
	"testing"
	"time"
)

var errBroken = errors.New("disk gone")

func readingSession(t *testing.T) (*session, string, readUploadOutput) {
	s := openedSession(t)
	id := s.setUpload(streamContent{})
	s.heard(send{ID: id, Credit: 100})
	return s, id, only[readUploadOutput](s)
}

func expectOutcome(t *testing.T, s *session, want runOutcome) {
	t.Helper()
	expect(t, "the outcome", only[closeRunOutput](s).outcome, want)
}

func TestBytesInMemoryUpToTheLimitGoInOneFrameWithTheirHeader(t *testing.T) {
	s := openedSession(t)

	s.setUpload(bytesOf(combinedLimit))

	frame, ok := only[sendOutput](s).frame.(binaryFrame)
	if !ok || frame[0] != combinedKind {
		t.Fatal("the upload is not a combined frame")
	}
	expect(t, "the number of uploads", len(s.state.uploads.uploads), 0)
}

func TestAWholeReadIsSentInOneFrameWithItsHeader(t *testing.T) {
	s := openedSession(t)
	id := s.setUpload(streamOf(3))
	read := only[readUploadOutput](s)
	expect(t, "the count", read.count, 3)

	s.uploadRead(read, []byte{7, 8, 9})

	frame := only[sendOutput](s).frame.(binaryFrame)
	expect(t, "the media", string(frame[len(frame)-3:]), "\x07\x08\x09")
	s.uploadRead(read, []byte{7, 8, 9})
	s.expectNoOutput()
	expect(t, "the open source", s.state.sources[0].id, id)
}

func TestAChunkedUploadNeverAsksForMoreThanAChunkItsCreditOrWhatIsLeft(t *testing.T) {
	const total = combinedLimit + chunkLimit + 100
	s := openedSession(t)
	id := s.setUpload(bytesOf(total))
	s.heard(send{ID: id, Credit: 10})
	read := only[readUploadOutput](s)
	expect(t, "the count under little credit", read.count, 10)
	s.uploadRead(read, make([]byte, 10))
	expect(t, "the number of reads without credit", len(outputsOf[readUploadOutput](s)), 0)

	s.heard(credit{ID: id, Bytes: total + 5000})
	left := int64(total - 10)
	for left > 0 {
		read = only[readUploadOutput](s)
		expect(t, "the count", read.count, min(chunkLimit, left))
		left -= read.count
		s.uploadRead(read, make([]byte, read.count))
	}

	expect(t, "the command after the last byte", s.sentCommands()[0]["type"], any("uploaded"))
}

func TestCreditPastTheRangeOfAnIntegerDoesNotStallAnUpload(t *testing.T) {
	s, id, read := readingSession(t)
	s.heard(credit{ID: id, Bytes: math.MaxInt64})
	s.heard(credit{ID: id, Bytes: math.MaxInt64})

	s.uploadRead(read, make([]byte, 100))

	expect(t, "the count", only[readUploadOutput](s).count, chunkLimit)
}

func TestTheNextUploadIsReadWhenTheOneBeforeItEnds(t *testing.T) {
	s, _, first := readingSession(t)
	second := s.setUpload(streamContent{})
	s.heard(send{ID: second, Credit: 100})
	s.expectNoOutput()

	s.feed(uploadReadInput{first.socketStamp, first.sourceID, first.token, nil, true})

	expect(t, "the source to read", only[readUploadOutput](s).sourceID, second)
}

func TestAStreamFailureEndsTheRunWithThatFailureWhateverHappensNext(t *testing.T) {
	for name, next := range map[string]func(s *session, id string){
		"the server answers with an error": func(s *session, id string) { s.refused(id, "no_such_source") },
		"a reconnect":                      func(s *session, _ string) { s.drop(); s.open() },
		"a quit":                           func(s *session, _ string) { s.feed(quitInput{}) },
		"the give-up limit beside a live source": func(s *session, _ string) {
			s.setLiveURL()
			s.drop()
			s.endBackoff()
			s.wait(15 * time.Minute)
			s.fail(upgradeFailure{})
		},
	} {
		t.Run(name, func(t *testing.T) {
			s, id, read := readingSession(t)
			s.uploadFailed(read, errBroken)

			next(s, id)

			expectOutcome(t, s, runStreamFailed{errBroken})
		})
	}
}

func TestACancelAfterAStreamFailureWinsOverATerminalFailure(t *testing.T) {
	s, id, read := readingSession(t)
	s.uploadFailed(read, errBroken)
	s.feed(stopSourceInput{id})

	s.fail(socketClosed{code: 1009})

	expectOutcome(t, s, runEnded{})
}

func TestAStreamFailureOfAnEarlierSendOfTheSourceIsDropped(t *testing.T) {
	s, id, stale := readingSession(t)
	s.refused(id, "overloaded")
	s.elapse(resendTimer{id})
	s.heard(send{ID: id, Credit: 100})
	fresh := only[readUploadOutput](s)

	s.uploadFailed(stale, errBroken)
	s.expectNoOutput()

	s.uploadFailed(fresh, errBroken)
	expect(t, "the command", s.sentCommands()[0]["type"], any("stopSource"))
}

func TestAStreamFailureIsNeverTheLastErrorEvenWhenItIsAnSDKError(t *testing.T) {
	s, id, read := readingSession(t)
	callers := connectionFailed("the caller's own pipeline failed")
	s.uploadFailed(read, callers)

	s.heard(EndMessage{ID: id, Reason: EndMessageReasonStopped})

	expectOutcome(t, s, runStreamFailed{callers})
	expect(t, "the last error", s.state.diagnostics.lastError, nil)
}

func TestALateAnswerToAWholeReadOfACancelledSourceIsIgnored(t *testing.T) {
	s := openedSession(t)
	id := s.setUpload(streamOf(10))
	read := only[readUploadOutput](s)
	s.feed(stopSourceInput{id})
	expectOutcome(t, s, runEnded{})

	s.uploadRead(read, make([]byte, 10))

	s.expectNoOutput()
}

func TestAnUploadIsReadFromItsStartAfterAReconnect(t *testing.T) {
	s, id, stale := readingSession(t)
	s.drop()
	s.open()

	s.heard(send{ID: id, Credit: 100})

	if fresh := only[readUploadOutput](s); fresh.token == stale.token {
		t.Fatal("the read continues the upload of the old socket")
	}
	expect(t, "the number of uploads", len(s.state.uploads.uploads), 1)
}

func TestAStreamFailureDoesNotReplaceACancel(t *testing.T) {
	s, id, read := readingSession(t)
	// A cancel drops the uploads of its source, so no input leads here.
	s.state.sources = changed(s.state.sources, func(s *openSource) { s.stop = cancelled{} })

	s.uploadFailed(read, errBroken)
	s.heard(EndMessage{ID: id, Reason: EndMessageReasonStopped})

	expectOutcome(t, s, runEnded{})
}
