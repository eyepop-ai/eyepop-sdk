import type { ErrorMessage, Pong, Result } from '../protocol'
import { connect, forgetPop, pipelineClosed } from './connection'
import type { Moment } from './moment'
import { failCommand, findPending, removePending } from './pending'
import { emit, send, takeId, update, type Progress } from './progress'
import { newSource, startSource } from './runs'
import type { SdkError } from './sdkError'
import { preempts, type Source } from './source'
import type { IssuedCommand, PendingCommand } from './state'
import { isListFull, joinTail, preemptWaiting, waitingListFull } from './waiting'

export function issueCommand(progress: Progress, build: (id: string) => IssuedCommand, moment: Moment): Progress {
  const { id, progress: numbered } = takeId(progress)
  const issued = emit(numbered, { kind: 'issued', id })
  const command = build(id)
  const { popError, pending } = issued.state
  if (popError !== undefined && command.type !== 'setPop') {
    return emit(issued, { kind: 'commandFailed', commandId: id, error: popError })
  }
  const kept = update(issued, {
    pending: [...pending, { command, issuedBy: 'caller' }],
    popError: command.type === 'setPop' ? undefined : popError,
  })
  switch (kept.state.phase) {
    case 'open':
      return send(kept, command)
    case 'idle':
      return connect(kept, moment)
    default:
      return kept
  }
}

export function openRun(progress: Progress, source: Source, moment: Moment): Progress {
  const { id, progress: numbered } = takeId(progress)
  const issued = emit(numbered, { kind: 'issued', id })
  const { popError, waiting } = issued.state
  if (popError !== undefined) return refuseRun(issued, id, popError)

  const open = newSource(id, source)
  const add = (to: Progress) => update(to, { sources: [...to.state.sources, open] })
  if (!preempts(source) && waiting.waiters.length > 0) {
    return isListFull(issued.state) ? refuseRun(issued, id, waitingListFull) : joinTail(add(issued), id, moment)
  }
  const added = add(preempts(source) ? preemptWaiting(issued, moment) : issued)
  switch (added.state.phase) {
    case 'open':
      return startSource(added, open)
    case 'idle':
      return connect(added, moment)
    default:
      return added
  }
}

function refuseRun(progress: Progress, runId: string, error: SdkError): Progress {
  return emit(progress, { kind: 'closeRun', runId, outcome: { kind: 'failed', error } })
}

export function refuseCommandAfterClose(progress: Progress): Progress {
  const { id, progress: numbered } = takeId(progress)
  return emit(emit(numbered, { kind: 'issued', id }), { kind: 'commandFailed', commandId: id, error: pipelineClosed })
}

export function refuseRunAfterClose(progress: Progress): Progress {
  const { id, progress: numbered } = takeId(progress)
  return refuseRun(emit(numbered, { kind: 'issued', id }), id, pipelineClosed)
}

export function commandAnswered(
  progress: Progress,
  { command, issuedBy }: PendingCommand,
  answer: Result | Pong,
): Progress {
  const answered = removePending(progress, command.id)
  const applied = command.type === 'setPop' ? update(answered, { pop: command.pop, popError: undefined }) : answered
  return issuedBy === 'caller' ? emit(applied, { kind: 'completed', commandId: command.id, answer }) : applied
}

export function commandRefused(progress: Progress, id: string, error: SdkError): Progress | undefined {
  const refused = findPending(progress.state, id)
  if (refused === undefined) return undefined
  return refused.issuedBy === 'reconnect'
    ? forgetPop(removePending(progress, id), error, 'usable')
    : failCommand(progress, refused, error)
}

export function toRejection({ message, error }: ErrorMessage): SdkError {
  return { kind: 'command_rejected', message: `the server refused the command: ${message}`, errorCode: error }
}
