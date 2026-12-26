import type { RunEvents } from './types.ts'

type On = <Self, Event extends keyof RunEvents>(
  this: Self,
  event: Event,
  callback: (value: RunEvents[Event]) => void,
) => Self
type Callbacks = { [Event in keyof RunEvents]: ((value: RunEvents[Event]) => void)[] }

export interface Listeners {
  readonly state: { over: boolean; readonly callbacks: Callbacks }
}

export function newListeners(): Listeners {
  return { state: { over: false, callbacks: { result: [], end: [], error: [], status: [] } } }
}

export function emit<Event extends keyof RunEvents>({ state }: Listeners, event: Event, value: RunEvents[Event]): void {
  if (state.over) return
  state.over = event === 'end' || event === 'error'
  for (const callback of state.callbacks[event]) callOutsideTheRun(callback, value)
}

export function reported<Value>(listeners: Listeners, work: Promise<Value>): Promise<Value> {
  const finished: Promise<Value> = work.catch((error) => {
    const alreadyEnded = listeners.state.over
    emit(listeners, 'error', error)
    if (alreadyEnded) handled(finished)
    throw error
  })
  return finished
}

export function listenerFor(listeners: Listeners, finished: Promise<unknown>): On {
  return function on(event, callback) {
    listeners.state.callbacks[event].push(callback)
    if (event === 'error') handled(finished)
    return this
  }
}

function callOutsideTheRun<Value>(callback: (value: Value) => void, value: Value): void {
  queueMicrotask(() => callback(value))
}

export function handled(promise: Promise<unknown>): void {
  promise.catch(() => {})
}
