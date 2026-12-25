import { withObjects } from './prediction.ts'
import type { Message } from './protocol.generated.ts'
import { statusOf } from './server-status.ts'
import type { Media, Result, RunEvents, Status } from './types.ts'

export interface Playback {
  readonly unitsBefore: number
  readonly unitsNow: number
  readonly reason: RunEvents['end']['reason']
  readonly stopped: boolean
}

export interface Step {
  playback: Playback
  status?: Status | undefined
  result?: Result
}

type On<Heard extends Message> = (playback: Playback, message: Heard, source: Media) => Step
type Steps = { [Type in Message['type']]: On<Extract<Message, { type: Type }>> }

export const newPlayback: Playback = { unitsBefore: 0, unitsNow: 0, reason: 'stopped', stopped: false }

const ignore: On<Message> = (playback) => ({ playback })

const told: On<Message> = (playback, message) => ({ playback, status: statusOf(message) })

const steps: Steps = {
  usage: (playback, { milliComputeUnits }) => ({ playback: counted(playback, milliComputeUnits) }),
  end: (playback, { milliComputeUnits, reason }) => ({
    playback: { ...counted(playback, milliComputeUnits), reason: reason === 'error' ? playback.reason : reason },
  }),
  status: told,
  warning: told,
  prediction: (playback, { prediction }, source) => ({
    playback,
    result: { source, predictions: [withObjects(prediction)], computeUnits: computeUnitsOf(playback) },
  }),
  start: ignore,
  dropped: ignore,
  result: ignore,
  send: ignore,
  credit: ignore,
  done: ignore,
  pong: ignore,
  error: ignore,
}

export function onMessage(playback: Playback, message: Message, source: Media): Step {
  if (playback.stopped) return { playback }
  const step = isKnown(message.type) ? (steps[message.type] as On<Message>) : ignore
  return step(playback, message, source)
}

function isKnown(type: string): type is keyof Steps {
  return Object.hasOwn(steps, type)
}

export function onDrop(playback: Playback): Playback {
  return { ...playback, unitsBefore: playback.unitsBefore + playback.unitsNow, unitsNow: 0 }
}

export function onStop(playback: Playback): Playback {
  return { ...playback, stopped: true }
}

export function endOf(playback: Playback): RunEvents['end'] {
  return { computeUnits: computeUnitsOf(playback), reason: playback.reason }
}

function counted(playback: Playback, milliComputeUnits = playback.unitsNow): Playback {
  return { ...playback, unitsNow: milliComputeUnits }
}

function computeUnitsOf({ unitsBefore, unitsNow }: Playback): number {
  return (unitsBefore + unitsNow) / 1000
}
