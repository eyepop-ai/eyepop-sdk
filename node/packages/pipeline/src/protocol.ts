// Generated from protocol/schema by protocol/scripts/generate.py. Do not edit.
export type JsonObject = { [key: string]: unknown }
export type Integer = number | bigint
type Reader<T> = (value: unknown) => T
type Variants<T> = ReadonlyArray<readonly [(obj: JsonObject) => boolean, Reader<T>]>
type Decimal = { negative: boolean; digits: string; exponent: number }

export class DecodeError extends Error {
  override name = 'DecodeError'
}

// A JSON number that a double cannot hold exactly, kept as the text it was written with so that it re-encodes unchanged.
export class ExactNumber {
  readonly source: string

  constructor(source: string) {
    this.source = source
  }
}

const NUMBER_TOKEN = /^(-?)(\d+)(?:\.(\d+))?(?:[eE]([+-]?\d+))?$/

function decimalOf(token: string): Decimal | undefined {
  const parts = NUMBER_TOKEN.exec(token)
  if (!parts) return undefined
  const [, sign, whole, fraction = '', exponentText = '0'] = parts
  const significant = (whole + fraction).replace(/^0+/, '')
  if (significant === '') return { negative: false, digits: '', exponent: 0 }
  const trimmed = significant.replace(/0+$/, '')
  const exponent = Number(exponentText) - fraction.length + (significant.length - trimmed.length)
  return { negative: sign === '-', digits: trimmed, exponent }
}

function sameDecimal(a: Decimal | undefined, b: Decimal | undefined): boolean {
  return a !== undefined && b !== undefined && a.negative === b.negative && a.digits === b.digits && a.exponent === b.exponent
}

function wholeValue(decimal: Decimal): bigint | undefined {
  if (decimal.digits === '') return 0n
  if (decimal.exponent < 0 || decimal.digits.length + decimal.exponent > INTEGER_DIGITS) return undefined
  const magnitude = BigInt(decimal.digits + '0'.repeat(decimal.exponent))
  return decimal.negative ? -magnitude : magnitude
}

// Reads JSON text keeping every number exact: a number a double holds as written stays a number, any other becomes an ExactNumber.
export function parseJson(text: string): unknown {
  const reviver = (_key: string, value: unknown, context: { source: string }): unknown =>
    typeof value === 'number' && !sameDecimal(decimalOf(context.source), decimalOf(String(value)))
      ? new ExactNumber(context.source)
      : value
  try {
    return JSON.parse(text, reviver as Parameters<typeof JSON.parse>[1])
  } catch (error) {
    if (!(error instanceof RangeError)) throw error
    // A reviver recurses on the native stack. Text nested deeply enough to overflow it is far past MAX_DEPTH, so no decoder reads it.
    return JSON.parse(text)
  }
}

// Node 22 has JSON.rawJSON, which the TypeScript library does not declare yet.
const rawJSON = (JSON as unknown as { rawJSON: (text: string) => object }).rawJSON

// Writes JSON text, giving a bigint and an ExactNumber their exact digits.
export function stringifyJson(value: unknown): string {
  return JSON.stringify(value, (_key, item: unknown) =>
    typeof item === 'bigint' ? rawJSON(String(item)) : item instanceof ExactNumber ? rawJSON(item.source) : item,
  )
}

function isObject(value: unknown): value is JsonObject {
  return typeof value === 'object' && value !== null && !Array.isArray(value) && !(value instanceof ExactNumber)
}

function describe(value: unknown): string {
  return value instanceof ExactNumber ? value.source : typeof value === 'bigint' ? String(value) : (JSON.stringify(value) ?? String(value))
}

function readObject(value: unknown): JsonObject {
  if (!isObject(value)) throw new DecodeError(`expected an object, got ${describe(value)}`)
  return value
}

function required<T>(obj: JsonObject, key: string, read: Reader<T>): T {
  if (!Object.hasOwn(obj, key)) throw new DecodeError(`missing ${key}`)
  return read(obj[key])
}

function optional<T>(obj: JsonObject, key: string, read: Reader<T>): T | undefined {
  return Object.hasOwn(obj, key) ? read(obj[key]) : undefined
}

function readString(value: unknown): string {
  if (typeof value !== 'string') throw new DecodeError(`expected a string, got ${describe(value)}`)
  return value
}

function readInteger(value: unknown): Integer {
  let whole: bigint | undefined
  if (typeof value === 'bigint') whole = value
  else if (typeof value === 'number' && Number.isInteger(value)) whole = BigInt(value)
  else if (value instanceof ExactNumber) {
    const decimal = decimalOf(value.source)
    whole = decimal && wholeValue(decimal)
  }
  if (whole === undefined || whole < INTEGER_MINIMUM || whole > INTEGER_MAXIMUM) {
    throw new DecodeError(`expected an integer from ${INTEGER_MINIMUM} to ${INTEGER_MAXIMUM}, got ${describe(value)}`)
  }
  return Number.isSafeInteger(Number(whole)) ? Number(whole) : whole
}

function readNumber(value: unknown): number {
  const number =
    typeof value === 'number' || typeof value === 'bigint'
      ? Number(value)
      : value instanceof ExactNumber
        ? Number(value.source)
        : undefined
  if (number === undefined || !Number.isFinite(number)) throw new DecodeError(`expected a number, got ${describe(value)}`)
  return number
}

function readBoolean(value: unknown): boolean {
  if (typeof value !== 'boolean') throw new DecodeError(`expected a boolean, got ${describe(value)}`)
  return value
}

function readFree(value: unknown): JsonObject {
  return copyObject(readObject(value))
}

function literal<const T extends string>(expected: T): Reader<T> {
  return (value) => {
    if (value !== expected) throw new DecodeError(`expected "${expected}", got ${describe(value)}`)
    return expected
  }
}

function oneOf<const T extends string>(allowed: readonly T[]): Reader<T> {
  return (value) => {
    if (typeof value !== 'string' || !(allowed as readonly string[]).includes(value)) {
      throw new DecodeError(`expected one of ${allowed.join(', ')}, got ${describe(value)}`)
    }
    return value as T
  }
}

function readArray<T>(item: Reader<T>): Reader<readonly T[]> {
  return (value) => {
    if (!Array.isArray(value)) throw new DecodeError(`expected an array, got ${describe(value)}`)
    return value.map(item)
  }
}

type NumericLimits = { minimum?: number; exclusiveMinimum?: number; exclusiveMaximum?: number }

function limitNumeric<T extends Integer>(read: Reader<T>, limits: NumericLimits): Reader<T> {
  return (value) => {
    const parsed = read(value)
    const size = Number(parsed)
    if (
      (limits.minimum !== undefined && size < limits.minimum) ||
      (limits.exclusiveMinimum !== undefined && size <= limits.exclusiveMinimum) ||
      (limits.exclusiveMaximum !== undefined && size >= limits.exclusiveMaximum)
    ) {
      throw new DecodeError(`${describe(value)} is out of range`)
    }
    return parsed
  }
}

function limitString(read: Reader<string>, minLength: number): Reader<string> {
  return (value) => {
    const parsed = read(value)
    if (length(parsed) < minLength) throw new DecodeError(`shorter than ${minLength}`)
    return parsed
  }
}

function exactlyOne(obj: JsonObject, keys: readonly string[]): void {
  const present = keys.filter((key) => Object.hasOwn(obj, key))
  if (present.length !== 1) throw new DecodeError(`expected exactly one of ${keys.join(', ')}, got ${present.length}`)
}

// One value that cannot be read must not fail the message that holds it: the fallback keeps the raw JSON.
function tolerant<T>(read: Reader<T>, empty: (raw: JsonObject) => T): Reader<T> {
  return (value) => {
    try {
      return read(value)
    } catch (error) {
      if (!(error instanceof DecodeError)) throw error
      return empty(readFree(value))
    }
  }
}

function tag(expected: string): (obj: JsonObject) => boolean {
  return (obj) => obj.type === expected
}

function key(name: string, selectors: readonly string[]): (obj: JsonObject) => boolean {
  return (obj) => {
    if (Object.hasOwn(obj, name)) exactlyOne(obj, selectors)
    return Object.hasOwn(obj, name)
  }
}

function always(): boolean {
  return true
}

function dispatch<T>(value: unknown, variants: Variants<T>): T {
  const obj = readObject(value)
  for (const [matches, read] of variants) {
    if (matches(obj)) return read(obj)
  }
  throw new DecodeError('no variant matches')
}

function within(value: unknown, levels: number): boolean {
  const children = Array.isArray(value) ? value : isObject(value) ? Object.values(value) : undefined
  return children === undefined || (levels > 0 && children.every((child) => within(child, levels - 1)))
}

function wellFormed(value: unknown): boolean {
  if (typeof value === 'string') return value.isWellFormed()
  if (Array.isArray(value)) return value.every(wellFormed)
  if (isObject(value)) return Object.entries(value).every(([name, item]) => name.isWellFormed() && wellFormed(item))
  return true
}

function deepCopy(value: unknown): unknown {
  if (Array.isArray(value)) return value.map(deepCopy)
  return isObject(value) ? copyObject(value) : value
}

function copyObject(source: Readonly<JsonObject>): JsonObject {
  return Object.fromEntries(Object.entries(source).map(([name, item]) => [name, deepCopy(item)]))
}

function numericValue(value: unknown): number | undefined {
  return typeof value === 'number' || typeof value === 'bigint' || value instanceof ExactNumber ? Number(value instanceof ExactNumber ? value.source : value) : undefined
}

// A number the retained JSON already holds with this value keeps its own spelling.
function putNumber(out: JsonObject, name: string, number: number): void {
  if (numericValue(out[name]) !== number) out[name] = number
}

const INTEGER_MINIMUM = -9223372036854775808n
const INTEGER_MAXIMUM = 9223372036854775807n
const INTEGER_DIGITS = 19
const MAX_DEPTH = 64

export function length(text: string): number {
  return [...text].length
}

// What a caller can name; the package entry point exports exactly these types.
export const publicNames: ReadonlySet<string> = new Set(['Camera', 'CameraDistortion', 'CameraExtrinsics', 'CameraExtrinsicsRotation', 'CameraExtrinsicsTranslation', 'CameraIntrinsics', 'Cause', 'ClosedEvent', 'ComponentParams', 'Contour', 'Depth', 'DroppedMessage', 'EndMessage', 'EndMessageReason', 'FailedEvent', 'Mask', 'OpenedEvent', 'Point', 'PredictedClass', 'PredictedKeyPoint', 'PredictedKeyPoints', 'PredictedMesh', 'PredictedObject', 'PredictedText', 'PredictedTokens', 'Prediction', 'PredictionMessage', 'QueuedMessage', 'ReconnectedMessage', 'ReconnectingMessage', 'RetryingMessage', 'RetryingMessageReason', 'Roi', 'RoiContour', 'RoiContourPoint', 'RoiRectangle', 'RunMessage', 'SourceDefaults', 'StartMessage', 'TrackEvent', 'UsageMessage'])

/** Why the source ended. */
export type EndMessageReason = 'eos' | 'error' | 'preempted' | 'stopped'

export type GetGraphFormat = 'dot' | 'png' | 'pdf'

/** Why the source is sent again. */
export type RetryingMessageReason = 'eos' | 'error' | 'overloaded'

export type SetSourceMode = 'queue' | 'preempt'

export interface Ability {
  readonly ability?: string
  readonly abilityUuid?: string
  readonly params?: JsonObject
  /** The JSON object this value was read from. `encodeAbility` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeAbility(value: unknown): Ability {
  const obj = readObject(value)
  exactlyOne(obj, ['ability', 'abilityUuid'])
  return {
    ability: optional(obj, 'ability', readString),
    abilityUuid: optional(obj, 'abilityUuid', readString),
    params: optional(obj, 'params', readFree),
    raw: copyObject(obj),
  }
}

export function encodeAbility(value: Ability): JsonObject {
  const out = copyObject(value.raw)
  if (value.ability !== undefined) {
    out['ability'] = value.ability
  } else {
    delete out['ability']
  }
  if (value.abilityUuid !== undefined) {
    out['abilityUuid'] = value.abilityUuid
  } else {
    delete out['abilityUuid']
  }
  if (value.params !== undefined) {
    out['params'] = copyObject(value.params)
  } else {
    delete out['params']
  }
  return out
}

/** The lens as a pinhole model. The values are fractions of the frame, not pixels. */
export interface CameraIntrinsics {
  /** Focal length as a fraction of the frame width. */
  readonly fx: number
  /** Focal length as a fraction of the frame height. */
  readonly fy: number
  /** Principal point across the frame, as a fraction of the width from 0 to 1. A centred lens is 0.5. */
  readonly cx: number
  /** Principal point down the frame, as a fraction of the height from 0 to 1. A centred lens is 0.5. */
  readonly cy: number
  /** The JSON object this value was read from. `encodeCameraIntrinsics` starts from it, so members the typed fields do not name are kept. Leave it out of a value you build. */
  readonly raw?: JsonObject
}

export function decodeCameraIntrinsics(value: unknown): CameraIntrinsics {
  const obj = readObject(value)
  return {
    fx: required(obj, 'fx', readNumber),
    fy: required(obj, 'fy', readNumber),
    cx: required(obj, 'cx', readNumber),
    cy: required(obj, 'cy', readNumber),
    raw: copyObject(obj),
  }
}

export function encodeCameraIntrinsics(value: CameraIntrinsics): JsonObject {
  const out = copyObject(value.raw ?? {})
  putNumber(out, 'fx', value.fx)
  putNumber(out, 'fy', value.fy)
  putNumber(out, 'cx', value.cx)
  putNumber(out, 'cy', value.cy)
  return out
}

/** OpenCV Brown-Conrady lens distortion coefficients. All zero, which is also the default, is a rectilinear lens. */
export interface CameraDistortion {
  /** First radial coefficient. */
  readonly k1?: number
  /** Second radial coefficient. */
  readonly k2?: number
  /** First tangential coefficient. */
  readonly p1?: number
  /** Second tangential coefficient. */
  readonly p2?: number
  /** Third radial coefficient. */
  readonly k3?: number
  /** The JSON object this value was read from. `encodeCameraDistortion` starts from it, so members the typed fields do not name are kept. Leave it out of a value you build. */
  readonly raw?: JsonObject
}

export function decodeCameraDistortion(value: unknown): CameraDistortion {
  const obj = readObject(value)
  return {
    k1: optional(obj, 'k1', readNumber),
    k2: optional(obj, 'k2', readNumber),
    p1: optional(obj, 'p1', readNumber),
    p2: optional(obj, 'p2', readNumber),
    k3: optional(obj, 'k3', readNumber),
    raw: copyObject(obj),
  }
}

export function encodeCameraDistortion(value: CameraDistortion): JsonObject {
  const out = copyObject(value.raw ?? {})
  if (value.k1 !== undefined) {
    putNumber(out, 'k1', value.k1)
  } else {
    delete out['k1']
  }
  if (value.k2 !== undefined) {
    putNumber(out, 'k2', value.k2)
  } else {
    delete out['k2']
  }
  if (value.p1 !== undefined) {
    putNumber(out, 'p1', value.p1)
  } else {
    delete out['p1']
  }
  if (value.p2 !== undefined) {
    putNumber(out, 'p2', value.p2)
  } else {
    delete out['p2']
  }
  if (value.k3 !== undefined) {
    putNumber(out, 'k3', value.k3)
  } else {
    delete out['k3']
  }
  return out
}

/** The camera's rotation as a unit quaternion. */
export interface CameraExtrinsicsRotation {
  /** Scalar part of the quaternion. */
  readonly w: number
  /** X part of the quaternion. */
  readonly x: number
  /** Y part of the quaternion. */
  readonly y: number
  /** Z part of the quaternion. */
  readonly z: number
  /** The JSON object this value was read from. `encodeCameraExtrinsicsRotation` starts from it, so members the typed fields do not name are kept. Leave it out of a value you build. */
  readonly raw?: JsonObject
}

export function decodeCameraExtrinsicsRotation(value: unknown): CameraExtrinsicsRotation {
  const obj = readObject(value)
  return {
    w: required(obj, 'w', readNumber),
    x: required(obj, 'x', readNumber),
    y: required(obj, 'y', readNumber),
    z: required(obj, 'z', readNumber),
    raw: copyObject(obj),
  }
}

export function encodeCameraExtrinsicsRotation(value: CameraExtrinsicsRotation): JsonObject {
  const out = copyObject(value.raw ?? {})
  putNumber(out, 'w', value.w)
  putNumber(out, 'x', value.x)
  putNumber(out, 'y', value.y)
  putNumber(out, 'z', value.z)
  return out
}

/** Where the camera sits, in metres. */
export interface CameraExtrinsicsTranslation {
  /** X position in metres. */
  readonly x: number
  /** Y position in metres. */
  readonly y: number
  /** Z position in metres. */
  readonly z: number
  /** The JSON object this value was read from. `encodeCameraExtrinsicsTranslation` starts from it, so members the typed fields do not name are kept. Leave it out of a value you build. */
  readonly raw?: JsonObject
}

export function decodeCameraExtrinsicsTranslation(value: unknown): CameraExtrinsicsTranslation {
  const obj = readObject(value)
  return {
    x: required(obj, 'x', readNumber),
    y: required(obj, 'y', readNumber),
    z: required(obj, 'z', readNumber),
    raw: copyObject(obj),
  }
}

export function encodeCameraExtrinsicsTranslation(value: CameraExtrinsicsTranslation): JsonObject {
  const out = copyObject(value.raw ?? {})
  putNumber(out, 'x', value.x)
  putNumber(out, 'y', value.y)
  putNumber(out, 'z', value.z)
  return out
}

/** Where the camera stands in the world, as a camera-to-world pose. Without it, world coordinates are in the camera's own frame. */
export interface CameraExtrinsics {
  /** The camera's rotation as a unit quaternion. */
  readonly rotation?: CameraExtrinsicsRotation
  /** Where the camera sits, in metres. */
  readonly translation?: CameraExtrinsicsTranslation
  /** The JSON object this value was read from. `encodeCameraExtrinsics` starts from it, so members the typed fields do not name are kept. Leave it out of a value you build. */
  readonly raw?: JsonObject
}

export function decodeCameraExtrinsics(value: unknown): CameraExtrinsics {
  const obj = readObject(value)
  return {
    rotation: optional(obj, 'rotation', decodeCameraExtrinsicsRotation),
    translation: optional(obj, 'translation', decodeCameraExtrinsicsTranslation),
    raw: copyObject(obj),
  }
}

export function encodeCameraExtrinsics(value: CameraExtrinsics): JsonObject {
  const out = copyObject(value.raw ?? {})
  if (value.rotation !== undefined) {
    out['rotation'] = encodeCameraExtrinsicsRotation(value.rotation)
  } else {
    delete out['rotation']
  }
  if (value.translation !== undefined) {
    out['translation'] = encodeCameraExtrinsicsTranslation(value.translation)
  } else {
    delete out['translation']
  }
  return out
}

/** Calibration of the camera that made a source, used to turn depth into world coordinates. Exactly one of the intrinsics and the horizontal field of view describes the lens. */
export interface Camera {
  /** The lens as a pinhole model. The values are fractions of the frame, not pixels. */
  readonly intrinsics?: CameraIntrinsics
  /** Horizontal field of view in degrees, above 0 and below 180. A shorthand for the intrinsics. */
  readonly hfovDegrees?: number
  /** OpenCV Brown-Conrady lens distortion coefficients. All zero, which is also the default, is a rectilinear lens. */
  readonly distortion?: CameraDistortion
  /** Where the camera stands in the world, as a camera-to-world pose. Without it, world coordinates are in the camera's own frame. */
  readonly extrinsics?: CameraExtrinsics
  /** The JSON object this value was read from. `encodeCamera` starts from it, so members the typed fields do not name are kept. Leave it out of a value you build. */
  readonly raw?: JsonObject
}

export function decodeCamera(value: unknown): Camera {
  const obj = readObject(value)
  exactlyOne(obj, ['intrinsics', 'hfovDegrees'])
  return {
    intrinsics: optional(obj, 'intrinsics', decodeCameraIntrinsics),
    hfovDegrees: optional(obj, 'hfovDegrees', limitNumeric(readNumber, { exclusiveMinimum: 0, exclusiveMaximum: 180 })),
    distortion: optional(obj, 'distortion', decodeCameraDistortion),
    extrinsics: optional(obj, 'extrinsics', decodeCameraExtrinsics),
    raw: copyObject(obj),
  }
}

export function encodeCamera(value: Camera): JsonObject {
  const out = copyObject(value.raw ?? {})
  if (value.intrinsics !== undefined) {
    out['intrinsics'] = encodeCameraIntrinsics(value.intrinsics)
  } else {
    delete out['intrinsics']
  }
  if (value.hfovDegrees !== undefined) {
    putNumber(out, 'hfovDegrees', value.hfovDegrees)
  } else {
    delete out['hfovDegrees']
  }
  if (value.distortion !== undefined) {
    out['distortion'] = encodeCameraDistortion(value.distortion)
  } else {
    delete out['distortion']
  }
  if (value.extrinsics !== undefined) {
    out['extrinsics'] = encodeCameraExtrinsics(value.extrinsics)
  } else {
    delete out['extrinsics']
  }
  return out
}

/** Why the Pipeline lost its connection or gave up. */
export interface Cause {
  /** The kind of failure, such as connection_failed. */
  readonly kind: string
  /** The HTTP status, when the failure had one. */
  readonly status?: Integer
  /** The WebSocket close code, when the socket closed with one. */
  readonly closeCode?: Integer
  /** The server's error code for a refused command, or its reason for closing the socket, when there is one. */
  readonly errorCode?: string
  /** The JSON object this value was read from. `encodeCause` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeCause(value: unknown): Cause {
  const obj = readObject(value)
  return {
    kind: required(obj, 'kind', limitString(readString, 1)),
    status: optional(obj, 'status', readInteger),
    closeCode: optional(obj, 'closeCode', readInteger),
    errorCode: optional(obj, 'errorCode', readString),
    raw: copyObject(obj),
  }
}

export function encodeCause(value: Cause): JsonObject {
  const out = copyObject(value.raw)
  out['kind'] = value.kind
  if (value.status !== undefined) {
    out['status'] = value.status
  } else {
    delete out['status']
  }
  if (value.closeCode !== undefined) {
    out['closeCode'] = value.closeCode
  } else {
    delete out['closeCode']
  }
  if (value.errorCode !== undefined) {
    out['errorCode'] = value.errorCode
  } else {
    delete out['errorCode']
  }
  return out
}

/** Made by the SDK, never sent by the server: the Pipeline was closed or disposed. */
export interface ClosedEvent {
  readonly type: 'closed'
  /** The JSON object this value was read from. `encodeClosedEvent` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeClosedEvent(value: unknown): ClosedEvent {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('closed')),
    raw: copyObject(obj),
  }
}

export function encodeClosedEvent(value: ClosedEvent): JsonObject {
  const out = copyObject(value.raw)
  out['type'] = 'closed'
  return out
}

/** Parameters for one inference component, set for one source. */
export interface ComponentParams {
  /** The id of the inference component the values are for. */
  readonly componentId: Integer
  /** The parameter values, as a JSON object. */
  readonly values: JsonObject
  /** The JSON object this value was read from. `encodeComponentParams` starts from it, so members the typed fields do not name are kept. Leave it out of a value you build. */
  readonly raw?: JsonObject
}

export function decodeComponentParams(value: unknown): ComponentParams {
  const obj = readObject(value)
  return {
    componentId: required(obj, 'componentId', readInteger),
    values: required(obj, 'values', readFree),
    raw: copyObject(obj),
  }
}

export function encodeComponentParams(value: ComponentParams): JsonObject {
  const out = copyObject(value.raw ?? {})
  out['componentId'] = value.componentId
  out['values'] = copyObject(value.values)
  return out
}

/** A closed outline of points in source pixels, with optional holes. */
export interface Contour {
  /** The points of the outer ring, in order. */
  readonly points?: ReadonlyArray<Point>
  /** Inner rings cut out of the contour, each a list of points. */
  readonly cutouts?: ReadonlyArray<ReadonlyArray<Point>>
  /** The JSON object this value was read from. `encodeContour` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeContour(value: unknown): Contour {
  const obj = readObject(value)
  return {
    points: optional(obj, 'points', readArray(decodePoint)),
    cutouts: optional(obj, 'cutouts', readArray(readArray(decodePoint))),
    raw: copyObject(obj),
  }
}

export function encodeContour(value: Contour): JsonObject {
  const out = copyObject(value.raw)
  if (value.points !== undefined) {
    out['points'] = value.points.map((item) => encodePoint(item))
  } else {
    delete out['points']
  }
  if (value.cutouts !== undefined) {
    out['cutouts'] = value.cutouts.map((item) => item.map((item) => encodePoint(item)))
  } else {
    delete out['cutouts']
  }
  return out
}

export interface Credit {
  readonly type: 'credit'
  readonly id: string
  readonly bytes: Integer
  readonly member?: Integer
  /** The JSON object this value was read from. `encodeCredit` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeCredit(value: unknown): Credit {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('credit')),
    id: required(obj, 'id', limitString(readString, 1)),
    bytes: required(obj, 'bytes', limitNumeric(readInteger, { minimum: 0 })),
    member: optional(obj, 'member', limitNumeric(readInteger, { minimum: 0 })),
    raw: copyObject(obj),
  }
}

export function encodeCredit(value: Credit): JsonObject {
  const out = copyObject(value.raw)
  out['id'] = value.id
  out['bytes'] = value.bytes
  if (value.member !== undefined) {
    out['member'] = value.member
  } else {
    delete out['member']
  }
  out['type'] = 'credit'
  return out
}

/** A frame-level depth map. The values and the world coordinates are base64 text. Semantic is an open string, so a value a newer pipeline adds is kept. */
export interface Depth {
  /** Width of the map, in pixels. */
  readonly width?: Integer
  /** Height of the map, in pixels. */
  readonly height?: Integer
  /** What the values mean. An open string. */
  readonly semantic?: string
  /** The map's values, as base64 text. */
  readonly values?: string
  /** World coordinates of the map's pixels, as base64 text. Present when the pop's depth map sets to-world. */
  readonly world?: string
  /** The JSON object this value was read from. `encodeDepth` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeDepth(value: unknown): Depth {
  const obj = readObject(value)
  return {
    width: optional(obj, 'width', readInteger),
    height: optional(obj, 'height', readInteger),
    semantic: optional(obj, 'semantic', readString),
    values: optional(obj, 'values', readString),
    world: optional(obj, 'world', readString),
    raw: copyObject(obj),
  }
}

export function encodeDepth(value: Depth): JsonObject {
  const out = copyObject(value.raw)
  if (value.width !== undefined) {
    out['width'] = value.width
  } else {
    delete out['width']
  }
  if (value.height !== undefined) {
    out['height'] = value.height
  } else {
    delete out['height']
  }
  if (value.semantic !== undefined) {
    out['semantic'] = value.semantic
  } else {
    delete out['semantic']
  }
  if (value.values !== undefined) {
    out['values'] = value.values
  } else {
    delete out['values']
  }
  if (value.world !== undefined) {
    out['world'] = value.world
  } else {
    delete out['world']
  }
  return out
}

export interface Done {
  readonly type: 'done'
  /** The JSON object this value was read from. `encodeDone` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeDone(value: unknown): Done {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('done')),
    raw: copyObject(obj),
  }
}

export function encodeDone(value: Done): JsonObject {
  const out = copyObject(value.raw)
  out['type'] = 'done'
  return out
}

/** Live sources only: the pipeline dropped predictions because the client read too slowly. */
export interface DroppedMessage {
  readonly type: 'dropped'
  /** The id of the Run the message belongs to. */
  readonly id: string
  /** The number of predictions dropped. */
  readonly count: Integer
  /** The JSON object this value was read from. `encodeDroppedMessage` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeDroppedMessage(value: unknown): DroppedMessage {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('dropped')),
    id: required(obj, 'id', limitString(readString, 1)),
    count: required(obj, 'count', limitNumeric(readInteger, { minimum: 0 })),
    raw: copyObject(obj),
  }
}

export function encodeDroppedMessage(value: DroppedMessage): JsonObject {
  const out = copyObject(value.raw)
  out['id'] = value.id
  out['count'] = value.count
  out['type'] = 'dropped'
  return out
}

/** The source ended. It is the last message of a Run that ends normally. A Run that ends with an error gets that error instead, and a live source that ends with reason eos or error, and was not cancelled, is sent again: the Run gets a retrying message instead of that end. */
export interface EndMessage {
  readonly type: 'end'
  /** The id of the Run the message belongs to. */
  readonly id: string
  /** Why the source ended. */
  readonly reason: EndMessageReason
  /** Text for the reason, when the pipeline gives one. */
  readonly message?: string
  /** Milli compute units the source's remote calls used in all. Absent when none. */
  readonly milliComputeUnits?: Integer
  /** The JSON object this value was read from. `encodeEndMessage` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeEndMessage(value: unknown): EndMessage {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('end')),
    id: required(obj, 'id', limitString(readString, 1)),
    reason: required(obj, 'reason', oneOf(['eos', 'error', 'preempted', 'stopped'])),
    message: optional(obj, 'message', readString),
    milliComputeUnits: optional(obj, 'milliComputeUnits', limitNumeric(readInteger, { minimum: 0 })),
    raw: copyObject(obj),
  }
}

export function encodeEndMessage(value: EndMessage): JsonObject {
  const out = copyObject(value.raw)
  out['id'] = value.id
  out['reason'] = value.reason
  if (value.message !== undefined) {
    out['message'] = value.message
  } else {
    delete out['message']
  }
  if (value.milliComputeUnits !== undefined) {
    out['milliComputeUnits'] = value.milliComputeUnits
  } else {
    delete out['milliComputeUnits']
  }
  out['type'] = 'end'
  return out
}

export interface ErrorMessage {
  readonly type: 'error'
  readonly id?: string
  readonly error: string
  readonly message: string
  /** The JSON object this value was read from. `encodeErrorMessage` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeErrorMessage(value: unknown): ErrorMessage {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('error')),
    id: optional(obj, 'id', limitString(readString, 1)),
    error: required(obj, 'error', limitString(readString, 1)),
    message: required(obj, 'message', readString),
    raw: copyObject(obj),
  }
}

export function encodeErrorMessage(value: ErrorMessage): JsonObject {
  const out = copyObject(value.raw)
  if (value.id !== undefined) {
    out['id'] = value.id
  } else {
    delete out['id']
  }
  out['error'] = value.error
  out['message'] = value.message
  out['type'] = 'error'
  return out
}

/** Made by the SDK, never sent by the server: the Pipeline gave up, and the cause says why. */
export interface FailedEvent {
  readonly type: 'failed'
  /** Why the Pipeline gave up. */
  readonly cause: Cause
  /** The JSON object this value was read from. `encodeFailedEvent` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeFailedEvent(value: unknown): FailedEvent {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('failed')),
    cause: required(obj, 'cause', decodeCause),
    raw: copyObject(obj),
  }
}

export function encodeFailedEvent(value: FailedEvent): JsonObject {
  const out = copyObject(value.raw)
  out['cause'] = encodeCause(value.cause)
  out['type'] = 'failed'
  return out
}

export interface GetGraph {
  readonly type: 'getGraph'
  readonly id: string
  readonly format: GetGraphFormat
  readonly verbose?: boolean
  /** The JSON object this value was read from. `encodeGetGraph` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeGetGraph(value: unknown): GetGraph {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('getGraph')),
    id: required(obj, 'id', limitString(readString, 1)),
    format: required(obj, 'format', oneOf(['dot', 'png', 'pdf'])),
    verbose: optional(obj, 'verbose', readBoolean),
    raw: copyObject(obj),
  }
}

export function encodeGetGraph(value: GetGraph): JsonObject {
  const out = copyObject(value.raw)
  out['id'] = value.id
  out['format'] = value.format
  if (value.verbose !== undefined) {
    out['verbose'] = value.verbose
  } else {
    delete out['verbose']
  }
  out['type'] = 'getGraph'
  return out
}

export interface InferenceComponent {
  readonly ability?: string
  readonly abilityUuid?: string
  readonly params?: JsonObject
  readonly type: 'inference'
  readonly id?: Integer
  /** The JSON object this value was read from. `encodeInferenceComponent` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeInferenceComponent(value: unknown): InferenceComponent {
  const obj = readObject(value)
  exactlyOne(obj, ['ability', 'abilityUuid'])
  return {
    ability: optional(obj, 'ability', readString),
    abilityUuid: optional(obj, 'abilityUuid', readString),
    params: optional(obj, 'params', readFree),
    type: required(obj, 'type', literal('inference')),
    id: optional(obj, 'id', readInteger),
    raw: copyObject(obj),
  }
}

export function encodeInferenceComponent(value: InferenceComponent): JsonObject {
  const out = copyObject(value.raw)
  if (value.ability !== undefined) {
    out['ability'] = value.ability
  } else {
    delete out['ability']
  }
  if (value.abilityUuid !== undefined) {
    out['abilityUuid'] = value.abilityUuid
  } else {
    delete out['abilityUuid']
  }
  if (value.params !== undefined) {
    out['params'] = copyObject(value.params)
  } else {
    delete out['params']
  }
  if (value.id !== undefined) {
    out['id'] = value.id
  } else {
    delete out['id']
  }
  out['type'] = 'inference'
  return out
}

/** The bitmap and the world coordinates are base64 text. */
export interface Mask {
  /** Width of the bitmap, in pixels. */
  readonly width?: Integer
  /** Height of the bitmap, in pixels. */
  readonly height?: Integer
  /** Bytes per row of the bitmap. */
  readonly stride?: Integer
  /** The bitmap, as base64 text. */
  readonly bitmap?: string
  /** World coordinates of the mask pixels, as base64 text. */
  readonly world?: string
  /** The JSON object this value was read from. `encodeMask` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeMask(value: unknown): Mask {
  const obj = readObject(value)
  return {
    width: optional(obj, 'width', readInteger),
    height: optional(obj, 'height', readInteger),
    stride: optional(obj, 'stride', readInteger),
    bitmap: optional(obj, 'bitmap', readString),
    world: optional(obj, 'world', readString),
    raw: copyObject(obj),
  }
}

export function encodeMask(value: Mask): JsonObject {
  const out = copyObject(value.raw)
  if (value.width !== undefined) {
    out['width'] = value.width
  } else {
    delete out['width']
  }
  if (value.height !== undefined) {
    out['height'] = value.height
  } else {
    delete out['height']
  }
  if (value.stride !== undefined) {
    out['stride'] = value.stride
  } else {
    delete out['stride']
  }
  if (value.bitmap !== undefined) {
    out['bitmap'] = value.bitmap
  } else {
    delete out['bitmap']
  }
  if (value.world !== undefined) {
    out['world'] = value.world
  } else {
    delete out['world']
  }
  return out
}

/** Made by the SDK, never sent by the server: the Pipeline connected and is ready for sources. */
export interface OpenedEvent {
  readonly type: 'opened'
  /** The JSON object this value was read from. `encodeOpenedEvent` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeOpenedEvent(value: unknown): OpenedEvent {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('opened')),
    raw: copyObject(obj),
  }
}

export function encodeOpenedEvent(value: OpenedEvent): JsonObject {
  const out = copyObject(value.raw)
  out['type'] = 'opened'
  return out
}

export interface Ping {
  readonly type: 'ping'
  readonly id: string
  /** The JSON object this value was read from. `encodePing` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodePing(value: unknown): Ping {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('ping')),
    id: required(obj, 'id', limitString(readString, 1)),
    raw: copyObject(obj),
  }
}

export function encodePing(value: Ping): JsonObject {
  const out = copyObject(value.raw)
  out['id'] = value.id
  out['type'] = 'ping'
  return out
}

/** A point in source pixels, with the origin at the top left of the frame. Z is model-relative depth; the world coordinates are in metres and absent for a point the pipeline could not place. */
export interface Point {
  /** Distance from the left edge of the frame, in source pixels. */
  readonly x?: number
  /** Distance from the top edge of the frame, in source pixels. */
  readonly y?: number
  /** Model-relative depth. */
  readonly z?: number
  /** X in metres. Absent for a point the pipeline could not place. */
  readonly worldX?: number
  /** Y in metres. Absent for a point the pipeline could not place. */
  readonly worldY?: number
  /** Z in metres. Absent for a point the pipeline could not place. */
  readonly worldZ?: number
  /** The JSON object this value was read from. `encodePoint` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodePoint(value: unknown): Point {
  const obj = readObject(value)
  return {
    x: optional(obj, 'x', readNumber),
    y: optional(obj, 'y', readNumber),
    z: optional(obj, 'z', readNumber),
    worldX: optional(obj, 'worldX', readNumber),
    worldY: optional(obj, 'worldY', readNumber),
    worldZ: optional(obj, 'worldZ', readNumber),
    raw: copyObject(obj),
  }
}

export function encodePoint(value: Point): JsonObject {
  const out = copyObject(value.raw)
  if (value.x !== undefined) {
    putNumber(out, 'x', value.x)
  } else {
    delete out['x']
  }
  if (value.y !== undefined) {
    putNumber(out, 'y', value.y)
  } else {
    delete out['y']
  }
  if (value.z !== undefined) {
    putNumber(out, 'z', value.z)
  } else {
    delete out['z']
  }
  if (value.worldX !== undefined) {
    putNumber(out, 'worldX', value.worldX)
  } else {
    delete out['worldX']
  }
  if (value.worldY !== undefined) {
    putNumber(out, 'worldY', value.worldY)
  } else {
    delete out['worldY']
  }
  if (value.worldZ !== undefined) {
    putNumber(out, 'worldZ', value.worldZ)
  } else {
    delete out['worldZ']
  }
  return out
}

export interface Pong {
  readonly type: 'pong'
  readonly id: string
  /** The JSON object this value was read from. `encodePong` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodePong(value: unknown): Pong {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('pong')),
    id: required(obj, 'id', limitString(readString, 1)),
    raw: copyObject(obj),
  }
}

export function encodePong(value: Pong): JsonObject {
  const out = copyObject(value.raw)
  out['id'] = value.id
  out['type'] = 'pong'
  return out
}

export interface Pop {
  readonly components: ReadonlyArray<PopComponent>
  readonly postTransform?: string
  readonly defaults?: SourceDefaults
  readonly depthMap?: PopDepthMap
  /** The JSON object this value was read from. `encodePop` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodePop(value: unknown): Pop {
  const obj = readObject(value)
  return {
    components: required(obj, 'components', readArray(decodePopComponent)),
    postTransform: optional(obj, 'postTransform', readString),
    defaults: optional(obj, 'defaults', decodeSourceDefaults),
    depthMap: optional(obj, 'depthMap', decodePopDepthMap),
    raw: copyObject(obj),
  }
}

export function encodePop(value: Pop): JsonObject {
  const out = copyObject(value.raw)
  out['components'] = value.components.map((item) => encodePopComponent(item))
  if (value.postTransform !== undefined) {
    out['postTransform'] = value.postTransform
  } else {
    delete out['postTransform']
  }
  if (value.defaults !== undefined) {
    out['defaults'] = encodeSourceDefaults(value.defaults)
  } else {
    delete out['defaults']
  }
  if (value.depthMap !== undefined) {
    out['depthMap'] = encodePopDepthMap(value.depthMap)
  } else {
    delete out['depthMap']
  }
  return out
}

export interface PopDepthMap {
  readonly ability?: string
  readonly abilityUuid?: string
  readonly toWorld?: boolean
  /** The JSON object this value was read from. `encodePopDepthMap` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodePopDepthMap(value: unknown): PopDepthMap {
  const obj = readObject(value)
  exactlyOne(obj, ['ability', 'abilityUuid'])
  return {
    ability: optional(obj, 'ability', readString),
    abilityUuid: optional(obj, 'abilityUuid', readString),
    toWorld: optional(obj, 'toWorld', readBoolean),
    raw: copyObject(obj),
  }
}

export function encodePopDepthMap(value: PopDepthMap): JsonObject {
  const out = copyObject(value.raw)
  if (value.ability !== undefined) {
    out['ability'] = value.ability
  } else {
    delete out['ability']
  }
  if (value.abilityUuid !== undefined) {
    out['abilityUuid'] = value.abilityUuid
  } else {
    delete out['abilityUuid']
  }
  if (value.toWorld !== undefined) {
    out['toWorld'] = value.toWorld
  } else {
    delete out['toWorld']
  }
  return out
}

/** A label with a confidence. */
export interface PredictedClass {
  /** The label. */
  readonly classLabel?: string
  /** The model's confidence. */
  readonly confidence?: number
  /** The category of the label. */
  readonly category?: string
  /** The JSON object this value was read from. `encodePredictedClass` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodePredictedClass(value: unknown): PredictedClass {
  const obj = readObject(value)
  return {
    classLabel: optional(obj, 'classLabel', readString),
    confidence: optional(obj, 'confidence', readNumber),
    category: optional(obj, 'category', readString),
    raw: copyObject(obj),
  }
}

export function encodePredictedClass(value: PredictedClass): JsonObject {
  const out = copyObject(value.raw)
  if (value.classLabel !== undefined) {
    out['classLabel'] = value.classLabel
  } else {
    delete out['classLabel']
  }
  if (value.confidence !== undefined) {
    putNumber(out, 'confidence', value.confidence)
  } else {
    delete out['confidence']
  }
  if (value.category !== undefined) {
    out['category'] = value.category
  } else {
    delete out['category']
  }
  return out
}

/** One key point. Its coordinates are in source pixels, with the origin at the top left of the frame. */
export interface PredictedKeyPoint {
  /** Distance from the left edge of the frame, in source pixels. */
  readonly x?: number
  /** Distance from the top edge of the frame, in source pixels. */
  readonly y?: number
  /** Model-relative depth. */
  readonly z?: number
  /** X in metres. Absent for a point the pipeline could not place. */
  readonly worldX?: number
  /** Y in metres. Absent for a point the pipeline could not place. */
  readonly worldY?: number
  /** Z in metres. Absent for a point the pipeline could not place. */
  readonly worldZ?: number
  /** The key point's name. */
  readonly classLabel?: string
  /** The model's confidence. */
  readonly confidence?: number
  /** The category of the key point. */
  readonly category?: string
  /** Whether the key point is visible. */
  readonly visible?: boolean
  /** The JSON object this value was read from. `encodePredictedKeyPoint` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodePredictedKeyPoint(value: unknown): PredictedKeyPoint {
  const obj = readObject(value)
  return {
    x: optional(obj, 'x', readNumber),
    y: optional(obj, 'y', readNumber),
    z: optional(obj, 'z', readNumber),
    worldX: optional(obj, 'worldX', readNumber),
    worldY: optional(obj, 'worldY', readNumber),
    worldZ: optional(obj, 'worldZ', readNumber),
    classLabel: optional(obj, 'classLabel', readString),
    confidence: optional(obj, 'confidence', readNumber),
    category: optional(obj, 'category', readString),
    visible: optional(obj, 'visible', readBoolean),
    raw: copyObject(obj),
  }
}

export function encodePredictedKeyPoint(value: PredictedKeyPoint): JsonObject {
  const out = copyObject(value.raw)
  if (value.x !== undefined) {
    putNumber(out, 'x', value.x)
  } else {
    delete out['x']
  }
  if (value.y !== undefined) {
    putNumber(out, 'y', value.y)
  } else {
    delete out['y']
  }
  if (value.z !== undefined) {
    putNumber(out, 'z', value.z)
  } else {
    delete out['z']
  }
  if (value.worldX !== undefined) {
    putNumber(out, 'worldX', value.worldX)
  } else {
    delete out['worldX']
  }
  if (value.worldY !== undefined) {
    putNumber(out, 'worldY', value.worldY)
  } else {
    delete out['worldY']
  }
  if (value.worldZ !== undefined) {
    putNumber(out, 'worldZ', value.worldZ)
  } else {
    delete out['worldZ']
  }
  if (value.classLabel !== undefined) {
    out['classLabel'] = value.classLabel
  } else {
    delete out['classLabel']
  }
  if (value.confidence !== undefined) {
    putNumber(out, 'confidence', value.confidence)
  } else {
    delete out['confidence']
  }
  if (value.category !== undefined) {
    out['category'] = value.category
  } else {
    delete out['category']
  }
  if (value.visible !== undefined) {
    out['visible'] = value.visible
  } else {
    delete out['visible']
  }
  return out
}

/** A group of key points, such as the joints of one body. */
export interface PredictedKeyPoints {
  /** The model's confidence for the group. */
  readonly confidence?: number
  /** The category of the group. */
  readonly category?: string
  /** The key points, with coordinates in source pixels. */
  readonly points?: ReadonlyArray<PredictedKeyPoint>
  /** The JSON object this value was read from. `encodePredictedKeyPoints` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodePredictedKeyPoints(value: unknown): PredictedKeyPoints {
  const obj = readObject(value)
  return {
    confidence: optional(obj, 'confidence', readNumber),
    category: optional(obj, 'category', readString),
    points: optional(obj, 'points', readArray(decodePredictedKeyPoint)),
    raw: copyObject(obj),
  }
}

export function encodePredictedKeyPoints(value: PredictedKeyPoints): JsonObject {
  const out = copyObject(value.raw)
  if (value.confidence !== undefined) {
    putNumber(out, 'confidence', value.confidence)
  } else {
    delete out['confidence']
  }
  if (value.category !== undefined) {
    out['category'] = value.category
  } else {
    delete out['category']
  }
  if (value.points !== undefined) {
    out['points'] = value.points.map((item) => encodePredictedKeyPoint(item))
  } else {
    delete out['points']
  }
  return out
}

/** A mesh of points. Its coordinates are in source pixels, with the origin at the top left of the frame. */
export interface PredictedMesh {
  /** The model's confidence for the mesh. */
  readonly confidence?: number
  /** The category of the mesh. */
  readonly category?: string
  /** The mesh's points. */
  readonly points?: ReadonlyArray<Point>
  /** The JSON object this value was read from. `encodePredictedMesh` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodePredictedMesh(value: unknown): PredictedMesh {
  const obj = readObject(value)
  return {
    confidence: optional(obj, 'confidence', readNumber),
    category: optional(obj, 'category', readString),
    points: optional(obj, 'points', readArray(decodePoint)),
    raw: copyObject(obj),
  }
}

export function encodePredictedMesh(value: PredictedMesh): JsonObject {
  const out = copyObject(value.raw)
  if (value.confidence !== undefined) {
    putNumber(out, 'confidence', value.confidence)
  } else {
    delete out['confidence']
  }
  if (value.category !== undefined) {
    out['category'] = value.category
  } else {
    delete out['category']
  }
  if (value.points !== undefined) {
    out['points'] = value.points.map((item) => encodePoint(item))
  } else {
    delete out['points']
  }
  return out
}

/** An object found in a frame. Its box is in source pixels, with the origin at the top left of the frame. Results for the object nest inside it. */
export interface PredictedObject {
  /** The object's class, such as person. */
  readonly classLabel?: string
  /** The model's confidence. */
  readonly confidence?: number
  /** The category of the result. */
  readonly category?: string
  /** Left edge of the bounding box, in source pixels. */
  readonly x?: number
  /** Top edge of the bounding box, in source pixels. */
  readonly y?: number
  /** Width of the bounding box, in source pixels. */
  readonly width?: number
  /** Height of the bounding box, in source pixels. */
  readonly height?: number
  /** The object's orientation, as the pipeline reports it. */
  readonly orientation?: number
  /** The track the object belongs to, when the pipeline tracks it. It stays the same across frames. */
  readonly trackId?: Integer
  /** The pipeline's global id for the object, when it assigns one. */
  readonly globalObjectId?: Integer
  /** The object's outline, as points in source pixels. */
  readonly outline?: ReadonlyArray<Point>
  /** The object's contours, in source pixels. */
  readonly contours?: ReadonlyArray<Contour>
  /** The object's segmentation mask. */
  readonly mask?: Mask
  /** Objects found inside this object. */
  readonly objects?: ReadonlyArray<PredictedObject>
  /** Further labels for the object. */
  readonly classes?: ReadonlyArray<PredictedClass>
  /** Text found in the object. */
  readonly texts?: ReadonlyArray<PredictedText>
  /** Groups of key points found on the object. */
  readonly keyPoints?: ReadonlyArray<PredictedKeyPoints>
  /** Meshes found on the object. */
  readonly meshes?: ReadonlyArray<PredictedMesh>
  /** Further results of the abilities, as raw JSON objects. The SDK does not type them. */
  readonly details?: ReadonlyArray<JsonObject>
  /** The JSON object this value was read from. `encodePredictedObject` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodePredictedObject(value: unknown): PredictedObject {
  const obj = readObject(value)
  return {
    classLabel: optional(obj, 'classLabel', readString),
    confidence: optional(obj, 'confidence', readNumber),
    category: optional(obj, 'category', readString),
    x: optional(obj, 'x', readNumber),
    y: optional(obj, 'y', readNumber),
    width: optional(obj, 'width', readNumber),
    height: optional(obj, 'height', readNumber),
    orientation: optional(obj, 'orientation', readNumber),
    trackId: optional(obj, 'trackId', readInteger),
    globalObjectId: optional(obj, 'globalObjectId', readInteger),
    outline: optional(obj, 'outline', readArray(decodePoint)),
    contours: optional(obj, 'contours', readArray(decodeContour)),
    mask: optional(obj, 'mask', decodeMask),
    objects: optional(obj, 'objects', readArray(decodePredictedObject)),
    classes: optional(obj, 'classes', readArray(decodePredictedClass)),
    texts: optional(obj, 'texts', readArray(decodePredictedText)),
    keyPoints: optional(obj, 'keyPoints', readArray(decodePredictedKeyPoints)),
    meshes: optional(obj, 'meshes', readArray(decodePredictedMesh)),
    details: optional(obj, 'details', readArray(readFree)),
    raw: copyObject(obj),
  }
}

export function encodePredictedObject(value: PredictedObject): JsonObject {
  const out = copyObject(value.raw)
  if (value.classLabel !== undefined) {
    out['classLabel'] = value.classLabel
  } else {
    delete out['classLabel']
  }
  if (value.confidence !== undefined) {
    putNumber(out, 'confidence', value.confidence)
  } else {
    delete out['confidence']
  }
  if (value.category !== undefined) {
    out['category'] = value.category
  } else {
    delete out['category']
  }
  if (value.x !== undefined) {
    putNumber(out, 'x', value.x)
  } else {
    delete out['x']
  }
  if (value.y !== undefined) {
    putNumber(out, 'y', value.y)
  } else {
    delete out['y']
  }
  if (value.width !== undefined) {
    putNumber(out, 'width', value.width)
  } else {
    delete out['width']
  }
  if (value.height !== undefined) {
    putNumber(out, 'height', value.height)
  } else {
    delete out['height']
  }
  if (value.orientation !== undefined) {
    putNumber(out, 'orientation', value.orientation)
  } else {
    delete out['orientation']
  }
  if (value.trackId !== undefined) {
    out['trackId'] = value.trackId
  } else {
    delete out['trackId']
  }
  if (value.globalObjectId !== undefined) {
    out['globalObjectId'] = value.globalObjectId
  } else {
    delete out['globalObjectId']
  }
  if (value.outline !== undefined) {
    out['outline'] = value.outline.map((item) => encodePoint(item))
  } else {
    delete out['outline']
  }
  if (value.contours !== undefined) {
    out['contours'] = value.contours.map((item) => encodeContour(item))
  } else {
    delete out['contours']
  }
  if (value.mask !== undefined) {
    out['mask'] = encodeMask(value.mask)
  } else {
    delete out['mask']
  }
  if (value.objects !== undefined) {
    out['objects'] = value.objects.map((item) => encodePredictedObject(item))
  } else {
    delete out['objects']
  }
  if (value.classes !== undefined) {
    out['classes'] = value.classes.map((item) => encodePredictedClass(item))
  } else {
    delete out['classes']
  }
  if (value.texts !== undefined) {
    out['texts'] = value.texts.map((item) => encodePredictedText(item))
  } else {
    delete out['texts']
  }
  if (value.keyPoints !== undefined) {
    out['keyPoints'] = value.keyPoints.map((item) => encodePredictedKeyPoints(item))
  } else {
    delete out['keyPoints']
  }
  if (value.meshes !== undefined) {
    out['meshes'] = value.meshes.map((item) => encodePredictedMesh(item))
  } else {
    delete out['meshes']
  }
  if (value.details !== undefined) {
    out['details'] = value.details.map((item) => copyObject(item))
  } else {
    delete out['details']
  }
  return out
}

/** Text read from a frame or an object. */
export interface PredictedText {
  /** The text. */
  readonly text?: string
  /** The model's confidence. */
  readonly confidence?: number
  /** The category of the text. */
  readonly category?: string
  /** The JSON object this value was read from. `encodePredictedText` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodePredictedText(value: unknown): PredictedText {
  const obj = readObject(value)
  return {
    text: optional(obj, 'text', readString),
    confidence: optional(obj, 'confidence', readNumber),
    category: optional(obj, 'category', readString),
    raw: copyObject(obj),
  }
}

export function encodePredictedText(value: PredictedText): JsonObject {
  const out = copyObject(value.raw)
  if (value.text !== undefined) {
    out['text'] = value.text
  } else {
    delete out['text']
  }
  if (value.confidence !== undefined) {
    putNumber(out, 'confidence', value.confidence)
  } else {
    delete out['confidence']
  }
  if (value.category !== undefined) {
    out['category'] = value.category
  } else {
    delete out['category']
  }
  return out
}

/** A sequence of model tokens. The SDK does not decode them. */
export interface PredictedTokens {
  /** The model's confidence. */
  readonly confidence?: number
  /** The category of the tokens. */
  readonly category?: string
  /** The token ids as the server reports them, raw and not decoded by the SDK. */
  readonly tokens?: ReadonlyArray<Integer>
  /** The JSON object this value was read from. `encodePredictedTokens` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodePredictedTokens(value: unknown): PredictedTokens {
  const obj = readObject(value)
  return {
    confidence: optional(obj, 'confidence', readNumber),
    category: optional(obj, 'category', readString),
    tokens: optional(obj, 'tokens', readArray(readInteger)),
    raw: copyObject(obj),
  }
}

export function encodePredictedTokens(value: PredictedTokens): JsonObject {
  const out = copyObject(value.raw)
  if (value.confidence !== undefined) {
    putNumber(out, 'confidence', value.confidence)
  } else {
    delete out['confidence']
  }
  if (value.category !== undefined) {
    out['category'] = value.category
  } else {
    delete out['category']
  }
  if (value.tokens !== undefined) {
    out['tokens'] = value.tokens.map((item) => item)
  } else {
    delete out['tokens']
  }
  return out
}

/** One processed frame, prediction format v4. Every member is optional and unknown members are kept. The raw output, features and embeddings are not typed: they stay in the original JSON. */
export interface Prediction {
  /** When the frame occurs, in nanoseconds from the start of the media. */
  readonly timestamp?: Integer
  /** The timestamp in seconds. */
  readonly seconds?: number
  /** A media-specific offset. For video, the frame number. */
  readonly offset?: Integer
  /** The length of media this prediction covers, as the pipeline reports it. */
  readonly duration?: Integer
  /** When the media was captured, as the pipeline reports it. Present only when the source gives it. */
  readonly captured_at?: Integer
  /** Identifies the source media, as the pipeline reports it. */
  readonly source_id?: string
  /** Width in pixels of the coordinate system of every coordinate in this prediction: the source frame. */
  readonly source_width?: Integer
  /** Height in pixels of the coordinate system of every coordinate in this prediction: the source frame. */
  readonly source_height?: Integer
  /** Compute units the frame's remote calls used, in whole units. Absent when they used none. */
  readonly compute_units?: number
  /** The same in milli compute units. */
  readonly milli_compute_units?: Integer
  /** True on a selected prediction. It describes an earlier frame and arrives after later ones, so skip it when counting frames. The track id of its selected object links it to the predictions of that track. */
  readonly selected?: boolean
  /** The objects found in the frame. */
  readonly objects?: ReadonlyArray<PredictedObject>
  /** Labels for the frame as a whole. */
  readonly classes?: ReadonlyArray<PredictedClass>
  /** Text found in the frame. */
  readonly texts?: ReadonlyArray<PredictedText>
  /** Groups of key points found in the frame. */
  readonly keyPoints?: ReadonlyArray<PredictedKeyPoints>
  /** Meshes found in the frame. */
  readonly meshes?: ReadonlyArray<PredictedMesh>
  /** The frame-level depth map. */
  readonly depth?: Depth
  /** Model token sequences found in the frame. */
  readonly tokens?: ReadonlyArray<PredictedTokens>
  /** Further results of the abilities, as raw JSON objects. The SDK does not type them. */
  readonly details?: ReadonlyArray<JsonObject>
  /** Tracks that started or ended at this frame. */
  readonly track_events?: ReadonlyArray<TrackEvent>
  /** The JSON object this value was read from. `encodePrediction` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodePrediction(value: unknown): Prediction {
  const obj = readObject(value)
  return {
    timestamp: optional(obj, 'timestamp', readInteger),
    seconds: optional(obj, 'seconds', readNumber),
    offset: optional(obj, 'offset', readInteger),
    duration: optional(obj, 'duration', readInteger),
    captured_at: optional(obj, 'captured_at', readInteger),
    source_id: optional(obj, 'source_id', readString),
    source_width: optional(obj, 'source_width', readInteger),
    source_height: optional(obj, 'source_height', readInteger),
    compute_units: optional(obj, 'compute_units', readNumber),
    milli_compute_units: optional(obj, 'milli_compute_units', readInteger),
    selected: optional(obj, 'selected', readBoolean),
    objects: optional(obj, 'objects', readArray(decodePredictedObject)),
    classes: optional(obj, 'classes', readArray(decodePredictedClass)),
    texts: optional(obj, 'texts', readArray(decodePredictedText)),
    keyPoints: optional(obj, 'keyPoints', readArray(decodePredictedKeyPoints)),
    meshes: optional(obj, 'meshes', readArray(decodePredictedMesh)),
    depth: optional(obj, 'depth', decodeDepth),
    tokens: optional(obj, 'tokens', readArray(decodePredictedTokens)),
    details: optional(obj, 'details', readArray(readFree)),
    track_events: optional(obj, 'track_events', readArray(decodeTrackEvent)),
    raw: copyObject(obj),
  }
}

export function encodePrediction(value: Prediction): JsonObject {
  const out = copyObject(value.raw)
  if (value.timestamp !== undefined) {
    out['timestamp'] = value.timestamp
  } else {
    delete out['timestamp']
  }
  if (value.seconds !== undefined) {
    putNumber(out, 'seconds', value.seconds)
  } else {
    delete out['seconds']
  }
  if (value.offset !== undefined) {
    out['offset'] = value.offset
  } else {
    delete out['offset']
  }
  if (value.duration !== undefined) {
    out['duration'] = value.duration
  } else {
    delete out['duration']
  }
  if (value.captured_at !== undefined) {
    out['captured_at'] = value.captured_at
  } else {
    delete out['captured_at']
  }
  if (value.source_id !== undefined) {
    out['source_id'] = value.source_id
  } else {
    delete out['source_id']
  }
  if (value.source_width !== undefined) {
    out['source_width'] = value.source_width
  } else {
    delete out['source_width']
  }
  if (value.source_height !== undefined) {
    out['source_height'] = value.source_height
  } else {
    delete out['source_height']
  }
  if (value.compute_units !== undefined) {
    putNumber(out, 'compute_units', value.compute_units)
  } else {
    delete out['compute_units']
  }
  if (value.milli_compute_units !== undefined) {
    out['milli_compute_units'] = value.milli_compute_units
  } else {
    delete out['milli_compute_units']
  }
  if (value.selected !== undefined) {
    out['selected'] = value.selected
  } else {
    delete out['selected']
  }
  if (value.objects !== undefined) {
    out['objects'] = value.objects.map((item) => encodePredictedObject(item))
  } else {
    delete out['objects']
  }
  if (value.classes !== undefined) {
    out['classes'] = value.classes.map((item) => encodePredictedClass(item))
  } else {
    delete out['classes']
  }
  if (value.texts !== undefined) {
    out['texts'] = value.texts.map((item) => encodePredictedText(item))
  } else {
    delete out['texts']
  }
  if (value.keyPoints !== undefined) {
    out['keyPoints'] = value.keyPoints.map((item) => encodePredictedKeyPoints(item))
  } else {
    delete out['keyPoints']
  }
  if (value.meshes !== undefined) {
    out['meshes'] = value.meshes.map((item) => encodePredictedMesh(item))
  } else {
    delete out['meshes']
  }
  if (value.depth !== undefined) {
    out['depth'] = encodeDepth(value.depth)
  } else {
    delete out['depth']
  }
  if (value.tokens !== undefined) {
    out['tokens'] = value.tokens.map((item) => encodePredictedTokens(item))
  } else {
    delete out['tokens']
  }
  if (value.details !== undefined) {
    out['details'] = value.details.map((item) => copyObject(item))
  } else {
    delete out['details']
  }
  if (value.track_events !== undefined) {
    out['track_events'] = value.track_events.map((item) => encodeTrackEvent(item))
  } else {
    delete out['track_events']
  }
  return out
}

/** A prediction for one processed frame of the source. */
export interface PredictionMessage {
  readonly type: 'prediction'
  /** The id of the Run the message belongs to. */
  readonly id: string
  /** The prediction. If its typed members cannot be read, they are all empty and the original JSON is kept. */
  readonly prediction: Prediction
  /** The JSON object this value was read from. `encodePredictionMessage` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodePredictionMessage(value: unknown): PredictionMessage {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('prediction')),
    id: required(obj, 'id', limitString(readString, 1)),
    prediction: required(obj, 'prediction', tolerant(decodePrediction, (raw) => ({ raw }) as Prediction)),
    raw: copyObject(obj),
  }
}

export function encodePredictionMessage(value: PredictionMessage): JsonObject {
  const out = copyObject(value.raw)
  out['id'] = value.id
  out['prediction'] = encodePrediction(value.prediction)
  out['type'] = 'prediction'
  return out
}

/** Made by the SDK, never sent by the server: the source was refused for lack of room and waits its turn. It is sent to a Run when its source starts to wait, and again if a source sent again after a reconnect goes back to the list. A reader that falls behind may get only the newest one. */
export interface QueuedMessage {
  readonly type: 'queued'
  /** Place in the waiting list when it started to wait; 1 is the head. */
  readonly position: Integer
  /** Sources waiting at that moment, this one included. */
  readonly waiting: Integer
  /** The JSON object this value was read from. `encodeQueuedMessage` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeQueuedMessage(value: unknown): QueuedMessage {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('queued')),
    position: required(obj, 'position', limitNumeric(readInteger, { minimum: 1 })),
    waiting: required(obj, 'waiting', limitNumeric(readInteger, { minimum: 1 })),
    raw: copyObject(obj),
  }
}

export function encodeQueuedMessage(value: QueuedMessage): JsonObject {
  const out = copyObject(value.raw)
  out['position'] = value.position
  out['waiting'] = value.waiting
  out['type'] = 'queued'
  return out
}

export interface Quit {
  readonly type: 'quit'
  readonly id: string
  /** The JSON object this value was read from. `encodeQuit` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeQuit(value: unknown): Quit {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('quit')),
    id: required(obj, 'id', limitString(readString, 1)),
    raw: copyObject(obj),
  }
}

export function encodeQuit(value: Quit): JsonObject {
  const out = copyObject(value.raw)
  out['id'] = value.id
  out['type'] = 'quit'
  return out
}

export interface RawComponent {
  readonly type: string
  /** The JSON object this value was read from. `encodeRawComponent` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeRawComponent(value: unknown): RawComponent {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', readString),
    raw: copyObject(obj),
  }
}

export function encodeRawComponent(value: RawComponent): JsonObject {
  const out = copyObject(value.raw)
  out['type'] = value.type
  return out
}

/** Made by the SDK, never sent by the server: the new socket is open and the sources were sent again. */
export interface ReconnectedMessage {
  readonly type: 'reconnected'
  /** The JSON object this value was read from. `encodeReconnectedMessage` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeReconnectedMessage(value: unknown): ReconnectedMessage {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('reconnected')),
    raw: copyObject(obj),
  }
}

export function encodeReconnectedMessage(value: ReconnectedMessage): JsonObject {
  const out = copyObject(value.raw)
  out['type'] = 'reconnected'
  return out
}

/** Made by the SDK, never sent by the server: it tells a Run that a reconnect attempt is about to be made. A reader that falls behind may get only the newest one. */
export interface ReconnectingMessage {
  readonly type: 'reconnecting'
  /** The failure the reconnect follows. */
  readonly cause: Cause
  /** The number of this attempt, from 1. */
  readonly attempt: Integer
  /** Milliseconds before the attempt. */
  readonly delay: Integer
  /** The JSON object this value was read from. `encodeReconnectingMessage` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeReconnectingMessage(value: unknown): ReconnectingMessage {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('reconnecting')),
    cause: required(obj, 'cause', decodeCause),
    attempt: required(obj, 'attempt', limitNumeric(readInteger, { minimum: 1 })),
    delay: required(obj, 'delay', limitNumeric(readInteger, { minimum: 0 })),
    raw: copyObject(obj),
  }
}

export function encodeReconnectingMessage(value: ReconnectingMessage): JsonObject {
  const out = copyObject(value.raw)
  out['cause'] = encodeCause(value.cause)
  out['attempt'] = value.attempt
  out['delay'] = value.delay
  out['type'] = 'reconnecting'
  return out
}

export interface Result {
  readonly type: 'result'
  readonly id: string
  /** The JSON object this value was read from. `encodeResult` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeResult(value: unknown): Result {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('result')),
    id: required(obj, 'id', limitString(readString, 1)),
    raw: copyObject(obj),
  }
}

export function encodeResult(value: Result): JsonObject {
  const out = copyObject(value.raw)
  out['id'] = value.id
  out['type'] = 'result'
  return out
}

/** Made by the SDK, never sent by the server: it tells a Run that its source is about to be sent again on the same socket, because a live source ended or the server was overloaded. A reader that falls behind may get only the newest one. */
export interface RetryingMessage {
  readonly type: 'retrying'
  /** Why the source is sent again. */
  readonly reason: RetryingMessageReason
  /** The number of this attempt, from 1. It sets the backoff, so it also counts reconnects and the other sources of the Pipeline, and it starts again after a healthy time. */
  readonly attempt: Integer
  /** Milliseconds before the source is sent again. */
  readonly delay: Integer
  /** The server's error code, when it sent one. */
  readonly errorCode?: string
  /** The server's text for the reason, when it sent any. */
  readonly message?: string
  /** The JSON object this value was read from. `encodeRetryingMessage` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeRetryingMessage(value: unknown): RetryingMessage {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('retrying')),
    reason: required(obj, 'reason', oneOf(['eos', 'error', 'overloaded'])),
    attempt: required(obj, 'attempt', limitNumeric(readInteger, { minimum: 1 })),
    delay: required(obj, 'delay', limitNumeric(readInteger, { minimum: 0 })),
    errorCode: optional(obj, 'errorCode', readString),
    message: optional(obj, 'message', readString),
    raw: copyObject(obj),
  }
}

export function encodeRetryingMessage(value: RetryingMessage): JsonObject {
  const out = copyObject(value.raw)
  out['reason'] = value.reason
  out['attempt'] = value.attempt
  out['delay'] = value.delay
  if (value.errorCode !== undefined) {
    out['errorCode'] = value.errorCode
  } else {
    delete out['errorCode']
  }
  if (value.message !== undefined) {
    out['message'] = value.message
  } else {
    delete out['message']
  }
  out['type'] = 'retrying'
  return out
}

export interface Send {
  readonly type: 'send'
  readonly id: string
  readonly credit: Integer
  readonly member?: Integer
  /** The JSON object this value was read from. `encodeSend` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeSend(value: unknown): Send {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('send')),
    id: required(obj, 'id', limitString(readString, 1)),
    credit: required(obj, 'credit', limitNumeric(readInteger, { minimum: 0 })),
    member: optional(obj, 'member', limitNumeric(readInteger, { minimum: 0 })),
    raw: copyObject(obj),
  }
}

export function encodeSend(value: Send): JsonObject {
  const out = copyObject(value.raw)
  out['id'] = value.id
  out['credit'] = value.credit
  if (value.member !== undefined) {
    out['member'] = value.member
  } else {
    delete out['member']
  }
  out['type'] = 'send'
  return out
}

export interface SetPop {
  readonly type: 'setPop'
  readonly id: string
  readonly pop: Pop
  /** The JSON object this value was read from. `encodeSetPop` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeSetPop(value: unknown): SetPop {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('setPop')),
    id: required(obj, 'id', limitString(readString, 1)),
    pop: required(obj, 'pop', decodePop),
    raw: copyObject(obj),
  }
}

export function encodeSetPop(value: SetPop): JsonObject {
  const out = copyObject(value.raw)
  out['id'] = value.id
  out['pop'] = encodePop(value.pop)
  out['type'] = 'setPop'
  return out
}

export interface SetSourceUpload {
  readonly contentType: string
  /** The JSON object this value was read from. `encodeSetSourceUpload` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeSetSourceUpload(value: unknown): SetSourceUpload {
  const obj = readObject(value)
  return {
    contentType: required(obj, 'contentType', readString),
    raw: copyObject(obj),
  }
}

export function encodeSetSourceUpload(value: SetSourceUpload): JsonObject {
  const out = copyObject(value.raw)
  out['contentType'] = value.contentType
  return out
}

export interface SetSource {
  readonly type: 'setSource'
  readonly id: string
  readonly url?: string
  readonly assetUuid?: string
  readonly upload?: SetSourceUpload
  readonly group?: ReadonlyArray<GroupMember>
  readonly params?: ReadonlyArray<ComponentParams>
  readonly fps?: string
  readonly roi?: Roi
  readonly camera?: Camera
  readonly live?: boolean
  readonly mode?: SetSourceMode
  /** The JSON object this value was read from. `encodeSetSource` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeSetSource(value: unknown): SetSource {
  const obj = readObject(value)
  exactlyOne(obj, ['url', 'assetUuid', 'upload', 'group'])
  return {
    type: required(obj, 'type', literal('setSource')),
    id: required(obj, 'id', limitString(readString, 1)),
    url: optional(obj, 'url', readString),
    assetUuid: optional(obj, 'assetUuid', readString),
    upload: optional(obj, 'upload', decodeSetSourceUpload),
    group: optional(obj, 'group', readArray(decodeGroupMember)),
    params: optional(obj, 'params', readArray(decodeComponentParams)),
    fps: optional(obj, 'fps', readString),
    roi: optional(obj, 'roi', decodeRoi),
    camera: optional(obj, 'camera', decodeCamera),
    live: optional(obj, 'live', readBoolean),
    mode: optional(obj, 'mode', oneOf(['queue', 'preempt'])),
    raw: copyObject(obj),
  }
}

export function encodeSetSource(value: SetSource): JsonObject {
  const out = copyObject(value.raw)
  out['id'] = value.id
  if (value.url !== undefined) {
    out['url'] = value.url
  } else {
    delete out['url']
  }
  if (value.assetUuid !== undefined) {
    out['assetUuid'] = value.assetUuid
  } else {
    delete out['assetUuid']
  }
  if (value.upload !== undefined) {
    out['upload'] = encodeSetSourceUpload(value.upload)
  } else {
    delete out['upload']
  }
  if (value.group !== undefined) {
    out['group'] = value.group.map((item) => encodeGroupMember(item))
  } else {
    delete out['group']
  }
  if (value.params !== undefined) {
    out['params'] = value.params.map((item) => encodeComponentParams(item))
  } else {
    delete out['params']
  }
  if (value.fps !== undefined) {
    out['fps'] = value.fps
  } else {
    delete out['fps']
  }
  if (value.roi !== undefined) {
    out['roi'] = encodeRoi(value.roi)
  } else {
    delete out['roi']
  }
  if (value.camera !== undefined) {
    out['camera'] = encodeCamera(value.camera)
  } else {
    delete out['camera']
  }
  if (value.live !== undefined) {
    out['live'] = value.live
  } else {
    delete out['live']
  }
  if (value.mode !== undefined) {
    out['mode'] = value.mode
  } else {
    delete out['mode']
  }
  out['type'] = 'setSource'
  return out
}

/** Source options a pop applies to every source. A source's own options replace them. */
export interface SourceDefaults {
  /** Calibration of the camera that made the source. */
  readonly camera?: Camera
  /** How often a video or live stream is processed, as a fraction string: `1/1` is one frame per second, `1/2` one every two seconds. Unset, every frame is processed. */
  readonly fps?: string
  /** A region that crops every frame before inference. */
  readonly roi?: Roi
  /** Whether to pause inference while the scene is still. */
  readonly motionDetect?: boolean
  /** How readily a grid cell counts as moved, from 0.0 to 1.0. */
  readonly motionSensitivity?: number
  /** The fraction of grid cells that must have moved to count as motion, from 0.0 to 1.0. */
  readonly motionThreshold?: number
  /** Seconds of stillness before motion counts as over. */
  readonly motionGap?: Integer
  /** Grid cells across the frame. */
  readonly motionGridX?: Integer
  /** Grid cells down the frame. */
  readonly motionGridY?: Integer
  /** The JSON object this value was read from. `encodeSourceDefaults` starts from it, so members the typed fields do not name are kept. Leave it out of a value you build. */
  readonly raw?: JsonObject
}

export function decodeSourceDefaults(value: unknown): SourceDefaults {
  const obj = readObject(value)
  return {
    camera: optional(obj, 'camera', decodeCamera),
    fps: optional(obj, 'fps', readString),
    roi: optional(obj, 'roi', decodeRoi),
    motionDetect: optional(obj, 'motionDetect', readBoolean),
    motionSensitivity: optional(obj, 'motionSensitivity', readNumber),
    motionThreshold: optional(obj, 'motionThreshold', readNumber),
    motionGap: optional(obj, 'motionGap', readInteger),
    motionGridX: optional(obj, 'motionGridX', readInteger),
    motionGridY: optional(obj, 'motionGridY', readInteger),
    raw: copyObject(obj),
  }
}

export function encodeSourceDefaults(value: SourceDefaults): JsonObject {
  const out = copyObject(value.raw ?? {})
  if (value.camera !== undefined) {
    out['camera'] = encodeCamera(value.camera)
  } else {
    delete out['camera']
  }
  if (value.fps !== undefined) {
    out['fps'] = value.fps
  } else {
    delete out['fps']
  }
  if (value.roi !== undefined) {
    out['roi'] = encodeRoi(value.roi)
  } else {
    delete out['roi']
  }
  if (value.motionDetect !== undefined) {
    out['motionDetect'] = value.motionDetect
  } else {
    delete out['motionDetect']
  }
  if (value.motionSensitivity !== undefined) {
    putNumber(out, 'motionSensitivity', value.motionSensitivity)
  } else {
    delete out['motionSensitivity']
  }
  if (value.motionThreshold !== undefined) {
    putNumber(out, 'motionThreshold', value.motionThreshold)
  } else {
    delete out['motionThreshold']
  }
  if (value.motionGap !== undefined) {
    out['motionGap'] = value.motionGap
  } else {
    delete out['motionGap']
  }
  if (value.motionGridX !== undefined) {
    out['motionGridX'] = value.motionGridX
  } else {
    delete out['motionGridX']
  }
  if (value.motionGridY !== undefined) {
    out['motionGridY'] = value.motionGridY
  } else {
    delete out['motionGridY']
  }
  return out
}

/** The pipeline began to play the source. */
export interface StartMessage {
  readonly type: 'start'
  /** The id of the Run the message belongs to. */
  readonly id: string
  /** The JSON object this value was read from. `encodeStartMessage` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeStartMessage(value: unknown): StartMessage {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('start')),
    id: required(obj, 'id', limitString(readString, 1)),
    raw: copyObject(obj),
  }
}

export function encodeStartMessage(value: StartMessage): JsonObject {
  const out = copyObject(value.raw)
  out['id'] = value.id
  out['type'] = 'start'
  return out
}

export interface StopSource {
  readonly type: 'stopSource'
  readonly id: string
  /** The JSON object this value was read from. `encodeStopSource` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeStopSource(value: unknown): StopSource {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('stopSource')),
    id: required(obj, 'id', limitString(readString, 1)),
    raw: copyObject(obj),
  }
}

export function encodeStopSource(value: StopSource): JsonObject {
  const out = copyObject(value.raw)
  out['id'] = value.id
  out['type'] = 'stopSource'
  return out
}

/** A track that started or ended at a frame. */
export interface TrackEvent {
  /** The track's id, as the track id of its objects. */
  readonly track_id?: Integer
  /** True when the track ended. */
  readonly is_ended?: boolean
  /** When the track started, in nanoseconds. Absent when not known. */
  readonly started_at?: Integer
  /** When the track ended, in nanoseconds. Absent when not known. */
  readonly ended_at?: Integer
  /** The JSON object this value was read from. `encodeTrackEvent` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeTrackEvent(value: unknown): TrackEvent {
  const obj = readObject(value)
  return {
    track_id: optional(obj, 'track_id', readInteger),
    is_ended: optional(obj, 'is_ended', readBoolean),
    started_at: optional(obj, 'started_at', readInteger),
    ended_at: optional(obj, 'ended_at', readInteger),
    raw: copyObject(obj),
  }
}

export function encodeTrackEvent(value: TrackEvent): JsonObject {
  const out = copyObject(value.raw)
  if (value.track_id !== undefined) {
    out['track_id'] = value.track_id
  } else {
    delete out['track_id']
  }
  if (value.is_ended !== undefined) {
    out['is_ended'] = value.is_ended
  } else {
    delete out['is_ended']
  }
  if (value.started_at !== undefined) {
    out['started_at'] = value.started_at
  } else {
    delete out['started_at']
  }
  if (value.ended_at !== undefined) {
    out['ended_at'] = value.ended_at
  } else {
    delete out['ended_at']
  }
  return out
}

export interface Uploaded {
  readonly type: 'uploaded'
  readonly id: string
  readonly member?: Integer
  /** The JSON object this value was read from. `encodeUploaded` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeUploaded(value: unknown): Uploaded {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('uploaded')),
    id: required(obj, 'id', limitString(readString, 1)),
    member: optional(obj, 'member', limitNumeric(readInteger, { minimum: 0 })),
    raw: copyObject(obj),
  }
}

export function encodeUploaded(value: Uploaded): JsonObject {
  const out = copyObject(value.raw)
  out['id'] = value.id
  if (value.member !== undefined) {
    out['member'] = value.member
  } else {
    delete out['member']
  }
  out['type'] = 'uploaded'
  return out
}

/** The compute the source's remote calls used so far. Each message carries the total since the source was last sent: it starts again from zero when the SDK sends the source again. */
export interface UsageMessage {
  readonly type: 'usage'
  /** The id of the Run the message belongs to. */
  readonly id: string
  /** Milli compute units used so far. */
  readonly milliComputeUnits: Integer
  /** The JSON object this value was read from. `encodeUsageMessage` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeUsageMessage(value: unknown): UsageMessage {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('usage')),
    id: required(obj, 'id', limitString(readString, 1)),
    milliComputeUnits: required(obj, 'milliComputeUnits', limitNumeric(readInteger, { minimum: 0 })),
    raw: copyObject(obj),
  }
}

export function encodeUsageMessage(value: UsageMessage): JsonObject {
  const out = copyObject(value.raw)
  out['id'] = value.id
  out['milliComputeUnits'] = value.milliComputeUnits
  out['type'] = 'usage'
  return out
}

export interface GroupMemberUrl {
  readonly url: string
  /** The JSON object this value was read from. `encodeGroupMemberUrl` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeGroupMemberUrl(value: unknown): GroupMemberUrl {
  const obj = readObject(value)
  return {
    url: required(obj, 'url', readString),
    raw: copyObject(obj),
  }
}

export function encodeGroupMemberUrl(value: GroupMemberUrl): JsonObject {
  const out = copyObject(value.raw)
  out['url'] = value.url
  return out
}

export interface GroupMemberUploadUpload {
  readonly contentType: string
  readonly bytes?: Integer
  /** The JSON object this value was read from. `encodeGroupMemberUploadUpload` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeGroupMemberUploadUpload(value: unknown): GroupMemberUploadUpload {
  const obj = readObject(value)
  return {
    contentType: required(obj, 'contentType', readString),
    bytes: optional(obj, 'bytes', limitNumeric(readInteger, { minimum: 0 })),
    raw: copyObject(obj),
  }
}

export function encodeGroupMemberUploadUpload(value: GroupMemberUploadUpload): JsonObject {
  const out = copyObject(value.raw)
  out['contentType'] = value.contentType
  if (value.bytes !== undefined) {
    out['bytes'] = value.bytes
  } else {
    delete out['bytes']
  }
  return out
}

export interface GroupMemberUpload {
  readonly upload: GroupMemberUploadUpload
  /** The JSON object this value was read from. `encodeGroupMemberUpload` starts from it, so members the typed fields do not name are kept. */
  readonly raw: JsonObject
}

export function decodeGroupMemberUpload(value: unknown): GroupMemberUpload {
  const obj = readObject(value)
  return {
    upload: required(obj, 'upload', decodeGroupMemberUploadUpload),
    raw: copyObject(obj),
  }
}

export function encodeGroupMemberUpload(value: GroupMemberUpload): JsonObject {
  const out = copyObject(value.raw)
  out['upload'] = encodeGroupMemberUploadUpload(value.upload)
  return out
}

/** A rectangular region. */
export interface RoiRectangle {
  readonly type: 'rectangle'
  /** Left edge, in source pixels. */
  readonly x: number
  /** Top edge, in source pixels. */
  readonly y: number
  /** Width, in source pixels. */
  readonly width: number
  /** Height, in source pixels. */
  readonly height: number
  /** The JSON object this value was read from. `encodeRoiRectangle` starts from it, so members the typed fields do not name are kept. Leave it out of a value you build. */
  readonly raw?: JsonObject
}

export function decodeRoiRectangle(value: unknown): RoiRectangle {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('rectangle')),
    x: required(obj, 'x', readNumber),
    y: required(obj, 'y', readNumber),
    width: required(obj, 'width', readNumber),
    height: required(obj, 'height', readNumber),
    raw: copyObject(obj),
  }
}

export function encodeRoiRectangle(value: RoiRectangle): JsonObject {
  const out = copyObject(value.raw ?? {})
  putNumber(out, 'x', value.x)
  putNumber(out, 'y', value.y)
  putNumber(out, 'width', value.width)
  putNumber(out, 'height', value.height)
  out['type'] = 'rectangle'
  return out
}

/** A point of a contour region. */
export interface RoiContourPoint {
  /** Distance from the left edge, in source pixels. */
  readonly x: number
  /** Distance from the top edge, in source pixels. */
  readonly y: number
  /** The JSON object this value was read from. `encodeRoiContourPoint` starts from it, so members the typed fields do not name are kept. Leave it out of a value you build. */
  readonly raw?: JsonObject
}

export function decodeRoiContourPoint(value: unknown): RoiContourPoint {
  const obj = readObject(value)
  return {
    x: required(obj, 'x', readNumber),
    y: required(obj, 'y', readNumber),
    raw: copyObject(obj),
  }
}

export function encodeRoiContourPoint(value: RoiContourPoint): JsonObject {
  const out = copyObject(value.raw ?? {})
  putNumber(out, 'x', value.x)
  putNumber(out, 'y', value.y)
  return out
}

/** A region bounded by a ring of points. */
export interface RoiContour {
  readonly type: 'contour'
  /** The ring's points, in order. */
  readonly points: ReadonlyArray<RoiContourPoint>
  /** The JSON object this value was read from. `encodeRoiContour` starts from it, so members the typed fields do not name are kept. Leave it out of a value you build. */
  readonly raw?: JsonObject
}

export function decodeRoiContour(value: unknown): RoiContour {
  const obj = readObject(value)
  return {
    type: required(obj, 'type', literal('contour')),
    points: required(obj, 'points', readArray(decodeRoiContourPoint)),
    raw: copyObject(obj),
  }
}

export function encodeRoiContour(value: RoiContour): JsonObject {
  const out = copyObject(value.raw ?? {})
  out['points'] = value.points.map((item) => encodeRoiContourPoint(item))
  out['type'] = 'contour'
  return out
}

/** A Command this SDK has no variant for, or one that does not match its schema. `raw` holds what the peer sent. */
export interface UnknownCommand {
  readonly type?: undefined
  readonly raw: JsonObject
}

export type Command = SetPop | Ping | SetSource | Uploaded | StopSource | GetGraph | Quit | UnknownCommand

const commandVariants: Variants<SetPop | Ping | SetSource | Uploaded | StopSource | GetGraph | Quit> = [
  [tag('setPop'), decodeSetPop],
  [tag('ping'), decodePing],
  [tag('setSource'), decodeSetSource],
  [tag('uploaded'), decodeUploaded],
  [tag('stopSource'), decodeStopSource],
  [tag('getGraph'), decodeGetGraph],
  [tag('quit'), decodeQuit],
]

export function decodeCommand(value: unknown): Command {
  if (!within(value, MAX_DEPTH)) return { raw: {} }
  try {
    if (!wellFormed(value)) throw new DecodeError('a string holds a lone surrogate')
    return dispatch(value, commandVariants)
  } catch (error) {
    if (!(error instanceof DecodeError)) throw error
    return { raw: isObject(value) ? copyObject(value) : {} }
  }
}

export function encodeCommand(value: Command): JsonObject {
  if (value.type === 'setPop') return encodeSetPop(value as SetPop)
  if (value.type === 'ping') return encodePing(value as Ping)
  if (value.type === 'setSource') return encodeSetSource(value as SetSource)
  if (value.type === 'uploaded') return encodeUploaded(value as Uploaded)
  if (value.type === 'stopSource') return encodeStopSource(value as StopSource)
  if (value.type === 'getGraph') return encodeGetGraph(value as GetGraph)
  if (value.type === 'quit') return encodeQuit(value as Quit)
  return copyObject(value.raw)
}

export type GroupMember = GroupMemberUrl | GroupMemberUpload

const groupMemberVariants: Variants<GroupMemberUrl | GroupMemberUpload> = [
  [key('url', ['url', 'upload']), decodeGroupMemberUrl],
  [key('upload', ['url', 'upload']), decodeGroupMemberUpload],
]

export function decodeGroupMember(value: unknown): GroupMember {
  return dispatch(value, groupMemberVariants)
}

export function encodeGroupMember(value: GroupMember): JsonObject {
  if ('url' in value) return encodeGroupMemberUrl(value as GroupMemberUrl)
  return encodeGroupMemberUpload(value as GroupMemberUpload)
}

/** A Message this SDK has no variant for, or one that does not match its schema. `raw` holds what the peer sent. */
export interface UnknownMessage {
  readonly type?: undefined
  readonly raw: JsonObject
}

export type Message = Result | Send | Credit | StartMessage | PredictionMessage | DroppedMessage | UsageMessage | EndMessage | Done | Pong | ErrorMessage | UnknownMessage

const messageVariants: Variants<Result | Send | Credit | StartMessage | PredictionMessage | DroppedMessage | UsageMessage | EndMessage | Done | Pong | ErrorMessage> = [
  [tag('result'), decodeResult],
  [tag('send'), decodeSend],
  [tag('credit'), decodeCredit],
  [tag('start'), decodeStartMessage],
  [tag('prediction'), decodePredictionMessage],
  [tag('dropped'), decodeDroppedMessage],
  [tag('usage'), decodeUsageMessage],
  [tag('end'), decodeEndMessage],
  [tag('done'), decodeDone],
  [tag('pong'), decodePong],
  [tag('error'), decodeErrorMessage],
]

export function decodeMessage(value: unknown): Message {
  if (!within(value, MAX_DEPTH)) return { raw: {} }
  try {
    if (!wellFormed(value)) throw new DecodeError('a string holds a lone surrogate')
    return dispatch(value, messageVariants)
  } catch (error) {
    if (!(error instanceof DecodeError)) throw error
    return { raw: isObject(value) ? copyObject(value) : {} }
  }
}

export function encodeMessage(value: Message): JsonObject {
  if (value.type === 'result') return encodeResult(value as Result)
  if (value.type === 'send') return encodeSend(value as Send)
  if (value.type === 'credit') return encodeCredit(value as Credit)
  if (value.type === 'start') return encodeStartMessage(value as StartMessage)
  if (value.type === 'prediction') return encodePredictionMessage(value as PredictionMessage)
  if (value.type === 'dropped') return encodeDroppedMessage(value as DroppedMessage)
  if (value.type === 'usage') return encodeUsageMessage(value as UsageMessage)
  if (value.type === 'end') return encodeEndMessage(value as EndMessage)
  if (value.type === 'done') return encodeDone(value as Done)
  if (value.type === 'pong') return encodePong(value as Pong)
  if (value.type === 'error') return encodeErrorMessage(value as ErrorMessage)
  return copyObject(value.raw)
}

export type PopComponent = InferenceComponent | RawComponent

const popComponentVariants: Variants<InferenceComponent | RawComponent> = [
  [tag('inference'), decodeInferenceComponent],
  [always, decodeRawComponent],
]

export function decodePopComponent(value: unknown): PopComponent {
  return dispatch(value, popComponentVariants)
}

export function encodePopComponent(value: PopComponent): JsonObject {
  if (value.type === 'inference') return encodeInferenceComponent(value as InferenceComponent)
  return encodeRawComponent(value as RawComponent)
}

/** A region that crops every frame before inference. Coordinates are source pixels, with the origin at the top left of the frame. */
export type Roi = RoiRectangle | RoiContour

const roiVariants: Variants<RoiRectangle | RoiContour> = [
  [tag('rectangle'), decodeRoiRectangle],
  [tag('contour'), decodeRoiContour],
]

export function decodeRoi(value: unknown): Roi {
  return dispatch(value, roiVariants)
}

export function encodeRoi(value: Roi): JsonObject {
  if (value.type === 'rectangle') return encodeRoiRectangle(value as RoiRectangle)
  return encodeRoiContour(value as RoiContour)
}

/** A message a Run delivers. The server sends start, prediction, dropped, usage and end; the Pipeline adds queued, retrying, reconnecting and reconnected. */
export type RunMessage = StartMessage | PredictionMessage | DroppedMessage | UsageMessage | EndMessage | QueuedMessage | RetryingMessage | ReconnectingMessage | ReconnectedMessage

const runMessageVariants: Variants<StartMessage | PredictionMessage | DroppedMessage | UsageMessage | EndMessage | QueuedMessage | RetryingMessage | ReconnectingMessage | ReconnectedMessage> = [
  [tag('start'), decodeStartMessage],
  [tag('prediction'), decodePredictionMessage],
  [tag('dropped'), decodeDroppedMessage],
  [tag('usage'), decodeUsageMessage],
  [tag('end'), decodeEndMessage],
  [tag('queued'), decodeQueuedMessage],
  [tag('retrying'), decodeRetryingMessage],
  [tag('reconnecting'), decodeReconnectingMessage],
  [tag('reconnected'), decodeReconnectedMessage],
]

export function decodeRunMessage(value: unknown): RunMessage {
  return dispatch(value, runMessageVariants)
}

export function encodeRunMessage(value: RunMessage): JsonObject {
  if (value.type === 'start') return encodeStartMessage(value as StartMessage)
  if (value.type === 'prediction') return encodePredictionMessage(value as PredictionMessage)
  if (value.type === 'dropped') return encodeDroppedMessage(value as DroppedMessage)
  if (value.type === 'usage') return encodeUsageMessage(value as UsageMessage)
  if (value.type === 'end') return encodeEndMessage(value as EndMessage)
  if (value.type === 'queued') return encodeQueuedMessage(value as QueuedMessage)
  if (value.type === 'retrying') return encodeRetryingMessage(value as RetryingMessage)
  if (value.type === 'reconnecting') return encodeReconnectingMessage(value as ReconnectingMessage)
  return encodeReconnectedMessage(value as ReconnectedMessage)
}
