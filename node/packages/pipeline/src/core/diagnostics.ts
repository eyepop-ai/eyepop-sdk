import type { Output } from './output'
import { update, type Progress } from './progress'
import type { SdkError } from './sdkError'

export interface Diagnostics {
  readonly reconnects: number
  readonly malformed: number
  readonly lastMalformed?: string
  readonly lastError?: SdkError
}

export const noDiagnostics: Diagnostics = { reconnects: 0, malformed: 0 }

export function countMalformed(progress: Progress, reason: string): Progress {
  const { diagnostics } = progress.state
  return update(progress, {
    diagnostics: { ...diagnostics, malformed: diagnostics.malformed + 1, lastMalformed: reason },
  })
}

export function countReconnect(progress: Progress, cause: SdkError): Progress {
  const { diagnostics } = progress.state
  return update(progress, {
    diagnostics: { ...diagnostics, reconnects: diagnostics.reconnects + 1, lastError: cause },
  })
}

export function recordError(progress: Progress, error: SdkError): Progress {
  return update(progress, { diagnostics: { ...progress.state.diagnostics, lastError: error } })
}

export function recordReportedError(progress: Progress): Progress {
  const error = progress.outputs.map(reportedError).findLast((reported) => reported !== undefined)
  return error === undefined ? progress : recordError(progress, error)
}

function reportedError(output: Output): SdkError | undefined {
  if (output.kind === 'commandFailed') return output.error
  return output.kind === 'closeRun' && output.outcome.kind === 'failed' ? output.outcome.error : undefined
}
