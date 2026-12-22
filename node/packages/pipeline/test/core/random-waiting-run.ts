import type { Input, SocketInput } from '../../src/core/input'
import type { Frame } from '../../src/core/frames'
import type { Output, ReadUpload } from '../../src/core/output'
import { defaultSettings } from '../../src/core/settings'
import { preempts, type Source } from '../../src/core/source'
import { initialState, type State } from '../../src/core/state'
import { step } from '../../src/core/step'
import { decodeMessage, type JsonObject } from '../../src/protocol'
import { bytes, emptyPop, HOUR, SECOND, stream, uploadSource, urlSource } from './session'

export type Server = 'legal' | 'repeatsAnswers'

type NamedInput = readonly [name: string, input: Input]

const STEPS = 150
const START = Date.UTC(2026, 0, 1)

/**
 * Feeds random events through the core, standing in for the shell and for a server that is legal: it answers only a
 * setSource that is out on the socket, and ends only a source it accepted. One that repeats answers, which no server does,
 * also gives answers it already gave. A run is a pure function of its seed, so a failure can be replayed.
 */
export class RandomWaitingRun {
  state: State = initialState({ ...defaultSettings, waitingLimit: 4, waitBound: 90 * SECOND })
  readonly log: string[] = []
  /** The order in which the sources joined the waiting list. */
  readonly joinOrder = new Map<string, number>()
  doubleSend: string | undefined

  readonly #server: Server
  readonly #random: () => number
  #elapsed = 0
  #joins = 0
  #socket = 0
  /** On this socket: each setSource sent and not answered, each source accepted and not ended, the answers given. */
  readonly #outstanding = new Set<string>()
  readonly #accepted = new Set<string>()
  readonly #answers: JsonObject[] = []
  #reads: readonly ReadUpload[] = []

  constructor(seed: number, server: Server) {
    this.#server = server
    this.#random = randomFrom(seed)
  }

  /** Whether a setSource of the source is on the socket, or waits for the shell to read its bytes. */
  isBeingSent(id: string): boolean {
    return this.#outstanding.has(id) || this.#reads.some((read) => read.extent === 'whole' && read.id === id)
  }

  /** The first thing that is wrong after any step. */
  firstViolation(violationIn: (run: RandomWaitingRun) => string | undefined): string | undefined {
    const opening: readonly (() => NamedInput)[] = [
      () => ['setPop', { kind: 'setPop', pop: emptyPop }],
      () => this.#report('exchanged', { kind: 'exchanged', epoch: this.state.epoch, expiresAt: START + 24 * HOUR }),
      () => this.#report('opened', { kind: 'opened', epoch: this.state.epoch }),
    ]
    for (let index = 0; index < opening.length + STEPS; index++) {
      const [name, input] = opening[index]?.() ?? this.#next()
      this.#feed(name, input)
      const violation = violationIn(this)
      if (violation !== undefined) return `${violation}\n${this.log.join('\n')}`
    }
    return undefined
  }

  #feed(name: string, input: Input): void {
    this.doubleSend = undefined
    this.#elapsed += this.#below(20 * SECOND)
    this.log.push(`${this.#elapsed} ${name}`)
    const time = { now: START + this.#elapsed, elapsed: this.#elapsed }
    const { state, outputs } = step(this.state, input, time, this.#below(9) / 8)
    this.state = state
    if (state.epoch !== this.#socket) this.#useSocket(state.epoch)
    for (const output of outputs) this.#observe(output)
    this.#reads = this.#reads.filter((read) => state.uploads.some(({ token }) => token === read.token))
  }

  #useSocket(epoch: number): void {
    this.#socket = epoch
    this.#outstanding.clear()
    this.#accepted.clear()
    this.#answers.length = 0
  }

  #observe(output: Output): void {
    if (output.kind === 'readUpload') this.#reads = [...this.#reads, output]
    if (output.kind === 'deliver' && output.message.type === 'queued') {
      this.joinOrder.set(output.runId, ++this.#joins)
    }
    if (output.kind !== 'send') return
    const id = setSourceId(output.frame)
    if (id === undefined) return
    this.log.push(`    sent setSource ${id}`)
    if (this.#outstanding.has(id)) this.doubleSend = `setSource ${id} was sent twice on a socket with no answer between`
    this.#outstanding.add(id)
  }

  #next(): NamedInput {
    if (this.state.phase !== 'open' && this.#below(10) < 7) return this.#progress()
    if (this.#server === 'repeatsAnswers') {
      const again = this.#below(4) === 0 ? this.#pick(this.#answers) : undefined
      if (again !== undefined) return this.#hear(again)
      const waiter = this.#below(6) === 0 ? this.#pick(this.state.waiting.waiters) : undefined
      if (waiter !== undefined) return this.#hear(errorFor(waiter.id, 'overloaded'))
    }
    return this.#act(this.#below(21)) ?? this.#runOutTimer()
  }

  /** Undefined when the state gives the action nothing to act on. */
  #act(action: number): NamedInput | undefined {
    switch (action) {
      case 0:
      case 1:
      case 2:
        return setSource(urlSource({ live: this.#below(5) === 0 }))
      case 3:
        return setSource(uploadSource(bytes(1 + this.#below(99))))
      case 4:
        return setSource(uploadSource(stream(10)))
      case 5:
        return setSource(uploadSource(stream()))
      case 6:
      case 7:
      case 8:
        return this.#answer(this.#refusable(), (id) => errorFor(id, 'queue_full'))
      case 9:
      case 10:
        return this.#answer([...this.#outstanding], (id) => ({ type: 'result', id }))
      case 11:
        return this.#answer([...this.#outstanding], (id) => errorFor(id, 'overloaded'))
      case 12:
        return this.#answer([...this.#outstanding], (id) => errorFor(id, 'invalid_request'))
      case 13: {
        const source = this.#pick(this.state.sources)
        return source && [`cancel ${source.id}`, { kind: 'stopSource', id: source.id }]
      }
      case 14:
        return this.#end()
      case 15:
        return this.#closeSocket()
      case 16:
        return setSource(urlSource({ mode: 'preempt' }))
      case 17:
        return this.#answerRead()
      case 18: {
        const id = this.#pick([...this.#accepted])
        return id === undefined ? undefined : this.#hear({ type: 'credit', id, bytes: 64 })
      }
      default:
        return undefined
    }
  }

  #answer(ids: readonly string[], answerFor: (id: string) => JsonObject): NamedInput | undefined {
    const id = this.#pick(ids)
    return id === undefined ? undefined : this.#hear(answerFor(id))
  }

  #refusable(): readonly string[] {
    const preempting = this.state.sources.filter(({ source }) => preempts(source)).map(({ id }) => id)
    return [...this.#outstanding].filter((id) => !preempting.includes(id))
  }

  #end(): NamedInput | undefined {
    const id = this.#pick([...this.#accepted])
    return id === undefined
      ? undefined
      : this.#hear({ type: 'end', id, reason: this.#below(2) === 0 ? 'eos' : 'stopped' })
  }

  #answerRead(): NamedInput | undefined {
    const read = this.#pick(this.#reads)
    if (read === undefined) return undefined
    this.#reads = this.#reads.filter((other) => other !== read)
    const { epoch, id, token, count } = read
    if (this.#below(5) === 0) {
      return this.#report(`upload failed ${id}`, { kind: 'uploadFailed', epoch, id, token, cause: 'read failed' })
    }
    const data = new Uint8Array(Math.min(count, 10))
    return this.#report(`upload read ${id}`, {
      kind: 'uploadRead',
      epoch,
      id,
      token,
      data,
      last: this.#below(3) === 0,
    })
  }

  #progress(): NamedInput {
    switch (this.state.phase) {
      case 'backingOff':
        return this.#runOutTimer()
      case 'connecting':
        return this.#report('opened', { kind: 'opened', epoch: this.state.epoch })
      default:
        return setSource(urlSource())
    }
  }

  #runOutTimer(): NamedInput {
    const timer = this.#pick(this.state.timers.armed)
    return timer === undefined
      ? this.#closeSocket()
      : [`${timer.purpose.kind} timer`, { kind: 'elapsed', timerId: timer.id }]
  }

  #closeSocket(): NamedInput {
    return this.#report('socket closes', {
      kind: 'failed',
      epoch: this.state.epoch,
      failure: { kind: 'closed', code: 1001 },
    })
  }

  // An answer to a send ends its wait, and a result means that the server holds the source until it ends.
  #hear(json: JsonObject): NamedInput {
    const id = String(json.id)
    if (json.type !== 'credit') this.#outstanding.delete(id)
    if (json.type === 'result') this.#accepted.add(id)
    if (json.type === 'end') this.#accepted.delete(id)
    if (json.type === 'result' || json.type === 'error') this.#answers.push(json)
    return this.#report(JSON.stringify(json), {
      kind: 'received',
      epoch: this.state.epoch,
      message: decodeMessage(json),
    })
  }

  #report(name: string, input: SocketInput): NamedInput {
    return [name, input]
  }

  #below(limit: number): number {
    return Math.floor(this.#random() * limit)
  }

  #pick<T>(items: readonly T[]): T | undefined {
    return items[this.#below(items.length)]
  }
}

function setSource(source: Source): NamedInput {
  const { media, options } = source
  return [`setSource ${media.kind} ${JSON.stringify(options)}`, { kind: 'setSource', source }]
}

function errorFor(id: string, error: string): JsonObject {
  return { type: 'error', id, error, message: 'no' }
}

function setSourceId(frame: Frame): string | undefined {
  const command = headerOf(frame)
  return command?.type === 'setSource' ? String(command.id) : undefined
}

function headerOf(frame: Frame): JsonObject | undefined {
  if (frame.kind === 'text') return JSON.parse(frame.text)
  if (frame.bytes[0] !== 2) return undefined
  const { buffer, byteOffset } = frame.bytes
  const length = new DataView(buffer, byteOffset).getUint32(1)
  return JSON.parse(new TextDecoder().decode(frame.bytes.subarray(5, 5 + length)))
}

/** The mulberry32 generator: small, and the same on every host. */
function randomFrom(seed: number): () => number {
  let state = seed
  return () => {
    state = (state + 0x6d2b79f5) | 0
    let mixed = Math.imul(state ^ (state >>> 15), 1 | state)
    mixed = (mixed + Math.imul(mixed ^ (mixed >>> 7), 61 | mixed)) ^ mixed
    return ((mixed ^ (mixed >>> 14)) >>> 0) / 2 ** 32
  }
}
