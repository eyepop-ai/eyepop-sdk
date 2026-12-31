import { heartbeatMs, paths } from './constants.ts'
import type { Context, Timers } from './context.ts'
import { EyePopError } from './error.ts'
import type { Command, Message } from './protocol.generated.ts'
import { within } from './retry.ts'

interface Asked {
  receive(message: Message): void
  fail(error: EyePopError): void
}

export interface Socket {
  readonly webSocket: WebSocket
  readonly timers: Timers
  readonly closed: PromiseWithResolvers<string>
  readonly state: {
    readonly asked: Map<string, Asked>
    failedWith?: EyePopError
    heard: boolean
    unsentBefore: number
    heartbeat?: ReturnType<typeof setInterval>
  }
}

export async function openSocket(context: Context, token: string): Promise<Socket> {
  const { WebSocket, pipelineUrl, timers } = context
  const pipelineSocketUrl = socketUrl(pipelineUrl)
  const subprotocols = ['eyepop.v1', `eyepop.bearer.${token}`]
  const webSocket = new WebSocket(pipelineSocketUrl, subprotocols)
  const socket: Socket = {
    webSocket,
    timers,
    closed: Promise.withResolvers<string>(),
    state: { asked: new Map(), heard: true, unsentBefore: 0 },
  }
  const opened = Promise.withResolvers<void>()
  socket.webSocket.addEventListener('open', () => opened.resolve())
  socket.webSocket.addEventListener('close', ({ reason }) => end(socket, reason))
  socket.webSocket.addEventListener('message', ({ data }) => {
    socket.state.heard = true
    receive(socket, data)
  })

  const closedBeforeOpen = socket.closed.promise.then(() => Promise.reject(socket.state.failedWith))
  try {
    const openedOrClosed = Promise.race([opened.promise, closedBeforeOpen])
    await within(context, openedOrClosed)
  } catch (error) {
    end(socket)
    throw error
  }
  socket.state.heartbeat = timers.setInterval(() => closeWhenSilent(socket), heartbeatMs)
  return socket
}

export function ask(
  socket: Socket,
  command: Command,
  isLast: (message: Message) => boolean,
  media?: Blob,
): Promise<void> {
  const { asked, failedWith } = socket.state
  const lastAnswer = new Promise<void>((resolve, reject) => {
    if (failedWith) return reject(failedWith)
    const receiveAnswer = (message: Message) => {
      const failure = failureIn(message)
      if (failure && message.type !== 'end') return reject(failure)
      const last = isLast(message)
      if (failure) reject(failure)
      else if (last) resolve()
    }
    asked.set(command.id, { receive: receiveAnswer, fail: reject })
    sendCommand(socket, command, media)
  })
  return lastAnswer.finally(() => asked.delete(command.id))
}

export function sendCommand({ webSocket }: Socket, command: Command, media?: Blob): void {
  const outgoingMessage = media ? withMedia(command, media) : JSON.stringify(command)
  webSocket.send(outgoingMessage)
}

export function sendChunk({ webSocket }: Socket, bytes: Blob): void {
  const chunkMarker = Uint8Array.of(chunkOfUpload)
  const uploadChunkMessage = new Blob([chunkMarker, bytes])
  webSocket.send(uploadChunkMessage)
}

export function quit(socket: Socket): void {
  if (!socket.state.failedWith) sendCommand(socket, { type: 'quit', id: 'quit' })
  end(socket)
}

function receive(socket: Socket, messageText: string): void {
  try {
    const message = parsed(messageText)
    if (!message) {
      const unreadableMessage = new EyePopError('unexpected_answer')
      end(socket, '', unreadableMessage)
    } else if ('id' in message && typeof message.id === 'string') {
      const askedFor = socket.state.asked.get(message.id)
      askedFor?.receive(message)
    } else if (message.type === 'error') {
      const serverError = failureIn(message)
      end(socket, message.error, serverError)
    }
  } catch (thrown) {
    const handlerFailure = new EyePopError('unexpected_answer', undefined, thrown)
    end(socket, '', handlerFailure)
  }
}

function end(socket: Socket, reason = '', error = new EyePopError('connection_failed', reason, reason)): void {
  const { state, timers, closed, webSocket } = socket
  timers.clearInterval(state.heartbeat)
  state.failedWith ??= error
  for (const { fail } of state.asked.values()) fail(state.failedWith)
  closed.resolve(reason)
  webSocket.close()
}

function closeWhenSilent(socket: Socket): void {
  const { state, webSocket } = socket
  const stillSending = webSocket.bufferedAmount < state.unsentBefore
  if (!state.heard && !stillSending) {
    end(socket)
    return
  }
  state.heard = false
  sendCommand(socket, { type: 'ping', id: 'ping' })
  state.unsentBefore = webSocket.bufferedAmount
}

const chunkOfUpload = 1
const combinedUpload = 2

function withMedia(command: Command, media: Blob): Blob {
  const commandJson = JSON.stringify(command)
  const commandHeader = new TextEncoder().encode(commandJson)
  const framePrefixBytes = new ArrayBuffer(5)
  const framePrefix = new DataView(framePrefixBytes)
  framePrefix.setUint8(0, combinedUpload)
  framePrefix.setUint32(1, commandHeader.length)
  return new Blob([framePrefix.buffer, commandHeader, media])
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
  if (message.type === 'error') return new EyePopError(message.error, message.message, message.message)
  if (message.type === 'end' && message.reason === 'error') {
    return new EyePopError('source_failed', message.message, message.message)
  }
}

function socketUrl(pipelineUrl: string): URL {
  const url = new URL(paths.pipeline, pipelineUrl)
  url.protocol = url.protocol === 'http:' ? 'ws:' : 'wss:'
  return url
}
