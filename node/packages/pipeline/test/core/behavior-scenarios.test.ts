import { expect, test } from 'vitest'
import type { Input } from '../../src/core/input'
import type { Output, ReadUpload } from '../../src/core/output'
import { isStopping } from '../../src/core/runs'
import type { SdkError } from '../../src/core/sdkError'
import { defaultSettings, type Settings } from '../../src/core/settings'
import type { MediaMember, Source } from '../../src/core/source'
import { initialState, type State } from '../../src/core/state'
import { step } from '../../src/core/step'
import type { TimerPurpose } from '../../src/core/timers'
import { decodeMessage, decodePop, encodeMessage, encodeRunMessage, stringifyJson } from '../../src/protocol'
import { deepFreeze } from './deepFreeze'
import { failureOf, loadFixture, replay, type FixtureCase, type FixtureFailure } from './fixtures'

interface MemberInput {
  readonly url?: string
  readonly upload?: { readonly contentType: string; readonly length?: number }
}

type ScenarioInput =
  | { readonly kind: 'setPop'; readonly pop: unknown }
  | ({
      readonly kind: 'setSource'
      readonly live?: boolean
      readonly preempt?: boolean
      readonly group?: readonly MemberInput[]
    } & MemberInput)
  | { readonly kind: 'stopSource' | 'uploadFailed'; readonly id: string }
  | { readonly kind: 'ping' | 'quit' | 'getGraph' }
  | { readonly kind: 'message'; readonly message: unknown; readonly epoch?: number }
  | { readonly kind: 'failed'; readonly failure: FixtureFailure; readonly epoch?: number }
  | { readonly kind: 'exchanged'; readonly expiresInMs: number; readonly epoch?: number }
  | { readonly kind: 'opened' | 'reading' | 'malformed'; readonly epoch?: number }
  | { readonly kind: 'elapsed'; readonly timer: string }

type Json = Readonly<Record<string, unknown>>

interface ScenarioStep {
  readonly atMs?: number
  readonly wallJumpMs?: number
  readonly random?: number
  readonly in: ScenarioInput
  readonly out: readonly Json[]
  readonly state?: Json
}

interface ScenarioSettings {
  readonly initialMs?: number
  readonly capMs?: number
  readonly healthyMs?: number
  readonly giveUpMs?: number
  readonly refreshMs?: number
  readonly silentMs?: number
  readonly waitingLimit?: number
  readonly waitBoundMs?: number
}

interface Scenario extends FixtureCase {
  readonly after?: string
  readonly settings?: ScenarioSettings
  readonly steps: readonly ScenarioStep[]
}

const WALL_START = Date.UTC(2026, 0, 1)

const scenarios: readonly Scenario[] = loadFixture('scenarios.json')

replay(scenarios, (scenario) => {
  const chain = chainOf(scenario)
  const run = new ScenarioRun(settingsOf(chain.find(({ settings }) => settings !== undefined)?.settings ?? {}))
  for (const { name, steps } of chain) {
    for (const [index, scenarioStep] of steps.entries()) {
      const problem = run.take(scenarioStep)
      if (problem !== '') return `${name}, step ${index + 1}: ${problem}`
    }
  }
  return ''
})

function chainOf(scenario: Scenario): readonly Scenario[] {
  if (scenario.after === undefined) return [scenario]
  // Only an earlier scenario can be continued, so a chain cannot loop.
  const earlier = scenarios.slice(0, scenarios.indexOf(scenario)).find(({ name }) => name === scenario.after)
  if (earlier === undefined) throw new Error(`${scenario.name}: no earlier scenario is named ${scenario.after}`)
  return [...chainOf(earlier), scenario]
}

function settingsOf(settings: ScenarioSettings): Settings {
  return {
    initialDelay: settings.initialMs ?? defaultSettings.initialDelay,
    capDelay: settings.capMs ?? defaultSettings.capDelay,
    healthyDuration: settings.healthyMs ?? defaultSettings.healthyDuration,
    giveUpDuration: settings.giveUpMs ?? defaultSettings.giveUpDuration,
    tokenMargin: settings.refreshMs ?? defaultSettings.tokenMargin,
    liveness: settings.silentMs ?? defaultSettings.liveness,
    waitingLimit: settings.waitingLimit ?? defaultSettings.waitingLimit,
    waitBound: settings.waitBoundMs ?? defaultSettings.waitBound,
  }
}

class ScenarioRun {
  #state: State
  #atMs = 0
  #wallJumpMs = 0
  #epoch = 0
  readonly #timerNames = new Map<number, string>()
  readonly #latestTimers = new Map<string, number>()
  readonly #latestReads = new Map<string, ReadUpload>()

  constructor(settings: Settings) {
    this.#state = deepFreeze(initialState(settings))
  }

  take({ atMs, wallJumpMs, random, in: input, out, state }: ScenarioStep): string {
    this.#atMs = atMs ?? this.#atMs
    this.#wallJumpMs += wallJumpMs ?? 0
    const time = { now: WALL_START + this.#atMs + this.#wallJumpMs, elapsed: this.#atMs }

    const next = step(this.#state, deepFreeze(this.#inputOf(input, time.now)), time, random ?? 0.5)
    this.#state = deepFreeze(next.state)
    this.#remember(next.outputs)

    const outputs = next.outputs.map((output) => toJson(this.#project(output)))
    if (!outputsMatch(out, outputs)) return `out is ${JSON.stringify(outputs)}, want ${JSON.stringify(out)}`
    const shown = toJson(projectState(this.#state))
    return state === undefined || matches(state, shown)
      ? ''
      : `state is ${JSON.stringify(shown)}, want ${JSON.stringify(state)}`
  }

  #inputOf(input: ScenarioInput, now: number): Input {
    const epoch = 'epoch' in input && input.epoch !== undefined ? input.epoch : this.#epoch
    switch (input.kind) {
      case 'setPop':
        return { kind: 'setPop', pop: decodePop(input.pop) }
      case 'setSource':
        return { kind: 'setSource', source: sourceOf(input) }
      case 'stopSource':
        return { kind: 'stopSource', id: input.id }
      case 'ping':
      case 'quit':
        return { kind: input.kind }
      case 'getGraph':
        return { kind: 'getGraph', format: 'dot' }
      case 'message':
        return { kind: 'received', epoch, message: decodeMessage(input.message) }
      case 'failed':
        return { kind: 'failed', epoch, failure: failureOf(input.failure) }
      case 'exchanged':
        return { kind: 'exchanged', epoch, expiresAt: now + input.expiresInMs }
      case 'opened':
      case 'reading':
        return { kind: input.kind, epoch }
      case 'malformed':
        return { kind: 'malformed', epoch, reason: 'not JSON' }
      case 'elapsed':
        return { kind: 'elapsed', timerId: known(this.#latestTimers, input.timer) }
      case 'uploadFailed': {
        const read = known(this.#latestReads, input.id)
        const cause = new Error("the caller's stream failed")
        return { kind: 'uploadFailed', epoch: read.epoch, id: read.id, token: read.token, cause }
      }
    }
  }

  #remember(outputs: readonly Output[]): void {
    for (const output of outputs) {
      if (output.kind === 'connect') this.#epoch = output.epoch
      if (output.kind === 'readUpload') this.#latestReads.set(output.id, output)
      if (output.kind === 'startTimer') this.#nameTimer(output.id)
    }
  }

  #nameTimer(id: number): void {
    const armed = this.#state.timers.armed.find((timer) => timer.id === id)
    // A timer that the same step cancelled has no name a scenario can use.
    this.#timerNames.set(id, armed === undefined ? 'cancelled in the step that armed it' : timerName(armed.purpose))
    if (armed !== undefined) this.#latestTimers.set(timerName(armed.purpose), id)
  }

  #project(output: Output): Json {
    const { kind } = output
    switch (kind) {
      case 'issued':
        return { kind, id: output.id }
      case 'send':
        return output.frame.kind === 'text'
          ? { kind, command: JSON.parse(output.frame.text) }
          : { kind: 'a binary frame, which no scenario can cause' }
      case 'readUpload':
        return { kind, id: output.id, whole: output.extent === 'whole' }
      case 'deliver':
        return { kind, run: output.runId, message: encodeRunMessage(output.message) }
      case 'closeRun': {
        const { outcome, runId: run } = output
        const error = outcome.kind === 'failed' ? projectCause(outcome.error) : null
        return { kind, run, error, fromCaller: outcome.kind === 'streamFailed' }
      }
      case 'completed':
        return { kind, command: output.commandId, result: encodeMessage(output.answer) }
      case 'commandFailed':
        return { kind, command: output.commandId, error: projectCause(output.error) }
      case 'connect':
        return { kind, epoch: output.epoch, exchange: output.token === 'exchanged' }
      case 'accept':
        return { kind, epoch: output.epoch }
      case 'closeSocket':
        return { kind }
      case 'goIdle': {
        const cause = output.reason.kind === 'gaveUp' ? projectCause(output.reason.cause) : null
        return { kind, socketFailed: output.socket === 'failed', cause }
      }
      case 'startTimer':
        return { kind, timer: known(this.#timerNames, output.id), delayMs: output.delay }
      case 'cancelTimer':
        return { kind, timer: known(this.#timerNames, output.id) }
    }
  }
}

function sourceOf(input: Extract<ScenarioInput, { kind: 'setSource' }>): Source {
  return {
    media: input.group ? { kind: 'group', members: input.group.map(memberOf) } : memberOf(input),
    options: { live: input.live, mode: input.preempt ? 'preempt' : undefined },
  }
}

function memberOf({ url = 'https://example.com/a.jpg', upload }: MemberInput): MediaMember {
  return upload === undefined
    ? { kind: 'url', url }
    : {
        kind: 'upload',
        contentType: upload.contentType,
        content: { kind: 'stream', open: () => undefined, length: upload.length },
      }
}

function known<K, V>(map: ReadonlyMap<K, V>, key: K): V {
  const value = map.get(key)
  if (value === undefined) throw new Error(`the scenario names ${key}, which the core never asked for`)
  return value
}

function timerName(purpose: TimerPurpose): string {
  return purpose.kind === 'resend' ? `resend:${purpose.sourceId}` : purpose.kind
}

function projectCause({ kind, status, closeCode, errorCode }: SdkError): Json {
  return { kind, status, closeCode, errorCode }
}

function projectState(state: State): Json {
  const { lastError } = state.diagnostics
  return {
    phase: state.phase,
    epoch: state.epoch,
    reconnects: state.diagnostics.reconnects,
    lastError: lastError && projectCause(lastError),
    timers: state.timers.armed.map(({ purpose }) => timerName(purpose)),
    waiting: state.waiting.waiters.map(({ id }) => id),
    sources: state.sources.map((source) => ({
      id: source.id,
      cancelled: source.stop.kind === 'cancelled',
      stopping: isStopping(source),
      awaitingResend: source.send === 'awaitingResend',
    })),
  }
}

function toJson(value: Json): Json {
  return JSON.parse(stringifyJson(value))
}

/** Gives each written item an output of its own. The sends and the items marked ordered take theirs in the order written. */
function outputsMatch(want: readonly Json[], got: readonly Json[]): boolean {
  return want.length === got.length && assign(want, got, new Set(), -1)
}

function assign(want: readonly Json[], got: readonly Json[], taken: ReadonlySet<number>, lastOrdered: number): boolean {
  const [first, ...rest] = want
  if (first === undefined) return true
  const { ordered, ...item } = first
  const isOrdered = ordered === true || item.kind === 'send'
  return got.some(
    (output, index) =>
      !taken.has(index) &&
      (!isOrdered || index > lastOrdered) &&
      matches(item, output) &&
      assign(rest, got, new Set([...taken, index]), isOrdered ? index : lastOrdered),
  )
}

/** An object matches by the keys it writes, an array element by element, and null matches null or nothing. */
function matches(want: unknown, got: unknown): boolean {
  if (want === null) return got === null || got === undefined
  if (Array.isArray(want)) {
    return Array.isArray(got) && want.length === got.length && want.every((item, index) => matches(item, got[index]))
  }
  if (isJson(want)) return isJson(got) && Object.entries(want).every(([key, value]) => matches(value, got[key]))
  return want === got
}

function isJson(value: unknown): value is Json {
  return typeof value === 'object' && value !== null && !Array.isArray(value)
}

test('the matcher finds an assignment that the first fit misses', () => {
  const specific = { kind: 'closeRun', run: '1' }

  expect(outputsMatch([{ kind: 'closeRun' }, specific], [specific, { kind: 'closeRun', run: '2' }])).toBe(true)
})

test('the matcher refuses ordered items in another order', () => {
  const [close, connect] = [{ kind: 'closeSocket' }, { kind: 'connect' }]
  const want = [close, connect].map((item) => ({ ...item, ordered: true }))

  expect([outputsMatch(want, [close, connect]), outputsMatch(want, [connect, close])]).toEqual([true, false])
})

test('the matcher refuses an output that no item names', () => {
  expect(outputsMatch([], [{ kind: 'closeSocket' }])).toBe(false)
})
