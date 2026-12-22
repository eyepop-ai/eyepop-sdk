package eyepop

import (
	"encoding/binary"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"strings"
)

// frame is a closed union of the two kinds of WebSocket message.
type frame interface {
	isFrame()
}

type textFrame string

type binaryFrame []byte

func (textFrame) isFrame()   {}
func (binaryFrame) isFrame() {}

const (
	chunkKind    byte = 0x01
	combinedKind byte = 0x02
)

func encode(c command) frame {
	return textFrame(commandJSON(c))
}

// A command holds only values that a snapshot already wrote as JSON, or that the core made itself, so writing one cannot fail.
func commandJSON(c command) []byte {
	text, _ := json.Marshal(c.ToJSON())
	return text
}

func chunkFrame(media []byte) frame {
	return append(binaryFrame{chunkKind}, media...)
}

func combinedFrame(header setSource, media []byte) frame {
	text := commandJSON(header)
	bytes := make(binaryFrame, 0, 1+4+len(text)+len(media))
	bytes = append(bytes, combinedKind)
	bytes = binary.BigEndian.AppendUint32(bytes, uint32(len(text)))
	bytes = append(bytes, text...)
	return append(bytes, media...)
}

// decode reads a frame from the server. A type this SDK does not know is an unknownMessage, so a newer server does not break it.
// An error says why the frame is malformed.
func decode(f frame) (message, error) {
	text, ok := f.(textFrame)
	if !ok {
		return nil, errors.New("the server sent a binary frame")
	}
	value, err := parseJSON(string(text))
	if err != nil {
		return nil, errors.New("not JSON")
	}
	object, _ := value.(map[string]any)
	tag, ok := object["type"].(string)
	if !ok {
		return nil, errors.New("not an object with a string type")
	}
	decoded := decodeMessage(object)
	if _, unknown := decoded.(unknownMessage); unknown && isKnownTag(tag) {
		return nil, fmt.Errorf("a %s message is missing a field or holds a wrong one", tag)
	}
	return decoded, nil
}

// isKnownTag asks the generated decoder, so that no second list of the message types exists. Given only a type, the decoder
// reports a missing field for a type it knows, and for any other type the same error as for an empty one.
func isKnownTag(tag string) bool {
	_, unmatched := messageFromJSON(map[string]any{"type": ""})
	_, err := messageFromJSON(map[string]any{"type": tag})
	return err == nil || err.Error() != unmatched.Error()
}

// parseJSON keeps every number as it was written, because a float64 cannot hold every int64.
func parseJSON(text string) (any, error) {
	decoder := json.NewDecoder(strings.NewReader(text))
	decoder.UseNumber()
	var value any
	if err := decoder.Decode(&value); err != nil {
		return nil, err
	}
	if _, err := decoder.Token(); err != io.EOF {
		return nil, errors.New("text after the JSON value")
	}
	return value, nil
}
