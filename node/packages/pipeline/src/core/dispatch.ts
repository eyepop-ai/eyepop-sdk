import type { ClosedEvent, FailedEvent, OpenedEvent, RunMessage } from '../protocol'

export type MessageType = RunMessage['type']
export type EventType = (OpenedEvent | ClosedEvent | FailedEvent)['type']

/** A handler as the core knows it: its identity and the type it is called for. */
export interface Registration {
  readonly id: string
  readonly type: MessageType | EventType
}

/** A Message a reader pulled from one Run, or an Event of the Pipeline, which has no Run. */
export type Notice = { readonly type: MessageType; readonly runId: string } | { readonly type: EventType }

export interface HandlerCall {
  readonly handlerId: string
  readonly runId?: string
}

export function callsFor(registrations: readonly Registration[], notice: Notice): readonly HandlerCall[] {
  const run = 'runId' in notice ? { runId: notice.runId } : {}
  return registrations.filter(({ type }) => type === notice.type).map(({ id }) => ({ handlerId: id, ...run }))
}
