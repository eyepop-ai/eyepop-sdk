import { expect } from 'vitest'
import type { Input, SocketInput } from '../../src/core/input'
import type { Output, ReadUpload } from '../../src/core/output'
import type { SdkError } from '../../src/core/sdkError'
import { defaultSettings, type Settings } from '../../src/core/settings'
import type { Source, SourceOptions, UploadContent } from '../../src/core/source'
import { initialState, type State } from '../../src/core/state'
import { step } from '../../src/core/step'
import type { Failure } from '../../src/core/supervision'
import type { TimerPurpose } from '../../src/core/timers'
import { decodeMessage, type EndMessageReason, type JsonObject, type Pop } from '../../src/protocol'
import { deepFreeze } from './deepFreeze'

export const SECOND = 1_000
export const MINUTE = 60 * SECOND
export const HOUR = 60 * MINUTE

export const dropped: Failure = { kind: 'closed', code: 1001 }
export const unreachable: Failure = { kind: 'upgrade' }

export interface At {
  /** How long after the previous input this one comes, in milliseconds. */
  readonly after?: number
  readonly random?: number
}

type OutputOf<K extends Output['kind']> = Extract<Output, { kind: K }>

/** Omit over each variant of a union. */
type WithoutEpoch<T> = T extends unknown ? Omit<T, 'epoch'> : never

/** Drives the core the way the shell does, with a clock that moves only when a test says so. Every state is frozen. */
export class Session {
  state: State
  out: readonly Output[] = []
  now = Date.UTC(2026, 0, 1)
  #elapsed = 0

  constructor(settings: Partial<Settings> = {}) {
    this.state = deepFreeze(initialState({ ...defaultSettings, ...settings }))
  }

  /** The socket is open, the token lasts an hour and an empty pop has applied. The next id is "2". */
  static opened(settings?: Partial<Settings>): Session {
    const session = new Session(settings).feed({ kind: 'setPop', pop: emptyPop })
    return session.exchanged(HOUR).open().hear({ type: 'result', id: '1' })
  }

  feed(input: Input, { after = 0, random = 0.5 }: At = {}): this {
    this.now += after
    this.#elapsed += after
    const next = step(this.state, deepFreeze(input), { now: this.now, elapsed: this.#elapsed }, random)
    this.state = deepFreeze(next.state)
    this.out = next.outputs
    return this
  }

  /** An input about the current socket or connect attempt. */
  report(input: WithoutEpoch<SocketInput>, at?: At): this {
    return this.feed({ ...input, epoch: this.state.epoch }, at)
  }

  exchanged(lifetime: number): this {
    return this.report({ kind: 'exchanged', expiresAt: this.now + lifetime })
  }

  /** The socket of the latest connect opens, after any backoff before it. */
  open(at?: At): this {
    return this.#endBackoff().report({ kind: 'opened' }, at)
  }

  /** The current socket or connect attempt fails, after any backoff before it. */
  fail(failure: Failure, at?: At): this {
    return this.#endBackoff().report({ kind: 'failed', failure }, at)
  }

  read(at?: At): this {
    return this.report({ kind: 'reading' }, at)
  }

  hear(json: JsonObject, at?: At): this {
    return this.report({ kind: 'received', message: decodeMessage(json) }, at)
  }

  refuse(id: string, error: string, at?: At): this {
    return this.hear({ type: 'error', id, error, message: 'no' }, at)
  }

  ping(): string {
    return this.feed({ kind: 'ping' }).issued()
  }

  setPop(pop: Pop = anotherPop): string {
    return this.feed({ kind: 'setPop', pop }).issued()
  }

  run(source: Source): string {
    return this.feed({ kind: 'setSource', source }).issued()
  }

  cancel(id: string, at?: At): this {
    return this.feed({ kind: 'stopSource', id }, at)
  }

  quit(): this {
    return this.feed({ kind: 'quit' })
  }

  /** The delay of the armed timer runs out. */
  elapse(purpose: TimerPurpose, at?: At): this {
    return this.feed({ kind: 'elapsed', timerId: this.timerId(purpose) }, at)
  }

  answerRead(read: ReadUpload, bytes: number, position: 'more' | 'last' = 'more'): this {
    const { epoch, id, token } = read
    return this.feed({ kind: 'uploadRead', epoch, id, token, data: new Uint8Array(bytes), last: position === 'last' })
  }

  failRead({ epoch, id, token }: ReadUpload, cause: unknown): this {
    return this.feed({ kind: 'uploadFailed', epoch, id, token, cause })
  }

  all<K extends Output['kind']>(kind: K): readonly OutputOf<K>[] {
    return this.out.filter((output): output is OutputOf<K> => output.kind === kind)
  }

  only<K extends Output['kind']>(kind: K): OutputOf<K> {
    return single(this.all(kind))
  }

  issued(): string {
    return this.only('issued').id
  }

  /** The id of the setPop the reconnect just sent. */
  issuedByReconnect(): string {
    return single(this.state.pending.filter(({ issuedBy }) => issuedBy === 'reconnect')).command.id
  }

  sent(): readonly JsonObject[] {
    return this.all('send').flatMap(({ frame }): JsonObject[] =>
      frame.kind === 'text' ? [JSON.parse(frame.text)] : [],
    )
  }

  endReasons(): readonly EndMessageReason[] {
    return this.all('deliver').flatMap(({ message }) => (message.type === 'end' ? [message.reason] : []))
  }

  runError(): SdkError {
    const { outcome } = this.only('closeRun')
    if (outcome.kind !== 'failed') throw new Error(`the Run ${outcome.kind}`)
    return outcome.error
  }

  timerId(purpose: TimerPurpose): number {
    return single(this.state.timers.armed.filter((timer) => timerKey(timer.purpose) === timerKey(purpose))).id
  }

  /** The wait before the connect the last step asked for. */
  connectDelay(): number | undefined {
    if (this.all('connect').length > 0) return 0
    return this.state.phase === 'backingOff' ? this.only('startTimer').delay : undefined
  }

  #endBackoff(): this {
    return this.state.phase === 'backingOff' ? this.elapse({ kind: 'backoff' }) : this
  }
}

function timerKey(purpose: TimerPurpose): string {
  return purpose.kind === 'resend' ? `resend ${purpose.sourceId}` : purpose.kind
}

export function single<T>(items: readonly T[]): T {
  expect(items).toHaveLength(1)
  const [item] = items
  if (item === undefined) throw new Error('the item is undefined')
  return item
}

export const emptyPop: Pop = { components: [], raw: {} }
export const anotherPop: Pop = { components: [{ type: 'source', raw: {} }], raw: {} }

export function urlSource(options: SourceOptions = {}): Source {
  return { media: { kind: 'url', url: 'https://example.com/a.jpg' }, options }
}

export function uploadSource(content: UploadContent, options: SourceOptions = {}): Source {
  return { media: { kind: 'upload', contentType: 'image/jpeg', content }, options }
}

export function bytes(length: number): UploadContent {
  return { kind: 'bytes', bytes: new Uint8Array(length) }
}

export function stream(length?: number): UploadContent {
  return { kind: 'stream', open: () => undefined, length }
}
