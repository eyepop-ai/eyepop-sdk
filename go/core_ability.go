package eyepop

import (
	"regexp"
	"strings"
)

var uuidText = regexp.MustCompile(`^(?:[0-9a-fA-F]{32}|[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12})$`)

// abilityName returns the one name a caller gives an ability, unchanged, as the field it is sent in: the server keeps an alias and a
// UUID apart. The other field is nil.
func abilityName(name string) (ability, abilityUUID *string, err error) {
	switch {
	case strings.Contains(name, ":"):
		return &name, nil, nil
	case uuidText.MatchString(name):
		return nil, &name, nil
	default:
		return nil, nil, invalidConfig("an ability that is not a UUID needs a tag: add one, such as eyepop.person:latest")
	}
}
