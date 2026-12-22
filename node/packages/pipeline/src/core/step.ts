import { issueCommand, openRun, refuseCommandAfterClose, refuseRunAfterClose } from './commands'
import { closePipeline, connectionFailed, openSocket, socketOpened } from './connection'
import { countMalformed, recordReportedError } from './diagnostics'
import type { Input, SocketInput } from './input'
import { checkLiveness, frameHeard, startReading } from './liveness'
import type { Moment, Time } from './moment'
import { update, type Progress } from './progress'
import { receive } from './receive'
import { resend } from './resend'
import { cancelRun, uploadFailed } from './runs'
import type { State } from './state'
import { forgetTimer, type TimerPurpose } from './timers'
import { unreachable } from './unreachable'
import { uploadRead } from './uploads'
import { expireWaiting, keepListMoving, trySendHead } from './waiting'

/** Every decision of a Pipeline, as a pure function. The shell carries the outputs out in order. */
export function step(state: State, input: Input, time: Time, random: number): Progress {
  const start: Progress = { state, outputs: [] }
  if ('epoch' in input && input.epoch !== state.epoch) return start
  if (state.phase === 'closed') return recordReportedError(refuseAfterClose(start, input))
  const moment: Moment = { ...time, random }
  return recordReportedError(keepListMoving(state, react(start, input, moment), moment))
}

function refuseAfterClose(progress: Progress, input: Input): Progress {
  switch (input.kind) {
    case 'setPop':
    case 'getGraph':
    case 'ping':
      return refuseCommandAfterClose(progress)
    case 'setSource':
      return refuseRunAfterClose(progress)
    default:
      return progress
  }
}

function react(progress: Progress, input: Input, moment: Moment): Progress {
  switch (input.kind) {
    case 'setPop':
      return issueCommand(progress, (id) => ({ type: 'setPop', id, pop: input.pop, raw: {} }), moment)
    case 'getGraph': {
      const { format, verbose } = input
      return issueCommand(progress, (id) => ({ type: 'getGraph', id, format, verbose, raw: {} }), moment)
    }
    case 'ping':
      return issueCommand(progress, (id) => ({ type: 'ping', id, raw: {} }), moment)
    case 'setSource':
      return openRun(progress, input.source, moment)
    case 'stopSource':
      return cancelRun(progress, input.id, moment)
    case 'quit':
      return closePipeline(progress)
    case 'elapsed':
      return timerElapsed(progress, input.timerId, moment)
    default:
      return reactToSocket(progress, input, moment)
  }
}

// What a socket reports in any other phase came too late to matter.
function reactToSocket(progress: Progress, input: SocketInput, moment: Moment): Progress {
  switch (progress.state.phase) {
    case 'connecting':
      return reactWhileConnecting(progress, input, moment)
    case 'open':
      return reactWhileOpen(progress, input, moment)
    default:
      return progress
  }
}

function reactWhileConnecting(progress: Progress, input: SocketInput, moment: Moment): Progress {
  switch (input.kind) {
    case 'exchanged':
      return update(progress, { credential: { kind: 'held', expiresAt: input.expiresAt } })
    case 'opened':
      return socketOpened(progress, moment)
    case 'failed':
      return connectionFailed(progress, input.failure, moment)
    case 'reading':
    case 'received':
    case 'malformed':
    case 'uploadRead':
    case 'uploadFailed':
      return progress
    default:
      return unreachable(input)
  }
}

function reactWhileOpen(progress: Progress, input: SocketInput, moment: Moment): Progress {
  switch (input.kind) {
    case 'reading':
      return startReading(progress, moment)
    case 'received':
      return receive(frameHeard(progress), input.message, moment)
    case 'malformed':
      return countMalformed(frameHeard(progress), input.reason)
    case 'failed':
      return connectionFailed(progress, input.failure, moment)
    case 'uploadRead':
      return uploadRead(progress, input)
    case 'uploadFailed':
      return uploadFailed(progress, input, moment)
    case 'exchanged':
    case 'opened':
      return progress
    default:
      return unreachable(input)
  }
}

function timerElapsed(progress: Progress, id: number, moment: Moment): Progress {
  const timer = progress.state.timers.armed.find((armed) => armed.id === id)
  return timer === undefined ? progress : runOut(forgetTimer(progress, id), timer.purpose, moment)
}

// A phase change cancels the timers of the phase it leaves, so a timer that is still armed belongs to this one.
function runOut(progress: Progress, purpose: TimerPurpose, moment: Moment): Progress {
  switch (purpose.kind) {
    case 'backoff':
      return openSocket(progress, moment)
    case 'liveness':
      return checkLiveness(progress, moment)
    case 'waiting':
      return trySendHead(expireWaiting(progress, moment))
    case 'resend':
      return resend(progress, purpose.sourceId, moment)
    default:
      return unreachable(purpose)
  }
}
