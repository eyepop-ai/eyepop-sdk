import { readFileSync } from 'node:fs'
import { describe, expect, test } from 'vitest'
import {
  decodeCommand,
  decodeMessage,
  encodeCommand,
  encodeMessage,
  ExactNumber,
  length,
  parseJson,
  stringifyJson,
  type JsonObject,
} from '../src/protocol'

type DecodingCase = {
  name?: string
  file?: string
  union: 'command' | 'message'
  text?: string
  variant: string
  unchanged: boolean
  keeps?: string
  diverges?: Record<string, string>
  rule?: string
}

const examples = new URL('../../../../protocol/examples/', import.meta.url)
const casesText = readFileSync(new URL('decoding.json', examples), 'utf8')
const cases: DecodingCase[] = JSON.parse(casesText)

function textOf(testCase: DecodingCase): string {
  return testCase.file ? readFileSync(new URL(testCase.file, examples), 'utf8') : (testCase.text ?? '')
}

function decodedVariant(union: DecodingCase['union'], value: unknown): { variant: string; encoded: JsonObject } {
  const decoded = union === 'command' ? decodeCommand(value) : decodeMessage(value)
  const encoded = union === 'command' ? encodeCommand(decoded as never) : encodeMessage(decoded as never)
  return { variant: decoded.type === undefined ? 'Unknown' : String(encoded.type), encoded }
}

// A number as exact digits and a power of ten, so that 1.0, 1e0 and 10e-1 are the same value.
function canonicalNumber(number: unknown): string {
  const token = number instanceof ExactNumber ? number.source : String(number)
  const [, sign, whole, fraction = '', exponent = '0'] = /^(-?)(\d+)(?:\.(\d+))?(?:[eE]([+-]?\d+))?$/.exec(token) ?? []
  const digits = (whole + fraction).replace(/^0+/, '')
  if (digits === '') return '0'
  const trimmed = digits.replace(/0+$/, '')
  return `${sign}${trimmed}e${Number(exponent) - fraction.length + digits.length - trimmed.length}`
}

function sameJson(a: unknown, b: unknown): boolean {
  if (Array.isArray(a) || Array.isArray(b)) {
    return Array.isArray(a) && Array.isArray(b) && a.length === b.length && a.every((item, i) => sameJson(item, b[i]))
  }
  const isNumber = (value: unknown) => typeof value === 'number' || value instanceof ExactNumber
  if (isNumber(a) || isNumber(b)) return isNumber(a) && isNumber(b) && canonicalNumber(a) === canonicalNumber(b)
  if (typeof a === 'object' && a !== null && typeof b === 'object' && b !== null) {
    const keys = Object.keys(a)
    return (
      keys.length === Object.keys(b).length &&
      keys.every((key) => key in b && sameJson((a as JsonObject)[key], (b as JsonObject)[key]))
    )
  }
  return a === b
}

function decodingProblem(testCase: DecodingCase, text: string): string {
  const { variant, encoded } = decodedVariant(testCase.union, parseJson(text))
  if (variant !== testCase.variant) return `decoded to ${variant}, want ${testCase.variant}`
  const encodedText = stringifyJson(encoded)
  if (sameJson(parseJson(encodedText), parseJson(text)) !== testCase.unchanged) {
    return `encoded ${encodedText}, want unchanged = ${testCase.unchanged}`
  }
  if (!encodedText.includes(testCase.keeps ?? '')) return `encoded ${encodedText}, want it to contain ${testCase.keeps}`
  return ''
}

describe('decoding.json', () => {
  test('reads every case in decoding.json', () => {
    // An independent count catches a case the parse dropped; the floor catches cases deleted from the file.
    expect(cases).toHaveLength(casesText.split('"union"').length - 1)
    expect(cases.length).toBeGreaterThanOrEqual(100)
  })

  test.each(cases.map((testCase) => [testCase.file ?? testCase.name, testCase] as const))('%s', (_name, testCase) => {
    const problem = (() => {
      try {
        return decodingProblem(testCase, textOf(testCase))
      } catch (error) {
        return String(error)
      }
    })()
    const reason = testCase.diverges?.node
    const rule = testCase.rule ? `wire rule ${testCase.rule}: ` : ''
    if (reason !== undefined)
      expect(problem, `${rule}passes but is marked as a known Node divergence (${reason})`).not.toBe('')
    else expect(problem, rule).toBe('')
  })
})

test('a decoded message is the same whether read from text or from plain parsed objects', () => {
  const text = '{"type":"credit","id":"c1","bytes":1}'

  expect(decodeMessage(JSON.parse(text))).toEqual(decodeMessage(parseJson(text)))
})

test('an encoded value decodes without a text round trip', () => {
  const credit = decodeMessage(parseJson('{"type":"credit","id":"c1","bytes":1}'))

  expect(decodeMessage(encodeMessage(credit as never)).type).toBe('credit')
})

test('a field set to undefined is removed from the retained JSON', () => {
  const command = decodeCommand(parseJson('{"type":"setSource","id":"s1","url":"u"}'))

  const encoded = encodeCommand({ ...command, url: undefined, assetUuid: 'a' } as never)

  expect(encoded).toMatchObject({ assetUuid: 'a' })
  expect(encoded).not.toHaveProperty('url')
})

test('a decoded value is a snapshot of its input', () => {
  const input = { type: 'result', id: 'r1', extra: { status: 'original' } }
  const message = decodeMessage(input)

  input.extra.status = 'changed'

  expect(encodeMessage(message as never)).toMatchObject({ extra: { status: 'original' } })
})

test('a string length counts code points', () => {
  expect([length('\u{1F600}'), length('e\u0301')]).toEqual([1, 2])
})
