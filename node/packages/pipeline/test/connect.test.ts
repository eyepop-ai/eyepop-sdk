import assert from 'node:assert/strict'
import { mock, type TestContext, test } from 'node:test'
import { setImmediate as settle } from 'node:timers/promises'
import { newTokenStore } from '../src/clients/compute-api.ts'
import { newConnection } from '../src/connection.ts'
import { createContext, type Dependencies } from '../src/context.ts'
import { createEyePop } from '../src/eyepop.ts'
import type { Config, EyePopError, Result, Run, Source } from '../src/index.ts'
import { closePhotoSender, newPhotoSender, sendPhoto } from '../src/photo-sender.ts'
import type { PlayablePhoto } from '../src/playable.ts'
import { popFrom } from '../src/pop.ts'
import type { Command, Message } from '../src/protocol.generated.ts'

const ability = 'eyepop.person:latest'
const camera = 'rtsp://front-door'
const photo = new Uint8Array([1])
const person = { classLabel: 'person' }

const createConnect = (dependencies: Dependencies) => createEyePop(dependencies).connect
const createRun = (dependencies: Dependencies) => createEyePop(dependencies).run

class FakeWebSocket extends EventTarget {
  commands: Command[] = []
  bufferedAmount = 0
  uploaded: number[][] = []
  traffic: (Command['type'] | Blob)[] = []
  closed = false
  readonly url: string
  readonly protocols: string[]
  readonly answersPings: boolean

  constructor(url: URL, protocols: string[], { refusedPop, answersPings = true, unreachable }: Server) {
    super()
    this.url = String(url)
    this.protocols = protocols
    this.answersPings = answersPings
    this.addEventListener('command', () => {
      const command = this.commands.at(-1)
      if (command?.type === 'setPop') this.says(refusedPop ?? { type: 'result', id: command.id })
      if (command?.type === 'ping' && answersPings) this.says({ type: 'pong', id: command.id })
    })
    queueMicrotask(() => (unreachable?.() ? this.drops() : this.dispatchEvent(new Event('open'))))
  }

  send(data: string | Blob) {
    if (typeof data === 'string' && this.bufferedAmount > 0) this.bufferedAmount += data.length
    if (typeof data === 'string') return this.takes(data)
    this.traffic.push(data)
    void data.bytes().then((bytes) => {
      if (bytes[0] === 1) return
      const mediaAt = 5 + new DataView(bytes.buffer, bytes.byteOffset).getUint32(1)
      assert.equal(bytes[0], 2)
      this.uploaded.push([...bytes.subarray(mediaAt)])
      this.takes(new TextDecoder().decode(bytes.subarray(5, mediaAt)))
    })
  }

  takes(text: string) {
    const command: Command = JSON.parse(text)
    this.commands.push(command)
    this.traffic.push(command.type)
    this.dispatchEvent(new Event('command'))
  }

  says(message: Message) {
    this.dispatchEvent(new MessageEvent('message', { data: JSON.stringify(message) }))
  }

  drops(reason = '') {
    if (this.closed) return
    this.closed = true
    this.dispatchEvent(Object.assign(new Event('close'), { reason }))
  }

  close() {
    this.drops()
  }

  sent(type: Command['type']) {
    return this.commands.filter((command) => command.type === type)
  }
}

interface Server {
  refusedPop?: Message
  answersPings?: boolean
  unreachable?: () => boolean
}

function fakeServer(server: Server = {}) {
  const sockets: FakeWebSocket[] = []
  let exchanges = 0
  const dependencies = {
    env: { EYEPOP_API_KEY: 'key' },
    now: () => Date.now(),
    random: () => 0.5,
    timers: globalThis,
    fetch: async () => Response.json({ access_token: `token-${++exchanges}`, expires_in: 3600 }),
    WebSocket: class extends FakeWebSocket {
      constructor(url: URL, protocols: string[]) {
        super(url, protocols, server)
        sockets.push(this)
      }
    },
  } as unknown as Dependencies

  function socket(index = 0): FakeWebSocket {
    const found = sockets[index]
    assert.ok(found, `socket ${index} was never opened`)
    return found
  }
  return { dependencies, sockets, socket }
}

function record(t: TestContext, run: Run) {
  t.after(async () => {
    run.stop()
    await settle()
  })
  const results: Result[] = []
  const finishes: string[] = []
  run
    .on('result', (result) => results.push(result))
    .on('end', ({ reason }) => finishes.push(`end ${reason}`))
    .on('error', ({ code }) => finishes.push(code))
  return { results, finishes }
}

const id = 'source-1'
const start: Message = { type: 'start', id }
const prediction: Message = { type: 'prediction', id, prediction: { objects: [person] } as never }

async function playing(t: TestContext, server: Server = {}, media = camera, config: Config = {}) {
  const fake = fakeServer(server)
  const run = createRun(fake.dependencies)(ability, media, config)
  const recorded = record(t, run)
  await settle()
  fake.socket().says(start)
  return { ...fake, ...recorded, run }
}

function useFakeTime() {
  mock.timers.enable({ apis: ['setTimeout', 'setInterval', 'Date'] })
  return async (milliseconds: number) => {
    await settle()
    for (let passed = 0; passed < milliseconds; passed += 1000) {
      mock.timers.tick(1000)
      await settle()
    }
  }
}

test.afterEach(() => {
  mock.timers.reset()
})

test('opens a socket with its token, then sets the Pop and the source', async (t) => {
  const { socket } = await playing(t)

  const { url, protocols, commands } = socket()
  assert.equal(url, 'wss://pipeline.eyepop.ai/api/v1/pipeline')
  assert.deepEqual(protocols, ['eyepop.v1', 'eyepop.bearer.token-1'])
  assert.deepEqual(commands, [
    { type: 'setPop', id: 'pop', pop: { components: [{ type: 'inference', ability }] } },
    { type: 'setSource', id, url: camera },
  ])
})

test('an ability name without a tag gets :latest', () => {
  assert.deepEqual(popFrom('eyepop.person'), { components: [{ type: 'inference', ability: 'eyepop.person:latest' }] })
  assert.deepEqual(popFrom('eyepop.person:2'), { components: [{ type: 'inference', ability: 'eyepop.person:2' }] })
})

test('gives a result for each prediction, with the compute units so far', async (t) => {
  const { socket, results } = await playing(t)

  socket().says(prediction)
  socket().says({ type: 'usage', id, milliComputeUnits: 1250 })
  socket().says(prediction)
  await settle()

  assert.deepEqual(results, [
    { source: camera, predictions: [{ objects: [person] }], computeUnits: 0 },
    { source: camera, predictions: [{ objects: [person] }], computeUnits: 1.25 },
  ])
})

test('the options of an address go with its source', async (t) => {
  const fake = fakeServer()
  record(t, createRun(fake.dependencies)(ability, { media: camera, fps: '5/1' }))
  await settle()

  assert.deepEqual(fake.socket().sent('setSource'), [{ type: 'setSource', id, url: camera, fps: '5/1' }])
})

test('an https address with live: true reconnects as a livestream does', async (t) => {
  const wait = useFakeTime()
  const fake = fakeServer()
  const { finishes } = record(
    t,
    createRun(fake.dependencies)(ability, { media: 'https://example.com/live.m3u8', live: true }),
  )
  await settle()
  fake.socket().says(start)

  fake.socket().drops()
  await wait(1000)

  assert.deepEqual([fake.socket(1).sent('setSource').length, finishes], [1, []])
})

test('a message of a type the SDK does not know is ignored', async (t) => {
  const { socket, results } = await playing(t)

  socket().says({ type: 'progress', id } as never)
  socket().says(prediction)
  await settle()

  assert.equal(results.length, 1)
})

test('a run that ends gives one end, quits and closes its socket', async (t) => {
  const { socket, finishes } = await playing(t)

  socket().says({ type: 'end', id, reason: 'preempted' })
  await settle()

  assert.deepEqual([finishes, socket().closed, socket().sent('stopSource')], [['end preempted'], true, []])
  assert.equal(socket().sent('quit').length, 1)
})

test('end gives the compute units used in all', async (t) => {
  const { socket, run } = await playing(t)
  const totals: number[] = []
  run.on('end', ({ computeUnits }) => totals.push(computeUnits))

  socket().says({ type: 'usage', id, milliComputeUnits: 1250 })
  socket().says({ type: 'end', id, reason: 'eos', milliComputeUnits: 2500 })
  await settle()

  assert.deepEqual(totals, [2.5])
})

test('stop gives one end, and no result after it', async (t) => {
  const { socket, run, results, finishes } = await playing(t)

  run.stop()
  socket().says(prediction)
  run.stop()
  await settle()

  assert.deepEqual(socket().sent('stopSource'), [{ type: 'stopSource', id }])
  assert.deepEqual([results, finishes], [[], ['end stopped']])
})

test('a source that fails gives one error with what the server said', async (t) => {
  const { socket, run, finishes } = await playing(t)
  let cause: unknown
  run.on('error', (error) => {
    cause = error.cause
  })

  socket().says({ type: 'end', id, reason: 'error', message: 'no route to host' })
  await settle()

  assert.deepEqual([finishes, cause], [['source_failed'], 'no route to host'])
})

test('a refused Pop gives its error and never sets the source', async (t) => {
  const refusedPop: Message = { type: 'error', id: 'pop', error: 'ability_unavailable', message: 'not yours' }
  const { dependencies, socket } = fakeServer({ refusedPop })

  const { finishes } = record(t, createRun(dependencies)(ability, camera))
  await settle()

  assert.deepEqual(finishes, ['ability_unavailable'])
  assert.deepEqual(socket().sent('setSource'), [])
  assert.ok(socket().closed)
})

test('an error without an id, sent before the server closes, gives its code', async (t) => {
  const { socket, finishes } = await playing(t)

  socket().says({ type: 'error', error: 'credit_exceeded', message: 'too many bytes' } as never)
  await settle()

  assert.deepEqual([finishes, socket().closed], [['credit_exceeded'], true])
})

test('a message that is not JSON gives unexpected_answer', async (t) => {
  const { socket, finishes } = await playing(t)

  socket().dispatchEvent(new MessageEvent('message', { data: 'not json' }))
  await settle()

  assert.deepEqual(finishes, ['unexpected_answer'])
})

for (const data of ['123', JSON.stringify({ type: 'prediction', id, prediction: null })]) {
  test(`the frame ${data} gives unexpected_answer`, async (t) => {
    const { socket, finishes } = await playing(t)

    socket().dispatchEvent(new MessageEvent('message', { data }))
    await settle()

    assert.deepEqual([finishes, socket().closed], [['unexpected_answer'], true])
  })
}

for (const media of [camera, 'https://example.com/clip.mp4']) {
  test(`a server that cannot be reached at the start of ${media} is tried again`, async (t) => {
    const wait = useFakeTime()
    let down = true
    const { dependencies, socket } = fakeServer({ unreachable: () => down })
    const { finishes } = record(t, createRun(dependencies)(ability, media))
    await settle()

    down = false
    await wait(1000)

    assert.deepEqual([socket(1).sent('setSource').length, finishes], [1, []])
  })
}

test("EyePop's status message becomes a status, and a result still follows", async (t) => {
  const { socket, run, results } = await playing(t)
  const statuses: unknown[] = []
  run.on('status', (status) => statuses.push(status))

  socket().says({ type: 'status', id, state: 'warming', message: 'the model is loading', ability: 'eyepop.vlm.image' })
  socket().says({ type: 'status', id, state: 'downloading' })
  socket().says(prediction)
  await settle()

  assert.deepEqual(statuses, [
    { state: 'warming', message: 'the model is loading', ability: 'eyepop.vlm.image' },
    { state: 'downloading' },
  ])
  assert.equal(results.length, 1)
})

test("EyePop's warning becomes a status, and a result still follows", async (t) => {
  const { socket, run, results } = await playing(t)
  const statuses: unknown[] = []
  run.on('status', (status) => statuses.push(status))
  const info = { code: 'output_dropped', output: 'alerts', dropped: 3 }

  socket().says({ type: 'warning', id, message: 'output "alerts" dropped 3 events', info })
  socket().says(prediction)
  await settle()

  assert.deepEqual(statuses, [{ state: 'warning', message: 'output "alerts" dropped 3 events', info }])
  assert.equal(results.length, 1)
})

test('a livestream read too slowly gives a dropped status with how many predictions EyePop left out', async (t) => {
  const { socket, run } = await playing(t)
  const statuses: unknown[] = []
  run.on('status', (status) => statuses.push(status))

  socket().says({ type: 'dropped', id, count: 4 })
  await settle()

  assert.deepEqual(statuses, [{ state: 'dropped', count: 4 }])
})

test('a livestream that records gives its mediaId in a status and on each result, and a new one after it reconnects', async (t) => {
  const wait = useFakeTime()
  const fake = fakeServer()
  const run = createRun(fake.dependencies)(ability, { media: camera, mediaCacheSeconds: 60 })
  const { results } = record(t, run)
  const recordings: unknown[] = []
  run.on('status', (status) => status.state === 'recording' && recordings.push(status))
  await settle()

  fake.socket().says({ ...start, mediaId: 'first' })
  fake.socket().says(prediction)
  fake.socket().drops()
  await wait(1000)
  fake.socket(1).says({ ...start, mediaId: 'second' })
  fake.socket(1).says(prediction)
  await settle()

  assert.deepEqual(recordings, [
    { state: 'recording', mediaId: 'first' },
    { state: 'recording', mediaId: 'second' },
  ])
  assert.deepEqual(
    results.map(({ mediaId }) => mediaId),
    ['first', 'second'],
  )
})

test('a stopped livestream ends with the frames EyePop skipped on every connection', async (t) => {
  const wait = useFakeTime()
  const { socket, run } = await playing(t)
  const skipped: unknown[] = []
  run.on('end', ({ droppedFrames }) => skipped.push(droppedFrames))
  const framesDropped = (total: number): Message => ({
    type: 'warning',
    id,
    info: { code: 'frames_dropped', dropped: 1, total },
  })

  socket().says(framesDropped(3))
  socket().says(framesDropped(4))
  socket().drops()
  await wait(1000)
  socket(1).says(start)
  socket(1).says(framesDropped(2))
  await settle()
  run.stop()
  await settle()

  assert.deepEqual(skipped, [6])
})

test('a list of livestreams ends with the frames EyePop skipped of all of them', async (t) => {
  const fake = fakeServer()
  const run = createRun(fake.dependencies)(ability, [camera, 'rtsp://back-door'])
  const { finishes } = record(t, run)
  const skipped: unknown[] = []
  run.on('end', ({ droppedFrames }) => skipped.push(droppedFrames))
  await settle()

  fake.socket(0).says({ type: 'end', id, reason: 'preempted', droppedFrames: 5 })
  fake.socket(1).says(start)
  fake.socket(1).says({ type: 'end', id, reason: 'eos', droppedFrames: 2 })
  await settle()

  assert.deepEqual([skipped, finishes], [[7], ['end eos']])
})

test('a livestream of a list that fails keeps its mediaId and the frames EyePop skipped', async (t) => {
  const { socket, run, results } = runList(t, [{ media: camera, mediaCacheSeconds: 60 }])
  const skipped: unknown[] = []
  run.on('end', ({ droppedFrames }) => skipped.push(droppedFrames))
  await settle()

  socket().says({ ...start, mediaId: 'recorded' })
  socket().says({ type: 'end', id, reason: 'error', droppedFrames: 4 })
  await settle()

  assert.deepEqual(
    results.map(({ error, mediaId }) => [error?.code, mediaId]),
    [['source_failed', 'recorded']],
  )
  assert.deepEqual(skipped, [4])
})

test('a livestream gives a retrying status before it reconnects', async (t) => {
  const wait = useFakeTime()
  const { socket, run } = await playing(t)
  const statuses: unknown[] = []
  run.on('status', ({ state, error, retryInMs }) => statuses.push([state, error?.code, retryInMs]))

  socket().drops()
  await wait(1000)

  assert.deepEqual(statuses, [['retrying', 'connection_failed', 500]])
})

test('a livestream carries on after a dropped connection, and so do its compute units', async (t) => {
  const wait = useFakeTime()
  const { socket, results, finishes } = await playing(t)
  socket().says({ type: 'usage', id, milliComputeUnits: 1000 })

  socket().drops()
  await wait(1000)
  socket(1).says(start)
  socket(1).says({ type: 'usage', id, milliComputeUnits: 500 })
  socket(1).says(prediction)
  await settle()

  assert.deepEqual(socket(1).commands, socket(0).commands)
  assert.deepEqual([results[0]?.computeUnits, finishes], [1.5, []])
})

test('a livestream reconnects after the server fails and closes its socket', async (t) => {
  const wait = useFakeTime()
  const { socket, finishes } = await playing(t)

  socket().says({ type: 'error', error: 'internal_error', message: 'the runner stopped' } as never)
  await wait(1000)

  assert.deepEqual([socket(1).sent('setSource').length, finishes], [1, []])
})

test('a livestream that a busy server turns away tries again', async (t) => {
  const wait = useFakeTime()
  const { socket, finishes } = await playing(t)

  socket().says({ type: 'error', id, error: 'overloaded', message: 'reconnect to reach another replica' })
  socket().drops('overloaded')
  await wait(1000)

  assert.equal(socket(1).sent('setSource').length, 1)
  assert.deepEqual(finishes, [])
})

test('a file that had started gives an error when the connection drops', async (t) => {
  const { socket, finishes } = await playing(t, {}, 'https://example.com/clip.mp4')

  socket().drops()
  await settle()

  assert.deepEqual(finishes, ['connection_failed'])
})

test('a livestream keeps reconnecting after timeoutMs, until EyePop answers', async (t) => {
  const wait = useFakeTime()
  let down = false
  const { socket, sockets, finishes } = await playing(t, { unreachable: () => down }, camera, { timeoutMs: 10_000 })

  down = true
  socket().drops()
  await wait(60_000)
  down = false
  await wait(30_000)

  assert.deepEqual([sockets.at(-1)?.sent('setSource').length, finishes], [1, []])
})

test('a video gives an error when it cannot reach EyePop within timeoutMs', async (t) => {
  const wait = useFakeTime()
  const { dependencies } = fakeServer({ unreachable: () => true })
  const { finishes } = record(
    t,
    createRun(dependencies)(ability, 'https://example.com/clip.mp4', { timeoutMs: 10_000 }),
  )

  await wait(6000)
  assert.deepEqual(finishes, [])
  await wait(5000)

  assert.deepEqual(finishes, ['connection_failed'])
})

test('a video EyePop never answers is tried again on a new connection after one try', async (t) => {
  const wait = useFakeTime()
  const { dependencies, sockets } = fakeServer()
  record(t, createRun(dependencies)(ability, 'https://example.com/clip.mp4'))

  await wait(179_000)
  assert.equal(sockets.length, 1)
  await wait(2000)

  assert.deepEqual(
    sockets.map((socket) => [socket.closed, socket.sent('setSource').length]),
    [
      [true, 1],
      [false, 1],
    ],
  )
})

test('a video EyePop answered but never starts is tried again after one try', async (t) => {
  const wait = useFakeTime()
  const { dependencies, socket, sockets } = fakeServer()
  record(t, createRun(dependencies)(ability, 'https://example.com/clip.mp4'))
  await settle()
  socket().says({ type: 'result', id })

  await wait(179_000)
  assert.equal(sockets.length, 1)
  await wait(2000)

  assert.deepEqual([socket(0).closed, sockets.length], [true, 2])
})

test('a run stopped while its socket opens never sets its source', async () => {
  const { dependencies, socket } = fakeServer()

  createRun(dependencies)(ability, camera).stop()
  await settle()

  assert.deepEqual(socket().sent('setSource'), [])
})

test('a livestream waits before it reconnects, and longer after each drop', async (t) => {
  const wait = useFakeTime()
  const { socket, sockets } = await playing(t)
  const opened: number[] = []
  const count = () => opened.push(sockets.length)

  socket(0).drops()
  await settle()
  count()
  await wait(1000)
  count()
  socket(1).says(start)
  socket(1).drops()
  await wait(1000)
  count()
  socket(2).says(start)
  socket(2).drops()
  await wait(1000)
  count()
  await wait(1000)
  count()

  assert.deepEqual(opened, [1, 2, 3, 3, 4])
})

test('a stopped livestream does not connect again when its connection drops', async (t) => {
  const wait = useFakeTime()
  const { socket, sockets, run } = await playing(t)

  run.stop()
  socket().drops()
  await wait(2000)

  assert.equal(sockets.length, 1)
})

test('a connection that stops answering counts as dropped', async (t) => {
  const wait = useFakeTime()
  const { sockets } = await playing(t, { answersPings: false })

  await wait(42_000)

  assert.equal(sockets.length, 2)
})

test('a connection still sending an upload does not count as dropped', async (t) => {
  const wait = useFakeTime()
  const { sockets, socket } = await playing(t, { answersPings: false })

  socket().bufferedAmount = 3_000_000
  for (let tick = 0; tick < 3; tick++) {
    socket().bufferedAmount -= 1
    await wait(20_000)
  }

  assert.equal(sockets.length, 1)
})

test('an expired token is renewed for the next connection', async (t) => {
  const wait = useFakeTime()
  const { socket } = await playing(t)

  socket().drops('credential_expired')
  await wait(1000)

  assert.equal(socket(1).protocols[1], 'eyepop.bearer.token-2')
})

test('an expired JWT that cannot be renewed gives unauthorized', async (t) => {
  const wait = useFakeTime()
  const claims = Buffer.from(JSON.stringify({ 'https://ident.eyepop.ai/account-uuid': 'account' }))
  const { socket, finishes } = await playing(t, {}, camera, { jwt: `header.${claims.toString('base64url')}.signature` })

  socket().drops('credential_expired')
  await wait(1000)

  assert.deepEqual(finishes, ['unauthorized'])
})

test('an expired JWT gives unauthorized even when another key is used before it reconnects', async (t) => {
  const wait = useFakeTime()
  const claims = Buffer.from(JSON.stringify({ 'https://ident.eyepop.ai/account-uuid': 'account' }))
  const jwt = `header.${claims.toString('base64url')}.signature`
  const { dependencies, socket } = fakeServer()
  const eyepop = createEyePop(dependencies)
  const { finishes } = record(t, eyepop.run(ability, camera, { jwt }))
  await settle()
  socket().says(start)

  socket().drops('credential_expired')
  await settle()
  record(t, eyepop.run(ability, 'rtsp://back-door', { apiKey: 'other' }))
  await wait(1000)

  assert.deepEqual(finishes, ['unauthorized'])
})

test('two livestreams on one pipeline play on, and reconnect, each on its own socket', async (t) => {
  const wait = useFakeTime()
  const { dependencies, sockets, socket } = fakeServer()
  const pipeline = createConnect(dependencies)(ability)
  const front = record(t, pipeline.run(camera))
  const back = record(t, pipeline.run('rtsp://back-door'))
  await settle()
  socket(0).says(start)
  socket(1).says(start)

  socket(0).drops()
  socket(1).says(prediction)
  await wait(1000)
  socket(2).says(start)
  socket(2).says(prediction)
  await settle()

  assert.deepEqual(
    [...front.results, ...back.results].map(({ source }) => source),
    [camera, 'rtsp://back-door'],
  )
  assert.deepEqual([front.finishes, back.finishes, socket(1).closed, sockets.length], [[], [], false, 3])
})

test('closing a pipeline ends its run and closes its socket', async (t) => {
  const { dependencies, socket } = fakeServer()
  const pipeline = createConnect(dependencies)(ability)
  const { finishes } = record(t, pipeline.run(camera))
  await settle()

  pipeline.close()
  await settle()

  assert.deepEqual([finishes, socket().closed], [['end stopped'], true])
})

test('a closed pipeline refuses a livestream and a photo with pipeline_closed', async (t) => {
  const { dependencies } = fakeServer()
  const pipeline = createConnect(dependencies)(ability)
  pipeline.close()

  const { finishes } = record(t, pipeline.run(camera))
  await assert.rejects(pipeline.run(photo), { code: 'pipeline_closed' })

  assert.deepEqual(finishes, ['pipeline_closed'])
})

test('a missing API key reaches the error listener of a livestream', async (t) => {
  const { dependencies } = fakeServer()

  const { finishes } = record(t, createRun({ ...dependencies, env: {} })(ability, camera))
  await settle()

  assert.deepEqual(finishes, ['missing_api_key'])
})

function runPhoto(answer: () => Promise<Response>) {
  const fetch = async (url: URL) =>
    url.pathname.includes('/authenticate') ? Response.json({ access_token: 'token', expires_in: 3600 }) : answer()
  return createRun({ ...fakeServer().dependencies, fetch: fetch as typeof globalThis.fetch })(ability, photo)
}

test('a photo gives its result to a listener and to await, then one end', async (t) => {
  const run = runPhoto(async () => Response.json({ predictions: [{ objects: [person] }], milliComputeUnits: 500 }))
  const { results, finishes } = record(t, run)

  const result = await run
  await settle()

  assert.deepEqual([results, finishes], [[result], ['end eos']])
})

test('a photo that fails gives its error to a listener, without await', async (t) => {
  const { finishes } = record(
    t,
    runPhoto(async () => new Response('no access', { status: 403 })),
  )
  await settle()

  assert.deepEqual(finishes, ['forbidden'])
})

test('a stopped photo gives one end, and await throws stopped', { timeout: 1000 }, async (t) => {
  const run = runPhoto(() => new Promise(() => {}))
  const { finishes } = record(t, run)

  run.stop()

  await assert.rejects(run, { code: 'stopped' })
  assert.deepEqual(finishes, ['end stopped'])
})

test('a pipeline takes a photo too', async () => {
  const { dependencies, sockets } = fakeServer()
  const answers = [{ access_token: 'token', expires_in: 3600 }, { predictions: [{ objects: [person] }] }]
  const fetch = async () => Response.json(answers.shift())

  const { predictions } = await createConnect({ ...dependencies, fetch })(ability).run(photo)

  assert.deepEqual([predictions, sockets.length], [[{ objects: [person] }], 0])
})

async function upload(server: ReturnType<typeof fakeServer>, onSocket: number, nth: number) {
  for (let turns = 0; turns < 100; turns++) {
    const socket = server.sockets[onSocket]
    const command = socket?.sent('setSource')[nth]
    if (socket && command) {
      const says = (message: object) => socket.says({ ...message, id: command.id } as Message)
      return {
        command,
        says,
        takes: () => says({ type: 'result' }),
        sees: (classLabel: string) => says({ type: 'prediction', prediction: { objects: [{ classLabel }] } }),
        ends: (reason = 'eos') => says({ type: 'end', reason, milliComputeUnits: 1000 }),
        refused: (error: string) => says({ type: 'error', error, message: error }),
      }
    }
    await settle()
  }
  assert.fail(`socket ${onSocket} never got upload ${nth}`)
}

function photoSender(t: TestContext, server: Server = {}, config: Config = {}) {
  const fake = fakeServer(server)
  const context = createContext(config, { ...fake.dependencies, random: () => 0.01 })
  const tokens = newTokenStore()
  const connection = newConnection(context, tokens, { components: [] })
  const sender = newPhotoSender(connection)
  t.after(() => closePhotoSender(sender))
  const sendUntil = (file: Uint8Array, stop: AbortSignal) => {
    const photo: PlayablePhoto = { kind: 'photo', source: file, file, options: {} }
    const tries = { stop, onRetry: () => {}, onStatus: () => {}, onPreempted: () => {} }
    return sendPhoto(sender, photo, tries)
  }
  return { ...fake, sendUntil, send: (photo: Uint8Array) => sendUntil(photo, new AbortController().signal) }
}

const labelsOf = async (results: (Result | Promise<Result>)[]) =>
  (await Promise.all(results)).map(({ predictions }) =>
    predictions.flatMap(({ objects }) => objects.map(({ classLabel }) => classLabel)),
  )

const numbered = (count: number) => Array.from({ length: count }, (_, number) => new Uint8Array([number]))
test('a livestream of a list that fails keeps the compute units reported after its last prediction', async (t) => {
  const list = runList(t, [camera])
  const totals: number[] = []
  list.run.on('end', ({ computeUnits }) => totals.push(computeUnits))
  await settle()

  list.socket().says(start)
  list.socket().says(prediction)
  list.socket().says({ type: 'usage', id, milliComputeUnits: 800 })
  list.socket().says({ type: 'error', id, error: 'unauthorized', message: 'expired' })
  await settle()

  assert.deepEqual([list.results.at(-1)?.computeUnits, totals], [0.8, [0.8]])
})

test('a photo of a list that ends with error keeps its compute units', async (t) => {
  const list = runList(t, [photo])
  const totals: number[] = []
  list.run.on('end', ({ computeUnits }) => totals.push(computeUnits))

  ;(await upload(list, 0, 0)).ends('error')
  const results = await list.run
  await settle()

  assert.deepEqual([results[0]?.computeUnits, totals], [1, [1]])
})

const twoPhotos = () => [new Uint8Array([0]), new Uint8Array([1])] as const

async function uploads(list: ReturnType<typeof fakeServer>, count: number) {
  for (let nth = 0; nth < count; nth++) await upload(list, 0, nth)
  await settle()
  await settle()
  return list.socket().sent('setSource').length
}

async function endAll(list: ReturnType<typeof fakeServer>, count: number) {
  for (let nth = 0; nth < count; nth++) (await upload(list, 0, nth)).ends()
}

test('every photo of a list goes on one socket without waiting for another to end', async (t) => {
  const list = photoSender(t)
  const results = numbered(17).map(list.send)

  const sentBeforeAnEnd = await uploads(list, 17)
  const two = await upload(list, 0, 1)
  two.sees('two')
  two.ends()
  const one = await upload(list, 0, 0)
  one.sees('one')
  one.ends()
  await endAll(list, 17)

  const answers = await labelsOf(results)
  assert.deepEqual(answers.slice(0, 2), [['one'], ['two']])
  assert.deepEqual([sentBeforeAnEnd, list.sockets.length], [17, 1])
  assert.deepEqual(one.command, { type: 'setSource', id: one.command.id, upload: { contentType: 'image/*' } })
})

test("EyePop's status and warning for a photo of a list reach the list run", async (t) => {
  const list = runList(t, [photo])
  const statuses: unknown[] = []
  list.run.on('status', (status) => statuses.push(status))
  const { says, ends } = await upload(list, 0, 0)

  says({ type: 'status', state: 'warming' })
  says({ type: 'warning', message: 'output "alerts" dropped 3 events' })
  ends()
  await list.run
  await settle()

  assert.deepEqual(statuses, [{ state: 'warming' }, { state: 'warning', message: 'output "alerts" dropped 3 events' }])
})

test('a photo of a list that records has its mediaId on its result', async (t) => {
  const list = runList(t, [{ file: photo, mediaCacheSeconds: 60 }])
  const { says, ends } = await upload(list, 0, 0)

  says({ type: 'start', mediaId: 'recorded' })
  ends()
  const results = await list.run

  assert.equal(results[0]?.mediaId, 'recorded')
})

for (const reason of ['preempted', 'error']) {
  test(`a photo of a list that ends with ${reason} keeps its mediaId`, async (t) => {
    const list = runList(t, [{ file: photo, mediaCacheSeconds: 60 }])
    const { says, ends } = await upload(list, 0, 0)

    says({ type: 'start', mediaId: 'recorded' })
    ends(reason)
    const results = await list.run

    assert.equal(results[0]?.mediaId, 'recorded')
  })
}

test('the options of a photo in a list go with its source', async (t) => {
  const params = [{ componentId: 1, values: { prompt: 'a dog' } }]
  const list = runList(t, [{ file: photo, params }])

  const { command } = await upload(list, 0, 0)

  assert.deepEqual(command, {
    type: 'setSource',
    id: command.id,
    params,
    upload: { contentType: 'image/*' },
  })
})

test('a group is one source with its images in order, and gives one result', async (t) => {
  const address = 'https://example.com/photo.jpg'
  const group = { group: [new Uint8Array([1, 2]), address, new Blob([new Uint8Array([3])])] }
  const fake = fakeServer()
  const run = createRun(fake.dependencies)(ability, group)
  const { results } = record(t, run)

  const one = await upload(fake, 0, 0)
  one.sees('both')
  one.ends()
  const result = await run
  await settle()

  assert.deepEqual(one.command, {
    type: 'setSource',
    id: one.command.id,
    group: [
      { upload: { contentType: 'image/*', bytes: 2 } },
      { url: address },
      { upload: { contentType: 'image/*', bytes: 1 } },
    ],
  })
  assert.deepEqual(fake.socket().uploaded, [[1, 2, 3]])
  assert.equal(result.source, group)
  assert.deepEqual([results, fake.socket().closed], [[result], true])
})

test('an asset is sent over a socket as its id, with nothing uploaded, and gives a result', async () => {
  const asset = { assetUuid: '0190a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b' }
  const fake = fakeServer()
  const run = createRun(fake.dependencies)(ability, asset)

  const one = await upload(fake, 0, 0)
  one.ends()
  const result = await run

  assert.deepEqual(one.command, { type: 'setSource', id: one.command.id, assetUuid: asset.assetUuid })
  assert.deepEqual(fake.socket().uploaded, [])
  assert.equal(result.source, asset)
})

for (const recording of [{ mediaCacheSeconds: 60 }, { dataset: { uuid: '0190a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b' } }]) {
  test(`one photo with ${Object.keys(recording)} goes over its own socket and has its mediaId`, async () => {
    const fake = fakeServer()
    const run = createRun(fake.dependencies)(ability, { file: photo, ...recording })

    const { command, says, ends } = await upload(fake, 0, 0)
    says({ type: 'start', mediaId: 'recorded' })
    ends()
    const result = await run

    assert.deepEqual(command, { type: 'setSource', id: command.id, ...recording, upload: { contentType: 'image/*' } })
    assert.deepEqual([result.mediaId, fake.socket().closed], ['recorded', true])
  })
}

test('a stopped photo stops its source on the server', async (t) => {
  const list = photoSender(t)
  const stopping = new AbortController()
  const stopped = list.sendUntil(new Uint8Array([0]), stopping.signal)
  const one = await upload(list, 0, 0)

  stopping.abort()
  await settle()
  const stopSources = list.socket().sent('stopSource')
  one.ends('stopped')
  await assert.rejects(stopped, { code: 'stopped' })

  assert.deepEqual(stopSources, [{ type: 'stopSource', id: one.command.id }])
})

test('a group EyePop ends preempted gives end preempted, and its await throws stopped', async (t) => {
  const fake = fakeServer()
  const run = createRun(fake.dependencies)(ability, { group: [new Uint8Array([1])] })
  const { finishes } = record(t, run)
  const group = await upload(fake, 0, 0)

  group.ends('preempted')

  await assert.rejects(run, { code: 'stopped' })
  assert.deepEqual(finishes, ['end preempted'])
})

test('a list photo EyePop ends preempted gives a result with the error stopped', async (t) => {
  const [first, second] = twoPhotos()
  const list = runList(t, [first, second])
  const one = await upload(list, 0, 0)
  const two = await upload(list, 0, 1)

  one.ends('preempted')
  two.ends()
  const results = await list.run

  assert.deepEqual(
    results.map(({ error }) => error?.code),
    ['stopped', undefined],
  )
})

test('each photo that ends lets one photo refused with queue_full be sent again', async (t) => {
  const list = photoSender(t)
  const results = numbered(3).map(list.send)
  const one = await upload(list, 0, 0)

  ;(await upload(list, 0, 1)).refused('queue_full')
  ;(await upload(list, 0, 2)).refused('queue_full')
  const sentBeforeAnEnd = await uploads(list, 3)
  one.ends()
  const sentAfterOneEnd = await uploads(list, 4)
  await endAll(list, 5)

  assert.equal((await Promise.all(results)).length, 3)
  assert.deepEqual(
    [sentBeforeAnEnd, sentAfterOneEnd, list.socket().uploaded.slice(3), list.sockets.length],
    [3, 4, [[1], [2]], 1],
  )
})

test('a held photo still gets its turn when the last photo on the socket is refused for good', async (t) => {
  useFakeTime()
  const list = photoSender(t, {}, { timeoutMs: 5 })
  const [held, refused] = numbered(2).map(list.send)
  const givenUp = assert.rejects(refused as Promise<Result>, { code: 'queue_full' })

  ;(await upload(list, 0, 0)).refused('queue_full')
  ;(await upload(list, 0, 1)).refused('queue_full')
  ;(await upload(list, 0, 2)).ends()

  await givenUp
  assert.deepEqual([(await held)?.computeUnits, list.socket().uploaded], [1, [[0], [1], [0]]])
})

test('a broken socket resends only the photos with no end, without their partial predictions', async (t) => {
  const wait = useFakeTime()
  const list = photoSender(t)
  const results = numbered(2).map(list.send)

  const one = await upload(list, 0, 0)
  one.sees('one')
  one.ends()
  const two = await upload(list, 0, 1)
  two.sees('partial')
  list.socket().drops()
  await wait(1000)
  const resent = await upload(list, 1, 0)
  resent.sees('whole')
  resent.ends()

  assert.deepEqual(await labelsOf(results), [['one'], ['whole']])
  assert.deepEqual(list.socket(1).uploaded, [[1]])
})

test('a photo that does not end within one try is stopped and sent again', async (t) => {
  const wait = useFakeTime()
  const list = photoSender(t)
  const result = list.send(new Uint8Array([0]))
  const one = await upload(list, 0, 0)
  one.says({ type: 'start' })

  await wait(181_000)
  await endAll(list, 2)
  await result

  assert.deepEqual(
    [list.socket().sent('stopSource'), list.socket().uploaded],
    [[{ type: 'stopSource', id: one.command.id }], [[0], [0]]],
  )
})

test('a photo stopped after a try that timed out stops only the try in progress', async (t) => {
  const wait = useFakeTime()
  const list = photoSender(t)
  const stopping = new AbortController()
  const stopped = list.sendUntil(new Uint8Array([0]), stopping.signal)
  const one = await upload(list, 0, 0)
  await wait(181_000)
  const two = await upload(list, 0, 1)

  stopping.abort()
  await settle()
  two.ends('stopped')
  await assert.rejects(stopped, { code: 'stopped' })

  const stoppedIds = list
    .socket()
    .sent('stopSource')
    .map(({ id }) => id)
  assert.deepEqual(stoppedIds, [one.command.id, two.command.id])
})

test('a photo EyePop never answers is stopped after one try', async (t) => {
  const wait = useFakeTime()
  const list = photoSender(t)
  void list.send(new Uint8Array([0]))
  const one = await upload(list, 0, 0)

  await wait(181_000)

  assert.deepEqual(list.socket().sent('stopSource'), [{ type: 'stopSource', id: one.command.id }])
})

test('a photo EyePop took is never stopped while it waits to start', async (t) => {
  const wait = useFakeTime()
  const list = photoSender(t)
  const result = list.send(new Uint8Array([0]))
  const one = await upload(list, 0, 0)
  one.takes()

  await wait(181_000)
  assert.deepEqual(list.socket().sent('stopSource'), [])

  one.says({ type: 'start' })
  one.ends()
  await result
})

function runList(t: TestContext, sources: Source[], server: Server = {}) {
  const fake = fakeServer(server)
  const run = createRun(fake.dependencies)(ability, sources)
  return { ...fake, ...record(t, run), run: run as Run & Promise<Result[]> }
}

test('a list sends its photos on one socket, and await gives a result for each in list order', async (t) => {
  const [first, second] = twoPhotos()
  const list = runList(t, [first, second])

  const one = await upload(list, 0, 0)
  one.takes()
  const two = await upload(list, 0, 1)
  two.takes()
  two.sees('two')
  two.ends()
  await settle()
  one.sees('one')
  one.ends()
  const results = await list.run
  await settle()

  assert.deepEqual(one.command, { type: 'setSource', id: one.command.id, upload: { contentType: 'image/*' } })
  assert.deepEqual(list.socket().uploaded, [[0], [1]])
  assert.deepEqual(await labelsOf(results), [['one'], ['two']])
  assert.deepEqual(
    results.map(({ source }) => source),
    [first, second],
  )
  assert.deepEqual(list.results, [results[1], results[0]])
  assert.deepEqual([list.finishes, list.sockets.length, list.socket().closed], [['end eos'], 1, true])
})

test('a photo that fails gives a result with its error, and the others succeed', async (t) => {
  const [first, second] = twoPhotos()
  const list = runList(t, [first, second])

  const one = await upload(list, 0, 0)
  one.takes()
  one.ends('error')
  const two = await upload(list, 0, 1)
  two.takes()
  two.sees('two')
  two.ends()
  const results = await list.run

  assert.deepEqual(
    results.map(({ error }) => error?.code),
    ['source_failed', undefined],
  )
  assert.deepEqual(await labelsOf(results), [[], ['two']])
  assert.equal(list.results.length, 2)
})

test('a failure for the whole list keeps the finished results and does not send a photo that waits for room', async (t) => {
  const list = runList(t, numbered(3))
  const one = await upload(list, 0, 0)
  const two = await upload(list, 0, 1)
  ;(await upload(list, 0, 2)).refused('queue_full')
  one.sees('one')
  one.ends()
  ;(await upload(list, 0, 3)).refused('queue_full')
  await settle()

  two.refused('unauthorized')
  await settle()
  assert.equal(list.socket().sent('setSource').length, 4)
  const results = await list.run
  await settle()

  assert.deepEqual(
    results.map(({ error }) => error?.code),
    [undefined, 'unauthorized', 'unauthorized'],
  )
  assert.deepEqual(await labelsOf(results), [['one'], [], []])
  assert.deepEqual([list.results.length, list.finishes], [3, ['end eos']])
})

test('a photo with a prediction counts as worked and goes on after a failure for the whole list', async (t) => {
  const list = runList(t, [...twoPhotos()])
  const one = await upload(list, 0, 0)
  const two = await upload(list, 0, 1)

  one.sees('one')
  two.refused('unauthorized')
  await settle()
  one.ends()
  const results = await list.run

  assert.deepEqual(
    results.map(({ error }) => error?.code),
    [undefined, 'unauthorized'],
  )
  assert.deepEqual(await labelsOf(results), [['one'], []])
})

test('a photo whose end arrived just before a failure for the whole list counts as worked', async (t) => {
  const list = runList(t, [...twoPhotos()])
  const one = await upload(list, 0, 0)
  const two = await upload(list, 0, 1)

  one.ends()
  two.refused('unauthorized')
  const results = await list.run

  assert.deepEqual(
    results.map(({ error }) => error?.code),
    [undefined, 'unauthorized'],
  )
})

test('a livestream of a list goes on after a failure for the whole list, and the list ends when it does', async (t) => {
  const list = runList(t, [camera, 'rtsp://back-door'])
  const totals: number[] = []
  list.run.on('end', ({ computeUnits }) => totals.push(computeUnits))
  await settle()
  list.socket(0).says(start)
  list.socket(0).says(prediction)
  await settle()

  list.socket(1).says({ type: 'error', id, error: 'unauthorized', message: 'expired' })
  await settle()
  list.socket(0).says(prediction)
  await settle()
  const beforeItsEnd = [...list.finishes]
  list.socket(0).says({ type: 'end', id, reason: 'eos', milliComputeUnits: 800 })
  await settle()

  assert.deepEqual(
    list.results.map(({ error }) => error?.code),
    [undefined, 'unauthorized', undefined],
  )
  assert.deepEqual([beforeItsEnd, list.finishes, totals], [[], ['end eos'], [0.8]])
})

test('a photo still waiting for its socket to open is not sent after a failure for the whole list', async (t) => {
  const unanswered: Message = { type: 'pong', id: 'pop' }
  const list = runList(t, [camera, photo], { refusedPop: unanswered })
  await settle()
  const answerPop = (socket: number) => list.socket(socket).says({ type: 'result', id: 'pop' })
  answerPop(0)
  await settle()
  list.socket(0).says(start)
  list.socket(0).says(prediction)
  list.socket(0).says({ type: 'error', id, error: 'unauthorized', message: 'expired' })
  await settle()

  answerPop(1)
  await settle()

  assert.deepEqual(list.socket(1).sent('setSource'), [])
})

test('a photo waiting to be sent again does not connect again after a failure for the whole list', async (t) => {
  const wait = useFakeTime()
  const list = runList(t, [camera, photo])
  await upload(list, 1, 0)
  list.socket(0).says(start)
  list.socket(0).says(prediction)
  list.socket(0).says({ type: 'error', id, error: 'unauthorized', message: 'expired' })
  await settle()

  list.socket(1).drops()
  await wait(1000)

  assert.equal(list.sockets.length, 2)
})

test('a failure for the whole list after only failed items still fails the list', async (t) => {
  const list = runList(t, [...twoPhotos()])
  const one = await upload(list, 0, 0)
  const two = await upload(list, 0, 1)

  one.ends('error')
  await settle()
  two.refused('unauthorized')

  await assert.rejects(list.run, { code: 'unauthorized' })
})

test('a Pop that no item could use fails the whole list with one error', async (t) => {
  const [first, second] = twoPhotos()
  const refusedPop: Message = { type: 'error', id: 'pop', error: 'ability_unavailable', message: 'no such ability' }
  const list = runList(t, [first, second], { refusedPop })

  await assert.rejects(list.run, { code: 'ability_unavailable' })
  await settle()

  assert.deepEqual([list.results, list.finishes], [[], ['ability_unavailable']])
})

test('a group in a list leaves the socket of the list open for its other photos', async (t) => {
  const [first, second] = twoPhotos()
  const list = runList(t, [{ group: [first] }, second])

  const sentSources = [await upload(list, 0, 0), await upload(list, 0, 1)]
  const group = sentSources.find(({ command }) => 'group' in command)
  const photo = sentSources.find((sent) => sent !== group)
  group?.ends()
  await new Promise((afterGroupEnds) => setTimeout(afterGroupEnds, 10))

  assert.equal(list.socket().closed, false)
  photo?.ends()
  await list.run
})

test('a list ends only after every item has ended', async (t) => {
  const [first] = twoPhotos()
  const list = runList(t, [first, camera])
  await settle()
  const onCameraSocket = list.sockets.findIndex((socket) => socket.sent('setSource').some((c) => c.id === id))
  const onPhotoSocket = onCameraSocket === 0 ? 1 : 0
  const one = await upload(list, onPhotoSocket, 0)
  one.takes()
  one.ends()
  await settle()
  const before = [...list.finishes]

  list.socket(onCameraSocket).says(start)
  list.socket(onCameraSocket).says({ type: 'end', id, reason: 'preempted', milliComputeUnits: 500 })
  await settle()

  assert.deepEqual([before, list.finishes, list.sockets.length], [[], ['end eos'], 2])
})

test('stop ends every item of a list, and await throws stopped', { timeout: 1000 }, async (t) => {
  const [first, second] = twoPhotos()
  const list = runList(t, [first, second])
  await upload(list, 0, 0)

  list.run.stop()

  await assert.rejects(list.run, { code: 'stopped' })
  await settle()
  assert.deepEqual([list.results, list.finishes, list.socket().closed], [[], ['end stopped'], true])
})

test('stop closes the socket of each livestream in a list', async (t) => {
  const list = runList(t, [camera, 'rtsp://back-door'])
  await settle()

  list.run.stop()
  await settle()

  assert.deepEqual([list.finishes, list.sockets.map(({ closed }) => closed)], [['end stopped'], [true, true]])
})

const clip = new Blob([new Uint8Array([10, 20, 30, 40, 50])], { type: 'video/mp4' })
const send: Message = { type: 'send', id, credit: 3 }
const moreCredit: Message = { type: 'credit', id, bytes: 10 }

async function uploading(t: TestContext, media: Blob = clip) {
  const fake = fakeServer()
  const run = createRun(fake.dependencies)(ability, { media })
  const recorded = record(t, run)
  await settle()
  return { ...fake, ...recorded, run }
}

function uploadTraffic({ traffic }: FakeWebSocket) {
  const frames = traffic.slice(traffic.indexOf('setSource') + 1)
  return Promise.all(frames.map(async (frame) => (typeof frame === 'string' ? frame : [...(await frame.bytes())])))
}

test('a video file is uploaded in chunks within the credit, then reported uploaded', async (t) => {
  const { socket } = await uploading(t)
  assert.deepEqual(socket().sent('setSource'), [{ type: 'setSource', id, upload: { contentType: 'video/mp4' } }])

  socket().says(send)
  assert.deepEqual(await uploadTraffic(socket()), [[1, 10, 20, 30]])
  socket().says(moreCredit)

  assert.deepEqual(await uploadTraffic(socket()), [[1, 10, 20, 30], [1, 40, 50], 'uploaded'])
})

test('a video file with no type is uploaded as video/*', async (t) => {
  const { socket } = await uploading(t, new Blob([photo]))

  assert.deepEqual(socket().sent('setSource'), [{ type: 'setSource', id, upload: { contentType: 'video/*' } }])
})

const endings: [string, (socket: FakeWebSocket, run: Run) => void][] = [
  ['ends', (socket) => socket.says({ type: 'end', id, reason: 'eos' })],
  ['is stopped', (_, run) => run.stop()],
]

for (const [ending, endSource] of endings) {
  test(`no more of a video file is sent once its source ${ending}`, async (t) => {
    const { socket, run } = await uploading(t)
    socket().says(send)

    endSource(socket(), run)
    socket().says(moreCredit)
    await settle()

    assert.equal(socket().traffic.filter((frame) => typeof frame !== 'string').length, 1)
  })
}

test('a connection that drops before start sends the whole video file again', async (t) => {
  const wait = useFakeTime()
  const { socket } = await uploading(t)
  socket().says(send)

  socket().drops()
  await wait(1000)
  socket(1).says(send)

  assert.deepEqual(await uploadTraffic(socket(1)), [[1, 10, 20, 30]])
})

function withFiles(t: TestContext, media: Source, readFile?: Dependencies['readFile']) {
  const fake = fakeServer()
  const run = createRun({ ...fake.dependencies, ...(readFile && { readFile }) })(ability, media)
  return { ...fake, ...record(t, run), run }
}

const bytesOfPath = async () => new Uint8Array([10, 20, 30])

test('a video file is not tried again while it uploads, only one try after its upload ends', async (t) => {
  const wait = useFakeTime()
  const { socket, sockets } = await uploading(t)
  socket().says(send)

  await wait(181_000)
  assert.equal(sockets.length, 1)
  socket().says(moreCredit)
  await wait(179_000)
  assert.equal(sockets.length, 1)
  await wait(2000)

  assert.deepEqual([socket(0).closed, sockets.length], [true, 2])
})

test('a path is read with readFile and uploaded', async (t) => {
  const { socket } = withFiles(t, 'clip.mp4', bytesOfPath)
  await settle()

  socket().says(send)

  assert.deepEqual(socket().sent('setSource'), [{ type: 'setSource', id, upload: { contentType: 'video/mp4' } }])
  assert.deepEqual(await uploadTraffic(socket()), [[1, 10, 20, 30], 'uploaded'])
})

const paths = [
  ['videos/CLIP.MOV', 'videos/CLIP.MOV', 'video/quicktime'],
  ['file://clip.webm', 'clip.webm', 'video/webm'],
  ['file:///videos/photo.jpg', '/videos/photo.jpg', 'image/jpeg'],
  ['C:\\videos\\clip.mkv', 'C:\\videos\\clip.mkv', 'video/x-matroska'],
  ['png', 'png', 'video/*'],
] as const

for (const [source, path, contentType] of paths) {
  test(`${source} reads ${path} as ${contentType}`, async (t) => {
    const read: string[] = []
    const { socket } = withFiles(t, source, (asked) => {
      read.push(asked)
      return bytesOfPath()
    })
    await settle()

    assert.deepEqual(read, [path])
    assert.deepEqual(socket().sent('setSource'), [{ type: 'setSource', id, upload: { contentType } }])
  })
}

test('a path where files cannot be read gives path_unsupported', async (t) => {
  const { finishes } = withFiles(t, 'clip.mp4')
  await settle()

  assert.deepEqual(finishes, ['path_unsupported'])
})

test("a file that cannot be read gives file_unreadable with readFile's error", async (t) => {
  const missing = new Error('ENOENT: no such file or directory')
  const { run } = withFiles(t, 'clip.mp4', () => Promise.reject(missing))
  const failed = Promise.withResolvers<unknown>()

  run.on('error', failed.resolve)

  const { code, message, cause } = (await failed.promise) as EyePopError
  assert.deepEqual([code, message, cause], ['file_unreadable', missing.message, missing.message])
})

test('a run stopped while its file is read opens no socket', async (t) => {
  const file = Promise.withResolvers<Uint8Array>()
  const { run, sockets } = withFiles(t, 'clip.mp4', () => file.promise)

  run.stop()
  file.resolve(new Uint8Array([1]))
  await settle()

  assert.equal(sockets.length, 0)
})

test('a path in a group is uploaded as the image type its extension names, or image/* for any other', async (t) => {
  const address = 'https://example.com/photo.jpg'
  const fake = withFiles(t, { group: ['side.png', 'scan', 'clip.mp4', address] }, bytesOfPath)

  const one = await upload(fake, 0, 0)

  assert.deepEqual(one.command, {
    type: 'setSource',
    id: one.command.id,
    group: [
      { upload: { contentType: 'image/png', bytes: 3 } },
      { upload: { contentType: 'image/*', bytes: 3 } },
      { upload: { contentType: 'image/*', bytes: 3 } },
      { url: address },
    ],
  })
  assert.deepEqual(fake.socket().uploaded, [[10, 20, 30, 10, 20, 30, 10, 20, 30]])
})
