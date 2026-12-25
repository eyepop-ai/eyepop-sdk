import type { RunEvents } from './types.ts'

type Emit = <Event extends keyof RunEvents>(event: Event, value: RunEvents[Event]) => void
type Callbacks = { [Event in keyof RunEvents]: ((value: RunEvents[Event]) => void)[] }

export interface Events<Value> {
  finished: Promise<Value>
  on<Self, Event extends keyof RunEvents>(this: Self, event: Event, callback: (value: RunEvents[Event]) => void): Self
  emit: Emit
}

export function withEvents<Value>(work: () => Promise<Value>): Events<Value> {
  const callbacks: Callbacks = { result: [], end: [], error: [], status: [] }
  let over = false

  const emit: Emit = (event, value) => {
    if (over) return
    over = event === 'end' || event === 'error'
    for (const callback of callbacks[event]) callOutsideTheRun(callback, value)
  }

  const finished = work().catch((error) => {
    emit('error', error)
    throw error
  })

  function on<Self, Event extends keyof RunEvents>(
    this: Self,
    event: Event,
    callback: (value: RunEvents[Event]) => void,
  ): Self {
    callbacks[event].push(callback)
    if (event === 'error') handled(finished)
    return this
  }

  return { finished, on, emit }
}

function callOutsideTheRun<Value>(callback: (value: Value) => void, value: Value): void {
  queueMicrotask(() => callback(value))
}

export function handled(promise: Promise<unknown>): void {
  promise.catch(() => {})
}
