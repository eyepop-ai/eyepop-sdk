import { callsFor, type EventType, type MessageType, type Notice } from '../../src/core/dispatch'
import { loadFixture, replay, type FixtureCase } from './fixtures'

interface DispatchCase extends FixtureCase {
  readonly handlers: readonly { readonly id: string; readonly on: MessageType | EventType }[]
  readonly notices: readonly ({ readonly message: MessageType; readonly run: string } | { readonly event: EventType })[]
  readonly calls: readonly { readonly handler: string; readonly run?: string }[]
}

const cases: readonly DispatchCase[] = loadFixture('dispatch.json')

replay(cases, ({ handlers, notices, calls }) => {
  const registrations = handlers.map(({ id, on }) => ({ id, type: on }))
  const got = JSON.stringify(
    notices
      .map((notice): Notice =>
        'event' in notice ? { type: notice.event } : { type: notice.message, runId: notice.run },
      )
      .flatMap((notice) => callsFor(registrations, notice))
      .map(({ handlerId, runId }) => [handlerId, runId]),
  )
  const want = JSON.stringify(calls.map(({ handler, run }) => [handler, run]))
  return got === want ? '' : `called ${got}, want ${want}`
})
