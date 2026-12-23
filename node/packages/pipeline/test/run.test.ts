import assert from 'node:assert/strict'
import { test } from 'node:test'
import { createContext } from '../src/context.ts'
import { createPipelineApiClient } from '../src/pipeline-api-client.ts'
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

test("a refused photo throws the server's code and message", async () => {
  const refusal = { error: 'ability_unavailable', message: 'no such ability' }
  const { fetch } = fakeServer({ upload: Response.json(refusal, { status: 422 }) })

  await assert.rejects(createRun({ fetch, env })(ability, photo), { code: refusal.error, message: refusal.message })
})

test("a refused API key throws the server's code and message", async () => {
  const error = { code: 'AUTH_001', message: 'Authentication failed' }
  const { fetch } = fakeServer({ exchange: Response.json({ error }, { status: 401 }) })

  await assert.rejects(createRun({ fetch, env })(ability, photo), error)
})

test('a rate limited exchange throws a code, not a sentence', async () => {
  const refusal = { error: 'rate limit exceeded', message: 'too many requests from this IP' }
  const { fetch } = fakeServer({ exchange: Response.json(refusal, { status: 429 }) })

  await assert.rejects(createRun({ fetch, env })(ability, photo), { code: 'http_429', message: refusal.message })
})

test('a network failure throws an EyePopError that keeps its cause', async () => {
  const cause = new TypeError('fetch failed')
  const fetch = () => Promise.reject(cause)

  await assert.rejects(createRun({ fetch, env })(ability, photo), {
    name: 'EyePopError',
    code: 'connection_failed',
    cause,
  })
})

async function exchangesForTwoPhotos(expires_in: number) {
  const { fetch, requests } = fakeServer({ exchange: Response.json({ access_token: 'token', expires_in }) })
  const client = createPipelineApiClient(createContext({}, { fetch, env }))
  await client.uploadPhoto({ components: [] }, photo)
  await client.uploadPhoto({ components: [] }, photo)
  return requests.filter(({ url }) => url.includes('/authenticate')).length
}

test('a client keeps its token while it is valid', async () => {
  assert.equal(await exchangesForTwoPhotos(3600), 1)
})

test('a client renews its token before it expires', async () => {
  assert.equal(await exchangesForTwoPhotos(30), 2)
})
