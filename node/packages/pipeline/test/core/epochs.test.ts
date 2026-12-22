import { expect, test } from 'vitest'
import { Session, uploadSource, stream, urlSource } from './session'

function openSession() {
  const session = Session.opened()
  const run = session.run(urlSource())
  const upload = session.run(uploadSource(stream()))
  session.hear({ type: 'send', id: upload, credit: 100 })
  const { token } = session.only('readUpload')
  return { session, run, upload, token }
}

type Report = Parameters<Session['report']>[0]

const reportsWhileOpen: readonly Report['kind'][] = [
  'received',
  'failed',
  'malformed',
  'reading',
  'uploadRead',
  'uploadFailed',
]

function reportOf(kind: Report['kind'], { run, upload, token }: ReturnType<typeof openSession>): Report {
  switch (kind) {
    case 'received':
      return { kind, message: { type: 'dropped', id: run, count: 1, raw: {} } }
    case 'failed':
      return { kind, failure: { kind: 'silent' } }
    case 'malformed':
      return { kind, reason: 'not JSON' }
    case 'uploadRead':
      return { kind, id: upload, token, data: new Uint8Array(10), last: false }
    case 'uploadFailed':
      return { kind, id: upload, token, cause: new Error('stream failed') }
    case 'exchanged':
      return { kind, expiresAt: Date.UTC(2030, 0, 1) }
    case 'opened':
    case 'reading':
      return { kind }
  }
}

test.each(reportsWhileOpen)('an open socket takes %s of its own epoch and drops it of any other', (kind) => {
  const opened = openSession()
  const { session } = opened
  const report = reportOf(kind, opened)
  const before = session.state

  for (const epoch of [before.epoch - 1, before.epoch + 1]) {
    session.feed({ ...report, epoch })
    expect(session.out).toEqual([])
    expect(session.state).toBe(before)
  }
  expect(session.report(report).state).not.toBe(before)
})

test.each(['opened', 'exchanged', 'failed'] as const)(
  'a connecting Pipeline takes %s of its own epoch and drops it of any other',
  (kind) => {
    const session = new Session()
    session.ping()
    const report = reportOf(kind, { session, run: '', upload: '', token: 0 })
    const before = session.state

    for (const epoch of [before.epoch - 1, before.epoch + 1]) {
      session.feed({ ...report, epoch })
      expect(session.out).toEqual([])
      expect(session.state).toBe(before)
    }
    expect(session.report(report).state).not.toBe(before)
  },
)
