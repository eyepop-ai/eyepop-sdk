package eyepop

import (
	"errors"
	"fmt"
	"strings"
	"testing"
	"time"
)

type configCase struct {
	caseHeader
	Env  map[string]string `json:"env"`
	Args struct {
		PipelineURL string `json:"pipelineUrl"`
		AuthURL     string `json:"authUrl"`
		APIKey      string `json:"apiKey"`
		AccountUUID string `json:"accountUuid"`
		GiveUpMs    int64  `json:"giveUpMs"`
	} `json:"args"`
	Config *shownConfig `json:"config"`
	Error  *struct {
		Kind         string   `json:"kind"`
		MessageLacks []string `json:"messageLacks"`
	} `json:"error"`
}

type shownConfig struct {
	PipelineURL string `json:"pipelineUrl"`
	Auth        struct {
		Kind    string `json:"kind"`
		AuthURL string `json:"authUrl"`
		APIKey  string `json:"apiKey"`
	} `json:"auth"`
	AccountUUID string `json:"accountUuid"`
	GiveUpMs    int64  `json:"giveUpMs"`
}

func TestAConfigCaseHasItsStatedOutcome(t *testing.T) {
	replayFixture(t, "config.json", func(c configCase) string {
		got, err := configFromEnvironment(c.Env, configArgs{c.Args.PipelineURL, c.Args.AuthURL, c.Args.APIKey, c.Args.AccountUUID, milliseconds(c.Args.GiveUpMs)})
		if err == nil {
			if c.Config == nil {
				return "built a config, want " + c.Error.Kind
			}
			return different("the config", showConfig(got), *c.Config)
		}
		if c.Error == nil {
			return fmt.Sprintf("refused with %q, want a config", err)
		}
		for _, secret := range c.Error.MessageLacks {
			if strings.Contains(err.Error(), secret) {
				return fmt.Sprintf("the error message echoes %q", secret)
			}
		}
		var refusal *sdkError
		if !errors.As(err, &refusal) {
			return fmt.Sprintf("refused with a %T", err)
		}
		return different("the kind", string(refusal.kind), c.Error.Kind)
	})
}

func showConfig(c config) shownConfig {
	shown := shownConfig{PipelineURL: strings.TrimSuffix(c.pipelineURL, "/"), AccountUUID: c.accountUUID, GiveUpMs: c.giveUpAfter.Milliseconds()}
	switch a := c.auth.(type) {
	case anonymousAuth:
		shown.Auth.Kind = "anonymous"
	case exchangeAuth:
		shown.Auth.Kind = "exchange"
		shown.Auth.AuthURL = strings.TrimSuffix(a.authURL, "/")
		shown.Auth.APIKey = a.apiKey.reveal()
	default:
		panic(fmt.Sprintf("no name for the auth %T", a))
	}
	return shown
}

func TestAPrintedConfigDoesNotShowTheAPIKey(t *testing.T) {
	c, err := configFromEnvironment(map[string]string{"EYEPOP_API_KEY": "fake-key"}, configArgs{})
	if err != nil {
		t.Fatal(err)
	}
	for _, verb := range []string{"%v", "%+v", "%#v", "%s", "%q"} {
		for _, value := range []any{c, &c, c.auth, c.auth.(exchangeAuth).apiKey} {
			if printed := fmt.Sprintf(verb, value); strings.Contains(printed, "fake-key") {
				t.Errorf("%s of a %T shows the key: %s", verb, value, printed)
			}
		}
	}
}

func TestTheGiveUpLimitOfAConfigIsBothTheGiveUpLimitAndTheWaitBound(t *testing.T) {
	got := settingsFrom(config{giveUpAfter: 30 * time.Minute})
	if got.giveUpAfter != 30*time.Minute || got.waitBound != 30*time.Minute {
		t.Errorf("the settings give up after %v and bound a wait at %v", got.giveUpAfter, got.waitBound)
	}
}

func TestPlainHTTPIsForALoopbackHostOnly(t *testing.T) {
	for text, want := range map[string]bool{
		"http://127.8.9.1:9002":        true,
		"http://[::1]:9002":            true,
		"http://LOCALHOST":             true,
		"http://localhost.example.com": false,
		"http://127.0.0.1.example.com": false,
		"http://10.0.0.1":              false,
	} {
		if got := isSafeURL(text); got != want {
			t.Errorf("isSafeURL(%q) = %v, want %v", text, got, want)
		}
	}
}

func TestAURLWithNoHostABadPortOrATrailingSpaceIsRefused(t *testing.T) {
	for _, text := range []string{"https://", "https://:443", "https://example.com:99999", "https:example.com", "https://example.com/a ", "ftp://example.com"} {
		if isSafeURL(text) {
			t.Errorf("isSafeURL(%q) = true", text)
		}
	}
}
