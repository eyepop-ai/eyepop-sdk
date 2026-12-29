import assert from 'node:assert/strict'
import { mock, test } from 'node:test'
import { setImmediate as settle, setTimeout as sleep } from 'node:timers/promises'
import { inspect } from 'node:util'
import { type Client, newClient } from '../src/connect.ts'
import type { Dependencies } from '../src/context.ts'
import { EyePopError } from '../src/error.ts'
import { createEyePop } from '../src/eyepop.ts'
import { runOnce } from '../src/run.ts'
import type { Config } from '../src/types.ts'

const ability = 'eyepop.person:latest'
const photo = new Uint8Array([1, 2, 3])
const env = { EYEPOP_API_KEY: 'key' }
const emptyFrame = { timestamp: 0, source_width: 1280, source_height: 720 }

type Faked = Pick<Dependencies, 'fetch' | 'env'> & Partial<Dependencies>

// The longest first wait is a second, so a shorter timeoutMs gives up without waiting.
function createRun(dependencies: Faked) {
  const faked = { WebSocket, now: () => Date.now(), random: () => 1, timers: globalThis, ...dependencies }
  return createEyePop(faked).run
}

const runWith = (client: Client) => (pop: string, source: Uint8Array, config?: Config) =>
  runOnce(client, pop, source, config)

const noRetry = { timeoutMs: 500 }

type Answer = Response | ((request: Request) => Response | Promise<Response>)

function fakeServer({
  exchange = Response.json({ access_token: 'token', expires_in: 3600 }),
  upload = Response.json({ predictions: [emptyFrame] }),
}: {
  exchange?: Answer
  upload?: Answer
}) {
  const requests: Request[] = []
  const fetch: typeof globalThis.fetch = async function (this: unknown, input, init) {
    if (this !== undefined) throw new TypeError('Illegal invocation')
    const request = new Request(input, init)
    requests.push(request)
    const answer = request.url.includes('/authenticate') ? exchange : upload
    return typeof answer === 'function' ? answer(request) : answer.clone()
  }
  return { fetch, requests }
}

function numberedTokens(expires_in: number) {
  let count = 0
  return () => Response.json({ access_token: `token-${++count}`, expires_in })
}

test('uploads the photo with its Pop', async () => {
  const { fetch, requests } = fakeServer({})

  await createRun({ fetch, env })(ability, photo)

  const [, upload] = requests
  assert.ok(upload)
  assert.equal(`${upload.method} ${upload.url}`, 'POST https://pipeline.eyepop.ai/api/v1/pipeline')
  const form = await upload.formData()
  const pop = { components: [{ type: 'inference', ability }] }
  assert.deepEqual(await new Response(form.get('request')).json(), { pop })
  const image = form.get('image') as File
  assert.equal(image.type, 'image/*')
  assert.deepEqual(await image.bytes(), photo)
})

test('the options of a photo go with its Pop', async () => {
  const { fetch, requests } = fakeServer({})
  const roi = { type: 'rectangle' as const, x: 1, y: 2, width: 3, height: 4 }

  await createRun({ fetch, env })(ability, { file: photo, roi })

  const form = await requests[1]?.formData()
  const pop = { components: [{ type: 'inference', ability }] }
  assert.deepEqual(await new Response(form?.get('request')).json(), { pop, roi })
})

test('takes a Blob and a full Pop as they are', async () => {
  const { fetch, requests } = fakeServer({})
  const pop = { components: [{ type: 'inference' as const, ability, params: { threshold: 0.5 } }] }

  await createRun({ fetch, env })(pop, new Blob([photo]))

  const [, upload] = requests
  assert.ok(upload)
  const form = await upload.formData()
  assert.deepEqual(await new Response(form.get('request')).json(), { pop })
  assert.deepEqual(await new Response(form.get('image')).bytes(), photo)
})

test('exchanges the API key for the token that the upload carries', async () => {
  const { fetch, requests } = fakeServer({})

  await createRun({ fetch, env })(ability, photo)

  const credentials = requests.map(({ headers }) => headers.get('Authorization'))
  assert.deepEqual(credentials, ['Bearer key', 'Bearer token'])
})

function jwtWith(claims: object) {
  return `header.${Buffer.from(JSON.stringify(claims)).toString('base64url')}.signature`
}

async function credentialsSentFor(jwt: string) {
  const { fetch, requests } = fakeServer({})
  await createRun({ fetch, env })(ability, photo, { jwt })
  return requests.map(({ headers }) => headers.get('Authorization'))
}

test("a login's JWT is exchanged, and wins over the API key in the environment", async () => {
  const jwt = jwtWith({ sub: 'user' })

  assert.deepEqual(await credentialsSentFor(jwt), [`Bearer ${jwt}`, 'Bearer token'])
})

test('EYEPOP_JWT wins over EYEPOP_API_KEY', async () => {
  const jwt = jwtWith({ 'https://ident.eyepop.ai/account-uuid': 'account' })
  const { fetch, requests } = fakeServer({})

  await createRun({ fetch, env: { ...env, EYEPOP_JWT: jwt } })(ability, photo)

  assert.deepEqual(
    requests.map(({ headers }) => headers.get('Authorization')),
    [`Bearer ${jwt}`],
  )
})

test('an empty EYEPOP_JWT leaves EYEPOP_API_KEY in use', async () => {
  const { fetch, requests } = fakeServer({})

  await createRun({ fetch, env: { ...env, EYEPOP_JWT: ' ' } })(ability, photo)

  assert.equal(requests[0]?.headers.get('Authorization'), 'Bearer key')
})

test('an empty jwt in the config leaves its apiKey in use', async () => {
  const { fetch, requests } = fakeServer({})

  await createRun({ fetch, env: {} })(ability, photo, { jwt: '', apiKey: 'config-key' })

  assert.equal(requests[0]?.headers.get('Authorization'), 'Bearer config-key')
})

test('a JWT that already names an account is sent as it is', async () => {
  const encodesToDashAndUnderscore = '>>>???>>>???'
  const jwt = jwtWith({ 'https://ident.eyepop.ai/account-uuid': 'account', name: encodesToDashAndUnderscore })

  assert.deepEqual(await credentialsSentFor(jwt), [`Bearer ${jwt}`])
})

test('the exchange names the account to use', async () => {
  const { fetch, requests } = fakeServer({})

  await createRun({ fetch, env })(ability, photo, { accountUuid: 'account' })

  assert.match(requests[0]?.url ?? '', /\?account_uuid=account$/)
})

async function originsCalledWith(variables: Record<string, string>) {
  const { fetch, requests } = fakeServer({})
  await createRun({ fetch, env: { ...env, ...variables } })(ability, photo)
  return requests.map(({ url }) => new URL(url).origin)
}

test('a pipeline on eyepop.xyz exchanges the API key on staging', async () => {
  const staging = 'https://pipeline.staging.eyepop.xyz'

  assert.deepEqual(await originsCalledWith({ EYEPOP_URL: staging }), ['https://compute.staging.eyepop.xyz', staging])
})

test('a pipeline on localhost exchanges the API key on production', async () => {
  const local = 'http://localhost:8080'

  assert.deepEqual(await originsCalledWith({ EYEPOP_URL: local }), ['https://compute.eyepop.ai', local])
})

test('EYEPOP_AUTH_URL overrides where the API key is exchanged', async () => {
  const auth = 'https://auth.example.com'

  assert.deepEqual(await originsCalledWith({ EYEPOP_AUTH_URL: auth }), [auth, 'https://pipeline.eyepop.ai'])
})

test('a pipelineUrl in the config wins over EYEPOP_URL', async () => {
  const { fetch, requests } = fakeServer({})
  const run = createRun({ fetch, env: { ...env, EYEPOP_URL: 'http://localhost:8080' } })

  await run(ability, photo, { pipelineUrl: 'https://pipeline.example.com' })

  assert.equal(requests[1]?.url, 'https://pipeline.example.com/api/v1/pipeline')
})

test('objects is an empty list when the server leaves it out', async () => {
  const { fetch } = fakeServer({})

  const { predictions } = await createRun({ fetch, env })(ability, photo)

  assert.deepEqual(predictions, [{ ...emptyFrame, objects: [] }])
})

test('computeUnits is 0 when the server leaves it out', async () => {
  const { fetch } = fakeServer({})

  assert.equal((await createRun({ fetch, env })(ability, photo)).computeUnits, 0)
})

test('gives back every prediction and the compute units', async () => {
  const person = { ...emptyFrame, objects: [{ classLabel: 'person' }] }
  const selected = { ...emptyFrame, selected: true, objects: [{ classLabel: 'face' }] }
  const predictions = [person, selected]
  const { fetch } = fakeServer({ upload: Response.json({ predictions, milliComputeUnits: 1250 }) })

  assert.deepEqual(await createRun({ fetch, env })(ability, photo), { source: photo, predictions, computeUnits: 1.25 })
})

test("a refused Pop throws the server's code and message", async () => {
  const refusal = { error: 'ability_unavailable', message: 'ability a.b:c is unavailable to this caller' }
  const { fetch } = fakeServer({ upload: Response.json(refusal, { status: 422 }) })

  await assert.rejects(createRun({ fetch, env })(ability, photo), {
    code: refusal.error,
    message: refusal.message,
  })
})

test("the server's message wins over the SDK's own wording for a code", async () => {
  const refusal = { error: 'too_large', message: 'the request is over image-max-bytes' }
  const { fetch } = fakeServer({ upload: Response.json(refusal, { status: 413 }) })

  await assert.rejects(createRun({ fetch, env })(ability, photo), { code: 'too_large', message: refusal.message })
})

test('no API key and no JWT throws missing_api_key', async () => {
  const { fetch } = fakeServer({})

  await assert.rejects(createRun({ fetch, env: {} })(ability, photo), { code: 'missing_api_key' })
})

test('a pipeline address that is not a URL throws invalid_request', async () => {
  const { fetch } = fakeServer({})

  await assert.rejects(createRun({ fetch, env: { ...env, EYEPOP_URL: 'pipeline.eyepop.ai' } })(ability, photo), {
    code: 'invalid_request',
  })
})

test('a pipeline address with a port and no scheme throws invalid_request', async () => {
  const { fetch } = fakeServer({})

  await assert.rejects(createRun({ fetch, env: { ...env, EYEPOP_URL: 'localhost:8080' } })(ability, photo), {
    code: 'invalid_request',
  })
})

test('a rejected pipelineUrl does not repeat its password in the error', async () => {
  const { fetch } = fakeServer({})
  const run = createRun({ fetch, env })
  const pipelineUrl = 'ftp://user:hunter2@example.com'

  const failure = await run(ability, photo, { pipelineUrl }).catch((error: unknown) => error)

  assert.ok(failure instanceof EyePopError)
  assert.doesNotMatch(failure.message, /hunter2/)
})

test('an authUrl that is not http or https throws invalid_request', async () => {
  const { fetch } = fakeServer({})
  const run = createRun({ fetch, env })
  const authUrl = 'ftp://auth.example.com'

  await assert.rejects(run(ability, photo, { authUrl }), { code: 'invalid_request' })
})

test('a list with a pipeline address that is not a URL fails as a whole', async () => {
  const { fetch } = fakeServer({})

  await assert.rejects(
    createRun({ fetch, env: { ...env, EYEPOP_URL: 'pipeline.eyepop.ai' } })(ability, [photo, photo]),
    {
      code: 'invalid_request',
    },
  )
})

test('a refused API key throws unauthorized', async () => {
  const error = { code: 'AUTH_001', message: 'Authentication failed' }
  const { fetch } = fakeServer({ exchange: Response.json({ error }, { status: 401 }) })

  await assert.rejects(createRun({ fetch, env })(ability, photo), {
    code: 'unauthorized',
    cause: error.message,
  })
})

test("the compute API's rate limit is tried again", async () => {
  let exchanges = 0
  const rateLimited = Response.json({ error: 'rate limit exceeded', message: 'too many requests' }, { status: 429 })
  const exchange = () => (++exchanges === 1 ? rateLimited : Response.json({ access_token: 'token', expires_in: 3600 }))
  const { fetch } = fakeServer({ exchange })

  await createRun({ fetch, env, random: () => 0 })(ability, photo)

  assert.equal(exchanges, 2)
})

test('a plain text refusal from the pipeline API still has a code', async () => {
  const { fetch } = fakeServer({ upload: new Response('no access', { status: 403 }) })

  await assert.rejects(createRun({ fetch, env })(ability, photo), { code: 'forbidden', cause: 'no access' })
})

test('an answer without predictions or without a token throws unexpected_answer', async () => {
  for (const server of [
    { upload: Response.json({}) },
    { upload: Response.json(null) },
    { exchange: Response.json({}) },
  ]) {
    const { fetch } = fakeServer(server)
    await assert.rejects(createRun({ fetch, env })(ability, photo), { code: 'unexpected_answer' })
  }
})

test('a photo answer whose predictions are not a list throws unexpected_answer', async () => {
  const { fetch } = fakeServer({ upload: Response.json({ predictions: {} }) })

  await assert.rejects(createRun({ fetch, env })(ability, photo), { code: 'unexpected_answer' })
})

test('a connection lost during an answer or a refusal throws connection_failed', async () => {
  for (const status of [200, 503]) {
    const lost = new ReadableStream({ start: (stream) => stream.error(new TypeError('terminated')) })
    const { fetch } = fakeServer({ upload: () => new Response(lost, { status }) })
    await assert.rejects(createRun({ fetch, env })(ability, photo, noRetry), { code: 'connection_failed' })
  }
})

test('a network failure throws connection_failed and keeps its cause', async () => {
  const cause = new TypeError('fetch failed')
  const fetch = () => Promise.reject(cause)

  await assert.rejects(createRun({ fetch, env })(ability, photo, noRetry), { code: 'connection_failed', cause })
})

test('an API key that cannot be sent as a header fails at once as unauthorized', async () => {
  const { fetch, requests } = fakeServer({})
  const run = createRun({ fetch, env: { EYEPOP_API_KEY: 'secret\nkey' } })

  await assert.rejects(run(ability, photo), { code: 'unauthorized' })
  assert.equal(requests.length, 0)
})

test('an error never shows an API key that cannot be sent as a header', async () => {
  const run = createRun({ fetch: fakeServer({}).fetch, env: { EYEPOP_API_KEY: 'secret\nkey' } })

  await assert.rejects(run(ability, photo), (error) => !inspect(error).includes('secret'))
})

function exchangesIn(requests: Request[]) {
  return requests.filter(({ url }) => url.includes('/authenticate')).length
}

test('photos sent together share one exchange', async () => {
  const { fetch, requests } = fakeServer({})
  const run = createRun({ fetch, env })

  await Promise.all([run(ability, photo), run(ability, photo)])
  await run(ability, photo)

  assert.equal(exchangesIn(requests), 1)
})

test('a run then a connect with the same key exchange once', async () => {
  const { fetch, requests } = fakeServer({})
  const dependencies = { fetch, env, WebSocket, now: () => Date.now(), random: () => 1, timers: globalThis }
  const eyepop = createEyePop(dependencies)

  await eyepop.run(ability, photo)
  await eyepop.connect(ability).run(photo)

  assert.equal(exchangesIn(requests), 1)
})

test('the store keeps nothing for a JWT that names an account', async () => {
  const { fetch } = fakeServer({})
  const dependencies = { fetch, env, WebSocket, now: () => Date.now(), random: () => 1, timers: globalThis }
  const client = newClient(dependencies)
  const jwt = jwtWith({ 'https://ident.eyepop.ai/account-uuid': 'account' })

  await runWith(client)(ability, photo, { jwt })

  assert.equal(client.tokens.state.exchanges.size, 0)
})

test('the store drops a token that is due for renewal', async () => {
  const { fetch } = fakeServer({})
  let time = 0
  const dependencies = { fetch, env, WebSocket, now: () => time, random: () => 1, timers: globalThis }
  const client = newClient(dependencies)
  const run = runWith(client)
  await run(ability, photo)

  time = 3600_000
  await run(ability, photo, { apiKey: 'other' })

  assert.equal(client.tokens.state.exchanges.size, 1)
})

test('a JWT that names an account also drops tokens due for renewal', async () => {
  const { fetch } = fakeServer({})
  let time = 0
  const dependencies = { fetch, env, WebSocket, now: () => time, random: () => 1, timers: globalThis }
  const client = newClient(dependencies)
  const run = runWith(client)
  await run(ability, photo)

  time = 3600_000
  await run(ability, photo, { jwt: jwtWith({ 'https://ident.eyepop.ai/account-uuid': 'account' }) })

  assert.equal(client.tokens.state.exchanges.size, 0)
})

test('another API key, account or auth URL never gets the token of the first', async () => {
  const { fetch, requests } = fakeServer({})
  const run = createRun({ fetch, env })

  for (const other of [{ apiKey: 'other' }, { accountUuid: 'other' }, { authUrl: 'https://other.example.com' }]) {
    await run(ability, photo)
    await run(ability, photo, other)
  }

  assert.equal(exchangesIn(requests), 4)
})

test('a setting that does not change the token keeps it', async () => {
  const { fetch, requests } = fakeServer({})
  const run = createRun({ fetch, env })

  await run(ability, photo)
  await run(ability, photo, { timeoutMs: 1000 })

  assert.equal(exchangesIn(requests), 1)
})

async function slowToken({ signal }: Request) {
  await sleep(100)
  signal.throwIfAborted()
  return Response.json({ access_token: 'token', expires_in: 3600 })
}

test('an exchange or an upload that takes longer than timeoutMs throws timed_out', async () => {
  for (const server of [{ exchange: slowToken }, { upload: slowToken }]) {
    const { fetch } = fakeServer(server)
    await assert.rejects(createRun({ fetch, env })(ability, photo, { timeoutMs: 20 }), { code: 'timed_out' })
  }
})

test('a short timeoutMs never ends the exchange that another photo waits for', async () => {
  const { fetch, requests } = fakeServer({ exchange: slowToken })
  const run = createRun({ fetch, env })

  const [impatient, patient] = await Promise.allSettled([run(ability, photo, { timeoutMs: 20 }), run(ability, photo)])

  assert.deepEqual([impatient.status, patient.status], ['rejected', 'fulfilled'])
  assert.equal(exchangesIn(requests), 1)
})

test('the next run does not wait for an exchange that timed out', { timeout: 1000 }, async () => {
  const answers = [new Promise<Response>(() => {}), slowToken]
  const { fetch } = fakeServer({
    exchange: (request) => {
      const answer = answers.shift()
      return typeof answer === 'function' ? answer(request) : (answer ?? Response.error())
    },
  })
  const run = createRun({ fetch, env })

  await assert.rejects(run(ability, photo, { timeoutMs: 20 }), { code: 'timed_out' })
  await run(ability, photo)
})

test('photos sent together share the renewal of a token about to expire', async () => {
  const { fetch, requests } = fakeServer({ exchange: numberedTokens(30) })
  const run = createRun({ fetch, env })
  await run(ability, photo)
  requests.length = 0

  await Promise.all([run(ability, photo), run(ability, photo), run(ability, photo)])

  assert.equal(exchangesIn(requests), 1)
})

test('a failed exchange is tried again on the next run', async () => {
  const { fetch, requests } = fakeServer({ exchange: new Response('', { status: 503 }) })
  const run = createRun({ fetch, env })

  await assert.rejects(run(ability, photo, noRetry), { code: 'overloaded' })
  await assert.rejects(run(ability, photo, noRetry), { code: 'overloaded' })

  assert.equal(exchangesIn(requests), 2)
})

test('photos sent together share the renewal of a refused token', async () => {
  const { fetch, requests } = fakeServer({
    exchange: numberedTokens(3600),
    upload: ({ headers }) =>
      headers.get('Authorization') === 'Bearer token-1'
        ? new Response('expired', { status: 401 })
        : Response.json({ predictions: [emptyFrame] }),
  })
  const run = createRun({ fetch, env })

  await Promise.all([run(ability, photo), run(ability, photo), run(ability, photo)])

  assert.equal(exchangesIn(requests), 2)
})

test('a photo refused with a new token is not sent a third time', async () => {
  const { fetch, requests } = fakeServer({
    exchange: numberedTokens(3600),
    upload: new Response('expired', { status: 401 }),
  })

  await assert.rejects(createRun({ fetch, env })(ability, photo), { code: 'unauthorized' })

  assert.equal(requests.length - exchangesIn(requests), 2)
})

test('a refused JWT that names an account is sent once', async () => {
  const { fetch, requests } = fakeServer({ upload: new Response('expired', { status: 401 }) })
  const jwt = jwtWith({ 'https://ident.eyepop.ai/account-uuid': 'account' })

  await assert.rejects(createRun({ fetch, env })(ability, photo, { jwt }), { code: 'unauthorized' })

  assert.equal(requests.length, 1)
})

const busy = () => new Response('busy', { status: 503 })

async function passTime(milliseconds: number) {
  await settle()
  for (let passed = 0; passed < milliseconds; passed += 100) {
    mock.timers.tick(100)
    await settle()
  }
}

/** A photo on fake time, and the seconds at which it was sent. */
function sendOnFakeTime(upload: (attempt: number) => Response, config = {}) {
  mock.timers.enable({ apis: ['setTimeout', 'Date'] })
  const sentAt: number[] = []
  const { fetch } = fakeServer({
    upload: () => {
      sentAt.push(Date.now() / 1000)
      return upload(sentAt.length)
    },
  })
  const run = createRun({ fetch, env, random: () => 0.5 })(ability, photo, config)
  run.on('error', () => {})
  return { run, sentAt }
}

test.afterEach(() => {
  mock.timers.reset()
})

test('a busy photo is sent again after random waits that double up to 30 seconds', async () => {
  const { run, sentAt } = sendOnFakeTime((attempt) =>
    attempt < 9 ? busy() : Response.json({ predictions: [emptyFrame] }),
  )

  await passTime(61_000)
  await run

  assert.deepEqual(sentAt, [0, 0.5, 1.5, 3.5, 7.5, 15.5, 30.5, 45.5, 60.5])
})

test('a busy photo gives a retrying status with the error and the wait before each try', async () => {
  const { run } = sendOnFakeTime((attempt) => (attempt < 3 ? busy() : Response.json({ predictions: [emptyFrame] })))
  const statuses: unknown[] = []
  run.on('status', ({ state, error, retryInMs }) => statuses.push([state, error?.code, retryInMs]))

  await passTime(2000)
  await run

  assert.deepEqual(statuses, [
    ['retrying', 'overloaded', 500],
    ['retrying', 'overloaded', 1000],
  ])
})

test('a photo is never sent again sooner than Retry-After', async () => {
  const { sentAt } = sendOnFakeTime(() => new Response('busy', { status: 503, headers: { 'Retry-After': '5' } }), {
    timeoutMs: 12_000,
  })

  await passTime(12_000)

  assert.deepEqual(sentAt, [0, 5, 10])
})

test('a photo gets the last error once the next wait would pass timeoutMs', async () => {
  const { run, sentAt } = sendOnFakeTime(busy, { timeoutMs: 3000 })
  const refused = assert.rejects(run, { code: 'overloaded', cause: 'busy' })

  await passTime(3000)

  await refused
  assert.deepEqual(sentAt, [0, 0.5, 1.5])
})

test('a stopped photo is not sent again', async () => {
  const { run, sentAt } = sendOnFakeTime(busy)
  await settle()

  run.stop()
  await passTime(2000)

  assert.deepEqual(sentAt, [0])
})

test('a photo stopped and never awaited leaves no unhandled rejection', async (t) => {
  const unhandled = mock.fn()
  process.on('unhandledRejection', unhandled)
  t.after(() => process.off('unhandledRejection', unhandled))
  const { fetch } = fakeServer({})

  createRun({ fetch, env })(ability, photo).stop()
  await sleep(10)

  assert.equal(unhandled.mock.callCount(), 0)
})

test('a photo stopped from its result listener still ends with eos', async () => {
  const { fetch } = fakeServer({})
  const endReasons: string[] = []
  const run = createRun({ fetch, env })(ability, photo)
  run.on('result', () => run.stop()).on('end', (end) => endReasons.push(end.reason))

  await run
  await sleep(10)

  assert.deepEqual(endReasons, ['eos'])
})

test('a busy token exchange is tried again', async () => {
  const answers = [busy(), Response.json({ access_token: 'token', expires_in: 3600 })]
  const { fetch, requests } = fakeServer({ exchange: () => answers.shift() ?? Response.error() })

  await createRun({ fetch, env, random: () => 0 })(ability, photo)

  assert.equal(exchangesIn(requests), 2)
})

async function timesSent(refusal: () => Response) {
  let sent = 0
  const answer = () => (++sent === 1 ? refusal() : Response.json({ predictions: [emptyFrame] }))
  const { fetch } = fakeServer({ upload: answer })
  await createRun({ fetch, env, random: () => 0 })(ability, photo).catch(() => {})
  return sent
}

function refusalWith(status: number, error: string) {
  return () => Response.json({ error }, { status })
}

test('a photo is sent again only after a failure at EyePop, too many requests or a lost connection', async () => {
  const temporary = [
    refusalWith(500, 'overloaded'),
    refusalWith(500, 'shutting_down'),
    refusalWith(500, 'pipeline_start_failed'),
    refusalWith(500, 'internal_error'),
    () => new Response('slow down', { status: 429 }),
    ...[502, 503, 504].map((status) => () => new Response('gateway', { status })),
    () => {
      throw new TypeError('fetch failed')
    },
  ]
  const lasting = [
    refusalWith(422, 'invalid_pop'),
    refusalWith(413, 'too_large'),
    refusalWith(413, 'Request too large'),
    () => new Response('not found', { status: 404 }),
  ]

  assert.deepEqual(await Promise.all(temporary.map(timesSent)), [2, 2, 2, 2, 2, 2, 2, 2, 2])
  assert.deepEqual(await Promise.all(lasting.map(timesSent)), [1, 1, 1, 1])
})
