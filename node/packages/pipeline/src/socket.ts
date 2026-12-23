import type { ComputeApi } from './clients/compute-api.ts'
import { within } from './clients/http.ts'
import { heartbeatMs, paths } from './constants.ts'
import type { Context } from './context.ts'
import { EyePopError } from './error.ts'
import type { Command, Message, Pop } from './protocol.ts'

export type Socket = Awaited<ReturnType<typeof openSocket>>
export type Connection = ReturnType<typeof createConnection>

export function createConnection(context: Context, computeApi: ComputeApi, pop: Pop) {
  let current: Promise<Socket> | undefined
  let expiredToken: string | undefined
  let sources = 0

  async function open(): Promise<Socket> {
    const token = await computeApi.token(context, expiredToken)
    if (token === expiredToken) throw new EyePopError('unauthorized')

    const socket = await openSocket(context, token)
    socket.closed.then((reason) => {
      if (reason === 'credential_expired') expiredToken = token
    })
    try {
      await within(
        context.timeoutMs,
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
    timeoutMs: context.timeoutMs,
    socket,
    newSourceId: () => `source-${++sources}`,
    close: () => {
      current?.then(({ close }) => close()).catch(() => {})
    },
  }
}

async function openSocket({ WebSocket, pipelineUrl, timeoutMs }: Context, token: string) {
  const webSocket = new WebSocket(socketUrl(pipelineUrl), ['eyepop.v1', `eyepop.bearer.${token}`])
  const listeners = new Map<string, (message: Message) => void>()
  const opened = Promise.withResolvers<void>()
  const closed = Promise.withResolvers<string>()
  let heard = true
  let heartbeat: ReturnType<typeof setInterval> | undefined

  webSocket.addEventListener('open', () => opened.resolve())
  webSocket.addEventListener('close', ({ reason }) => close(reason))
  webSocket.addEventListener('message', ({ data }) => {
    heard = true
    const message: Message = JSON.parse(data)
    if ('id' in message && message.id) listeners.get(message.id)?.(message)
  })

  function close(reason = '') {
    clearInterval(heartbeat)
    closed.resolve(reason)
    webSocket.close()
  }

  function send(command: Command) {
    webSocket.send(JSON.stringify(command))
  }

  function ask(command: Command, isLast: (message: Message) => boolean): Promise<void> {
    const answered = new Promise<void>((resolve, reject) => {
      closed.promise.then((reason) => reject(new EyePopError('connection_failed', reason)))
      listeners.set(command.id, (message) => {
        const failure = failureIn(message)
        if (failure) reject(failure)
        else if (isLast(message)) resolve()
      })
      send(command)
    })
    return answered.finally(() => listeners.delete(command.id))
  }

  // A connection can die without a close event, as when the wifi drops.
  function closeWhenSilent() {
    if (!heard) return close('no answer to a ping')
    heard = false
    send({ type: 'ping', id: 'ping' })
  }

  const refused = closed.promise.then((reason) => Promise.reject(new EyePopError('connection_failed', reason)))
  try {
    await within(timeoutMs, Promise.race([opened.promise, refused]))
  } catch (error) {
    close()
    throw error
  }
  heartbeat = setInterval(closeWhenSilent, heartbeatMs)
  return { ask, send, close: () => close(), closed: closed.promise }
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
