import assert from 'node:assert/strict'
import { mock, type TestContext, test } from 'node:test'
import { setImmediate as settle, setTimeout as sleep } from 'node:timers/promises'
import { createTokenStore } from '../src/clients/compute-api.ts'
import { createPipelines } from '../src/connect.ts'
import { createContext, type Dependencies } from '../src/context.ts'
import type { Config, Result, Run } from '../src/index.ts'
import { createPhotoSocket } from '../src/photo-socket.ts'
import type { Command, Message } from '../src/protocol.generated.ts'
import { createRun as createRunWith } from '../src/run.ts'
import { createConnection } from '../src/socket.ts'

const ability = 'eyepop.person:latest'
const camera = 'rtsp://front-door'
const photo = new Uint8Array([1])
const person = { classLabel: 'person' }

const createConnect = (dependencies: Dependencies) => createPipelines(dependencies, createTokenStore())
const createRun = (dependencies: Dependencies) => createRunWith(createConnect(dependencies))

class FakeWebSocket extends EventTarget {
  commands: Command[] = []
  uploaded: number[][] = []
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
    if (typeof data === 'string') return this.takes(data)
    void data.bytes().then((bytes) => {
      const mediaAt = 5 + new DataView(bytes.buffer, bytes.byteOffset).getUint32(1)
      assert.equal(bytes[0], 2)
      this.uploaded.push([...bytes.subarray(mediaAt)])
      this.takes(new TextDecoder().decode(bytes.subarray(5, mediaAt)))
    })
  }

  takes(text: string) {
    this.commands.push(JSON.parse(text))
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

const threePhotos = () => [new Uint8Array([1]), new Uint8Array([2]), new Uint8Array([3])] as const

function photoSocket(t: TestContext, server: Server = {}, config: Config = {}) {
  const fake = fakeServer(server)
  const context = createContext(config, { ...fake.dependencies, random: () => 0.01 })
  const tokens = createTokenStore()
  const photos = createPhotoSocket(() => createConnection(context, tokens, { components: [] }))
  t.after(photos.close)
  const tries = { stop: new AbortController().signal, onRetry: () => {} }
  return { ...fake, send: (photo: Uint8Array) => photos.upload(photo, tries) }
}

const labelsOf = async (results: Promise<Result>[]) =>
  (await Promise.all(results)).map(({ predictions }) =>
    predictions.flatMap(({ objects }) => objects.map(({ classLabel }) => classLabel)),
  )

test('photos go on one socket, each once the one before is taken, and each gets its own answer', async (t) => {
  const list = photoSocket(t)
  const [first, second] = threePhotos()
  const results = [list.send(first), list.send(second)]

  const one = await upload(list, 0, 0)
  await settle()
  const sentBeforeTaken = list.socket().sent('setSource').length
  one.takes()
  const two = await upload(list, 0, 1)
  two.takes()
  one.sees('one')
  one.ends()
  two.sees('two')
  two.ends()

  assert.deepEqual(await labelsOf(results), [['one'], ['two']])
  assert.deepEqual(one.command, { type: 'setSource', id: one.command.id, upload: { contentType: 'image/*' } })
  assert.deepEqual([sentBeforeTaken, list.socket().uploaded, list.sockets.length], [1, [[1], [2]], 1])
})

test('a photo refused with queue_full is sent again on the same socket once a photo of its own ends', async (t) => {
  const list = photoSocket(t)
  const [first, second] = threePhotos()
  const results = [list.send(first), list.send(second)]

  const one = await upload(list, 0, 0)
  one.takes()
  ;(await upload(list, 0, 1)).refused('queue_full')
  await settle()
  const sentBeforeAnEnd = list.socket().sent('setSource').length
  one.ends()
  const two = await upload(list, 0, 2)
  two.takes()
  two.ends()

  const [oneResult, twoResult] = await Promise.all(results)
  assert.notStrictEqual(oneResult?.predictions, twoResult?.predictions)
  assert.deepEqual([sentBeforeAnEnd, list.socket().uploaded, list.sockets.length], [2, [[1], [2], [2]], 1])
})

test('a broken socket resends only the photos with no end, without their partial predictions', async (t) => {
  const list = photoSocket(t)
  const [first, second] = threePhotos()
  const results = [list.send(first), list.send(second)]

  const one = await upload(list, 0, 0)
  one.takes()
  one.sees('one')
  one.ends()
  const two = await upload(list, 0, 1)
  two.takes()
  two.sees('partial')
  list.socket().drops()
  await sleep(50)
  const resent = await upload(list, 1, 0)
  resent.takes()
  resent.sees('whole')
  resent.ends()

  assert.deepEqual(await labelsOf(results), [['one'], ['whole']])
  assert.deepEqual(list.socket(1).uploaded, [[2]])
})

test('a retried photo is sent before the photos still waiting', async (t) => {
  const list = photoSocket(t)
  const results = threePhotos().map(list.send)

  ;(await upload(list, 0, 0)).refused('internal_error')
  const two = await upload(list, 0, 1)
  await sleep(50)
  two.takes()
  const next = await upload(list, 0, 2)
  next.takes()
  const last = await upload(list, 0, 3)
  last.takes()
  two.ends()
  next.ends()
  last.ends()

  assert.equal((await Promise.all(results)).length, 3)
  assert.deepEqual(list.socket().uploaded, [[1], [2], [1], [3]])
})

test('a photo not ended within one try of reaching the head of its socket is stopped and sent again', async (t) => {
  const list = photoSocket(t, {}, { timeoutMs: 200 })
  const [first, second] = threePhotos()
  const results = [list.send(first), list.send(second)]
  const one = await upload(list, 0, 0)
  one.takes()
  const two = await upload(list, 0, 1)
  two.takes()

  await sleep(120)
  one.ends()
  await sleep(140)
  const stoppedEarly = list.socket().sent('stopSource').length
  await sleep(120)
  const resent = await upload(list, 0, 2)
  resent.takes()
  resent.ends()

  assert.equal((await Promise.all(results)).length, 2)
  assert.deepEqual(
    [stoppedEarly, list.socket().sent('stopSource'), list.socket().uploaded],
    [0, [{ type: 'stopSource', id: two.command.id }], [[1], [2], [2]]],
  )
})
