import {
  decodeMessage,
  encodeCommand,
  encodeSetSource,
  parseJson,
  stringifyJson,
  type Command,
  type Message,
  type SetSource,
} from '../protocol'

export interface TextFrame {
  readonly kind: 'text'
  readonly text: string
}

export interface BinaryFrame {
  readonly kind: 'binary'
  readonly bytes: Uint8Array
}

export type Frame = TextFrame | BinaryFrame

export type Decoded =
  { readonly kind: 'message'; readonly message: Message } | { readonly kind: 'malformed'; readonly reason: string }

const CHUNK_KIND = 0x01
const COMBINED_KIND = 0x02
const HEADER_START = 5

type MessageTag = Exclude<Message['type'], undefined>

// The compiler keeps this equal to the generated union: a missing tag and an extra one are both errors.
const knownTags: Readonly<Record<MessageTag, true>> = {
  result: true,
  send: true,
  credit: true,
  start: true,
  prediction: true,
  dropped: true,
  usage: true,
  end: true,
  done: true,
  pong: true,
  error: true,
}

export function encode(command: Command): TextFrame {
  return { kind: 'text', text: stringifyJson(encodeCommand(command)) }
}

export function chunkFrame(media: Uint8Array): BinaryFrame {
  const bytes = new Uint8Array(1 + media.length)
  bytes[0] = CHUNK_KIND
  bytes.set(media, 1)
  return { kind: 'binary', bytes }
}

export function combinedFrame(header: SetSource, media: Uint8Array): BinaryFrame {
  const json = new TextEncoder().encode(stringifyJson(encodeSetSource(header)))
  const bytes = new Uint8Array(HEADER_START + json.length + media.length)
  bytes[0] = COMBINED_KIND
  new DataView(bytes.buffer).setUint32(1, json.length)
  bytes.set(json, HEADER_START)
  bytes.set(media, HEADER_START + json.length)
  return { kind: 'binary', bytes }
}

/** Never throws. A message of a type this SDK does not know decodes with no type, so a newer server does not break it. */
export function decode(frame: Frame): Decoded {
  if (frame.kind === 'binary') return malformed('the server sent a binary frame')
  let value: unknown
  try {
    value = parseJson(frame.text)
  } catch {
    return malformed('not JSON')
  }
  const tag = tagOf(value)
  if (tag === undefined) return malformed('not an object with a string type')
  const message = decodeMessage(value)
  return message.type === undefined && Object.hasOwn(knownTags, tag)
    ? malformed(`a ${tag} message is missing a field or holds a wrong one`)
    : { kind: 'message', message }
}

function tagOf(value: unknown): string | undefined {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) return undefined
  return 'type' in value && typeof value.type === 'string' ? value.type : undefined
}

function malformed(reason: string): Decoded {
  return { kind: 'malformed', reason }
}
