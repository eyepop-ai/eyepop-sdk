import assert from 'node:assert/strict'
import { test } from 'node:test'
import { inspect } from 'node:util'
import { createRun } from '../src/run.ts'

const ability = 'eyepop.person:latest'
const photo = new Uint8Array([1, 2, 3])
const env = { EYEPOP_API_KEY: 'key' }
const emptyFrame = { timestamp: 0, source_width: 1280, source_height: 720 }

function fakeServer({
  exchange = Response.json({ access_token: 'token', expires_in: 3600 }),
  upload = Response.json({ predictions: [emptyFrame] }),
}) {
  const requests: Request[] = []
  const fetch: typeof globalThis.fetch = async function (this: unknown, input, init) {
    if (this !== undefined) throw new TypeError('Illegal invocation')
    const request = new Request(input, init)
    requests.push(request)
    return request.url.includes('/authenticate') ? exchange.clone() : upload.clone()
  }
  return { fetch, requests }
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
  assert.deepEqual(await new Response(form.get('image')).bytes(), photo)
})

test('exchanges the API key for the token that the upload carries', async () => {
  const { fetch, requests } = fakeServer({})

  await createRun({ fetch, env })(ability, photo)

  const credentials = requests.map(({ headers }) => headers.get('Authorization'))
  assert.deepEqual(credentials, ['Bearer key', 'Bearer token'])
})

test("a user's JWT wins over the API key in the environment", async () => {
  const { fetch, requests } = fakeServer({})

  await createRun({ fetch, env })(ability, photo, { jwt: 'jwt' })

  assert.equal(requests[0]?.headers.get('Authorization'), 'Bearer jwt')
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

test('objects is an empty list when the server leaves it out', async () => {
  const { fetch } = fakeServer({})

  const { objects } = await createRun({ fetch, env })(ability, photo)

  assert.deepEqual(objects, [])
})

test("a refused Pop throws the server's code and message", async () => {
  const refusal = { error: 'ability_unavailable', message: 'ability a.b:c is unavailable to this caller' }
  const { fetch } = fakeServer({ upload: Response.json(refusal, { status: 422 }) })

  await assert.rejects(createRun({ fetch, env })(ability, photo), { code: refusal.error, message: refusal.message })
})

test("internal wording becomes a plain message, with the server's words as the cause", async () => {
  const refusal = { error: 'too_large', message: 'the request is over image-max-bytes' }
  const { fetch } = fakeServer({ upload: Response.json(refusal, { status: 413 }) })

  await assert.rejects(createRun({ fetch, env })(ability, photo), {
    name: 'EyePopError',
    code: 'too_large',
    message: 'The photo is too large.',
    cause: refusal.message,
  })
})

test('a refused API key throws unauthorized', async () => {
  const error = { code: 'AUTH_001', message: 'Authentication failed' }
  const { fetch } = fakeServer({ exchange: Response.json({ error }, { status: 401 }) })

  await assert.rejects(createRun({ fetch, env })(ability, photo), { code: 'unauthorized', cause: error.message })
})

test('a plain text refusal from the pipeline API still has a code', async () => {
  const { fetch } = fakeServer({ upload: new Response('no access', { status: 403 }) })

  await assert.rejects(createRun({ fetch, env })(ability, photo), { code: 'forbidden', cause: 'no access' })
})

test('an answer without a prediction throws unexpected_answer', async () => {
  const { fetch } = fakeServer({ upload: Response.json({ predictions: [] }) })

  await assert.rejects(createRun({ fetch, env })(ability, photo), { code: 'unexpected_answer' })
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

test('another API key never gets the token of the first', async () => {
  const { fetch, requests } = fakeServer({})
  const run = createRun({ fetch, env })

  await run(ability, photo, { apiKey: 'one' })
  await run(ability, photo, { apiKey: 'two' })

  assert.equal(exchangesIn(requests), 2)
})

test('a token is renewed before it expires', async () => {
  const { fetch, requests } = fakeServer({ exchange: Response.json({ access_token: 'token', expires_in: 30 }) })
  const run = createRun({ fetch, env })

  await run(ability, photo)
  requests.length = 0
  await run(ability, photo)

  assert.equal(exchangesIn(requests), 1)
})

test('a failed exchange is tried again on the next run', async () => {
  const { fetch, requests } = fakeServer({ exchange: new Response('', { status: 503 }) })
  const run = createRun({ fetch, env })

  await assert.rejects(run(ability, photo), { code: 'overloaded' })
  await assert.rejects(run(ability, photo), { code: 'overloaded' })

  assert.equal(exchangesIn(requests), 2)
})

test('a token that the pipeline API refuses is renewed once', async () => {
  const { fetch, requests } = fakeServer({ upload: new Response('expired', { status: 401 }) })

  await assert.rejects(createRun({ fetch, env })(ability, photo), { code: 'unauthorized' })

  assert.deepEqual([requests.length, exchangesIn(requests)], [4, 2])
})
