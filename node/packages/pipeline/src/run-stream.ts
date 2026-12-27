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
  readonly state: { over: boolean; readonly callbacks: Callbacks; readonly stopping: AbortController }
}

export function startRun(play: Play<unknown>, pipelineClosing?: AbortSignal): Run {
  const { runStream, finished } = started(play, false, pipelineClosing)
  return methodsOf(runStream, finished)
}

export function startAwaitableRun<Value>(play: Play<Value>, pipelineClosing?: AbortSignal): Run & Promise<Value> {
  const { runStream, finished } = started(play, true, pipelineClosing)
  const methods = methodsOf(runStream, finished)
  return Object.assign(finished, methods)
}

function started<Value>(play: Play<Value>, awaitable: boolean, pipelineClosing?: AbortSignal) {
  const stopping = new AbortController()
  const stopSignal = pipelineClosing ? AbortSignal.any([stopping.signal, pipelineClosing]) : stopping.signal
  const callbacks: Callbacks = { result: [], end: [], error: [], status: [] }
  const runStream: RunStream = { awaitable, state: { over: false, callbacks, stopping } }
  const report: Report = (event, value) => emit(runStream, event, value)
  const playing = play(report, stopSignal)
  const finished = finishedRun(runStream, playing, stopSignal)
  return { runStream, finished }
}

function methodsOf(runStream: RunStream, finished: Promise<unknown>): Run {
  const on: On = function (event, callback) {
    listen(runStream, finished, event, callback)
    return this
  }
  const stop = () => stopRun(runStream)
  return { on, stop }
}

function finishedRun<Value>(
  runStream: RunStream,
  playing: Promise<Played<Value>>,
  stopSignal: AbortSignal,
): Promise<Value> {
  const expectRejection = () => {
    if (runStream.awaitable) handled(finished)
  }
  const finished: Promise<Value> = playedToEnd(runStream, playing)
    .catch((error) => failed(runStream, finished, error))
    .finally(() => {
      stopSignal.removeEventListener('abort', expectRejection)
      runStream.state.stopping.abort()
    })
  stopSignal.addEventListener('abort', expectRejection, { once: true })
  return finished
}

async function playedToEnd<Value>(runStream: RunStream, playing: Promise<Played<Value>>): Promise<Value> {
  const { end, value } = await playing
  emit(runStream, 'end', end)
  if (runStream.awaitable && end.reason === 'stopped') throw new EyePopError('stopped')
  return value
}

function failed(runStream: RunStream, finished: Promise<unknown>, error: EyePopError): never {
  const alreadyEnded = runStream.state.over
  emit(runStream, 'error', error)
  if (alreadyEnded) handled(finished)
  throw error
}

function listen<Event extends keyof RunEvents>(
  { state }: RunStream,
  finished: Promise<unknown>,
  event: Event,
  callback: (value: RunEvents[Event]) => void,
): void {
  state.callbacks[event].push(callback)
  if (event === 'error') handled(finished)
}

function stopRun({ state }: RunStream): void {
  const stopped = new EyePopError('stopped')
  state.stopping.abort(stopped)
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
