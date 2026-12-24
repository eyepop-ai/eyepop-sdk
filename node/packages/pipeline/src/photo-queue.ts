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

interface OpenSocket {
  readonly connection: Connection
  readonly socket: Socket
  readonly sent: readonly Sent[]
  readonly full: boolean
  readonly closed: boolean
}

export interface PhotoQueue {
  readonly waiting: readonly Job[]
  readonly sockets: readonly OpenSocket[]
  readonly idle: readonly Connection[]
  readonly opening: boolean
  readonly mayOpenMore: boolean
  readonly closed: boolean
  readonly sentCount: number
}

interface OfPhoto {
  socket: Socket
  id: string
}

export type Event =
  | { type: 'added'; job: Job }
  | { type: 'opened'; connection: Connection; socket: Socket }
  | { type: 'openFailed'; connection: Connection | undefined; error: unknown }
  | ({ type: 'taken' } & OfPhoto)
  | ({ type: 'heard'; message: Message } & OfPhoto)
  | ({ type: 'ended' } & OfPhoto)
  | ({ type: 'queueFull'; error: unknown } & OfPhoto)
  | ({ type: 'failed'; error: unknown } & OfPhoto)
  | ({ type: 'timedOut' } & OfPhoto)
  | { type: 'socketClosed'; socket: Socket }
  | { type: 'closed' }

export type Effect =
  | { type: 'open'; connection: Connection | undefined }
  | { type: 'send'; socket: Socket; id: string; photo: Photo }
  | { type: 'limit'; connection: Connection; socket: Socket; id: string }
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
  waiting: [],
  sockets: [],
  idle: [],
  opening: false,
  mayOpenMore: true,
  closed: false,
  sentCount: 0,
}

const steps: Steps = {
  added: (queue, { job }) =>
    queue.closed
      ? { queue, effects: [rejected(job, new EyePopError('stopped'))] }
      : unchanged({ ...queue, waiting: [...queue.waiting, job] }),
  opened: (queue, { connection, socket }) => {
    if (queue.closed) return { queue, effects: [{ type: 'close', connection }] }
    const opened = { connection, socket, sent: [], full: false, closed: false }
    return unchanged({ ...queue, opening: false, sockets: [...queue.sockets, opened] })
  },
  openFailed: (queue, { connection, error }) => {
    const others = liveSockets(queue).length > 0
    return {
      queue: {
        ...queue,
        opening: false,
        idle: connection ? [...queue.idle, connection] : queue.idle,
        mayOpenMore: queue.mayOpenMore && !others,
        waiting: others ? queue.waiting : [],
      },
      effects: others ? [] : queue.waiting.map((job) => rejected(job, error)),
    }
  },
  taken: (queue, event) => unchanged(withSent(queue, event, (sent) => ({ ...sent, taken: true }))),
  heard: (queue, event) =>
    unchanged(withSent(queue, event, (sent) => ({ ...sent, answer: collect(sent.answer, event.message) }))),
  ended: (queue, event) =>
    finished(queue, event, ({ job, answer }) => ({ type: 'resolve', job, result: resultOf(job.photo, answer) })),
  failed: (queue, event) => finished(queue, event, ({ job }) => rejected(job, event.error)),
  queueFull: (queue, event) => {
    const full = queue.sockets.find(({ socket }) => socket === event.socket)
    const refused = full?.sent.find(({ id }) => id === event.id)
    if (!full || !refused || full.sent.length === 1) return steps.failed(queue, { ...event, type: 'failed' })
    const sent = full.sent.filter((other) => other !== refused)
    return unchanged({ ...withSocket(queue, { ...full, sent, full: true }), waiting: [refused.job, ...queue.waiting] })
  },
  timedOut: (queue, event) => {
    const step = finished(queue, event, ({ job }) => rejected(job, new EyePopError('timed_out')))
    const stop: Effect = { type: 'stop', socket: event.socket, id: event.id }
    return step.effects.length ? { queue: step.queue, effects: [stop, ...step.effects] } : step
  },
  socketClosed: (queue, { socket }) => {
    const gone = queue.sockets.find((open) => open.socket === socket)
    return unchanged(gone ? withSocket(queue, { ...gone, closed: true }) : queue)
  },
  closed: (queue) => ({
    queue: { ...queue, closed: true, waiting: [] },
    effects: [
      ...queue.waiting.map((job) => rejected(job, new EyePopError('stopped'))),
      ...[...queue.sockets.map(({ connection }) => connection), ...queue.idle].map(
        (connection): Effect => ({ type: 'close', connection }),
      ),
    ],
  }),
}

export function onEvent(queue: PhotoQueue, event: Event): Step {
  const step = (steps[event.type] as On<Event>)(queue, event)
  const next = [retire, assign, openWhenNeeded].reduce(andThen, step)
  return andThen(next, (after) => ({ queue: after, effects: limitsOfNewHeads(queue, after) }))
}

function limitsOfNewHeads(before: PhotoQueue, after: PhotoQueue): Effect[] {
  return after.sockets.flatMap(({ connection, socket, sent: [head] }) => {
    const headBefore = before.sockets.find((open) => open.socket === socket)?.sent[0]
    return head && head.id !== headBefore?.id ? [{ type: 'limit', connection, socket, id: head.id }] : []
  })
}

function andThen({ queue, effects }: Step, next: (queue: PhotoQueue) => Step): Step {
  const step = next(queue)
  return { queue: step.queue, effects: [...effects, ...step.effects] }
}

function retire(queue: PhotoQueue): Step {
  const done = queue.sockets.filter(({ closed, sent }) => closed && sent.length === 0)
  return unchanged({
    ...queue,
    sockets: queue.sockets.filter((open) => !done.includes(open)),
    idle: [...queue.idle, ...done.map(({ connection }) => connection)],
  })
}

function assign(queue: PhotoQueue): Step {
  const free = liveSockets(queue).find(({ full, sent }) => !full && sent.every(({ taken }) => taken))
  const [job, ...waiting] = queue.waiting
  if (queue.closed || !free || !job) return unchanged(queue)
  const sentCount = queue.sentCount + 1
  const id = `photo-${sentCount}`
  const sent = [...free.sent, { id, job, answer: noAnswer, taken: false }]
  const send: Effect = { type: 'send', socket: free.socket, id, photo: job.photo }
  return andThen({ queue: { ...withSocket(queue, { ...free, sent }), waiting, sentCount }, effects: [send] }, assign)
}

function openWhenNeeded(queue: PhotoQueue): Step {
  const live = liveSockets(queue)
  const othersHaveRoom = live.length > 0 && (!queue.mayOpenMore || live.some(({ full }) => !full))
  if (queue.closed || queue.opening || queue.waiting.length === 0 || othersHaveRoom) return unchanged(queue)
  const [connection, ...idle] = queue.idle
  return { queue: { ...queue, idle, opening: true }, effects: [{ type: 'open', connection }] }
}

function finished(queue: PhotoQueue, { socket, id }: OfPhoto, effectOf: (sent: Sent) => Effect): Step {
  const open = queue.sockets.find((other) => other.socket === socket)
  const done = open?.sent.find((sent) => sent.id === id)
  if (!open || !done) return unchanged(queue)
  const sent = open.sent.filter((other) => other !== done)
  return { queue: withSocket(queue, { ...open, sent, full: false }), effects: [effectOf(done)] }
}

function withSent(queue: PhotoQueue, { socket, id }: OfPhoto, change: (sent: Sent) => Sent): PhotoQueue {
  const open = queue.sockets.find((other) => other.socket === socket)
  if (!open) return queue
  return withSocket(queue, { ...open, sent: open.sent.map((sent) => (sent.id === id ? change(sent) : sent)) })
}

function withSocket(queue: PhotoQueue, changed: OpenSocket): PhotoQueue {
  return { ...queue, sockets: queue.sockets.map((open) => (open.socket === changed.socket ? changed : open)) }
}

function liveSockets({ sockets }: PhotoQueue): OpenSocket[] {
  return sockets.filter(({ closed }) => !closed)
}

function unchanged(queue: PhotoQueue): Step {
  return { queue, effects: [] }
}

function rejected(job: Job, error: unknown): Effect {
  return { type: 'reject', job, error }
}
