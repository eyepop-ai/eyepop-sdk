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
