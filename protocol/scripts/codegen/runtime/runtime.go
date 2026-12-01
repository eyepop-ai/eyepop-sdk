
package eyepop

import (
	"encoding/json"
	"fmt"
	"math"
	"math/big"
	"strconv"
	"strings"
)

func parseObject(value any) (map[string]any, error) {
	obj, ok := value.(map[string]any)
	if !ok {
		return nil, fmt.Errorf("expected an object, got %v", value)
	}
	return obj, nil
}

func parseString(value any) (string, error) {
	text, ok := value.(string)
	if !ok {
		return "", fmt.Errorf("expected a string, got %v", value)
	}
	return text, nil
}

func wholeInt64(number float64) (int64, bool) {
	if math.IsInf(number, 0) || number != math.Trunc(number) {
		return 0, false
	}
	whole, accuracy := big.NewFloat(number).Int64()
	return whole, accuracy == big.Exact
}

func integerToken(token string) (int64, bool) {
	sign := ""
	if strings.HasPrefix(token, "-") {
		sign, token = "-", token[1:]
	}
	mantissa, exponentText, _ := strings.Cut(strings.ToLower(token), "e")
	whole, fraction, _ := strings.Cut(mantissa, ".")
	digits := strings.TrimLeft(whole+fraction, "0")
	if digits == "" {
		return 0, true
	}
	exponent := int64(0)
	if exponentText != "" {
		parsed, err := strconv.ParseInt(strings.TrimPrefix(exponentText, "+"), 10, 32)
		if err != nil {
			return 0, false
		}
		exponent = parsed
	}
	exponent -= int64(len(fraction))
	trimmed := strings.TrimRight(digits, "0")
	exponent += int64(len(digits) - len(trimmed))
	if exponent < 0 || int64(len(trimmed))+exponent > integerDigits {
		return 0, false
	}
	parsed, err := strconv.ParseInt(sign+trimmed+strings.Repeat("0", int(exponent)), 10, 64)
	return parsed, err == nil
}

func parseInteger(value any) (int64, error) {
	whole, ok := int64(0), false
	switch number := value.(type) {
	case int64:
		whole, ok = number, true
	case int:
		whole, ok = int64(number), true
	case float64:
		whole, ok = wholeInt64(number)
	case json.Number:
		whole, ok = integerToken(string(number))
	}
	if !ok || whole < integerMinimum || whole > integerMaximum {
		return 0, fmt.Errorf("expected an integer from %d to %d, got %v", int64(integerMinimum), int64(integerMaximum), value)
	}
	return whole, nil
}

func parseNumber(value any) (float64, error) {
	switch number := value.(type) {
	case float64:
		if !math.IsInf(number, 0) && !math.IsNaN(number) {
			return number, nil
		}
	case int64:
		return float64(number), nil
	case int:
		return float64(number), nil
	case json.Number:
		if parsed, err := number.Float64(); err == nil {
			return parsed, nil
		}
	}
	return 0, fmt.Errorf("expected a number, got %v", value)
}

func parseBoolean(value any) (bool, error) {
	flag, ok := value.(bool)
	if !ok {
		return false, fmt.Errorf("expected a boolean, got %v", value)
	}
	return flag, nil
}

func parseFree(value any) (map[string]any, error) {
	obj, err := parseObject(value)
	if err != nil {
		return nil, err
	}
	return copyMap(obj), nil
}

type bound struct {
	set   bool
	value float64
}

var noBound = bound{}

func at(value float64) bound {
	return bound{set: true, value: value}
}

func limitNumeric[T int64 | float64](parse func(any) (T, error), minimum, exclusiveMinimum, exclusiveMaximum bound) func(any) (T, error) {
	return func(value any) (T, error) {
		parsed, err := parse(value)
		if err != nil {
			return parsed, err
		}
		size := float64(parsed)
		if (minimum.set && size < minimum.value) ||
			(exclusiveMinimum.set && size <= exclusiveMinimum.value) ||
			(exclusiveMaximum.set && size >= exclusiveMaximum.value) {
			var zero T
			return zero, fmt.Errorf("%v is out of range", value)
		}
		return parsed, nil
	}
}

func limitString(parse func(any) (string, error), minLength int) func(any) (string, error) {
	return func(value any) (string, error) {
		parsed, err := parse(value)
		if err != nil {
			return parsed, err
		}
		if length(parsed) < minLength {
			return "", fmt.Errorf("shorter than %d", minLength)
		}
		return parsed, nil
	}
}

func exactlyOne(obj map[string]any, keys ...string) error {
	present := 0
	for _, key := range keys {
		if _, ok := obj[key]; ok {
			present++
		}
	}
	if present != 1 {
		return fmt.Errorf("expected exactly one of %v, got %d", keys, present)
	}
	return nil
}

func within(value any, levels int) bool {
	var items []any
	switch typed := value.(type) {
	case map[string]any:
		for _, item := range typed {
			items = append(items, item)
		}
	case []any:
		items = typed
	default:
		return true
	}
	if levels == 0 {
		return false
	}
	for _, item := range items {
		if !within(item, levels-1) {
			return false
		}
	}
	return true
}

func putNumber(out map[string]any, key string, number float64) {
	if existing, ok := out[key]; ok {
		if current, err := parseNumber(existing); err == nil && current == number {
			return
		}
	}
	out[key] = number
}

func parseConst(expected string) func(any) (string, error) {
	return func(value any) (string, error) {
		if value != expected {
			return "", fmt.Errorf("expected %q, got %v", expected, value)
		}
		return expected, nil
	}
}

func parseArray[T any](item func(any) (T, error)) func(any) ([]T, error) {
	return func(value any) ([]T, error) {
		elements, ok := value.([]any)
		if !ok {
			return nil, fmt.Errorf("expected an array, got %v", value)
		}
		out := make([]T, 0, len(elements))
		for _, element := range elements {
			parsed, err := item(element)
			if err != nil {
				return nil, err
			}
			out = append(out, parsed)
		}
		return out, nil
	}
}

// One value that cannot be read must not fail the message that holds it: the fallback keeps the raw object.
func tolerant[T any](parse func(any) (T, error), empty func(map[string]any) T) func(any) (T, error) {
	return func(value any) (T, error) {
		parsed, err := parse(value)
		if err == nil {
			return parsed, nil
		}
		obj, objErr := parseObject(value)
		if objErr != nil {
			var zero T
			return zero, objErr
		}
		return empty(obj), nil
	}
}

func required[T any](obj map[string]any, key string, parse func(any) (T, error)) (T, error) {
	value, ok := obj[key]
	if !ok {
		var zero T
		return zero, fmt.Errorf("missing %s", key)
	}
	return parse(value)
}

func optional[T any](obj map[string]any, key string, parse func(any) (T, error)) (*T, error) {
	value, ok := obj[key]
	if !ok {
		return nil, nil
	}
	parsed, err := parse(value)
	if err != nil {
		return nil, err
	}
	return &parsed, nil
}

func optionalNil[T any](obj map[string]any, key string, parse func(any) (T, error)) (T, error) {
	value, ok := obj[key]
	if !ok {
		var zero T
		return zero, nil
	}
	return parse(value)
}

func hasKey(obj map[string]any, key string) bool {
	_, ok := obj[key]
	return ok
}

func deepCopy(value any) any {
	switch typed := value.(type) {
	case map[string]any:
		return copyMap(typed)
	case []any:
		out := make([]any, len(typed))
		for i, element := range typed {
			out[i] = deepCopy(element)
		}
		return out
	default:
		return value
	}
}

func copyMap(source map[string]any) map[string]any {
	out := make(map[string]any, len(source))
	for key, value := range source {
		out[key] = deepCopy(value)
	}
	return out
}

func mapList[T any](items []T, convert func(T) any) []any {
	out := make([]any, 0, len(items))
	for _, item := range items {
		out = append(out, convert(item))
	}
	return out
}
