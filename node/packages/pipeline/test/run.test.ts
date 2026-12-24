import assert from 'node:assert/strict'
import { test } from 'node:test'
import { setTimeout as sleep } from 'node:timers/promises'
import { inspect } from 'node:util'
import type { Dependencies } from '../src/context.ts'
import type { EyePopError } from '../src/error.ts'
import { createRun as createRunWith } from '../src/run.ts'

const ability = 'eyepop.person:latest'
const photo = new Uint8Array([1, 2, 3])
const env = { EYEPOP_API_KEY: 'key' }
const emptyFrame = { timestamp: 0, source_width: 1280, source_height: 720 }

function createRun(dependencies: Omit<Dependencies, 'WebSocket'>) {
  return createRunWith({ WebSocket, ...dependencies })
}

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

test("internal wording becomes a plain message, with the server's words as the cause", async () => {
  const refusal = { error: 'too_large', message: 'the request is over image-max-bytes' }
  const { fetch } = fakeServer({ upload: Response.json(refusal, { status: 413 }) })

  await assert.rejects(createRun({ fetch, env })(ability, photo), (error: EyePopError) => {
    assert.deepEqual([error.code, error.cause], ['too_large', refusal.message])
    assert.ok(!error.message.includes('image-max-bytes'))
    return true
  })
})

test('no API key and no JWT throws missing_api_key', async () => {
  const { fetch } = fakeServer({})

  await assert.rejects(createRun({ fetch, env: {} })(ability, photo), { code: 'missing_api_key' })
})

test('a refused API key throws unauthorized', async () => {
  const error = { code: 'AUTH_001', message: 'Authentication failed' }
  const { fetch } = fakeServer({ exchange: Response.json({ error }, { status: 401 }) })

  await assert.rejects(createRun({ fetch, env })(ability, photo), {
    code: 'unauthorized',
    cause: error.message,
  })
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

test('a connection lost during an answer or a refusal throws connection_failed', async () => {
  for (const status of [200, 503]) {
    const lost = new ReadableStream({ start: (stream) => stream.error(new TypeError('terminated')) })
    const { fetch } = fakeServer({ upload: () => new Response(lost, { status }) })
    await assert.rejects(createRun({ fetch, env })(ability, photo), { code: 'connection_failed' })
  }
})

test('a network failure throws connection_failed and keeps its cause', async () => {
  const cause = new TypeError('fetch failed')
  const fetch = () => Promise.reject(cause)

  await assert.rejects(createRun({ fetch, env })(ability, photo), { code: 'connection_failed', cause })
})

test('an error never shows an API key that has a line break in it', async () => {
  const run = createRun({ fetch, env: { EYEPOP_API_KEY: 'secret\nkey' } })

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

test('another API key, account or auth URL never gets the token of the first', async () => {
  const { fetch, requests } = fakeServer({})
  const run = createRun({ fetch, env })

  for (const other of [{ apiKey: 'other' }, { accountUuid: 'other' }, { authUrl: 'https://other.example.com' }]) {
    await run(ability, photo)
    await run(ability, photo, other)
  }

  assert.equal(exchangesIn(requests), 6)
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

  await assert.rejects(run(ability, photo), { code: 'overloaded' })
  await assert.rejects(run(ability, photo), { code: 'overloaded' })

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
  const { fetch, requests } = fakeServer({ upload: new Response('expired', { status: 401 }) })

  await assert.rejects(createRun({ fetch, env })(ability, photo), { code: 'unauthorized' })

  assert.equal(requests.length - exchangesIn(requests), 2)
})
