import type { TokenStore } from './clients/compute-api.ts'
import { heartbeatMs, paths } from './constants.ts'
import type { Context } from './context.ts'
import { EyePopError } from './error.ts'
import { within } from './http.ts'
import type { Command, Message, Pop } from './protocol.generated.ts'

export interface Socket {
  ask(command: Command, isLast: (message: Message) => boolean, media?: Blob): Promise<void>
  send(command: Command): void
  sendChunk(bytes: Blob): void
  close(): void
  closed: Promise<string>
}

export interface Connection {
  context: Context
  socket(): Promise<Socket>
  close(): void
}

export function createConnection(context: Context, tokens: TokenStore, pop: Pop): Connection {
  let current: Promise<Socket> | undefined
  let expiredToken: string | undefined

  async function open(): Promise<Socket> {
    const token = await tokens.token(context, expiredToken)
    if (token === expiredToken) throw new EyePopError('unauthorized')

    const socket = await openSocket(context, token)
    socket.closed.then((reason) => {
      if (reason === 'credential_expired') expiredToken = token
    })
    try {
      await within(
        context.requestTimeoutMs,
        socket.ask({ type: 'setPop', id: 'pop', pop }, ({ type }) => type === 'result'),
      )
    } catch (error) {
      socket.close()
      throw error
    }
    return socket
  }

  function socket(): Promise<Socket> {
    if (current) return current
    const opening = open()
    const forget = () => {
      if (current === opening) current = undefined
    }
    opening.then(({ closed }) => closed.then(forget), forget)
    current = opening
    return opening
  }

  return {
    context,
    socket,
    close: () => {
      current?.then(({ close }) => close()).catch(() => {})
    },
  }
}

async function openSocket({ WebSocket, pipelineUrl, requestTimeoutMs }: Context, token: string): Promise<Socket> {
  const webSocket = new WebSocket(socketUrl(pipelineUrl), ['eyepop.v1', `eyepop.bearer.${token}`])
  const pending = new Map<string, { receive: (message: Message) => void; fail: (error: EyePopError) => void }>()
  let failedWith: EyePopError | undefined
  const opened = Promise.withResolvers<void>()
  const closed = Promise.withResolvers<string>()
  let heard = true
  let unsentBefore = 0
  let heartbeat: ReturnType<typeof setInterval> | undefined

  webSocket.addEventListener('open', () => opened.resolve())
  webSocket.addEventListener('close', ({ reason }) => close(reason))
  webSocket.addEventListener('message', ({ data }) => {
    heard = true
    closeOnThrow(() => handle(data))
  })

  function closeOnThrow(work: () => void) {
    try {
      work()
    } catch (thrown) {
      close('', new EyePopError('unexpected_answer', thrown))
    }
  }

  function handle(data: string) {
    const message = parsed(data)
    if (!message) return close('', new EyePopError('unexpected_answer'))
    if ('id' in message && message.id) return pending.get(message.id)?.receive(message)
    if (message.type === 'error') close(message.error, failureIn(message))
  }

  function close(reason = '', error = new EyePopError('connection_failed', reason)) {
    clearInterval(heartbeat)
    failedWith ??= error
    for (const { fail } of pending.values()) fail(failedWith)
    closed.resolve(reason)
    webSocket.close()
  }

  function send(command: Command, media?: Blob) {
    webSocket.send(media ? withMedia(command, media) : JSON.stringify(command))
  }

  function sendChunk(bytes: Blob) {
    webSocket.send(new Blob([Uint8Array.of(chunkOfUpload), bytes]))
  }

  function ask(command: Command, isLast: (message: Message) => boolean, media?: Blob): Promise<void> {
    const answered = new Promise<void>((resolve, reject) => {
      if (failedWith) return reject(failedWith)
      const receive = (message: Message) => {
        const failure = failureIn(message)
        if (failure) reject(failure)
        else if (isLast(message)) resolve()
      }
      pending.set(command.id, { receive, fail: reject })
      send(command, media)
    })
    return answered.finally(() => pending.delete(command.id))
  }

  function quit() {
    if (!failedWith) send({ type: 'quit', id: 'quit' })
    close()
  }

  // A connection can die without a close event, as when the wifi drops.
  function closeWhenSilent() {
    const unsent = webSocket.bufferedAmount
    const stillSending = unsent < unsentBefore
    unsentBefore = unsent
    if (!heard && !stillSending) return close()
    heard = false
    send({ type: 'ping', id: 'ping' })
  }

  const refused = closed.promise.then(() => Promise.reject(failedWith))
  try {
    await within(requestTimeoutMs, Promise.race([opened.promise, refused]))
  } catch (error) {
    close()
    throw error
  }
  heartbeat = setInterval(closeWhenSilent, heartbeatMs)
  return { ask, send, sendChunk, close: quit, closed: closed.promise }
}

const chunkOfUpload = 1
const combinedUpload = 2

function withMedia(command: Command, media: Blob): Blob {
  const header = new TextEncoder().encode(JSON.stringify(command))
  const prefix = new DataView(new ArrayBuffer(5))
  prefix.setUint8(0, combinedUpload)
  prefix.setUint32(1, header.length)
  return new Blob([prefix.buffer, header, media])
}

function parsed(data: string): Message | undefined {
  try {
    const value = JSON.parse(data)
    return typeof value?.type === 'string' ? value : undefined
  } catch {
    return undefined
  }
}

function failureIn(message: Message): EyePopError | undefined {
  if (message.type === 'error') return new EyePopError(message.error, message.message)
  if (message.type === 'end' && message.reason === 'error') return new EyePopError('source_failed', message.message)
}

function socketUrl(pipelineUrl: string): URL {
  const url = new URL(paths.pipeline, pipelineUrl)
  url.protocol = url.protocol === 'http:' ? 'ws:' : 'wss:'
  return url
}
