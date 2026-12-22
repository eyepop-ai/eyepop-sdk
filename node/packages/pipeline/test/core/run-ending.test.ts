import { expect, test } from 'vitest'
import type { SdkError } from '../../src/core/sdkError'
import { dropped, MINUTE, Session, stream, unreachable, uploadSource, urlSource } from './session'

const broken = new Error('disk gone')
const failedWith = (cause: unknown) => ({ kind: 'streamFailed', cause })

function readingUpload() {
  const session = Session.opened()
  const id = session.run(uploadSource(stream()))
  session.hear({ type: 'send', id, credit: 100 })
  return { session, id, read: session.only('readUpload') }
}

function brokenUpload(cause: unknown = broken) {
  const { session, id, read } = readingUpload()
  session.failRead(read, cause)
  return { session, id }
}

test('a stream failure the server answers with an error ends the Run with the stream failure', () => {
  const { session, id } = brokenUpload()

  session.refuse(id, 'no_such_source')

  expect(session.endReasons()).toEqual(['stopped'])
  expect(session.only('closeRun')).toEqual({ kind: 'closeRun', runId: id, outcome: failedWith(broken) })
})

test('a source whose stream failed is not sent again after a reconnect and ends with the failure', () => {
  const { session, id } = brokenUpload()

  session.fail(dropped).open()

  expect(session.sent()).toMatchObject([{ type: 'setPop' }])
  expect(session.only('closeRun')).toEqual({ kind: 'closeRun', runId: id, outcome: failedWith(broken) })
})

test('a close ends a Run whose stream failed with that failure and no end message', () => {
  const { session } = brokenUpload()

  session.quit()

  expect(session.endReasons()).toEqual([])
  expect(session.only('closeRun').outcome).toEqual(failedWith(broken))
})

test('the give-up limit ends a source whose stream failed with that failure', () => {
  const { session, id } = brokenUpload()
  session.run(urlSource({ live: true }))

  session.fail(dropped).fail(unreachable, { after: 15 * MINUTE })

  expect(session.only('closeRun')).toEqual({ kind: 'closeRun', runId: id, outcome: failedWith(broken) })
})

test('a stream failure is never the last error, even one shaped like an error of the SDK', () => {
  const callers: SdkError = { kind: 'connection_failed', message: "the caller's own failure" }
  const { session, id } = brokenUpload(callers)

  session.hear({ type: 'end', id, reason: 'stopped' })

  expect(session.only('closeRun').outcome).toEqual(failedWith(callers))
  expect(session.state.diagnostics.lastError).toBeUndefined()
})

test('a stream failure of an earlier socket is dropped', () => {
  const { session, read } = readingUpload()
  session.fail(dropped).open()
  const before = session.state

  session.failRead(read, broken)

  expect(session.out).toEqual([])
  expect(session.state).toBe(before)
})

test('a stream failure of an earlier send of the source is dropped', () => {
  const { session, id, read } = readingUpload()
  session.refuse(id, 'overloaded').elapse({ kind: 'resend', sourceId: id })
  session.hear({ type: 'send', id, credit: 100 })
  const before = session.state

  session.failRead(read, broken)

  expect(session.out).toEqual([])
  expect(session.state).toBe(before)
})

test('a whole read that arrives after its source was cancelled is ignored', () => {
  const session = Session.opened()
  const id = session.run(uploadSource(stream(10)))
  const read = session.only('readUpload')
  session.cancel(id)

  session.answerRead(read, 10, 'last')

  expect(session.out).toEqual([])
  expect(session.state.uploads).toEqual([])
})
