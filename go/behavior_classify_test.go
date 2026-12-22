package eyepop

import (
	"fmt"
	"testing"
)

type classifyCase struct {
	caseHeader
	Failure failureCase `json:"failure"`
	Facts   struct {
		PopPending     bool `json:"popPending"`
		UpgradeRetried bool `json:"upgradeRetried"`
		HasWork        bool `json:"hasWork"`
	} `json:"facts"`
	Verdict verdictCase `json:"verdict"`
}

type verdictCase struct {
	Kind          string    `json:"kind"`
	Cause         causeCase `json:"cause"`
	FloorMs       int64     `json:"floorMs"`
	Immediate     bool      `json:"immediate"`
	ForceExchange bool      `json:"forceExchange"`
	UpgradeRetry  bool      `json:"upgradeRetry"`
}

func TestAClassifyCaseHasItsStatedVerdict(t *testing.T) {
	replayFixture(t, "classify.json", func(c classifyCase) string {
		got := c.Failure.failure().classify(circumstances{c.Facts.PopPending, c.Facts.UpgradeRetried, c.Facts.HasWork})
		return different("the verdict", verdictShown(got), c.Verdict)
	})
}

func verdictShown(v verdict) verdictCase {
	switch v := v.(type) {
	case retry:
		return verdictCase{Kind: "retry", Cause: causeOf(v.cause), FloorMs: v.floor.Milliseconds()}
	case retryWithNewToken:
		return verdictCase{Kind: "retry", Cause: causeOf(v.cause), Immediate: true, ForceExchange: true, UpgradeRetry: v.reason == upgradeRefused}
	case terminal:
		return verdictCase{Kind: "terminal", Cause: causeOf(v.cause)}
	case popStopped:
		return verdictCase{Kind: "popStopped", Cause: causeOf(v.cause)}
	case idleClose:
		return verdictCase{Kind: "idle"}
	default:
		panic(fmt.Sprintf("no name for the verdict %T", v))
	}
}
