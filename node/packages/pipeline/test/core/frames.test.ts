import { expect, test } from 'vitest'
import { chunkFrame, combinedFrame, decode, encode, type Decoded } from '../../src/core/frames'
import { toCause } from '../../src/core/sdkError'
import { decodeCommand, decodeSetSource, encodeCause, type JsonObject } from '../../src/protocol'
import { exampleFiles, loadFixture, readExample, replay, type FixtureCase } from './fixtures'

interface UploadFrameCase extends FixtureCase {
  readonly kind: 'chunk' | 'combined'
  readonly header?: JsonObject
  readonly media: string
  readonly frame: string
}

const cases: readonly UploadFrameCase[] = loadFixture('uploadFrames.json')

replay(cases, ({ kind, header, media: mediaHex, frame }) => {
  const media = fromHex(mediaHex)
  if (kind === 'chunk') return difference([...chunkFrame(media).bytes], [...fromHex(frame)])
  const { bytes } = combinedFrame(decodeSetSource(header), media)
  const headerEnd = 5 + new DataView(bytes.buffer).getUint32(1)
  // Key order and spacing belong to each JSON writer, so the header is compared as JSON.
  const got = [
    bytes[0],
    JSON.parse(new TextDecoder().decode(bytes.subarray(5, headerEnd))),
    ...bytes.subarray(headerEnd),
  ]
  return difference(got, [0x02, header, ...media])
})

function difference(got: unknown, want: unknown): string {
  try {
    expect(got).toEqual(want)
    return ''
  } catch (error) {
    return String(error)
  }
}

function fromHex(hex: string): Uint8Array {
  return Uint8Array.from(hex.match(/../g) ?? [], (byte) => parseInt(byte, 16))
}

function decodeText(text: string): Decoded {
  return decode({ kind: 'text', text })
}

test.each(exampleFiles('valid/', 'command-'))('%s encodes to a text frame with the same JSON', (file) => {
  const command: JsonObject = JSON.parse(readExample(file))

  expect(JSON.parse(encode(decodeCommand(command)).text)).toEqual(command)
})

test.each(exampleFiles('sdk/valid/', 'reconnecting-'))(
  'the cause in %s is written from an error of the SDK',
  (file) => {
    const { cause } = JSON.parse(readExample(file))

    expect(encodeCause(toCause({ message: 'unused', ...cause }))).toEqual(cause)
  },
)

test.each(exampleFiles('invalid/', 'message-reconnect'))(
  '%s, which a server never sends, decodes with no type',
  (file) => {
    expect(decodeText(readExample(file))).toEqual({
      kind: 'message',
      message: { raw: JSON.parse(readExample(file)) },
    })
  },
)

test('a message type the SDK does not know decodes with no type and keeps its JSON', () => {
  const json = { type: 'from-the-future', id: 's1' }

  expect(decodeText(JSON.stringify(json))).toEqual({ kind: 'message', message: { raw: json } })
})

test.each(['constructor', '__proto__'])('a message of type %s, a name every object has, is unknown', (type) => {
  expect(decodeText(JSON.stringify({ type }))).toEqual({ kind: 'message', message: { raw: { type } } })
})

const messageTags: readonly string[] = JSON.parse(readExample('../schema/message.json')).oneOf.map(
  ({ $ref }: { $ref: string }) => JSON.parse(readExample(`../schema/${$ref}`)).properties.type.const,
)

test.each(messageTags.filter((tag) => tag !== 'done'))('a %s message that lacks its fields is malformed', (tag) => {
  expect(decodeText(JSON.stringify({ type: tag })).kind).toBe('malformed')
})

test.each([
  'not json',
  '',
  '[1,2]',
  '42',
  '1e999',
  'null',
  '{"id":"s1"}',
  '{"type":7}',
  '{"type":"send","id":"s1","credit":"many"}',
  '{"type":"send","id":"s1","credit":1.5}',
])('a frame that is not a message is malformed: %s', (text) => {
  expect(decodeText(text).kind).toBe('malformed')
})

test('a binary frame from the server is malformed', () => {
  expect(decode({ kind: 'binary', bytes: Uint8Array.of(1, 2, 3) }).kind).toBe('malformed')
})

test('a number a double cannot hold keeps its value', () => {
  expect(decodeText('{"type":"credit","id":"s1","bytes":9223372036854775807}')).toMatchObject({
    message: { bytes: 9_223_372_036_854_775_807n },
  })
})

test.each([500, 100_000])('an unknown message nested %i levels deep decodes', (levels) => {
  const nested = '['.repeat(levels) + ']'.repeat(levels)

  expect(decodeText(`{"type":"from-the-future","extra":${nested}}`).kind).toBe('message')
})

test('no truncated or altered message makes decode throw', () => {
  for (const sample of exampleFiles('valid/', 'message-').map(readExample)) {
    for (let index = 0; index < sample.length; index++) {
      const altered = ['', '"', '{', '\ud800', '9'].map(
        (text) => sample.slice(0, index) + text + sample.slice(index + 1),
      )
      for (const text of [sample.slice(0, index), ...altered]) expect(() => decodeText(text)).not.toThrow()
    }
  }
})
