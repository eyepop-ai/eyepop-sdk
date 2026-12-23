import assert from 'node:assert/strict'
import { createServer } from 'node:http'
import type { AddressInfo } from 'node:net'
import { after, before, beforeEach, test } from 'node:test'
import { eyepop } from '../dist/index.js'

const photo = new Uint8Array([1, 2, 3])

let signIns = 0
let received: FormData
let answer = { status: 200, body: {} }

const server = createServer(async (request, response) => {
  if (request.url?.startsWith('/v1/auth/authenticate')) {
    signIns++
    if (request.headers.authorization === 'Bearer wrong') {
      response.writeHead(401).end(JSON.stringify({ error: { message: 'Authentication failed' } }))
      return
    }
    response.end(JSON.stringify({ access_token: 'token', expires_in: 3600 }))
    return
  }
  const body = await new Response(request as unknown as ReadableStream).arrayBuffer()
  received = await new Response(body, { headers: { 'Content-Type': request.headers['content-type'] ?? '' } }).formData()
  response.writeHead(answer.status).end(JSON.stringify(answer.body))
})

before(async () => {
  await new Promise<void>((listening) => server.listen(0, '127.0.0.1', listening))
  const url = `http://127.0.0.1:${(server.address() as AddressInfo).port}`
  process.env.EYEPOP_URL = url
  process.env.EYEPOP_AUTH_URL = url
})
after(() => server.close())
beforeEach(() => {
  signIns = 0
  answer = { status: 200, body: { predictions: [{ source_width: 640 }] } }
})

test('bytes go up as an image, with the ability as a Pop', async () => {
  await eyepop.run('eyepop.person:latest', photo, { apiKey: 'upload' })

  const image = received.get('image') as File
  assert.equal(image.type, 'image/*')
  assert.deepEqual(new Uint8Array(await image.arrayBuffer()), photo)
  assert.deepEqual(JSON.parse(await (received.get('request') as File).text()), {
    pop: { components: [{ type: 'inference', ability: 'eyepop.person:latest' }] },
  })
})

test('objects is an empty list when nothing is found', async () => {
  const { objects } = await eyepop.run('eyepop.person:latest', photo, { apiKey: 'empty' })

  assert.deepEqual(objects, [])
})

test("a refused photo throws the server's code and message", async () => {
  answer = { status: 422, body: { error: 'ability_unavailable', message: 'no such ability' } }

  await assert.rejects(eyepop.run('eyepop.nope:latest', photo, { apiKey: 'refused' }), {
    name: 'EyePopError',
    code: 'ability_unavailable',
    message: 'no such ability',
  })
})

test('a wrong key throws the reason the server gives', async () => {
  await assert.rejects(eyepop.run('eyepop.person:latest', photo, { apiKey: 'wrong' }), {
    code: 'sign_in_failed',
    message: 'Authentication failed',
  })
})

test('a second photo uses the same sign-in', async () => {
  await eyepop.run('eyepop.person:latest', photo, { apiKey: 'twice' })
  await eyepop.run('eyepop.person:latest', photo, { apiKey: 'twice' })

  assert.equal(signIns, 1)
})
