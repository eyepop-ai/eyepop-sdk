package eyepop

import (
	"cmp"
	"fmt"
	"testing"
)

type dispatchCase struct {
	caseHeader
	Handlers []struct {
		ID string `json:"id"`
		On string `json:"on"`
	} `json:"handlers"`
	Notices []struct {
		Message string `json:"message"`
		Event   string `json:"event"`
		Run     string `json:"run"`
	} `json:"notices"`
	Calls []struct {
		Handler string `json:"handler"`
		Run     string `json:"run"`
	} `json:"calls"`
}

func TestADispatchCaseCallsItsStatedHandlers(t *testing.T) {
	replayFixture(t, "dispatch.json", func(c dispatchCase) string {
		var registrations []registration
		for _, h := range c.Handlers {
			registrations = append(registrations, registration{h.ID, h.On})
		}
		var got, want []handlerCall
		for _, n := range c.Notices {
			got = append(got, dispatch(registrations, notice{cmp.Or(n.Message, n.Event), n.Run})...)
		}
		for _, call := range c.Calls {
			want = append(want, handlerCall{call.Handler, call.Run})
		}
		return different("the list of calls", fmt.Sprint(got), fmt.Sprint(want))
	})
}
