import type { Result } from './clients/pipeline-api.ts'
import type { EyePopError } from './error.ts'

export interface Run {
  on(event: 'result', callback: (result: Result) => void): this
  on(event: 'end', callback: (total: { computeUnits: number }) => void): this
  on(event: 'error', callback: (error: EyePopError) => void): this
  stop(): void
}

interface Events {
  result: Result
  end: { computeUnits: number }
  error: EyePopError
}

type Callbacks = { [Name in keyof Events]: ((value: Events[Name]) => void)[] }
type Emit = <Name extends keyof Events>(name: Name, value: Events[Name]) => void

export function withEvents<Value>(work: () => Promise<Value>) {
  const callbacks: Callbacks = { result: [], end: [], error: [] }
  let over = false

  const emit: Emit = (name, value) => {
    if (over) return
    over = name !== 'result'
    // On its own, so that a callback that throws is never taken for a failed run.
    for (const callback of callbacks[name]) queueMicrotask(() => callback(value))
  }

  const finished = work().catch((error) => {
    emit('error', error)
    throw error
  })

  function on<Self, Name extends keyof Events>(this: Self, name: Name, callback: Callbacks[Name][number]): Self {
    callbacks[name].push(callback)
    if (name === 'error') handled(finished)
    return this
  }

  return { finished, on, emit }
}

export function handled(promise: Promise<unknown>) {
  promise.catch(() => {})
}
