import type { GetGraph, Ping, Pop, SetPop } from '../protocol'
import type { Credential } from './credential'
import { noDiagnostics, type Diagnostics } from './diagnostics'
import type { Listening } from './liveness'
import type { OpenSource } from './runs'
import type { SdkError } from './sdkError'
import { newSeries, type ReconnectSeries } from './series'
import type { Settings } from './settings'
import { noTimers, type TimerTable } from './timers'
import type { UploadTask } from './uploads'
import { emptyWaitingList, type WaitingList } from './waitingList'

export type Phase = 'idle' | 'connecting' | 'backingOff' | 'open' | 'closed'

export type IssuedCommand = SetPop | GetGraph | Ping

export interface PendingCommand {
  readonly command: IssuedCommand
  readonly issuedBy: 'caller' | 'reconnect'
}

export interface State {
  readonly settings: Settings
  readonly phase: Phase
  /** The last pop that applied. */
  readonly pop?: Pop
  /** Why commands fail until a new setPop is issued. */
  readonly popError?: SdkError
  readonly sources: readonly OpenSource[]
  readonly pending: readonly PendingCommand[]
  readonly waiting: WaitingList
  readonly uploads: readonly UploadTask[]
  /** Commands, Runs and upload reads share one counter, so no id repeats. */
  readonly nextId: number
  /** Counts connects. */
  readonly epoch: number
  readonly timers: TimerTable
  readonly credential: Credential
  readonly listening: Listening
  readonly series: ReconnectSeries
  readonly diagnostics: Diagnostics
}

export function initialState(settings: Settings): State {
  return {
    settings,
    phase: 'idle',
    sources: [],
    pending: [],
    waiting: emptyWaitingList,
    uploads: [],
    nextId: 1,
    epoch: 0,
    timers: noTimers,
    credential: { kind: 'none' },
    listening: { kind: 'notReading' },
    series: newSeries,
    diagnostics: noDiagnostics,
  }
}
