import { expect, test } from 'vitest'
import type { Source } from '../../src/core/source'
import { bytes, dropped, Session, single, stream, uploadSource } from './session'

const EIGHT_MIB = 8 * 1024 * 1024
const CHUNK = 64 * 1024

/** The first byte of each binary frame the last step sent. */
function frameKinds(session: Session): readonly (number | undefined)[] {
  return session.all('send').flatMap(({ frame }) => (frame.kind === 'binary' ? [frame.bytes[0]] : []))
}

function chunkedUpload() {
  const session = Session.opened()
  return { session, id: session.run(uploadSource(stream())) }
}

function creditedUpload(credit: number) {
  const { session, id } = chunkedUpload()
  session.hear({ type: 'send', id, credit })
  return { session, id, read: session.only('readUpload') }
}

const group: Source = {
  media: {
    kind: 'group',
    members: [
      { kind: 'upload', contentType: 'image/png', content: bytes(2048) },
      { kind: 'url', url: 'https://example.com/a.jpg' },
      { kind: 'upload', contentType: 'image/jpeg', content: stream() },
    ],
  },
  options: {},
}

function groupUpload() {
  const session = Session.opened()
  return { session, id: session.run(group) }
}

test('bytes of 8 MiB go in one combined frame', () => {
  const session = Session.opened()

  session.run(uploadSource(bytes(EIGHT_MIB)))

  expect(session.out.map(({ kind }) => kind)).toEqual(['issued', 'send'])
  expect(frameKinds(session)).toEqual([2])
})

test('bytes of more than 8 MiB send their header as text and wait for credit', () => {
  const session = Session.opened()

  const id = session.run(uploadSource(bytes(EIGHT_MIB + 1)))

  expect(session.sent()).toEqual([{ type: 'setSource', id, upload: { contentType: 'image/jpeg' } }])
  expect(session.all('readUpload')).toEqual([])
})

test('a stream of known length within 8 MiB is read whole and then sent combined', () => {
  const session = Session.opened()
  session.run(uploadSource(stream(10)))
  const read = session.only('readUpload')
  expect(read).toMatchObject({ count: 10, extent: 'whole' })
  expect(session.all('send')).toEqual([])

  session.answerRead(read, 10, 'last')

  expect(frameKinds(session)).toEqual([2])
})

test('credit is spent in chunks of at most 64 KiB', () => {
  const { session, read } = creditedUpload(100_000)
  expect(read.count).toBe(CHUNK)

  session.answerRead(read, CHUNK)

  expect(frameKinds(session)).toEqual([1])
  expect(session.only('readUpload').count).toBe(100_000 - CHUNK)
})

test('the last read sends its bytes and then uploaded', () => {
  const { session, id, read } = creditedUpload(100)

  session.answerRead(read, 100, 'last')

  expect(session.all('send').map(({ frame }) => frame.kind)).toEqual(['binary', 'text'])
  expect(session.sent()).toEqual([{ type: 'uploaded', id }])
})

test('a last read with no bytes sends uploaded without an empty chunk', () => {
  const { session, read } = creditedUpload(10)

  session.answerRead(read, 0, 'last')

  expect(frameKinds(session)).toEqual([])
  expect(session.sent()).toMatchObject([{ type: 'uploaded' }])
})

test('reading stops when the credit is spent and goes on with new credit', () => {
  const { session, id, read } = creditedUpload(10)
  session.answerRead(read, 10)
  expect(session.all('readUpload')).toEqual([])

  session.hear({ type: 'credit', id, bytes: 20 })

  expect(session.only('readUpload').count).toBe(20)
})

test('credit too large for a double to hold exactly still reads one chunk', () => {
  const { session, id } = chunkedUpload()

  session.report({ kind: 'received', message: { type: 'send', id, credit: 9_223_372_036_854_775_807n, raw: {} } })

  expect(session.only('readUpload').count).toBe(CHUNK)
})

test('an upload of known length never asks for more than is left', () => {
  const session = Session.opened()
  const total = EIGHT_MIB + 100
  const id = session.run(uploadSource(bytes(total)))
  session.hear({ type: 'send', id, credit: total + 5000 })

  for (let sent = 0; sent < EIGHT_MIB; sent += CHUNK) session.answerRead(session.only('readUpload'), CHUNK)

  expect(session.only('readUpload').count).toBe(100)
})

test('an upload of known length is over when its bytes are sent, even with its credit spent', () => {
  const { session, id } = groupUpload()
  session.hear({ type: 'send', id, credit: 2048, member: 0 })

  session.answerRead(session.only('readUpload'), 2048)

  expect(session.sent()).toEqual([{ type: 'uploaded', id, member: 0 }])
})

test('one upload reads at a time, and the next starts when the first is over', () => {
  const { session, id: first } = chunkedUpload()
  const second = session.run(uploadSource(stream()))
  session.hear({ type: 'send', id: second, credit: 100 })
  expect(session.all('readUpload')).toEqual([])
  session.hear({ type: 'send', id: first, credit: 100 })
  const read = session.only('readUpload')
  expect(read.id).toBe(first)

  session.answerRead(read, 5, 'last')

  expect(session.only('readUpload').id).toBe(second)
})

test('the members of a group upload in member order', () => {
  const { session, id } = groupUpload()
  session.hear({ type: 'send', id, credit: 1000, member: 2 })
  expect(session.all('readUpload')).toEqual([])
  session.hear({ type: 'send', id, credit: 3000, member: 0 })
  const first = session.only('readUpload')
  expect(first).toMatchObject({ member: 0, count: 2048 })

  session.answerRead(first, 2048, 'last')

  expect(session.only('readUpload')).toMatchObject({ member: 2, count: 1000 })
})

test('credit for a member the group does not have is ignored', () => {
  const { session, id } = groupUpload()

  session.hear({ type: 'credit', id, bytes: 20, member: 2 ** 32 })

  expect(session.out).toEqual([])
})

test('a read in flight when its source ended is ignored', () => {
  const { session, id, read } = creditedUpload(100)
  session.hear({ type: 'end', id, reason: 'error' })

  expect(session.answerRead(read, 5).out).toEqual([])
})

test('a reconnect starts the upload again from its header, with no credit', () => {
  const { session, id, read } = creditedUpload(100)

  session.fail(dropped).open()

  expect(session.sent()).toContainEqual({ type: 'setSource', id, upload: { contentType: 'image/jpeg' } })
  expect(session.all('readUpload')).toEqual([])
  expect(session.answerRead(read, 5).out).toEqual([])
})

test('an answer to a read of an earlier send of the source is not credited to the new send', () => {
  const { session, id, read: stale } = creditedUpload(100)
  session.refuse(id, 'overloaded').elapse({ kind: 'resend', sourceId: id })
  session.hear({ type: 'send', id, credit: 100 })
  const fresh = session.only('readUpload')
  expect(fresh.epoch).toBe(stale.epoch)

  expect(session.answerRead(stale, 5).out).toEqual([])
  expect(session.answerRead(fresh, 5).all('send')).toHaveLength(1)
})

const departures: Readonly<Record<string, (session: Session, id: string) => void>> = {
  cancelled: (session, id) => session.cancel(id),
  ended: (session, id) => session.hear({ type: 'end', id, reason: 'stopped' }),
  rejected: (session, id) => session.refuse(id, 'invalid_request'),
  overloaded: (session, id) => session.refuse(id, 'overloaded'),
}

test.each(Object.entries(departures))('when the current upload is %s the next one starts to read', (_how, depart) => {
  const { session, id: current } = chunkedUpload()
  const next = session.run(uploadSource(stream()))
  session.hear({ type: 'send', id: next, credit: 100 })

  depart(session, current)

  expect(single(session.all('readUpload')).id).toBe(next)
})
