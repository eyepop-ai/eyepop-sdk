package eyepop

import (
	"net/netip"
	"net/url"
	"regexp"
	"strconv"
	"strings"
	"time"
)

// config is what a Pipeline needs. One made by configFromEnvironment is valid, and nothing checks it again.
type config struct {
	pipelineURL string
	auth        auth
	// 32 lowercase hex digits, or empty for none.
	accountUUID string
	giveUpAfter time.Duration
}

// auth is a closed union of how a Pipeline gets its token.
type auth interface {
	isAuth()
}

// anonymousAuth is for a pipeline that takes sockets without a token.
type anonymousAuth struct{}

type exchangeAuth struct {
	authURL string
	apiKey  secret
}

func (anonymousAuth) isAuth() {}
func (exchangeAuth) isAuth()  {}

// secret keeps a value out of logs: fmt prints a pointer as an address, at any depth, where it would not call a String method on an unexported field.
type secret struct{ value *string }

func newSecret(value string) secret { return secret{&value} }

func (s secret) reveal() string { return *s.value }

// configArgs holds explicit values, which win over the environment. A blank one counts as unset.
type configArgs struct {
	pipelineURL string
	authURL     string
	apiKey      string
	accountUUID string
	// Zero is unset, the default. It is not read from the environment.
	giveUpAfter time.Duration
}

type deployment struct {
	pipelineURL string
	// Empty when the pipeline takes anonymous sockets.
	authURL string
}

const defaultDeployment = "production"

func deploymentNamed(name string) (deployment, bool) {
	switch name {
	case "production":
		return deployment{pipelineURL: "https://pipeline.eyepop.ai", authURL: "https://compute.eyepop.ai"}, true
	case "local":
		return deployment{pipelineURL: "http://127.0.0.1:9002"}, true
	default:
		return deployment{}, false
	}
}

// configFromEnvironment reads only the map it is given. Its errors never repeat a value, which could be a secret.
func configFromEnvironment(env map[string]string, args configArgs) (config, error) {
	deployed, ok := deploymentNamed(firstSet(env["EYEPOP_ENV"], defaultDeployment))
	if !ok {
		return config{}, invalidConfig("EYEPOP_ENV is not the name of an environment")
	}
	pipelineURL := firstSet(args.pipelineURL, env["EYEPOP_URL"], deployed.pipelineURL)
	if !isSafeURL(pipelineURL) {
		return config{}, invalidConfig("the pipeline URL " + safeURLRule)
	}
	auth, err := authFrom(
		firstSet(args.authURL, env["EYEPOP_AUTH_URL"], deployed.authURL),
		firstSet(args.apiKey, env["EYEPOP_API_KEY"]))
	if err != nil {
		return config{}, err
	}
	accountUUID, ok := normalUUID(firstSet(args.accountUUID, env["EYEPOP_ACCOUNT_UUID"]))
	if !ok {
		return config{}, invalidConfig("the account UUID is not a UUID")
	}
	giveUpAfter := args.giveUpAfter
	if giveUpAfter == 0 {
		giveUpAfter = defaultSettings().giveUpAfter
	}
	if giveUpAfter < 0 {
		return config{}, invalidConfig("the give-up limit must be more than zero")
	}
	return config{pipelineURL: pipelineURL, auth: auth, accountUUID: accountUUID, giveUpAfter: giveUpAfter}, nil
}

func authFrom(authURL, apiKey string) (auth, error) {
	switch {
	case authURL == "" && apiKey == "":
		return anonymousAuth{}, nil
	case authURL == "":
		return nil, invalidConfig("an API key needs an auth URL")
	case apiKey == "":
		return nil, invalidConfig("an auth URL needs an API key: set EYEPOP_API_KEY")
	case !isSafeURL(authURL):
		return nil, invalidConfig("the auth URL " + safeURLRule)
	default:
		return exchangeAuth{authURL: authURL, apiKey: newSecret(apiKey)}, nil
	}
}

func firstSet(values ...string) string {
	for _, value := range values {
		if !isBlank(value) {
			return value
		}
	}
	return ""
}

const safeURLRule = "must be https, or http to a loopback host, and hold no user info"

// Plain http would send the API key or the token in the clear, and a password in a URL would show wherever the URL does.
func isSafeURL(text string) bool {
	parsed, err := url.Parse(text)
	if err != nil || strings.TrimSpace(text) != text || parsed.Hostname() == "" || parsed.User != nil || !isPort(parsed.Port()) {
		return false
	}
	return parsed.Scheme == "https" || parsed.Scheme == "http" && isLoopback(parsed.Hostname())
}

func isPort(text string) bool {
	_, err := strconv.ParseUint(text, 10, 16)
	return text == "" || err == nil
}

func isLoopback(host string) bool {
	address, err := netip.ParseAddr(host)
	return strings.EqualFold(host, "localhost") || err == nil && address.IsLoopback()
}

var uuidForm = regexp.MustCompile(`^(?:[0-9a-f]{32}|[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})$`)

// normalUUID accepts an empty text as no UUID.
func normalUUID(text string) (string, bool) {
	lower := strings.ToLower(text)
	return strings.ReplaceAll(lower, "-", ""), text == "" || uuidForm.MatchString(lower)
}
