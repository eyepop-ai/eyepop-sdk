package eyepop

import (
	"encoding/json"
	"fmt"
	"os"
	"strings"
	"testing"
	"time"
)

// caseHeader is what every behaviour case may hold besides its own keys.
type caseHeader struct {
	Name     string            `json:"name"`
	Row      string            `json:"row"`
	Diverges map[string]string `json:"diverges"`
}

func (h caseHeader) header() caseHeader { return h }

type behaviorCase interface{ header() caseHeader }

// replayFixture runs problem on each case of a fixture file. A case fails when it has a problem, and also when it has none
// but is marked as a Go divergence.
func replayFixture[C behaviorCase](t *testing.T, file string, problem func(C) string) {
	t.Helper()
	for _, c := range loadFixture[C](t, file) {
		t.Run(c.header().Name, func(t *testing.T) {
			found := problem(c)
			reason, diverges := c.header().Diverges["go"]
			if diverges && found == "" {
				t.Fatalf("passes but is marked as a known Go divergence (%s); remove the marker", reason)
			}
			if !diverges && found != "" {
				t.Fatal(found)
			}
		})
	}
}

// loadFixture refuses a key that the case type does not name, so a replay cannot ignore a part of a case.
func loadFixture[C any](t *testing.T, file string) []C {
	t.Helper()
	text, err := os.ReadFile("../protocol/examples/" + file)
	if err != nil {
		t.Fatal(err)
	}
	decoder := json.NewDecoder(strings.NewReader(string(text)))
	decoder.DisallowUnknownFields()
	decoder.UseNumber()
	var cases []C
	if err := decoder.Decode(&cases); err != nil {
		t.Fatal(err)
	}
	if len(cases) == 0 {
		t.Fatalf("%s holds no case", file)
	}
	return cases
}

type failureCase struct {
	Kind         string `json:"kind"`
	Status       int    `json:"status"`
	Code         int    `json:"code"`
	Reason       string `json:"reason"`
	RetryAfterMs int64  `json:"retryAfterMs"`
}

func (f failureCase) failure() failure {
	switch f.Kind {
	case "exchange":
		return exchangeFailure{f.Status, milliseconds(f.RetryAfterMs)}
	case "upgrade":
		return upgradeFailure{f.Status, milliseconds(f.RetryAfterMs)}
	case "closed":
		return socketClosed{f.Code, f.Reason}
	case "unexpected":
		return unexpectedFailure{}
	case "silent":
		return silentSocket{}
	default:
		panic("unknown failure kind " + f.Kind)
	}
}

type causeCase struct {
	Kind      string `json:"kind"`
	Status    int    `json:"status"`
	CloseCode int    `json:"closeCode"`
	ErrorCode string `json:"errorCode"`
}

// The text of an error is not part of the contract, so a cause is compared without it.
func causeOf(err *sdkError) causeCase {
	return causeCase{string(err.kind), err.status, err.closeCode, err.errorCode}
}

func milliseconds(ms int64) time.Duration { return time.Duration(ms) * time.Millisecond }

func different[T comparable](what string, got, want T) string {
	if got == want {
		return ""
	}
	return fmt.Sprintf("%s is %+v, want %+v", what, got, want)
}
