import type { SetPop } from '../protocol'
import { emit, update, type Progress } from './progress'
import type { SdkError } from './sdkError'
import type { PendingCommand, State } from './state'

export interface PendingSetPop extends PendingCommand {
  readonly command: SetPop
}

export function isSetPop(pending: PendingCommand): pending is PendingSetPop {
  return pending.command.type === 'setPop'
}

export function findPending({ pending }: State, id: string): PendingCommand | undefined {
  return pending.find(({ command }) => command.id === id)
}

export function removePending(progress: Progress, id: string): Progress {
  return update(progress, { pending: progress.state.pending.filter(({ command }) => command.id !== id) })
}

/** A setPop a reconnect sent has no caller waiting for it. */
export function failPending(progress: Progress, error: SdkError): Progress {
  return progress.state.pending
    .filter(({ issuedBy }) => issuedBy === 'caller')
    .reduce((acc, { command }) => emit(acc, { kind: 'commandFailed', commandId: command.id, error }), progress)
}

export function failCommand(progress: Progress, failed: PendingCommand, error: SdkError): Progress {
  const { id } = failed.command
  const reported = removePending(emit(progress, { kind: 'commandFailed', commandId: id, error }), id)
  // With no pop ever applied there is nothing to fall back on.
  return isSetPop(failed) && reported.state.pop === undefined ? update(reported, { popError: error }) : reported
}
