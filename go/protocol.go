// Types for protocol/schema. No generator writes this file at the moment, so change it together with the schemas.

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

const (
	integerMinimum = -9223372036854775808
	integerMaximum = 9223372036854775807
	integerDigits  = 19
	maxDepth       = 64
)

func length(text string) int {
	return len([]rune(text))
}

type EndMessageReason string

const (
	EndMessageReasonEos       EndMessageReason = "eos"
	EndMessageReasonError     EndMessageReason = "error"
	EndMessageReasonPreempted EndMessageReason = "preempted"
	EndMessageReasonStopped   EndMessageReason = "stopped"
)

func EndMessageReasonFromJSON(value any) (EndMessageReason, error) {
	switch parsed := EndMessageReason(fmt.Sprint(value)); parsed {
	case EndMessageReasonEos, EndMessageReasonError, EndMessageReasonPreempted, EndMessageReasonStopped:
		return parsed, nil
	}
	return "", fmt.Errorf("unexpected value %v", value)
}

type getGraphFormat string

const (
	getGraphFormatDot getGraphFormat = "dot"
	getGraphFormatPng getGraphFormat = "png"
	getGraphFormatPdf getGraphFormat = "pdf"
)

func getGraphFormatFromJSON(value any) (getGraphFormat, error) {
	switch parsed := getGraphFormat(fmt.Sprint(value)); parsed {
	case getGraphFormatDot, getGraphFormatPng, getGraphFormatPdf:
		return parsed, nil
	}
	return "", fmt.Errorf("unexpected value %v", value)
}

type RetryingMessageReason string

const (
	RetryingMessageReasonEos        RetryingMessageReason = "eos"
	RetryingMessageReasonError      RetryingMessageReason = "error"
	RetryingMessageReasonOverloaded RetryingMessageReason = "overloaded"
)

func RetryingMessageReasonFromJSON(value any) (RetryingMessageReason, error) {
	switch parsed := RetryingMessageReason(fmt.Sprint(value)); parsed {
	case RetryingMessageReasonEos, RetryingMessageReasonError, RetryingMessageReasonOverloaded:
		return parsed, nil
	}
	return "", fmt.Errorf("unexpected value %v", value)
}

type setSourceMode string

const (
	setSourceModeQueue   setSourceMode = "queue"
	setSourceModePreempt setSourceMode = "preempt"
)

func setSourceModeFromJSON(value any) (setSourceMode, error) {
	switch parsed := setSourceMode(fmt.Sprint(value)); parsed {
	case setSourceModeQueue, setSourceModePreempt:
		return parsed, nil
	}
	return "", fmt.Errorf("unexpected value %v", value)
}

type ability struct {
	Ability     *string
	AbilityUUID *string
	Params      map[string]any
	Raw         map[string]any
}

func abilityFromJSON(value any) (ability, error) {
	obj, err := parseObject(value)
	if err != nil {
		return ability{}, err
	}
	if err := exactlyOne(obj, "ability", "abilityUuid"); err != nil {
		return ability{}, err
	}
	v0, err := optional(obj, "ability", parseString)
	if err != nil {
		return ability{}, err
	}
	v1, err := optional(obj, "abilityUuid", parseString)
	if err != nil {
		return ability{}, err
	}
	v2, err := optionalNil(obj, "params", parseFree)
	if err != nil {
		return ability{}, err
	}
	return ability{Ability: v0, AbilityUUID: v1, Params: v2, Raw: copyMap(obj)}, nil
}

func (v ability) ToJSON() any {
	out := copyMap(v.Raw)
	if v.Ability != nil {
		out["ability"] = (*v.Ability)
	} else {
		delete(out, "ability")
	}
	if v.AbilityUUID != nil {
		out["abilityUuid"] = (*v.AbilityUUID)
	} else {
		delete(out, "abilityUuid")
	}
	if v.Params != nil {
		out["params"] = deepCopy(v.Params)
	} else {
		delete(out, "params")
	}
	return out
}

type Camera struct {
	Intrinsics  *CameraIntrinsics
	HfovDegrees *float64
	Distortion  *CameraDistortion
	Extrinsics  *CameraExtrinsics
	Raw         map[string]any
}

func CameraFromJSON(value any) (Camera, error) {
	obj, err := parseObject(value)
	if err != nil {
		return Camera{}, err
	}
	if err := exactlyOne(obj, "intrinsics", "hfovDegrees"); err != nil {
		return Camera{}, err
	}
	v0, err := optional(obj, "intrinsics", CameraIntrinsicsFromJSON)
	if err != nil {
		return Camera{}, err
	}
	v1, err := optional(obj, "hfovDegrees", limitNumeric(parseNumber, noBound, at(0), at(180)))
	if err != nil {
		return Camera{}, err
	}
	v2, err := optional(obj, "distortion", CameraDistortionFromJSON)
	if err != nil {
		return Camera{}, err
	}
	v3, err := optional(obj, "extrinsics", CameraExtrinsicsFromJSON)
	if err != nil {
		return Camera{}, err
	}
	return Camera{Intrinsics: v0, HfovDegrees: v1, Distortion: v2, Extrinsics: v3, Raw: copyMap(obj)}, nil
}

func (v Camera) ToJSON() any {
	out := copyMap(v.Raw)
	if v.Intrinsics != nil {
		out["intrinsics"] = (*v.Intrinsics).ToJSON()
	} else {
		delete(out, "intrinsics")
	}
	if v.HfovDegrees != nil {
		putNumber(out, "hfovDegrees", *v.HfovDegrees)
	} else {
		delete(out, "hfovDegrees")
	}
	if v.Distortion != nil {
		out["distortion"] = (*v.Distortion).ToJSON()
	} else {
		delete(out, "distortion")
	}
	if v.Extrinsics != nil {
		out["extrinsics"] = (*v.Extrinsics).ToJSON()
	} else {
		delete(out, "extrinsics")
	}
	return out
}

type CameraDistortion struct {
	K1  *float64
	K2  *float64
	P1  *float64
	P2  *float64
	K3  *float64
	Raw map[string]any
}

func CameraDistortionFromJSON(value any) (CameraDistortion, error) {
	obj, err := parseObject(value)
	if err != nil {
		return CameraDistortion{}, err
	}
	v0, err := optional(obj, "k1", parseNumber)
	if err != nil {
		return CameraDistortion{}, err
	}
	v1, err := optional(obj, "k2", parseNumber)
	if err != nil {
		return CameraDistortion{}, err
	}
	v2, err := optional(obj, "p1", parseNumber)
	if err != nil {
		return CameraDistortion{}, err
	}
	v3, err := optional(obj, "p2", parseNumber)
	if err != nil {
		return CameraDistortion{}, err
	}
	v4, err := optional(obj, "k3", parseNumber)
	if err != nil {
		return CameraDistortion{}, err
	}
	return CameraDistortion{K1: v0, K2: v1, P1: v2, P2: v3, K3: v4, Raw: copyMap(obj)}, nil
}

func (v CameraDistortion) ToJSON() any {
	out := copyMap(v.Raw)
	if v.K1 != nil {
		putNumber(out, "k1", *v.K1)
	} else {
		delete(out, "k1")
	}
	if v.K2 != nil {
		putNumber(out, "k2", *v.K2)
	} else {
		delete(out, "k2")
	}
	if v.P1 != nil {
		putNumber(out, "p1", *v.P1)
	} else {
		delete(out, "p1")
	}
	if v.P2 != nil {
		putNumber(out, "p2", *v.P2)
	} else {
		delete(out, "p2")
	}
	if v.K3 != nil {
		putNumber(out, "k3", *v.K3)
	} else {
		delete(out, "k3")
	}
	return out
}

type CameraExtrinsics struct {
	Rotation    *CameraExtrinsicsRotation
	Translation *CameraExtrinsicsTranslation
	Raw         map[string]any
}

func CameraExtrinsicsFromJSON(value any) (CameraExtrinsics, error) {
	obj, err := parseObject(value)
	if err != nil {
		return CameraExtrinsics{}, err
	}
	v0, err := optional(obj, "rotation", CameraExtrinsicsRotationFromJSON)
	if err != nil {
		return CameraExtrinsics{}, err
	}
	v1, err := optional(obj, "translation", CameraExtrinsicsTranslationFromJSON)
	if err != nil {
		return CameraExtrinsics{}, err
	}
	return CameraExtrinsics{Rotation: v0, Translation: v1, Raw: copyMap(obj)}, nil
}

func (v CameraExtrinsics) ToJSON() any {
	out := copyMap(v.Raw)
	if v.Rotation != nil {
		out["rotation"] = (*v.Rotation).ToJSON()
	} else {
		delete(out, "rotation")
	}
	if v.Translation != nil {
		out["translation"] = (*v.Translation).ToJSON()
	} else {
		delete(out, "translation")
	}
	return out
}

type CameraExtrinsicsRotation struct {
	W   float64
	X   float64
	Y   float64
	Z   float64
	Raw map[string]any
}

func CameraExtrinsicsRotationFromJSON(value any) (CameraExtrinsicsRotation, error) {
	obj, err := parseObject(value)
	if err != nil {
		return CameraExtrinsicsRotation{}, err
	}
	v0, err := required(obj, "w", parseNumber)
	if err != nil {
		return CameraExtrinsicsRotation{}, err
	}
	v1, err := required(obj, "x", parseNumber)
	if err != nil {
		return CameraExtrinsicsRotation{}, err
	}
	v2, err := required(obj, "y", parseNumber)
	if err != nil {
		return CameraExtrinsicsRotation{}, err
	}
	v3, err := required(obj, "z", parseNumber)
	if err != nil {
		return CameraExtrinsicsRotation{}, err
	}
	return CameraExtrinsicsRotation{W: v0, X: v1, Y: v2, Z: v3, Raw: copyMap(obj)}, nil
}

func (v CameraExtrinsicsRotation) ToJSON() any {
	out := copyMap(v.Raw)
	putNumber(out, "w", v.W)
	putNumber(out, "x", v.X)
	putNumber(out, "y", v.Y)
	putNumber(out, "z", v.Z)
	return out
}

type CameraExtrinsicsTranslation struct {
	X   float64
	Y   float64
	Z   float64
	Raw map[string]any
}

func CameraExtrinsicsTranslationFromJSON(value any) (CameraExtrinsicsTranslation, error) {
	obj, err := parseObject(value)
	if err != nil {
		return CameraExtrinsicsTranslation{}, err
	}
	v0, err := required(obj, "x", parseNumber)
	if err != nil {
		return CameraExtrinsicsTranslation{}, err
	}
	v1, err := required(obj, "y", parseNumber)
	if err != nil {
		return CameraExtrinsicsTranslation{}, err
	}
	v2, err := required(obj, "z", parseNumber)
	if err != nil {
		return CameraExtrinsicsTranslation{}, err
	}
	return CameraExtrinsicsTranslation{X: v0, Y: v1, Z: v2, Raw: copyMap(obj)}, nil
}

func (v CameraExtrinsicsTranslation) ToJSON() any {
	out := copyMap(v.Raw)
	putNumber(out, "x", v.X)
	putNumber(out, "y", v.Y)
	putNumber(out, "z", v.Z)
	return out
}

type CameraIntrinsics struct {
	Fx  float64
	Fy  float64
	Cx  float64
	Cy  float64
	Raw map[string]any
}

func CameraIntrinsicsFromJSON(value any) (CameraIntrinsics, error) {
	obj, err := parseObject(value)
	if err != nil {
		return CameraIntrinsics{}, err
	}
	v0, err := required(obj, "fx", parseNumber)
	if err != nil {
		return CameraIntrinsics{}, err
	}
	v1, err := required(obj, "fy", parseNumber)
	if err != nil {
		return CameraIntrinsics{}, err
	}
	v2, err := required(obj, "cx", parseNumber)
	if err != nil {
		return CameraIntrinsics{}, err
	}
	v3, err := required(obj, "cy", parseNumber)
	if err != nil {
		return CameraIntrinsics{}, err
	}
	return CameraIntrinsics{Fx: v0, Fy: v1, Cx: v2, Cy: v3, Raw: copyMap(obj)}, nil
}

func (v CameraIntrinsics) ToJSON() any {
	out := copyMap(v.Raw)
	putNumber(out, "fx", v.Fx)
	putNumber(out, "fy", v.Fy)
	putNumber(out, "cx", v.Cx)
	putNumber(out, "cy", v.Cy)
	return out
}

type Cause struct {
	Kind      string
	Status    *int64
	CloseCode *int64
	ErrorCode *string
	Raw       map[string]any
}

func CauseFromJSON(value any) (Cause, error) {
	obj, err := parseObject(value)
	if err != nil {
		return Cause{}, err
	}
	v0, err := required(obj, "kind", limitString(parseString, 1))
	if err != nil {
		return Cause{}, err
	}
	v1, err := optional(obj, "status", parseInteger)
	if err != nil {
		return Cause{}, err
	}
	v2, err := optional(obj, "closeCode", parseInteger)
	if err != nil {
		return Cause{}, err
	}
	v3, err := optional(obj, "errorCode", parseString)
	if err != nil {
		return Cause{}, err
	}
	return Cause{Kind: v0, Status: v1, CloseCode: v2, ErrorCode: v3, Raw: copyMap(obj)}, nil
}

func (v Cause) ToJSON() any {
	out := copyMap(v.Raw)
	out["kind"] = v.Kind
	if v.Status != nil {
		out["status"] = (*v.Status)
	} else {
		delete(out, "status")
	}
	if v.CloseCode != nil {
		out["closeCode"] = (*v.CloseCode)
	} else {
		delete(out, "closeCode")
	}
	if v.ErrorCode != nil {
		out["errorCode"] = (*v.ErrorCode)
	} else {
		delete(out, "errorCode")
	}
	return out
}

type ClosedEvent struct {
	Raw map[string]any
}

func ClosedEventFromJSON(value any) (ClosedEvent, error) {
	obj, err := parseObject(value)
	if err != nil {
		return ClosedEvent{}, err
	}
	if _, err := required(obj, "type", parseConst("closed")); err != nil {
		return ClosedEvent{}, err
	}

	return ClosedEvent{Raw: copyMap(obj)}, nil
}

func (v ClosedEvent) ToJSON() any {
	out := copyMap(v.Raw)
	out["type"] = "closed"
	return out
}

type ComponentParams struct {
	ComponentID int64
	Values      map[string]any
	Raw         map[string]any
}

func ComponentParamsFromJSON(value any) (ComponentParams, error) {
	obj, err := parseObject(value)
	if err != nil {
		return ComponentParams{}, err
	}
	v0, err := required(obj, "componentId", parseInteger)
	if err != nil {
		return ComponentParams{}, err
	}
	v1, err := required(obj, "values", parseFree)
	if err != nil {
		return ComponentParams{}, err
	}
	return ComponentParams{ComponentID: v0, Values: v1, Raw: copyMap(obj)}, nil
}

func (v ComponentParams) ToJSON() any {
	out := copyMap(v.Raw)
	out["componentId"] = v.ComponentID
	out["values"] = deepCopy(v.Values)
	return out
}

type Contour struct {
	Points  []Point
	Cutouts [][]Point
	Raw     map[string]any
}

func ContourFromJSON(value any) (Contour, error) {
	obj, err := parseObject(value)
	if err != nil {
		return Contour{}, err
	}
	v0, err := optionalNil(obj, "points", parseArray(PointFromJSON))
	if err != nil {
		return Contour{}, err
	}
	v1, err := optionalNil(obj, "cutouts", parseArray(parseArray(PointFromJSON)))
	if err != nil {
		return Contour{}, err
	}
	return Contour{Points: v0, Cutouts: v1, Raw: copyMap(obj)}, nil
}

func (v Contour) ToJSON() any {
	out := copyMap(v.Raw)
	if v.Points != nil {
		out["points"] = mapList(v.Points, func(x Point) any { return x.ToJSON() })
	} else {
		delete(out, "points")
	}
	if v.Cutouts != nil {
		out["cutouts"] = mapList(v.Cutouts, func(x []Point) any { return mapList(x, func(x Point) any { return x.ToJSON() }) })
	} else {
		delete(out, "cutouts")
	}
	return out
}

type credit struct {
	ID     string
	Bytes  int64
	Member *int64
	Raw    map[string]any
}

func creditFromJSON(value any) (credit, error) {
	obj, err := parseObject(value)
	if err != nil {
		return credit{}, err
	}
	if _, err := required(obj, "type", parseConst("credit")); err != nil {
		return credit{}, err
	}
	v0, err := required(obj, "id", limitString(parseString, 1))
	if err != nil {
		return credit{}, err
	}
	v1, err := required(obj, "bytes", limitNumeric(parseInteger, at(0), noBound, noBound))
	if err != nil {
		return credit{}, err
	}
	v2, err := optional(obj, "member", limitNumeric(parseInteger, at(0), noBound, noBound))
	if err != nil {
		return credit{}, err
	}
	return credit{ID: v0, Bytes: v1, Member: v2, Raw: copyMap(obj)}, nil
}

func (v credit) ToJSON() any {
	out := copyMap(v.Raw)
	out["id"] = v.ID
	out["bytes"] = v.Bytes
	if v.Member != nil {
		out["member"] = (*v.Member)
	} else {
		delete(out, "member")
	}
	out["type"] = "credit"
	return out
}

func (credit) isMessage() {}

type Depth struct {
	Width    *int64
	Height   *int64
	Semantic *string
	Values   *string
	World    *string
	Raw      map[string]any
}

func DepthFromJSON(value any) (Depth, error) {
	obj, err := parseObject(value)
	if err != nil {
		return Depth{}, err
	}
	v0, err := optional(obj, "width", parseInteger)
	if err != nil {
		return Depth{}, err
	}
	v1, err := optional(obj, "height", parseInteger)
	if err != nil {
		return Depth{}, err
	}
	v2, err := optional(obj, "semantic", parseString)
	if err != nil {
		return Depth{}, err
	}
	v3, err := optional(obj, "values", parseString)
	if err != nil {
		return Depth{}, err
	}
	v4, err := optional(obj, "world", parseString)
	if err != nil {
		return Depth{}, err
	}
	return Depth{Width: v0, Height: v1, Semantic: v2, Values: v3, World: v4, Raw: copyMap(obj)}, nil
}

func (v Depth) ToJSON() any {
	out := copyMap(v.Raw)
	if v.Width != nil {
		out["width"] = (*v.Width)
	} else {
		delete(out, "width")
	}
	if v.Height != nil {
		out["height"] = (*v.Height)
	} else {
		delete(out, "height")
	}
	if v.Semantic != nil {
		out["semantic"] = (*v.Semantic)
	} else {
		delete(out, "semantic")
	}
	if v.Values != nil {
		out["values"] = (*v.Values)
	} else {
		delete(out, "values")
	}
	if v.World != nil {
		out["world"] = (*v.World)
	} else {
		delete(out, "world")
	}
	return out
}

type done struct {
	Raw map[string]any
}

func doneFromJSON(value any) (done, error) {
	obj, err := parseObject(value)
	if err != nil {
		return done{}, err
	}
	if _, err := required(obj, "type", parseConst("done")); err != nil {
		return done{}, err
	}

	return done{Raw: copyMap(obj)}, nil
}

func (v done) ToJSON() any {
	out := copyMap(v.Raw)
	out["type"] = "done"
	return out
}

func (done) isMessage() {}

type DroppedMessage struct {
	ID    string
	Count int64
	Raw   map[string]any
}

func DroppedMessageFromJSON(value any) (DroppedMessage, error) {
	obj, err := parseObject(value)
	if err != nil {
		return DroppedMessage{}, err
	}
	if _, err := required(obj, "type", parseConst("dropped")); err != nil {
		return DroppedMessage{}, err
	}
	v0, err := required(obj, "id", limitString(parseString, 1))
	if err != nil {
		return DroppedMessage{}, err
	}
	v1, err := required(obj, "count", limitNumeric(parseInteger, at(0), noBound, noBound))
	if err != nil {
		return DroppedMessage{}, err
	}
	return DroppedMessage{ID: v0, Count: v1, Raw: copyMap(obj)}, nil
}

func (v DroppedMessage) ToJSON() any {
	out := copyMap(v.Raw)
	out["id"] = v.ID
	out["count"] = v.Count
	out["type"] = "dropped"
	return out
}

func (DroppedMessage) isMessage()    {}
func (DroppedMessage) isRunMessage() {}

type EndMessage struct {
	ID                string
	Reason            EndMessageReason
	Message           *string
	MilliComputeUnits *int64
	Raw               map[string]any
}

func EndMessageFromJSON(value any) (EndMessage, error) {
	obj, err := parseObject(value)
	if err != nil {
		return EndMessage{}, err
	}
	if _, err := required(obj, "type", parseConst("end")); err != nil {
		return EndMessage{}, err
	}
	v0, err := required(obj, "id", limitString(parseString, 1))
	if err != nil {
		return EndMessage{}, err
	}
	v1, err := required(obj, "reason", EndMessageReasonFromJSON)
	if err != nil {
		return EndMessage{}, err
	}
	v2, err := optional(obj, "message", parseString)
	if err != nil {
		return EndMessage{}, err
	}
	v3, err := optional(obj, "milliComputeUnits", limitNumeric(parseInteger, at(0), noBound, noBound))
	if err != nil {
		return EndMessage{}, err
	}
	return EndMessage{ID: v0, Reason: v1, Message: v2, MilliComputeUnits: v3, Raw: copyMap(obj)}, nil
}

func (v EndMessage) ToJSON() any {
	out := copyMap(v.Raw)
	out["id"] = v.ID
	out["reason"] = string(v.Reason)
	if v.Message != nil {
		out["message"] = (*v.Message)
	} else {
		delete(out, "message")
	}
	if v.MilliComputeUnits != nil {
		out["milliComputeUnits"] = (*v.MilliComputeUnits)
	} else {
		delete(out, "milliComputeUnits")
	}
	out["type"] = "end"
	return out
}

func (EndMessage) isMessage()    {}
func (EndMessage) isRunMessage() {}

type errorMessage struct {
	ID      *string
	Error   string
	Message string
	Raw     map[string]any
}

func errorMessageFromJSON(value any) (errorMessage, error) {
	obj, err := parseObject(value)
	if err != nil {
		return errorMessage{}, err
	}
	if _, err := required(obj, "type", parseConst("error")); err != nil {
		return errorMessage{}, err
	}
	v0, err := optional(obj, "id", limitString(parseString, 1))
	if err != nil {
		return errorMessage{}, err
	}
	v1, err := required(obj, "error", limitString(parseString, 1))
	if err != nil {
		return errorMessage{}, err
	}
	v2, err := required(obj, "message", parseString)
	if err != nil {
		return errorMessage{}, err
	}
	return errorMessage{ID: v0, Error: v1, Message: v2, Raw: copyMap(obj)}, nil
}

func (v errorMessage) ToJSON() any {
	out := copyMap(v.Raw)
	if v.ID != nil {
		out["id"] = (*v.ID)
	} else {
		delete(out, "id")
	}
	out["error"] = v.Error
	out["message"] = v.Message
	out["type"] = "error"
	return out
}

func (errorMessage) isMessage() {}

type FailedEvent struct {
	Cause Cause
	Raw   map[string]any
}

func FailedEventFromJSON(value any) (FailedEvent, error) {
	obj, err := parseObject(value)
	if err != nil {
		return FailedEvent{}, err
	}
	if _, err := required(obj, "type", parseConst("failed")); err != nil {
		return FailedEvent{}, err
	}
	v0, err := required(obj, "cause", CauseFromJSON)
	if err != nil {
		return FailedEvent{}, err
	}
	return FailedEvent{Cause: v0, Raw: copyMap(obj)}, nil
}

func (v FailedEvent) ToJSON() any {
	out := copyMap(v.Raw)
	out["cause"] = v.Cause.ToJSON()
	out["type"] = "failed"
	return out
}

type getGraph struct {
	ID      string
	Format  getGraphFormat
	Verbose *bool
	Raw     map[string]any
}

func getGraphFromJSON(value any) (getGraph, error) {
	obj, err := parseObject(value)
	if err != nil {
		return getGraph{}, err
	}
	if _, err := required(obj, "type", parseConst("getGraph")); err != nil {
		return getGraph{}, err
	}
	v0, err := required(obj, "id", limitString(parseString, 1))
	if err != nil {
		return getGraph{}, err
	}
	v1, err := required(obj, "format", getGraphFormatFromJSON)
	if err != nil {
		return getGraph{}, err
	}
	v2, err := optional(obj, "verbose", parseBoolean)
	if err != nil {
		return getGraph{}, err
	}
	return getGraph{ID: v0, Format: v1, Verbose: v2, Raw: copyMap(obj)}, nil
}

func (v getGraph) ToJSON() any {
	out := copyMap(v.Raw)
	out["id"] = v.ID
	out["format"] = string(v.Format)
	if v.Verbose != nil {
		out["verbose"] = (*v.Verbose)
	} else {
		delete(out, "verbose")
	}
	out["type"] = "getGraph"
	return out
}

func (getGraph) isCommand() {}

type groupMemberUpload struct {
	Upload groupMemberUploadUpload
	Raw    map[string]any
}

func groupMemberUploadFromJSON(value any) (groupMemberUpload, error) {
	obj, err := parseObject(value)
	if err != nil {
		return groupMemberUpload{}, err
	}
	v0, err := required(obj, "upload", groupMemberUploadUploadFromJSON)
	if err != nil {
		return groupMemberUpload{}, err
	}
	return groupMemberUpload{Upload: v0, Raw: copyMap(obj)}, nil
}

func (v groupMemberUpload) ToJSON() any {
	out := copyMap(v.Raw)
	out["upload"] = v.Upload.ToJSON()
	return out
}

func (groupMemberUpload) isGroupMember() {}

type groupMemberUploadUpload struct {
	ContentType string
	Bytes       *int64
	Raw         map[string]any
}

func groupMemberUploadUploadFromJSON(value any) (groupMemberUploadUpload, error) {
	obj, err := parseObject(value)
	if err != nil {
		return groupMemberUploadUpload{}, err
	}
	v0, err := required(obj, "contentType", parseString)
	if err != nil {
		return groupMemberUploadUpload{}, err
	}
	v1, err := optional(obj, "bytes", limitNumeric(parseInteger, at(0), noBound, noBound))
	if err != nil {
		return groupMemberUploadUpload{}, err
	}
	return groupMemberUploadUpload{ContentType: v0, Bytes: v1, Raw: copyMap(obj)}, nil
}

func (v groupMemberUploadUpload) ToJSON() any {
	out := copyMap(v.Raw)
	out["contentType"] = v.ContentType
	if v.Bytes != nil {
		out["bytes"] = (*v.Bytes)
	} else {
		delete(out, "bytes")
	}
	return out
}

type groupMemberUrl struct {
	URL string
	Raw map[string]any
}

func groupMemberUrlFromJSON(value any) (groupMemberUrl, error) {
	obj, err := parseObject(value)
	if err != nil {
		return groupMemberUrl{}, err
	}
	v0, err := required(obj, "url", parseString)
	if err != nil {
		return groupMemberUrl{}, err
	}
	return groupMemberUrl{URL: v0, Raw: copyMap(obj)}, nil
}

func (v groupMemberUrl) ToJSON() any {
	out := copyMap(v.Raw)
	out["url"] = v.URL
	return out
}

func (groupMemberUrl) isGroupMember() {}

type inferenceComponent struct {
	Ability     *string
	AbilityUUID *string
	Params      map[string]any
	ID          *int64
	Raw         map[string]any
}

func inferenceComponentFromJSON(value any) (inferenceComponent, error) {
	obj, err := parseObject(value)
	if err != nil {
		return inferenceComponent{}, err
	}
	if _, err := required(obj, "type", parseConst("inference")); err != nil {
		return inferenceComponent{}, err
	}
	if err := exactlyOne(obj, "ability", "abilityUuid"); err != nil {
		return inferenceComponent{}, err
	}
	v0, err := optional(obj, "ability", parseString)
	if err != nil {
		return inferenceComponent{}, err
	}
	v1, err := optional(obj, "abilityUuid", parseString)
	if err != nil {
		return inferenceComponent{}, err
	}
	v2, err := optionalNil(obj, "params", parseFree)
	if err != nil {
		return inferenceComponent{}, err
	}
	v3, err := optional(obj, "id", parseInteger)
	if err != nil {
		return inferenceComponent{}, err
	}
	return inferenceComponent{Ability: v0, AbilityUUID: v1, Params: v2, ID: v3, Raw: copyMap(obj)}, nil
}

func (v inferenceComponent) ToJSON() any {
	out := copyMap(v.Raw)
	if v.Ability != nil {
		out["ability"] = (*v.Ability)
	} else {
		delete(out, "ability")
	}
	if v.AbilityUUID != nil {
		out["abilityUuid"] = (*v.AbilityUUID)
	} else {
		delete(out, "abilityUuid")
	}
	if v.Params != nil {
		out["params"] = deepCopy(v.Params)
	} else {
		delete(out, "params")
	}
	if v.ID != nil {
		out["id"] = (*v.ID)
	} else {
		delete(out, "id")
	}
	out["type"] = "inference"
	return out
}

func (inferenceComponent) isPopComponent() {}

type Mask struct {
	Width  *int64
	Height *int64
	Stride *int64
	Bitmap *string
	World  *string
	Raw    map[string]any
}

func MaskFromJSON(value any) (Mask, error) {
	obj, err := parseObject(value)
	if err != nil {
		return Mask{}, err
	}
	v0, err := optional(obj, "width", parseInteger)
	if err != nil {
		return Mask{}, err
	}
	v1, err := optional(obj, "height", parseInteger)
	if err != nil {
		return Mask{}, err
	}
	v2, err := optional(obj, "stride", parseInteger)
	if err != nil {
		return Mask{}, err
	}
	v3, err := optional(obj, "bitmap", parseString)
	if err != nil {
		return Mask{}, err
	}
	v4, err := optional(obj, "world", parseString)
	if err != nil {
		return Mask{}, err
	}
	return Mask{Width: v0, Height: v1, Stride: v2, Bitmap: v3, World: v4, Raw: copyMap(obj)}, nil
}

func (v Mask) ToJSON() any {
	out := copyMap(v.Raw)
	if v.Width != nil {
		out["width"] = (*v.Width)
	} else {
		delete(out, "width")
	}
	if v.Height != nil {
		out["height"] = (*v.Height)
	} else {
		delete(out, "height")
	}
	if v.Stride != nil {
		out["stride"] = (*v.Stride)
	} else {
		delete(out, "stride")
	}
	if v.Bitmap != nil {
		out["bitmap"] = (*v.Bitmap)
	} else {
		delete(out, "bitmap")
	}
	if v.World != nil {
		out["world"] = (*v.World)
	} else {
		delete(out, "world")
	}
	return out
}

type OpenedEvent struct {
	Raw map[string]any
}

func OpenedEventFromJSON(value any) (OpenedEvent, error) {
	obj, err := parseObject(value)
	if err != nil {
		return OpenedEvent{}, err
	}
	if _, err := required(obj, "type", parseConst("opened")); err != nil {
		return OpenedEvent{}, err
	}

	return OpenedEvent{Raw: copyMap(obj)}, nil
}

func (v OpenedEvent) ToJSON() any {
	out := copyMap(v.Raw)
	out["type"] = "opened"
	return out
}

type ping struct {
	ID  string
	Raw map[string]any
}

func pingFromJSON(value any) (ping, error) {
	obj, err := parseObject(value)
	if err != nil {
		return ping{}, err
	}
	if _, err := required(obj, "type", parseConst("ping")); err != nil {
		return ping{}, err
	}
	v0, err := required(obj, "id", limitString(parseString, 1))
	if err != nil {
		return ping{}, err
	}
	return ping{ID: v0, Raw: copyMap(obj)}, nil
}

func (v ping) ToJSON() any {
	out := copyMap(v.Raw)
	out["id"] = v.ID
	out["type"] = "ping"
	return out
}

func (ping) isCommand() {}

type Point struct {
	X      *float64
	Y      *float64
	Z      *float64
	WorldX *float64
	WorldY *float64
	WorldZ *float64
	Raw    map[string]any
}

func PointFromJSON(value any) (Point, error) {
	obj, err := parseObject(value)
	if err != nil {
		return Point{}, err
	}
	v0, err := optional(obj, "x", parseNumber)
	if err != nil {
		return Point{}, err
	}
	v1, err := optional(obj, "y", parseNumber)
	if err != nil {
		return Point{}, err
	}
	v2, err := optional(obj, "z", parseNumber)
	if err != nil {
		return Point{}, err
	}
	v3, err := optional(obj, "worldX", parseNumber)
	if err != nil {
		return Point{}, err
	}
	v4, err := optional(obj, "worldY", parseNumber)
	if err != nil {
		return Point{}, err
	}
	v5, err := optional(obj, "worldZ", parseNumber)
	if err != nil {
		return Point{}, err
	}
	return Point{X: v0, Y: v1, Z: v2, WorldX: v3, WorldY: v4, WorldZ: v5, Raw: copyMap(obj)}, nil
}

func (v Point) ToJSON() any {
	out := copyMap(v.Raw)
	if v.X != nil {
		putNumber(out, "x", *v.X)
	} else {
		delete(out, "x")
	}
	if v.Y != nil {
		putNumber(out, "y", *v.Y)
	} else {
		delete(out, "y")
	}
	if v.Z != nil {
		putNumber(out, "z", *v.Z)
	} else {
		delete(out, "z")
	}
	if v.WorldX != nil {
		putNumber(out, "worldX", *v.WorldX)
	} else {
		delete(out, "worldX")
	}
	if v.WorldY != nil {
		putNumber(out, "worldY", *v.WorldY)
	} else {
		delete(out, "worldY")
	}
	if v.WorldZ != nil {
		putNumber(out, "worldZ", *v.WorldZ)
	} else {
		delete(out, "worldZ")
	}
	return out
}

type pong struct {
	ID  string
	Raw map[string]any
}

func pongFromJSON(value any) (pong, error) {
	obj, err := parseObject(value)
	if err != nil {
		return pong{}, err
	}
	if _, err := required(obj, "type", parseConst("pong")); err != nil {
		return pong{}, err
	}
	v0, err := required(obj, "id", limitString(parseString, 1))
	if err != nil {
		return pong{}, err
	}
	return pong{ID: v0, Raw: copyMap(obj)}, nil
}

func (v pong) ToJSON() any {
	out := copyMap(v.Raw)
	out["id"] = v.ID
	out["type"] = "pong"
	return out
}

func (pong) isMessage() {}

type pop struct {
	Components    []popComponent
	PostTransform *string
	Defaults      *SourceDefaults
	DepthMap      *popDepthMap
	Raw           map[string]any
}

func popFromJSON(value any) (pop, error) {
	obj, err := parseObject(value)
	if err != nil {
		return pop{}, err
	}
	v0, err := required(obj, "components", parseArray(popComponentFromJSON))
	if err != nil {
		return pop{}, err
	}
	v1, err := optional(obj, "postTransform", parseString)
	if err != nil {
		return pop{}, err
	}
	v2, err := optional(obj, "defaults", SourceDefaultsFromJSON)
	if err != nil {
		return pop{}, err
	}
	v3, err := optional(obj, "depthMap", popDepthMapFromJSON)
	if err != nil {
		return pop{}, err
	}
	return pop{Components: v0, PostTransform: v1, Defaults: v2, DepthMap: v3, Raw: copyMap(obj)}, nil
}

func (v pop) ToJSON() any {
	out := copyMap(v.Raw)
	out["components"] = mapList(v.Components, func(x popComponent) any { return x.ToJSON() })
	if v.PostTransform != nil {
		out["postTransform"] = (*v.PostTransform)
	} else {
		delete(out, "postTransform")
	}
	if v.Defaults != nil {
		out["defaults"] = (*v.Defaults).ToJSON()
	} else {
		delete(out, "defaults")
	}
	if v.DepthMap != nil {
		out["depthMap"] = (*v.DepthMap).ToJSON()
	} else {
		delete(out, "depthMap")
	}
	return out
}

type popDepthMap struct {
	Ability     *string
	AbilityUUID *string
	ToWorld     *bool
	Raw         map[string]any
}

func popDepthMapFromJSON(value any) (popDepthMap, error) {
	obj, err := parseObject(value)
	if err != nil {
		return popDepthMap{}, err
	}
	if err := exactlyOne(obj, "ability", "abilityUuid"); err != nil {
		return popDepthMap{}, err
	}
	v0, err := optional(obj, "ability", parseString)
	if err != nil {
		return popDepthMap{}, err
	}
	v1, err := optional(obj, "abilityUuid", parseString)
	if err != nil {
		return popDepthMap{}, err
	}
	v2, err := optional(obj, "toWorld", parseBoolean)
	if err != nil {
		return popDepthMap{}, err
	}
	return popDepthMap{Ability: v0, AbilityUUID: v1, ToWorld: v2, Raw: copyMap(obj)}, nil
}

func (v popDepthMap) ToJSON() any {
	out := copyMap(v.Raw)
	if v.Ability != nil {
		out["ability"] = (*v.Ability)
	} else {
		delete(out, "ability")
	}
	if v.AbilityUUID != nil {
		out["abilityUuid"] = (*v.AbilityUUID)
	} else {
		delete(out, "abilityUuid")
	}
	if v.ToWorld != nil {
		out["toWorld"] = (*v.ToWorld)
	} else {
		delete(out, "toWorld")
	}
	return out
}

type PredictedClass struct {
	ClassLabel *string
	Confidence *float64
	Category   *string
	Raw        map[string]any
}

func PredictedClassFromJSON(value any) (PredictedClass, error) {
	obj, err := parseObject(value)
	if err != nil {
		return PredictedClass{}, err
	}
	v0, err := optional(obj, "classLabel", parseString)
	if err != nil {
		return PredictedClass{}, err
	}
	v1, err := optional(obj, "confidence", parseNumber)
	if err != nil {
		return PredictedClass{}, err
	}
	v2, err := optional(obj, "category", parseString)
	if err != nil {
		return PredictedClass{}, err
	}
	return PredictedClass{ClassLabel: v0, Confidence: v1, Category: v2, Raw: copyMap(obj)}, nil
}

func (v PredictedClass) ToJSON() any {
	out := copyMap(v.Raw)
	if v.ClassLabel != nil {
		out["classLabel"] = (*v.ClassLabel)
	} else {
		delete(out, "classLabel")
	}
	if v.Confidence != nil {
		putNumber(out, "confidence", *v.Confidence)
	} else {
		delete(out, "confidence")
	}
	if v.Category != nil {
		out["category"] = (*v.Category)
	} else {
		delete(out, "category")
	}
	return out
}

type PredictedKeyPoint struct {
	X          *float64
	Y          *float64
	Z          *float64
	WorldX     *float64
	WorldY     *float64
	WorldZ     *float64
	ClassLabel *string
	Confidence *float64
	Category   *string
	Visible    *bool
	Raw        map[string]any
}

func PredictedKeyPointFromJSON(value any) (PredictedKeyPoint, error) {
	obj, err := parseObject(value)
	if err != nil {
		return PredictedKeyPoint{}, err
	}
	v0, err := optional(obj, "x", parseNumber)
	if err != nil {
		return PredictedKeyPoint{}, err
	}
	v1, err := optional(obj, "y", parseNumber)
	if err != nil {
		return PredictedKeyPoint{}, err
	}
	v2, err := optional(obj, "z", parseNumber)
	if err != nil {
		return PredictedKeyPoint{}, err
	}
	v3, err := optional(obj, "worldX", parseNumber)
	if err != nil {
		return PredictedKeyPoint{}, err
	}
	v4, err := optional(obj, "worldY", parseNumber)
	if err != nil {
		return PredictedKeyPoint{}, err
	}
	v5, err := optional(obj, "worldZ", parseNumber)
	if err != nil {
		return PredictedKeyPoint{}, err
	}
	v6, err := optional(obj, "classLabel", parseString)
	if err != nil {
		return PredictedKeyPoint{}, err
	}
	v7, err := optional(obj, "confidence", parseNumber)
	if err != nil {
		return PredictedKeyPoint{}, err
	}
	v8, err := optional(obj, "category", parseString)
	if err != nil {
		return PredictedKeyPoint{}, err
	}
	v9, err := optional(obj, "visible", parseBoolean)
	if err != nil {
		return PredictedKeyPoint{}, err
	}
	return PredictedKeyPoint{X: v0, Y: v1, Z: v2, WorldX: v3, WorldY: v4, WorldZ: v5, ClassLabel: v6, Confidence: v7, Category: v8, Visible: v9, Raw: copyMap(obj)}, nil
}

func (v PredictedKeyPoint) ToJSON() any {
	out := copyMap(v.Raw)
	if v.X != nil {
		putNumber(out, "x", *v.X)
	} else {
		delete(out, "x")
	}
	if v.Y != nil {
		putNumber(out, "y", *v.Y)
	} else {
		delete(out, "y")
	}
	if v.Z != nil {
		putNumber(out, "z", *v.Z)
	} else {
		delete(out, "z")
	}
	if v.WorldX != nil {
		putNumber(out, "worldX", *v.WorldX)
	} else {
		delete(out, "worldX")
	}
	if v.WorldY != nil {
		putNumber(out, "worldY", *v.WorldY)
	} else {
		delete(out, "worldY")
	}
	if v.WorldZ != nil {
		putNumber(out, "worldZ", *v.WorldZ)
	} else {
		delete(out, "worldZ")
	}
	if v.ClassLabel != nil {
		out["classLabel"] = (*v.ClassLabel)
	} else {
		delete(out, "classLabel")
	}
	if v.Confidence != nil {
		putNumber(out, "confidence", *v.Confidence)
	} else {
		delete(out, "confidence")
	}
	if v.Category != nil {
		out["category"] = (*v.Category)
	} else {
		delete(out, "category")
	}
	if v.Visible != nil {
		out["visible"] = (*v.Visible)
	} else {
		delete(out, "visible")
	}
	return out
}

type PredictedKeyPoints struct {
	Confidence *float64
	Category   *string
	Points     []PredictedKeyPoint
	Raw        map[string]any
}

func PredictedKeyPointsFromJSON(value any) (PredictedKeyPoints, error) {
	obj, err := parseObject(value)
	if err != nil {
		return PredictedKeyPoints{}, err
	}
	v0, err := optional(obj, "confidence", parseNumber)
	if err != nil {
		return PredictedKeyPoints{}, err
	}
	v1, err := optional(obj, "category", parseString)
	if err != nil {
		return PredictedKeyPoints{}, err
	}
	v2, err := optionalNil(obj, "points", parseArray(PredictedKeyPointFromJSON))
	if err != nil {
		return PredictedKeyPoints{}, err
	}
	return PredictedKeyPoints{Confidence: v0, Category: v1, Points: v2, Raw: copyMap(obj)}, nil
}

func (v PredictedKeyPoints) ToJSON() any {
	out := copyMap(v.Raw)
	if v.Confidence != nil {
		putNumber(out, "confidence", *v.Confidence)
	} else {
		delete(out, "confidence")
	}
	if v.Category != nil {
		out["category"] = (*v.Category)
	} else {
		delete(out, "category")
	}
	if v.Points != nil {
		out["points"] = mapList(v.Points, func(x PredictedKeyPoint) any { return x.ToJSON() })
	} else {
		delete(out, "points")
	}
	return out
}

type PredictedMesh struct {
	Confidence *float64
	Category   *string
	Points     []Point
	Raw        map[string]any
}

func PredictedMeshFromJSON(value any) (PredictedMesh, error) {
	obj, err := parseObject(value)
	if err != nil {
		return PredictedMesh{}, err
	}
	v0, err := optional(obj, "confidence", parseNumber)
	if err != nil {
		return PredictedMesh{}, err
	}
	v1, err := optional(obj, "category", parseString)
	if err != nil {
		return PredictedMesh{}, err
	}
	v2, err := optionalNil(obj, "points", parseArray(PointFromJSON))
	if err != nil {
		return PredictedMesh{}, err
	}
	return PredictedMesh{Confidence: v0, Category: v1, Points: v2, Raw: copyMap(obj)}, nil
}

func (v PredictedMesh) ToJSON() any {
	out := copyMap(v.Raw)
	if v.Confidence != nil {
		putNumber(out, "confidence", *v.Confidence)
	} else {
		delete(out, "confidence")
	}
	if v.Category != nil {
		out["category"] = (*v.Category)
	} else {
		delete(out, "category")
	}
	if v.Points != nil {
		out["points"] = mapList(v.Points, func(x Point) any { return x.ToJSON() })
	} else {
		delete(out, "points")
	}
	return out
}

type PredictedObject struct {
	ClassLabel     *string
	Confidence     *float64
	Category       *string
	X              *float64
	Y              *float64
	Width          *float64
	Height         *float64
	Orientation    *float64
	TrackID        *int64
	GlobalObjectID *int64
	Outline        []Point
	Contours       []Contour
	Mask           *Mask
	Objects        []PredictedObject
	Classes        []PredictedClass
	Texts          []PredictedText
	KeyPoints      []PredictedKeyPoints
	Meshes         []PredictedMesh
	Details        []map[string]any
	Raw            map[string]any
}

func PredictedObjectFromJSON(value any) (PredictedObject, error) {
	obj, err := parseObject(value)
	if err != nil {
		return PredictedObject{}, err
	}
	v0, err := optional(obj, "classLabel", parseString)
	if err != nil {
		return PredictedObject{}, err
	}
	v1, err := optional(obj, "confidence", parseNumber)
	if err != nil {
		return PredictedObject{}, err
	}
	v2, err := optional(obj, "category", parseString)
	if err != nil {
		return PredictedObject{}, err
	}
	v3, err := optional(obj, "x", parseNumber)
	if err != nil {
		return PredictedObject{}, err
	}
	v4, err := optional(obj, "y", parseNumber)
	if err != nil {
		return PredictedObject{}, err
	}
	v5, err := optional(obj, "width", parseNumber)
	if err != nil {
		return PredictedObject{}, err
	}
	v6, err := optional(obj, "height", parseNumber)
	if err != nil {
		return PredictedObject{}, err
	}
	v7, err := optional(obj, "orientation", parseNumber)
	if err != nil {
		return PredictedObject{}, err
	}
	v8, err := optional(obj, "trackId", parseInteger)
	if err != nil {
		return PredictedObject{}, err
	}
	v9, err := optional(obj, "globalObjectId", parseInteger)
	if err != nil {
		return PredictedObject{}, err
	}
	v10, err := optionalNil(obj, "outline", parseArray(PointFromJSON))
	if err != nil {
		return PredictedObject{}, err
	}
	v11, err := optionalNil(obj, "contours", parseArray(ContourFromJSON))
	if err != nil {
		return PredictedObject{}, err
	}
	v12, err := optional(obj, "mask", MaskFromJSON)
	if err != nil {
		return PredictedObject{}, err
	}
	v13, err := optionalNil(obj, "objects", parseArray(PredictedObjectFromJSON))
	if err != nil {
		return PredictedObject{}, err
	}
	v14, err := optionalNil(obj, "classes", parseArray(PredictedClassFromJSON))
	if err != nil {
		return PredictedObject{}, err
	}
	v15, err := optionalNil(obj, "texts", parseArray(PredictedTextFromJSON))
	if err != nil {
		return PredictedObject{}, err
	}
	v16, err := optionalNil(obj, "keyPoints", parseArray(PredictedKeyPointsFromJSON))
	if err != nil {
		return PredictedObject{}, err
	}
	v17, err := optionalNil(obj, "meshes", parseArray(PredictedMeshFromJSON))
	if err != nil {
		return PredictedObject{}, err
	}
	v18, err := optionalNil(obj, "details", parseArray(parseFree))
	if err != nil {
		return PredictedObject{}, err
	}
	return PredictedObject{ClassLabel: v0, Confidence: v1, Category: v2, X: v3, Y: v4, Width: v5, Height: v6, Orientation: v7, TrackID: v8, GlobalObjectID: v9, Outline: v10, Contours: v11, Mask: v12, Objects: v13, Classes: v14, Texts: v15, KeyPoints: v16, Meshes: v17, Details: v18, Raw: copyMap(obj)}, nil
}

func (v PredictedObject) ToJSON() any {
	out := copyMap(v.Raw)
	if v.ClassLabel != nil {
		out["classLabel"] = (*v.ClassLabel)
	} else {
		delete(out, "classLabel")
	}
	if v.Confidence != nil {
		putNumber(out, "confidence", *v.Confidence)
	} else {
		delete(out, "confidence")
	}
	if v.Category != nil {
		out["category"] = (*v.Category)
	} else {
		delete(out, "category")
	}
	if v.X != nil {
		putNumber(out, "x", *v.X)
	} else {
		delete(out, "x")
	}
	if v.Y != nil {
		putNumber(out, "y", *v.Y)
	} else {
		delete(out, "y")
	}
	if v.Width != nil {
		putNumber(out, "width", *v.Width)
	} else {
		delete(out, "width")
	}
	if v.Height != nil {
		putNumber(out, "height", *v.Height)
	} else {
		delete(out, "height")
	}
	if v.Orientation != nil {
		putNumber(out, "orientation", *v.Orientation)
	} else {
		delete(out, "orientation")
	}
	if v.TrackID != nil {
		out["trackId"] = (*v.TrackID)
	} else {
		delete(out, "trackId")
	}
	if v.GlobalObjectID != nil {
		out["globalObjectId"] = (*v.GlobalObjectID)
	} else {
		delete(out, "globalObjectId")
	}
	if v.Outline != nil {
		out["outline"] = mapList(v.Outline, func(x Point) any { return x.ToJSON() })
	} else {
		delete(out, "outline")
	}
	if v.Contours != nil {
		out["contours"] = mapList(v.Contours, func(x Contour) any { return x.ToJSON() })
	} else {
		delete(out, "contours")
	}
	if v.Mask != nil {
		out["mask"] = (*v.Mask).ToJSON()
	} else {
		delete(out, "mask")
	}
	if v.Objects != nil {
		out["objects"] = mapList(v.Objects, func(x PredictedObject) any { return x.ToJSON() })
	} else {
		delete(out, "objects")
	}
	if v.Classes != nil {
		out["classes"] = mapList(v.Classes, func(x PredictedClass) any { return x.ToJSON() })
	} else {
		delete(out, "classes")
	}
	if v.Texts != nil {
		out["texts"] = mapList(v.Texts, func(x PredictedText) any { return x.ToJSON() })
	} else {
		delete(out, "texts")
	}
	if v.KeyPoints != nil {
		out["keyPoints"] = mapList(v.KeyPoints, func(x PredictedKeyPoints) any { return x.ToJSON() })
	} else {
		delete(out, "keyPoints")
	}
	if v.Meshes != nil {
		out["meshes"] = mapList(v.Meshes, func(x PredictedMesh) any { return x.ToJSON() })
	} else {
		delete(out, "meshes")
	}
	if v.Details != nil {
		out["details"] = mapList(v.Details, func(x map[string]any) any { return deepCopy(x) })
	} else {
		delete(out, "details")
	}
	return out
}

type PredictedText struct {
	Text       *string
	Confidence *float64
	Category   *string
	Raw        map[string]any
}

func PredictedTextFromJSON(value any) (PredictedText, error) {
	obj, err := parseObject(value)
	if err != nil {
		return PredictedText{}, err
	}
	v0, err := optional(obj, "text", parseString)
	if err != nil {
		return PredictedText{}, err
	}
	v1, err := optional(obj, "confidence", parseNumber)
	if err != nil {
		return PredictedText{}, err
	}
	v2, err := optional(obj, "category", parseString)
	if err != nil {
		return PredictedText{}, err
	}
	return PredictedText{Text: v0, Confidence: v1, Category: v2, Raw: copyMap(obj)}, nil
}

func (v PredictedText) ToJSON() any {
	out := copyMap(v.Raw)
	if v.Text != nil {
		out["text"] = (*v.Text)
	} else {
		delete(out, "text")
	}
	if v.Confidence != nil {
		putNumber(out, "confidence", *v.Confidence)
	} else {
		delete(out, "confidence")
	}
	if v.Category != nil {
		out["category"] = (*v.Category)
	} else {
		delete(out, "category")
	}
	return out
}

type PredictedTokens struct {
	Confidence *float64
	Category   *string
	Tokens     []int64
	Raw        map[string]any
}

func PredictedTokensFromJSON(value any) (PredictedTokens, error) {
	obj, err := parseObject(value)
	if err != nil {
		return PredictedTokens{}, err
	}
	v0, err := optional(obj, "confidence", parseNumber)
	if err != nil {
		return PredictedTokens{}, err
	}
	v1, err := optional(obj, "category", parseString)
	if err != nil {
		return PredictedTokens{}, err
	}
	v2, err := optionalNil(obj, "tokens", parseArray(parseInteger))
	if err != nil {
		return PredictedTokens{}, err
	}
	return PredictedTokens{Confidence: v0, Category: v1, Tokens: v2, Raw: copyMap(obj)}, nil
}

func (v PredictedTokens) ToJSON() any {
	out := copyMap(v.Raw)
	if v.Confidence != nil {
		putNumber(out, "confidence", *v.Confidence)
	} else {
		delete(out, "confidence")
	}
	if v.Category != nil {
		out["category"] = (*v.Category)
	} else {
		delete(out, "category")
	}
	if v.Tokens != nil {
		out["tokens"] = mapList(v.Tokens, func(x int64) any { return x })
	} else {
		delete(out, "tokens")
	}
	return out
}

type Prediction struct {
	Timestamp         *int64
	Seconds           *float64
	Offset            *int64
	Duration          *int64
	CapturedAt        *int64
	SourceID          *string
	SourceWidth       *int64
	SourceHeight      *int64
	ComputeUnits      *float64
	MilliComputeUnits *int64
	Selected          *bool
	Objects           []PredictedObject
	Classes           []PredictedClass
	Texts             []PredictedText
	KeyPoints         []PredictedKeyPoints
	Meshes            []PredictedMesh
	Depth             *Depth
	Tokens            []PredictedTokens
	Details           []map[string]any
	TrackEvents       []TrackEvent
	Raw               map[string]any
}

func PredictionFromJSON(value any) (Prediction, error) {
	obj, err := parseObject(value)
	if err != nil {
		return Prediction{}, err
	}
	v0, err := optional(obj, "timestamp", parseInteger)
	if err != nil {
		return Prediction{}, err
	}
	v1, err := optional(obj, "seconds", parseNumber)
	if err != nil {
		return Prediction{}, err
	}
	v2, err := optional(obj, "offset", parseInteger)
	if err != nil {
		return Prediction{}, err
	}
	v3, err := optional(obj, "duration", parseInteger)
	if err != nil {
		return Prediction{}, err
	}
	v4, err := optional(obj, "captured_at", parseInteger)
	if err != nil {
		return Prediction{}, err
	}
	v5, err := optional(obj, "source_id", parseString)
	if err != nil {
		return Prediction{}, err
	}
	v6, err := optional(obj, "source_width", parseInteger)
	if err != nil {
		return Prediction{}, err
	}
	v7, err := optional(obj, "source_height", parseInteger)
	if err != nil {
		return Prediction{}, err
	}
	v8, err := optional(obj, "compute_units", parseNumber)
	if err != nil {
		return Prediction{}, err
	}
	v9, err := optional(obj, "milli_compute_units", parseInteger)
	if err != nil {
		return Prediction{}, err
	}
	v10, err := optional(obj, "selected", parseBoolean)
	if err != nil {
		return Prediction{}, err
	}
	v11, err := optionalNil(obj, "objects", parseArray(PredictedObjectFromJSON))
	if err != nil {
		return Prediction{}, err
	}
	v12, err := optionalNil(obj, "classes", parseArray(PredictedClassFromJSON))
	if err != nil {
		return Prediction{}, err
	}
	v13, err := optionalNil(obj, "texts", parseArray(PredictedTextFromJSON))
	if err != nil {
		return Prediction{}, err
	}
	v14, err := optionalNil(obj, "keyPoints", parseArray(PredictedKeyPointsFromJSON))
	if err != nil {
		return Prediction{}, err
	}
	v15, err := optionalNil(obj, "meshes", parseArray(PredictedMeshFromJSON))
	if err != nil {
		return Prediction{}, err
	}
	v16, err := optional(obj, "depth", DepthFromJSON)
	if err != nil {
		return Prediction{}, err
	}
	v17, err := optionalNil(obj, "tokens", parseArray(PredictedTokensFromJSON))
	if err != nil {
		return Prediction{}, err
	}
	v18, err := optionalNil(obj, "details", parseArray(parseFree))
	if err != nil {
		return Prediction{}, err
	}
	v19, err := optionalNil(obj, "track_events", parseArray(TrackEventFromJSON))
	if err != nil {
		return Prediction{}, err
	}
	return Prediction{Timestamp: v0, Seconds: v1, Offset: v2, Duration: v3, CapturedAt: v4, SourceID: v5, SourceWidth: v6, SourceHeight: v7, ComputeUnits: v8, MilliComputeUnits: v9, Selected: v10, Objects: v11, Classes: v12, Texts: v13, KeyPoints: v14, Meshes: v15, Depth: v16, Tokens: v17, Details: v18, TrackEvents: v19, Raw: copyMap(obj)}, nil
}

func (v Prediction) ToJSON() any {
	out := copyMap(v.Raw)
	if v.Timestamp != nil {
		out["timestamp"] = (*v.Timestamp)
	} else {
		delete(out, "timestamp")
	}
	if v.Seconds != nil {
		putNumber(out, "seconds", *v.Seconds)
	} else {
		delete(out, "seconds")
	}
	if v.Offset != nil {
		out["offset"] = (*v.Offset)
	} else {
		delete(out, "offset")
	}
	if v.Duration != nil {
		out["duration"] = (*v.Duration)
	} else {
		delete(out, "duration")
	}
	if v.CapturedAt != nil {
		out["captured_at"] = (*v.CapturedAt)
	} else {
		delete(out, "captured_at")
	}
	if v.SourceID != nil {
		out["source_id"] = (*v.SourceID)
	} else {
		delete(out, "source_id")
	}
	if v.SourceWidth != nil {
		out["source_width"] = (*v.SourceWidth)
	} else {
		delete(out, "source_width")
	}
	if v.SourceHeight != nil {
		out["source_height"] = (*v.SourceHeight)
	} else {
		delete(out, "source_height")
	}
	if v.ComputeUnits != nil {
		putNumber(out, "compute_units", *v.ComputeUnits)
	} else {
		delete(out, "compute_units")
	}
	if v.MilliComputeUnits != nil {
		out["milli_compute_units"] = (*v.MilliComputeUnits)
	} else {
		delete(out, "milli_compute_units")
	}
	if v.Selected != nil {
		out["selected"] = (*v.Selected)
	} else {
		delete(out, "selected")
	}
	if v.Objects != nil {
		out["objects"] = mapList(v.Objects, func(x PredictedObject) any { return x.ToJSON() })
	} else {
		delete(out, "objects")
	}
	if v.Classes != nil {
		out["classes"] = mapList(v.Classes, func(x PredictedClass) any { return x.ToJSON() })
	} else {
		delete(out, "classes")
	}
	if v.Texts != nil {
		out["texts"] = mapList(v.Texts, func(x PredictedText) any { return x.ToJSON() })
	} else {
		delete(out, "texts")
	}
	if v.KeyPoints != nil {
		out["keyPoints"] = mapList(v.KeyPoints, func(x PredictedKeyPoints) any { return x.ToJSON() })
	} else {
		delete(out, "keyPoints")
	}
	if v.Meshes != nil {
		out["meshes"] = mapList(v.Meshes, func(x PredictedMesh) any { return x.ToJSON() })
	} else {
		delete(out, "meshes")
	}
	if v.Depth != nil {
		out["depth"] = (*v.Depth).ToJSON()
	} else {
		delete(out, "depth")
	}
	if v.Tokens != nil {
		out["tokens"] = mapList(v.Tokens, func(x PredictedTokens) any { return x.ToJSON() })
	} else {
		delete(out, "tokens")
	}
	if v.Details != nil {
		out["details"] = mapList(v.Details, func(x map[string]any) any { return deepCopy(x) })
	} else {
		delete(out, "details")
	}
	if v.TrackEvents != nil {
		out["track_events"] = mapList(v.TrackEvents, func(x TrackEvent) any { return x.ToJSON() })
	} else {
		delete(out, "track_events")
	}
	return out
}

type PredictionMessage struct {
	ID         string
	Prediction Prediction
	Raw        map[string]any
}

func PredictionMessageFromJSON(value any) (PredictionMessage, error) {
	obj, err := parseObject(value)
	if err != nil {
		return PredictionMessage{}, err
	}
	if _, err := required(obj, "type", parseConst("prediction")); err != nil {
		return PredictionMessage{}, err
	}
	v0, err := required(obj, "id", limitString(parseString, 1))
	if err != nil {
		return PredictionMessage{}, err
	}
	v1, err := required(obj, "prediction", tolerant(PredictionFromJSON, func(raw map[string]any) Prediction { return Prediction{Raw: copyMap(raw)} }))
	if err != nil {
		return PredictionMessage{}, err
	}
	return PredictionMessage{ID: v0, Prediction: v1, Raw: copyMap(obj)}, nil
}

func (v PredictionMessage) ToJSON() any {
	out := copyMap(v.Raw)
	out["id"] = v.ID
	out["prediction"] = v.Prediction.ToJSON()
	out["type"] = "prediction"
	return out
}

func (PredictionMessage) isMessage()    {}
func (PredictionMessage) isRunMessage() {}

type QueuedMessage struct {
	Position int64
	Waiting  int64
	Raw      map[string]any
}

func QueuedMessageFromJSON(value any) (QueuedMessage, error) {
	obj, err := parseObject(value)
	if err != nil {
		return QueuedMessage{}, err
	}
	if _, err := required(obj, "type", parseConst("queued")); err != nil {
		return QueuedMessage{}, err
	}
	v0, err := required(obj, "position", limitNumeric(parseInteger, at(1), noBound, noBound))
	if err != nil {
		return QueuedMessage{}, err
	}
	v1, err := required(obj, "waiting", limitNumeric(parseInteger, at(1), noBound, noBound))
	if err != nil {
		return QueuedMessage{}, err
	}
	return QueuedMessage{Position: v0, Waiting: v1, Raw: copyMap(obj)}, nil
}

func (v QueuedMessage) ToJSON() any {
	out := copyMap(v.Raw)
	out["position"] = v.Position
	out["waiting"] = v.Waiting
	out["type"] = "queued"
	return out
}

func (QueuedMessage) isRunMessage() {}

type quit struct {
	ID  string
	Raw map[string]any
}

func quitFromJSON(value any) (quit, error) {
	obj, err := parseObject(value)
	if err != nil {
		return quit{}, err
	}
	if _, err := required(obj, "type", parseConst("quit")); err != nil {
		return quit{}, err
	}
	v0, err := required(obj, "id", limitString(parseString, 1))
	if err != nil {
		return quit{}, err
	}
	return quit{ID: v0, Raw: copyMap(obj)}, nil
}

func (v quit) ToJSON() any {
	out := copyMap(v.Raw)
	out["id"] = v.ID
	out["type"] = "quit"
	return out
}

func (quit) isCommand() {}

type rawComponent struct {
	Type string
	Raw  map[string]any
}

func rawComponentFromJSON(value any) (rawComponent, error) {
	obj, err := parseObject(value)
	if err != nil {
		return rawComponent{}, err
	}
	v0, err := required(obj, "type", parseString)
	if err != nil {
		return rawComponent{}, err
	}
	return rawComponent{Type: v0, Raw: copyMap(obj)}, nil
}

func (v rawComponent) ToJSON() any {
	out := copyMap(v.Raw)
	out["type"] = v.Type
	return out
}

func (rawComponent) isPopComponent() {}

type ReconnectedMessage struct {
	Raw map[string]any
}

func ReconnectedMessageFromJSON(value any) (ReconnectedMessage, error) {
	obj, err := parseObject(value)
	if err != nil {
		return ReconnectedMessage{}, err
	}
	if _, err := required(obj, "type", parseConst("reconnected")); err != nil {
		return ReconnectedMessage{}, err
	}

	return ReconnectedMessage{Raw: copyMap(obj)}, nil
}

func (v ReconnectedMessage) ToJSON() any {
	out := copyMap(v.Raw)
	out["type"] = "reconnected"
	return out
}

func (ReconnectedMessage) isRunMessage() {}

type ReconnectingMessage struct {
	Cause   Cause
	Attempt int64
	Delay   int64
	Raw     map[string]any
}

func ReconnectingMessageFromJSON(value any) (ReconnectingMessage, error) {
	obj, err := parseObject(value)
	if err != nil {
		return ReconnectingMessage{}, err
	}
	if _, err := required(obj, "type", parseConst("reconnecting")); err != nil {
		return ReconnectingMessage{}, err
	}
	v0, err := required(obj, "cause", CauseFromJSON)
	if err != nil {
		return ReconnectingMessage{}, err
	}
	v1, err := required(obj, "attempt", limitNumeric(parseInteger, at(1), noBound, noBound))
	if err != nil {
		return ReconnectingMessage{}, err
	}
	v2, err := required(obj, "delay", limitNumeric(parseInteger, at(0), noBound, noBound))
	if err != nil {
		return ReconnectingMessage{}, err
	}
	return ReconnectingMessage{Cause: v0, Attempt: v1, Delay: v2, Raw: copyMap(obj)}, nil
}

func (v ReconnectingMessage) ToJSON() any {
	out := copyMap(v.Raw)
	out["cause"] = v.Cause.ToJSON()
	out["attempt"] = v.Attempt
	out["delay"] = v.Delay
	out["type"] = "reconnecting"
	return out
}

func (ReconnectingMessage) isRunMessage() {}

type result struct {
	ID  string
	Raw map[string]any
}

func resultFromJSON(value any) (result, error) {
	obj, err := parseObject(value)
	if err != nil {
		return result{}, err
	}
	if _, err := required(obj, "type", parseConst("result")); err != nil {
		return result{}, err
	}
	v0, err := required(obj, "id", limitString(parseString, 1))
	if err != nil {
		return result{}, err
	}
	return result{ID: v0, Raw: copyMap(obj)}, nil
}

func (v result) ToJSON() any {
	out := copyMap(v.Raw)
	out["id"] = v.ID
	out["type"] = "result"
	return out
}

func (result) isMessage() {}

type RetryingMessage struct {
	Reason    RetryingMessageReason
	Attempt   int64
	Delay     int64
	ErrorCode *string
	Message   *string
	Raw       map[string]any
}

func RetryingMessageFromJSON(value any) (RetryingMessage, error) {
	obj, err := parseObject(value)
	if err != nil {
		return RetryingMessage{}, err
	}
	if _, err := required(obj, "type", parseConst("retrying")); err != nil {
		return RetryingMessage{}, err
	}
	v0, err := required(obj, "reason", RetryingMessageReasonFromJSON)
	if err != nil {
		return RetryingMessage{}, err
	}
	v1, err := required(obj, "attempt", limitNumeric(parseInteger, at(1), noBound, noBound))
	if err != nil {
		return RetryingMessage{}, err
	}
	v2, err := required(obj, "delay", limitNumeric(parseInteger, at(0), noBound, noBound))
	if err != nil {
		return RetryingMessage{}, err
	}
	v3, err := optional(obj, "errorCode", parseString)
	if err != nil {
		return RetryingMessage{}, err
	}
	v4, err := optional(obj, "message", parseString)
	if err != nil {
		return RetryingMessage{}, err
	}
	return RetryingMessage{Reason: v0, Attempt: v1, Delay: v2, ErrorCode: v3, Message: v4, Raw: copyMap(obj)}, nil
}

func (v RetryingMessage) ToJSON() any {
	out := copyMap(v.Raw)
	out["reason"] = string(v.Reason)
	out["attempt"] = v.Attempt
	out["delay"] = v.Delay
	if v.ErrorCode != nil {
		out["errorCode"] = (*v.ErrorCode)
	} else {
		delete(out, "errorCode")
	}
	if v.Message != nil {
		out["message"] = (*v.Message)
	} else {
		delete(out, "message")
	}
	out["type"] = "retrying"
	return out
}

func (RetryingMessage) isRunMessage() {}

type RoiContour struct {
	Points []RoiContourPoint
	Raw    map[string]any
}

func RoiContourFromJSON(value any) (RoiContour, error) {
	obj, err := parseObject(value)
	if err != nil {
		return RoiContour{}, err
	}
	if _, err := required(obj, "type", parseConst("contour")); err != nil {
		return RoiContour{}, err
	}
	v0, err := required(obj, "points", parseArray(RoiContourPointFromJSON))
	if err != nil {
		return RoiContour{}, err
	}
	return RoiContour{Points: v0, Raw: copyMap(obj)}, nil
}

func (v RoiContour) ToJSON() any {
	out := copyMap(v.Raw)
	out["points"] = mapList(v.Points, func(x RoiContourPoint) any { return x.ToJSON() })
	out["type"] = "contour"
	return out
}

func (RoiContour) isRoi() {}

type RoiContourPoint struct {
	X   float64
	Y   float64
	Raw map[string]any
}

func RoiContourPointFromJSON(value any) (RoiContourPoint, error) {
	obj, err := parseObject(value)
	if err != nil {
		return RoiContourPoint{}, err
	}
	v0, err := required(obj, "x", parseNumber)
	if err != nil {
		return RoiContourPoint{}, err
	}
	v1, err := required(obj, "y", parseNumber)
	if err != nil {
		return RoiContourPoint{}, err
	}
	return RoiContourPoint{X: v0, Y: v1, Raw: copyMap(obj)}, nil
}

func (v RoiContourPoint) ToJSON() any {
	out := copyMap(v.Raw)
	putNumber(out, "x", v.X)
	putNumber(out, "y", v.Y)
	return out
}

type RoiRectangle struct {
	X      float64
	Y      float64
	Width  float64
	Height float64
	Raw    map[string]any
}

func RoiRectangleFromJSON(value any) (RoiRectangle, error) {
	obj, err := parseObject(value)
	if err != nil {
		return RoiRectangle{}, err
	}
	if _, err := required(obj, "type", parseConst("rectangle")); err != nil {
		return RoiRectangle{}, err
	}
	v0, err := required(obj, "x", parseNumber)
	if err != nil {
		return RoiRectangle{}, err
	}
	v1, err := required(obj, "y", parseNumber)
	if err != nil {
		return RoiRectangle{}, err
	}
	v2, err := required(obj, "width", parseNumber)
	if err != nil {
		return RoiRectangle{}, err
	}
	v3, err := required(obj, "height", parseNumber)
	if err != nil {
		return RoiRectangle{}, err
	}
	return RoiRectangle{X: v0, Y: v1, Width: v2, Height: v3, Raw: copyMap(obj)}, nil
}

func (v RoiRectangle) ToJSON() any {
	out := copyMap(v.Raw)
	putNumber(out, "x", v.X)
	putNumber(out, "y", v.Y)
	putNumber(out, "width", v.Width)
	putNumber(out, "height", v.Height)
	out["type"] = "rectangle"
	return out
}

func (RoiRectangle) isRoi() {}

type send struct {
	ID     string
	Credit int64
	Member *int64
	Raw    map[string]any
}

func sendFromJSON(value any) (send, error) {
	obj, err := parseObject(value)
	if err != nil {
		return send{}, err
	}
	if _, err := required(obj, "type", parseConst("send")); err != nil {
		return send{}, err
	}
	v0, err := required(obj, "id", limitString(parseString, 1))
	if err != nil {
		return send{}, err
	}
	v1, err := required(obj, "credit", limitNumeric(parseInteger, at(0), noBound, noBound))
	if err != nil {
		return send{}, err
	}
	v2, err := optional(obj, "member", limitNumeric(parseInteger, at(0), noBound, noBound))
	if err != nil {
		return send{}, err
	}
	return send{ID: v0, Credit: v1, Member: v2, Raw: copyMap(obj)}, nil
}

func (v send) ToJSON() any {
	out := copyMap(v.Raw)
	out["id"] = v.ID
	out["credit"] = v.Credit
	if v.Member != nil {
		out["member"] = (*v.Member)
	} else {
		delete(out, "member")
	}
	out["type"] = "send"
	return out
}

func (send) isMessage() {}

type setPop struct {
	ID  string
	Pop pop
	Raw map[string]any
}

func setPopFromJSON(value any) (setPop, error) {
	obj, err := parseObject(value)
	if err != nil {
		return setPop{}, err
	}
	if _, err := required(obj, "type", parseConst("setPop")); err != nil {
		return setPop{}, err
	}
	v0, err := required(obj, "id", limitString(parseString, 1))
	if err != nil {
		return setPop{}, err
	}
	v1, err := required(obj, "pop", popFromJSON)
	if err != nil {
		return setPop{}, err
	}
	return setPop{ID: v0, Pop: v1, Raw: copyMap(obj)}, nil
}

func (v setPop) ToJSON() any {
	out := copyMap(v.Raw)
	out["id"] = v.ID
	out["pop"] = v.Pop.ToJSON()
	out["type"] = "setPop"
	return out
}

func (setPop) isCommand() {}

type setSource struct {
	ID        string
	URL       *string
	AssetUUID *string
	Upload    *setSourceUpload
	Group     []groupMember
	Params    []ComponentParams
	Fps       *string
	Roi       *Roi
	Camera    *Camera
	Live      *bool
	Mode      *setSourceMode
	Raw       map[string]any
}

func setSourceFromJSON(value any) (setSource, error) {
	obj, err := parseObject(value)
	if err != nil {
		return setSource{}, err
	}
	if _, err := required(obj, "type", parseConst("setSource")); err != nil {
		return setSource{}, err
	}
	if err := exactlyOne(obj, "url", "assetUuid", "upload", "group"); err != nil {
		return setSource{}, err
	}
	v0, err := required(obj, "id", limitString(parseString, 1))
	if err != nil {
		return setSource{}, err
	}
	v1, err := optional(obj, "url", parseString)
	if err != nil {
		return setSource{}, err
	}
	v2, err := optional(obj, "assetUuid", parseString)
	if err != nil {
		return setSource{}, err
	}
	v3, err := optional(obj, "upload", setSourceUploadFromJSON)
	if err != nil {
		return setSource{}, err
	}
	v4, err := optionalNil(obj, "group", parseArray(groupMemberFromJSON))
	if err != nil {
		return setSource{}, err
	}
	v5, err := optionalNil(obj, "params", parseArray(ComponentParamsFromJSON))
	if err != nil {
		return setSource{}, err
	}
	v6, err := optional(obj, "fps", parseString)
	if err != nil {
		return setSource{}, err
	}
	v7, err := optional(obj, "roi", RoiFromJSON)
	if err != nil {
		return setSource{}, err
	}
	v8, err := optional(obj, "camera", CameraFromJSON)
	if err != nil {
		return setSource{}, err
	}
	v9, err := optional(obj, "live", parseBoolean)
	if err != nil {
		return setSource{}, err
	}
	v10, err := optional(obj, "mode", setSourceModeFromJSON)
	if err != nil {
		return setSource{}, err
	}
	return setSource{ID: v0, URL: v1, AssetUUID: v2, Upload: v3, Group: v4, Params: v5, Fps: v6, Roi: v7, Camera: v8, Live: v9, Mode: v10, Raw: copyMap(obj)}, nil
}

func (v setSource) ToJSON() any {
	out := copyMap(v.Raw)
	out["id"] = v.ID
	if v.URL != nil {
		out["url"] = (*v.URL)
	} else {
		delete(out, "url")
	}
	if v.AssetUUID != nil {
		out["assetUuid"] = (*v.AssetUUID)
	} else {
		delete(out, "assetUuid")
	}
	if v.Upload != nil {
		out["upload"] = (*v.Upload).ToJSON()
	} else {
		delete(out, "upload")
	}
	if v.Group != nil {
		out["group"] = mapList(v.Group, func(x groupMember) any { return x.ToJSON() })
	} else {
		delete(out, "group")
	}
	if v.Params != nil {
		out["params"] = mapList(v.Params, func(x ComponentParams) any { return x.ToJSON() })
	} else {
		delete(out, "params")
	}
	if v.Fps != nil {
		out["fps"] = (*v.Fps)
	} else {
		delete(out, "fps")
	}
	if v.Roi != nil {
		out["roi"] = (*v.Roi).ToJSON()
	} else {
		delete(out, "roi")
	}
	if v.Camera != nil {
		out["camera"] = (*v.Camera).ToJSON()
	} else {
		delete(out, "camera")
	}
	if v.Live != nil {
		out["live"] = (*v.Live)
	} else {
		delete(out, "live")
	}
	if v.Mode != nil {
		out["mode"] = string((*v.Mode))
	} else {
		delete(out, "mode")
	}
	out["type"] = "setSource"
	return out
}

func (setSource) isCommand() {}

type setSourceUpload struct {
	ContentType string
	Raw         map[string]any
}

func setSourceUploadFromJSON(value any) (setSourceUpload, error) {
	obj, err := parseObject(value)
	if err != nil {
		return setSourceUpload{}, err
	}
	v0, err := required(obj, "contentType", parseString)
	if err != nil {
		return setSourceUpload{}, err
	}
	return setSourceUpload{ContentType: v0, Raw: copyMap(obj)}, nil
}

func (v setSourceUpload) ToJSON() any {
	out := copyMap(v.Raw)
	out["contentType"] = v.ContentType
	return out
}

type SourceDefaults struct {
	Camera            *Camera
	Fps               *string
	Roi               *Roi
	MotionDetect      *bool
	MotionSensitivity *float64
	MotionThreshold   *float64
	MotionGap         *int64
	MotionGridX       *int64
	MotionGridY       *int64
	Raw               map[string]any
}

func SourceDefaultsFromJSON(value any) (SourceDefaults, error) {
	obj, err := parseObject(value)
	if err != nil {
		return SourceDefaults{}, err
	}
	v0, err := optional(obj, "camera", CameraFromJSON)
	if err != nil {
		return SourceDefaults{}, err
	}
	v1, err := optional(obj, "fps", parseString)
	if err != nil {
		return SourceDefaults{}, err
	}
	v2, err := optional(obj, "roi", RoiFromJSON)
	if err != nil {
		return SourceDefaults{}, err
	}
	v3, err := optional(obj, "motionDetect", parseBoolean)
	if err != nil {
		return SourceDefaults{}, err
	}
	v4, err := optional(obj, "motionSensitivity", parseNumber)
	if err != nil {
		return SourceDefaults{}, err
	}
	v5, err := optional(obj, "motionThreshold", parseNumber)
	if err != nil {
		return SourceDefaults{}, err
	}
	v6, err := optional(obj, "motionGap", parseInteger)
	if err != nil {
		return SourceDefaults{}, err
	}
	v7, err := optional(obj, "motionGridX", parseInteger)
	if err != nil {
		return SourceDefaults{}, err
	}
	v8, err := optional(obj, "motionGridY", parseInteger)
	if err != nil {
		return SourceDefaults{}, err
	}
	return SourceDefaults{Camera: v0, Fps: v1, Roi: v2, MotionDetect: v3, MotionSensitivity: v4, MotionThreshold: v5, MotionGap: v6, MotionGridX: v7, MotionGridY: v8, Raw: copyMap(obj)}, nil
}

func (v SourceDefaults) ToJSON() any {
	out := copyMap(v.Raw)
	if v.Camera != nil {
		out["camera"] = (*v.Camera).ToJSON()
	} else {
		delete(out, "camera")
	}
	if v.Fps != nil {
		out["fps"] = (*v.Fps)
	} else {
		delete(out, "fps")
	}
	if v.Roi != nil {
		out["roi"] = (*v.Roi).ToJSON()
	} else {
		delete(out, "roi")
	}
	if v.MotionDetect != nil {
		out["motionDetect"] = (*v.MotionDetect)
	} else {
		delete(out, "motionDetect")
	}
	if v.MotionSensitivity != nil {
		putNumber(out, "motionSensitivity", *v.MotionSensitivity)
	} else {
		delete(out, "motionSensitivity")
	}
	if v.MotionThreshold != nil {
		putNumber(out, "motionThreshold", *v.MotionThreshold)
	} else {
		delete(out, "motionThreshold")
	}
	if v.MotionGap != nil {
		out["motionGap"] = (*v.MotionGap)
	} else {
		delete(out, "motionGap")
	}
	if v.MotionGridX != nil {
		out["motionGridX"] = (*v.MotionGridX)
	} else {
		delete(out, "motionGridX")
	}
	if v.MotionGridY != nil {
		out["motionGridY"] = (*v.MotionGridY)
	} else {
		delete(out, "motionGridY")
	}
	return out
}

type StartMessage struct {
	ID  string
	Raw map[string]any
}

func StartMessageFromJSON(value any) (StartMessage, error) {
	obj, err := parseObject(value)
	if err != nil {
		return StartMessage{}, err
	}
	if _, err := required(obj, "type", parseConst("start")); err != nil {
		return StartMessage{}, err
	}
	v0, err := required(obj, "id", limitString(parseString, 1))
	if err != nil {
		return StartMessage{}, err
	}
	return StartMessage{ID: v0, Raw: copyMap(obj)}, nil
}

func (v StartMessage) ToJSON() any {
	out := copyMap(v.Raw)
	out["id"] = v.ID
	out["type"] = "start"
	return out
}

func (StartMessage) isMessage()    {}
func (StartMessage) isRunMessage() {}

type stopSource struct {
	ID  string
	Raw map[string]any
}

func stopSourceFromJSON(value any) (stopSource, error) {
	obj, err := parseObject(value)
	if err != nil {
		return stopSource{}, err
	}
	if _, err := required(obj, "type", parseConst("stopSource")); err != nil {
		return stopSource{}, err
	}
	v0, err := required(obj, "id", limitString(parseString, 1))
	if err != nil {
		return stopSource{}, err
	}
	return stopSource{ID: v0, Raw: copyMap(obj)}, nil
}

func (v stopSource) ToJSON() any {
	out := copyMap(v.Raw)
	out["id"] = v.ID
	out["type"] = "stopSource"
	return out
}

func (stopSource) isCommand() {}

type TrackEvent struct {
	TrackID   *int64
	IsEnded   *bool
	StartedAt *int64
	EndedAt   *int64
	Raw       map[string]any
}

func TrackEventFromJSON(value any) (TrackEvent, error) {
	obj, err := parseObject(value)
	if err != nil {
		return TrackEvent{}, err
	}
	v0, err := optional(obj, "track_id", parseInteger)
	if err != nil {
		return TrackEvent{}, err
	}
	v1, err := optional(obj, "is_ended", parseBoolean)
	if err != nil {
		return TrackEvent{}, err
	}
	v2, err := optional(obj, "started_at", parseInteger)
	if err != nil {
		return TrackEvent{}, err
	}
	v3, err := optional(obj, "ended_at", parseInteger)
	if err != nil {
		return TrackEvent{}, err
	}
	return TrackEvent{TrackID: v0, IsEnded: v1, StartedAt: v2, EndedAt: v3, Raw: copyMap(obj)}, nil
}

func (v TrackEvent) ToJSON() any {
	out := copyMap(v.Raw)
	if v.TrackID != nil {
		out["track_id"] = (*v.TrackID)
	} else {
		delete(out, "track_id")
	}
	if v.IsEnded != nil {
		out["is_ended"] = (*v.IsEnded)
	} else {
		delete(out, "is_ended")
	}
	if v.StartedAt != nil {
		out["started_at"] = (*v.StartedAt)
	} else {
		delete(out, "started_at")
	}
	if v.EndedAt != nil {
		out["ended_at"] = (*v.EndedAt)
	} else {
		delete(out, "ended_at")
	}
	return out
}

type uploaded struct {
	ID     string
	Member *int64
	Raw    map[string]any
}

func uploadedFromJSON(value any) (uploaded, error) {
	obj, err := parseObject(value)
	if err != nil {
		return uploaded{}, err
	}
	if _, err := required(obj, "type", parseConst("uploaded")); err != nil {
		return uploaded{}, err
	}
	v0, err := required(obj, "id", limitString(parseString, 1))
	if err != nil {
		return uploaded{}, err
	}
	v1, err := optional(obj, "member", limitNumeric(parseInteger, at(0), noBound, noBound))
	if err != nil {
		return uploaded{}, err
	}
	return uploaded{ID: v0, Member: v1, Raw: copyMap(obj)}, nil
}

func (v uploaded) ToJSON() any {
	out := copyMap(v.Raw)
	out["id"] = v.ID
	if v.Member != nil {
		out["member"] = (*v.Member)
	} else {
		delete(out, "member")
	}
	out["type"] = "uploaded"
	return out
}

func (uploaded) isCommand() {}

type UsageMessage struct {
	ID                string
	MilliComputeUnits int64
	Raw               map[string]any
}

func UsageMessageFromJSON(value any) (UsageMessage, error) {
	obj, err := parseObject(value)
	if err != nil {
		return UsageMessage{}, err
	}
	if _, err := required(obj, "type", parseConst("usage")); err != nil {
		return UsageMessage{}, err
	}
	v0, err := required(obj, "id", limitString(parseString, 1))
	if err != nil {
		return UsageMessage{}, err
	}
	v1, err := required(obj, "milliComputeUnits", limitNumeric(parseInteger, at(0), noBound, noBound))
	if err != nil {
		return UsageMessage{}, err
	}
	return UsageMessage{ID: v0, MilliComputeUnits: v1, Raw: copyMap(obj)}, nil
}

func (v UsageMessage) ToJSON() any {
	out := copyMap(v.Raw)
	out["id"] = v.ID
	out["milliComputeUnits"] = v.MilliComputeUnits
	out["type"] = "usage"
	return out
}

func (UsageMessage) isMessage()    {}
func (UsageMessage) isRunMessage() {}

type command interface {
	ToJSON() any
	isCommand()
}

func commandFromJSON(value any) (command, error) {
	obj, err := parseObject(value)
	if err != nil {
		return nil, err
	}
	if obj["type"] == "setPop" {
		parsed, err := setPopFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "ping" {
		parsed, err := pingFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "setSource" {
		parsed, err := setSourceFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "uploaded" {
		parsed, err := uploadedFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "stopSource" {
		parsed, err := stopSourceFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "getGraph" {
		parsed, err := getGraphFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "quit" {
		parsed, err := quitFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	return nil, fmt.Errorf("no variant matches")
}

type unknownCommand struct {
	Raw map[string]any
}

func (unknownCommand) isCommand() {}

func (u unknownCommand) ToJSON() any {
	return copyMap(u.Raw)
}

func decodeCommand(value any) command {
	if !within(value, maxDepth) {
		return unknownCommand{Raw: map[string]any{}}
	}
	parsed, err := commandFromJSON(value)
	if err != nil {
		raw, _ := value.(map[string]any)
		return unknownCommand{Raw: copyMap(raw)}
	}
	return parsed
}

type groupMember interface {
	ToJSON() any
	isGroupMember()
}

func groupMemberFromJSON(value any) (groupMember, error) {
	obj, err := parseObject(value)
	if err != nil {
		return nil, err
	}
	if hasKey(obj, "url") {
		if err := exactlyOne(obj, "url", "upload"); err != nil {
			return nil, err
		}
		parsed, err := groupMemberUrlFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if hasKey(obj, "upload") {
		if err := exactlyOne(obj, "url", "upload"); err != nil {
			return nil, err
		}
		parsed, err := groupMemberUploadFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	return nil, fmt.Errorf("no variant matches")
}

type message interface {
	ToJSON() any
	isMessage()
}

func messageFromJSON(value any) (message, error) {
	obj, err := parseObject(value)
	if err != nil {
		return nil, err
	}
	if obj["type"] == "result" {
		parsed, err := resultFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "send" {
		parsed, err := sendFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "credit" {
		parsed, err := creditFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "start" {
		parsed, err := StartMessageFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "prediction" {
		parsed, err := PredictionMessageFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "dropped" {
		parsed, err := DroppedMessageFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "usage" {
		parsed, err := UsageMessageFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "end" {
		parsed, err := EndMessageFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "done" {
		parsed, err := doneFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "pong" {
		parsed, err := pongFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "error" {
		parsed, err := errorMessageFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	return nil, fmt.Errorf("no variant matches")
}

type unknownMessage struct {
	Raw map[string]any
}

func (unknownMessage) isMessage() {}

func (u unknownMessage) ToJSON() any {
	return copyMap(u.Raw)
}

func decodeMessage(value any) message {
	if !within(value, maxDepth) {
		return unknownMessage{Raw: map[string]any{}}
	}
	parsed, err := messageFromJSON(value)
	if err != nil {
		raw, _ := value.(map[string]any)
		return unknownMessage{Raw: copyMap(raw)}
	}
	return parsed
}

type popComponent interface {
	ToJSON() any
	isPopComponent()
}

func popComponentFromJSON(value any) (popComponent, error) {
	obj, err := parseObject(value)
	if err != nil {
		return nil, err
	}
	if obj["type"] == "inference" {
		parsed, err := inferenceComponentFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	parsed, err := rawComponentFromJSON(value)
	if err != nil {
		return nil, err
	}
	return parsed, nil
}

type Roi interface {
	ToJSON() any
	isRoi()
}

func RoiFromJSON(value any) (Roi, error) {
	obj, err := parseObject(value)
	if err != nil {
		return nil, err
	}
	if obj["type"] == "rectangle" {
		parsed, err := RoiRectangleFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "contour" {
		parsed, err := RoiContourFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	return nil, fmt.Errorf("no variant matches")
}

type RunMessage interface {
	ToJSON() any
	isRunMessage()
}

func RunMessageFromJSON(value any) (RunMessage, error) {
	obj, err := parseObject(value)
	if err != nil {
		return nil, err
	}
	if obj["type"] == "start" {
		parsed, err := StartMessageFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "prediction" {
		parsed, err := PredictionMessageFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "dropped" {
		parsed, err := DroppedMessageFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "usage" {
		parsed, err := UsageMessageFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "end" {
		parsed, err := EndMessageFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "queued" {
		parsed, err := QueuedMessageFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "retrying" {
		parsed, err := RetryingMessageFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "reconnecting" {
		parsed, err := ReconnectingMessageFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	if obj["type"] == "reconnected" {
		parsed, err := ReconnectedMessageFromJSON(value)
		if err != nil {
			return nil, err
		}
		return parsed, nil
	}
	return nil, fmt.Errorf("no variant matches")
}
