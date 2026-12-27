import { EyePopError } from './error.ts'
import type { Run, RunEvents } from './types.ts'

export type Report = <Event extends keyof RunEvents>(event: Event, value: RunEvents[Event]) => void

export interface Played<Value> {
  readonly end: RunEvents['end']
  readonly value: Value
}

export type Play<Value> = (report: Report, stop: AbortSignal) => Promise<Played<Value>>

type On = <Self, Event extends keyof RunEvents>(
  this: Self,
  event: Event,
  callback: (value: RunEvents[Event]) => void,
) => Self
type Callbacks = { [Event in keyof RunEvents]: ((value: RunEvents[Event]) => void)[] }

interface RunStream {
  readonly awaitable: boolean
  readonly stopping: AbortController
  readonly state: { over: boolean; readonly callbacks: Callbacks }
}

export function startRun(play: Play<unknown>, pipelineClosing?: AbortSignal): Run {
  const { on, stop } = started(play, false, pipelineClosing)
  return { on, stop }
}

export function startAwaitableRun<Value>(play: Play<Value>, pipelineClosing?: AbortSignal): Run & Promise<Value> {
  const { finished, on, stop } = started(play, true, pipelineClosing)
  return Object.assign(finished, { on, stop })
}

function started<Value>(play: Play<Value>, awaitable: boolean, pipelineClosing?: AbortSignal) {
  const stopping = new AbortController()
  const stopSignal = pipelineClosing ? AbortSignal.any([stopping.signal, pipelineClosing]) : stopping.signal
  const callbacks: Callbacks = { result: [], end: [], error: [], status: [] }
  const runStream: RunStream = { awaitable, stopping, state: { over: false, callbacks } }
  const report: Report = (event, value) => emit(runStream, event, value)
  const playing = play(report, stopSignal)
  const finished: Promise<Value> = playedToEnd(runStream, playing)
    .catch((error) => {
      const alreadyEnded = runStream.state.over
      emit(runStream, 'error', error)
      if (alreadyEnded) handled(finished)
      throw error
    })
    .finally(() => {
      stopSignal.removeEventListener('abort', expectRejection)
      stopping.abort()
    })
  const expectRejection = () => {
    if (awaitable) handled(finished)
  }
  stopSignal.addEventListener('abort', expectRejection, { once: true })
  const on: On = function (event, callback) {
    runStream.state.callbacks[event].push(callback)
    if (event === 'error') handled(finished)
    return this
  }
  const stop = () => {
    const stopped = new EyePopError('stopped')
    stopping.abort(stopped)
  }
  return { finished, on, stop }
}

async function playedToEnd<Value>(runStream: RunStream, playing: Promise<Played<Value>>): Promise<Value> {
  const { end, value } = await playing
  emit(runStream, 'end', end)
  if (runStream.awaitable && end.reason === 'stopped') throw new EyePopError('stopped')
  return value
}

function emit<Event extends keyof RunEvents>({ state }: RunStream, event: Event, value: RunEvents[Event]): void {
  if (state.over) return
  state.over = event === 'end' || event === 'error'
  for (const callback of state.callbacks[event]) callOutsideTheRun(callback, value)
}

function callOutsideTheRun<Value>(callback: (value: Value) => void, value: Value): void {
  queueMicrotask(() => callback(value))
}

function handled(promise: Promise<unknown>): void {
  promise.catch(() => {})
}
