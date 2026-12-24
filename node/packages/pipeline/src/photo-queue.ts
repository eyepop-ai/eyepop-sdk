import { EyePopError } from './error.ts'
import { collect, noAnswer, type PhotoAnswer, resultOf } from './photo-answer.ts'
import type { Message } from './protocol.generated.ts'
import type { Connection, Socket } from './socket.ts'
import type { Photo, Result } from './types.ts'

export interface Job {
  readonly photo: Photo
  resolve(result: Result): void
  reject(error: unknown): void
}

interface Sent {
  readonly id: string
  readonly job: Job
  readonly answer: PhotoAnswer
  readonly taken: boolean
}

export interface PhotoQueue {
  readonly connection: Connection | undefined
  readonly socket: Socket | undefined
  readonly opening: boolean
  readonly waiting: readonly Job[]
  readonly sent: readonly Sent[]
  readonly holding: boolean
  readonly closed: boolean
  readonly sentCount: number
}

export type Event =
  | { type: 'added'; job: Job; retried: boolean }
  | { type: 'opened'; connection: Connection; socket: Socket }
  | { type: 'openFailed'; connection: Connection | undefined; error: unknown }
  | { type: 'taken'; id: string }
  | { type: 'heard'; id: string; message: Message }
  | { type: 'ended'; id: string }
  | { type: 'queueFull'; id: string; error: unknown }
  | { type: 'failed'; id: string; error: unknown }
  | { type: 'timedOut'; id: string }
  | { type: 'socketClosed' }
  | { type: 'closed' }

export type Effect =
  | { type: 'open'; connection: Connection | undefined }
  | { type: 'send'; socket: Socket; id: string; photo: Photo }
  | { type: 'limit'; connection: Connection; id: string }
  | { type: 'stop'; socket: Socket; id: string }
  | { type: 'close'; connection: Connection }
  | { type: 'resolve'; job: Job; result: Result }
  | { type: 'reject'; job: Job; error: unknown }

export interface Step {
  readonly queue: PhotoQueue
  readonly effects: readonly Effect[]
}

type On<Heard extends Event> = (queue: PhotoQueue, event: Heard) => Step
type Steps = { [Type in Event['type']]: On<Extract<Event, { type: Type }>> }

export const newPhotoQueue: PhotoQueue = {
  connection: undefined,
  socket: undefined,
  opening: false,
  waiting: [],
  sent: [],
  holding: false,
  closed: false,
  sentCount: 0,
}

const steps: Steps = {
  added: (queue, { job, retried }) =>
    queue.closed
      ? { queue, effects: [rejected(job, new EyePopError('stopped'))] }
      : unchanged({ ...queue, waiting: retried ? [job, ...queue.waiting] : [...queue.waiting, job] }),
  opened: (queue, { connection, socket }) =>
    queue.closed
      ? { queue, effects: [{ type: 'close', connection }] }
      : unchanged({ ...queue, connection, socket, opening: false }),
  openFailed: (queue, { connection, error }) => ({
    queue: { ...queue, connection, opening: false, waiting: [] },
    effects: queue.waiting.map((job) => rejected(job, error)),
  }),
  taken: (queue, { id }) => unchanged(withSent(queue, id, (sent) => ({ ...sent, taken: true }))),
  heard: (queue, { id, message }) =>
    unchanged(withSent(queue, id, (sent) => ({ ...sent, answer: collect(sent.answer, message) }))),
  ended: (queue, { id }) =>
    finished(queue, id, ({ job, answer }) => ({ type: 'resolve', job, result: resultOf(job.photo, answer) })),
  failed: (queue, { id, error }) => finished(queue, id, ({ job }) => rejected(job, error)),
  queueFull: (queue, { id, error }) => {
    const refused = queue.sent.find((sent) => sent.id === id)
    if (!refused || queue.sent.length === 1) return finished(queue, id, ({ job }) => rejected(job, error))
    const sent = queue.sent.filter((other) => other !== refused)
    return unchanged({ ...queue, sent, waiting: [refused.job, ...queue.waiting], holding: true })
  },
  timedOut: (queue, { id }) => {
    const step = finished(queue, id, ({ job }) => rejected(job, new EyePopError('timed_out')))
    if (!queue.socket || step.effects.length === 0) return step
    return { queue: step.queue, effects: [{ type: 'stop', socket: queue.socket, id }, ...step.effects] }
  },
  socketClosed: (queue) => unchanged({ ...queue, socket: undefined, holding: false }),
  closed: (queue) => ({
    queue: { ...queue, closed: true, waiting: [] },
    effects: [
      ...queue.waiting.map((job) => rejected(job, new EyePopError('stopped'))),
      ...(queue.connection ? [{ type: 'close' as const, connection: queue.connection }] : []),
    ],
  }),
}

export function onEvent(queue: PhotoQueue, event: Event): Step {
  const heard = (steps[event.type] as On<Event>)(queue, event)
  const next = openOrSend(heard.queue)
  return { queue: next.queue, effects: [...heard.effects, ...next.effects, ...limitOfNewHead(queue, next.queue)] }
}

function openOrSend(queue: PhotoQueue): Step {
  const { connection, socket, opening, holding, closed, sent } = queue
  const [job, ...waiting] = queue.waiting
  if (closed || !job) return unchanged(queue)
  if (!socket) {
    return opening ? unchanged(queue) : { queue: { ...queue, opening: true }, effects: [{ type: 'open', connection }] }
  }
  if (holding || sent.some(({ taken }) => !taken)) return unchanged(queue)
  const sentCount = queue.sentCount + 1
  const id = `photo-${sentCount}`
  return {
    queue: { ...queue, waiting, sentCount, sent: [...sent, { id, job, answer: noAnswer(), taken: false }] },
    effects: [{ type: 'send', socket, id, photo: job.photo }],
  }
}

function limitOfNewHead(before: PhotoQueue, { connection, sent: [head] }: PhotoQueue): Effect[] {
  if (!connection || !head || head.id === before.sent[0]?.id) return []
  return [{ type: 'limit', connection, id: head.id }]
}

function finished(queue: PhotoQueue, id: string, effectOf: (sent: Sent) => Effect): Step {
  const done = queue.sent.find((sent) => sent.id === id)
  if (!done) return unchanged(queue)
  const sent = queue.sent.filter((other) => other !== done)
  return { queue: { ...queue, sent, holding: false }, effects: [effectOf(done)] }
}

function withSent(queue: PhotoQueue, id: string, change: (sent: Sent) => Sent): PhotoQueue {
  return { ...queue, sent: queue.sent.map((sent) => (sent.id === id ? change(sent) : sent)) }
}

function unchanged(queue: PhotoQueue): Step {
  return { queue, effects: [] }
}

function rejected(job: Job, error: unknown): Effect {
  return { type: 'reject', job, error }
}
