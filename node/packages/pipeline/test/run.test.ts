import assert from 'node:assert/strict'
import { test } from 'node:test'
import { createRun } from '../src/run.ts'

const ability = 'eyepop.person:latest'
const photo = new Uint8Array([1, 2, 3])
const env = { EYEPOP_API_KEY: 'key' }

function fakeServer(photoAnswer: Response) {
  const requests: Request[] = []
  const fetch: typeof globalThis.fetch = async (input, init) => {
    const request = new Request(input, init)
    requests.push(request)
    return request.url.includes('/authenticate') ? Response.json({ access_token: 'token' }) : photoAnswer
  }
  return { fetch, requests }
}

test('sends the photo and its Pop with the token from signing in', async () => {
  const { fetch, requests } = fakeServer(Response.json({ predictions: [{}] }))

  await createRun({ fetch, env })(ability, photo)

  const [signIn, upload] = requests
  assert.ok(signIn && upload)
  assert.equal(signIn.headers.get('Authorization'), 'Bearer key')
  assert.equal(upload.headers.get('Authorization'), 'Bearer token')

  const form = await upload.formData()
  const pop = { components: [{ type: 'inference', ability }] }
  assert.deepEqual(await new Response(form.get('request')).json(), { pop })
  assert.deepEqual(await new Response(form.get('image')).bytes(), photo)
})

test('objects is an empty list when the server leaves it out', async () => {
  const { fetch } = fakeServer(Response.json({ predictions: [{}] }))

  const { objects } = await createRun({ fetch, env })(ability, photo)

  assert.deepEqual(objects, [])
})

test("a refused photo throws the server's code and message", async () => {
  const refusal = { error: 'ability_unavailable', message: 'no such ability' }
  const { fetch } = fakeServer(Response.json(refusal, { status: 422 }))

  await assert.rejects(createRun({ fetch, env })(ability, photo), { code: refusal.error, message: refusal.message })
})
