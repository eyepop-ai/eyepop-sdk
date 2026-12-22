package eyepop

import (
	"errors"
	"fmt"
	"strings"
	"testing"
)

type abilityCase struct {
	caseHeader
	Value string    `json:"value"`
	Sends *sentName `json:"sends"`
	Error *struct {
		Kind string `json:"kind"`
	} `json:"error"`
}

type sentName struct {
	Ability     string `json:"ability"`
	AbilityUUID string `json:"abilityUuid"`
}

func TestAnAbilityCaseHasItsStatedOutcome(t *testing.T) {
	replayFixture(t, "ability.json", func(c abilityCase) string {
		ability, abilityUUID, err := abilityName(c.Value)
		if err == nil {
			got := sentName{textOf(ability), textOf(abilityUUID)}
			if c.Sends == nil {
				return fmt.Sprintf("sends %+v, want %s", got, c.Error.Kind)
			}
			return different("the name sent", got, *c.Sends)
		}
		if c.Error == nil {
			return fmt.Sprintf("refused with %q, want %+v", err, *c.Sends)
		}
		var refusal *sdkError
		if !errors.As(err, &refusal) {
			return fmt.Sprintf("refused with a %T", err)
		}
		return different("the kind", string(refusal.kind), c.Error.Kind)
	})
}

func textOf(text *string) string {
	if text == nil {
		return ""
	}
	return *text
}

func TestARefusedAbilityNameIsToldToAddATag(t *testing.T) {
	_, _, err := abilityName("eyepop.person")
	if err == nil || !strings.Contains(err.Error(), "add one, such as eyepop.person:latest") {
		t.Fatalf("the error is %v", err)
	}
}
