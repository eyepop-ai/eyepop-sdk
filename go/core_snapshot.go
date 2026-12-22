package eyepop

import (
	"encoding/json"
	"errors"
)

// The decoders need an id, and the core assigns one only when the command is issued.
const unassignedID = "unassigned"

func newSetPopInput(p pop) (setPopInput, error) {
	copied, err := snapshot(setPop{ID: unassignedID, Pop: p}, setPopFromJSON)
	if err != nil {
		return setPopInput{}, invalidConfig("the pop holds a value the protocol cannot carry")
	}
	return setPopInput{command: copied}, nil
}

// snapshot copies a command through its JSON. The caller can then change its own maps without changing what a reconnect sends,
// and a value that JSON cannot hold is refused here instead of when it is sent.
func snapshot[C command](c C, read func(any) (C, error)) (copied C, err error) {
	// The generated writers dereference a nil component or a nil pointer to one.
	defer func() {
		if recover() != nil {
			err = errors.New("a nil value where the protocol needs one")
		}
	}()
	text, err := json.Marshal(c.ToJSON())
	if err != nil {
		return copied, err
	}
	value, err := parseJSON(string(text))
	if err != nil {
		return copied, err
	}
	return read(value)
}
