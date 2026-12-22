import { emit, update, type Progress } from './progress'

export type TimerPurpose =
  | { readonly kind: 'backoff' }
  | { readonly kind: 'liveness' }
  | { readonly kind: 'waiting' }
  | { readonly kind: 'resend'; readonly sourceId: string }

export interface ArmedTimer {
  readonly id: number
  readonly purpose: TimerPurpose
}

export interface TimerTable {
  readonly nextId: number
  /** A run-out of a timer that is not here is stale. */
  readonly armed: readonly ArmedTimer[]
}

export const noTimers: TimerTable = { nextId: 1, armed: [] }

export function isArmed({ armed }: TimerTable, kind: Exclude<TimerPurpose['kind'], 'resend'>): boolean {
  return armed.some(({ purpose }) => purpose.kind === kind)
}

export function armTimer(progress: Progress, delay: number, purpose: TimerPurpose): Progress {
  const { nextId: id, armed } = progress.state.timers
  const started = emit(progress, { kind: 'startTimer', id, delay })
  return update(started, { timers: { nextId: id + 1, armed: [...armed, { id, purpose }] } })
}

export function cancelTimer(progress: Progress, purpose: TimerPurpose): Progress {
  const timer = progress.state.timers.armed.find((armed) => isSamePurpose(armed.purpose, purpose))
  return timer === undefined ? progress : forgetTimer(emit(progress, { kind: 'cancelTimer', id: timer.id }), timer.id)
}

export function cancelAllTimers(progress: Progress): Progress {
  const { timers } = progress.state
  if (timers.armed.length === 0) return progress
  const cancelled = timers.armed.reduce((acc, { id }) => emit(acc, { kind: 'cancelTimer', id }), progress)
  return update(cancelled, { timers: { ...timers, armed: [] } })
}

export function forgetTimer(progress: Progress, id: number): Progress {
  const { timers } = progress.state
  return update(progress, { timers: { ...timers, armed: timers.armed.filter((timer) => timer.id !== id) } })
}

function isSamePurpose(a: TimerPurpose, b: TimerPurpose): boolean {
  if (a.kind === 'resend' && b.kind === 'resend') return a.sourceId === b.sourceId
  return a.kind === b.kind
}
