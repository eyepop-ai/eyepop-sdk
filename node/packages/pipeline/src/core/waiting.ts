import { backoffDelay } from './backoff'
import type { Moment } from './moment'
import { emit, update, type Progress } from './progress'
import {
  closeRun,
  endStopped,
  findSentSource,
  findSource,
  isStopping,
  patchSource,
  removeSource,
  restartHealthy,
  startSource,
  type OpenSource,
} from './runs'
import type { SdkError } from './sdkError'
import { isLive } from './source'
import type { State } from './state'
import { armTimer, cancelTimer, isArmed } from './timers'
import { removeUploads } from './uploads'
import { headAccepted, insertWaiter, isWaiting, type Waiter } from './waitingList'

export const waitingListFull: SdkError = {
  kind: 'command_rejected',
  message: 'the waiting list is full',
  errorCode: 'queue_full',
}

const waitedTooLong: SdkError = {
  kind: 'command_rejected',
  message: 'the source waited too long for room',
  errorCode: 'queue_full',
}

export function isListFull({ waiting, settings }: State): boolean {
  return waiting.waiters.length >= settings.waitingLimit
}

export function joinTail(progress: Progress, id: string, moment: Moment): Progress {
  return enqueue(progress, { id, since: moment.elapsed, arrival: 'joined' }, progress.state.waiting.waiters.length)
}

function enqueue(progress: Progress, waiter: Waiter, index: number): Progress {
  const waiting = insertWaiter(progress.state.waiting, index, waiter)
  const queued = emit(progress, {
    kind: 'deliver',
    runId: waiter.id,
    message: { type: 'queued', position: index + 1, waiting: waiting.waiters.length, raw: {} },
  })
  return update(queued, { waiting })
}

/** The server had no room for the source. */
export function sourceRefused(progress: Progress, source: OpenSource, moment: Moment): Progress {
  const { waiting } = progress.state
  if (isWaiting(waiting, source.id)) {
    // Only the head is sent from the list, so only its refusal counts.
    if (waiting.probe !== source.id) return progress
    return armWaiting(takeOffWire(update(progress, { waiting: { ...waiting, probe: undefined } }), source.id), moment)
  }
  // The limit is for newcomers: a source the server accepted before held a slot.
  if (!source.accepted && isListFull(progress.state)) {
    return removeSource(closeRun(progress, source, waitingListFull), source.id)
  }
  const cleared = takeOffWire(progress, source.id)
  return armWaiting(
    source.accepted ? returnToHead(cleared, source.id, moment) : joinTail(cleared, source.id, moment),
    moment,
  )
}

// It comes from the server's own queue, so it is ahead of the ones that waited here, and behind those that came back before it.
function returnToHead(progress: Progress, id: string, { elapsed }: Moment): Progress {
  const returned = progress.state.waiting.waiters.filter(({ arrival }) => arrival === 'returned').length
  return enqueue(progress, { id, since: elapsed, arrival: 'returned' }, returned)
}

function takeOffWire(progress: Progress, id: string): Progress {
  return removeUploads(patchSource(progress, id, { send: 'sent' }), id)
}

function armWaiting(progress: Progress, moment: Moment): Progress {
  const { phase, waiting: before, timers } = progress.state
  if (phase !== 'open' || before.probe !== undefined || isArmed(timers, 'waiting')) return progress
  const expired = expireWaiting(progress, moment)
  const { waiting, settings } = expired.state
  if (waiting.waiters.length === 0) return expired
  const timeLeft = waiting.waiters
    .filter(({ id }) => !isLiveSource(expired.state, id))
    .map(({ since }) => since + settings.waitBound - moment.elapsed)
  const delay = Math.min(backoffDelay(waiting.attempt, moment.random, settings), ...timeLeft)
  return armTimer(update(expired, { waiting: { ...waiting, attempt: waiting.attempt + 1 } }), delay, {
    kind: 'waiting',
  })
}

function isLiveSource(state: State, id: string): boolean {
  const open = findSource(state, id)
  return open !== undefined && isLive(open.source)
}

/** A live source waits without a bound, and the head being sent has an answer coming. */
export function expireWaiting(progress: Progress, { elapsed }: Moment): Progress {
  const { settings, waiting } = progress.state
  return waiting.waiters.reduce((acc, { id, since }) => {
    const source = findSource(acc.state, id)
    if (source === undefined || id === waiting.probe || isLive(source.source)) return acc
    if (elapsed - since < settings.waitBound) return acc
    return removeSource(closeRun(acc, source, waitedTooLong), id)
  }, progress)
}

/** Sends the head, unless it is out already or a source sent again is unanswered. */
export function trySendHead(progress: Progress): Progress {
  const { phase, waiting, sources } = progress.state
  if (phase !== 'open' || waiting.probe !== undefined || sources.some(({ send }) => send === 'sentAgain')) {
    return progress
  }
  const [first] = waiting.waiters
  const head = first && findSource(progress.state, first.id)
  if (head === undefined) return progress
  // Cancelled while it was being sent, and the socket dropped before the server answered: it is not sent again.
  if (isStopping(head)) return trySendHead(endStopped(progress, head))
  const probing = update(progress, { waiting: { ...waiting, probe: head.id } })
  return startSource(cancelTimer(probing, { kind: 'waiting' }), head)
}

/** Any answer or message for a source shows that the server holds it. */
export function sourceTaken(progress: Progress, id: string, { elapsed }: Moment): Progress {
  const source = findSentSource(progress.state, id)
  if (source === undefined) return progress
  const isNews = !source.accepted || source.send === 'sentAgain'
  const taken = isNews ? patchSource(progress, id, { send: 'sent', accepted: true }) : progress
  const { waiting } = taken.state
  if (waiting.probe !== id) return taken
  return trySendHead(update(taken, { waiting: headAccepted(waiting, id, elapsed) }))
}

/**
 * Keeps the list moving after every step: with the socket open and sources waiting, the head is out, a source sent again
 * awaits its answer, the timer is armed, or the head goes now. Checked only here, so no other rule can strand the list.
 */
export function keepListMoving(before: State, progress: Progress, moment: Moment): Progress {
  if (progress.state.phase !== 'open' || progress.state.waiting.waiters.length === 0) return progress
  const isSlotFree = progress.outputs.some((output) => output.kind === 'closeRun' && heldSlot(before, output.runId))
  const expired = expireWaiting(progress, moment)
  return isSlotFree || !isArmed(expired.state.timers, 'waiting') ? trySendHead(expired) : expired
}

function heldSlot(state: State, id: string): boolean {
  return findSource(state, id)?.accepted === true && !isWaiting(state.waiting, id)
}

/** The server drops the sources it queued when a preempting one arrives, so the ones waiting here end too. */
export function preemptWaiting(progress: Progress, moment: Moment): Progress {
  const emptied = progress.state.waiting.waiters.reduce((acc, { id }) => {
    const source = findSource(acc.state, id)
    if (source === undefined) return acc
    if (isStopping(source)) return endStopped(acc, source)
    const ended = emit(acc, {
      kind: 'deliver',
      runId: id,
      message: { type: 'end', id, reason: 'preempted', raw: {} },
    })
    return removeSource(closeRun(restartHealthy(ended, source, moment), source), id)
  }, progress)
  return cancelTimer(update(emptied, { waiting: { ...emptied.state.waiting, attempt: 0 } }), { kind: 'waiting' })
}
