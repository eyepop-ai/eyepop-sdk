import type { Context } from './context.ts'
import { EyePopError } from './error.ts'
import { ask, type PipelineSocket, sendCommand } from './pipeline-socket.ts'
import type { Message, SetSource } from './protocol.generated.ts'
import { within } from './retry.ts'
import { advanceUpload, newUploader, type UploadEvent } from './upload.ts'

export interface SourcePlay {
  readonly kind: 'photo' | 'media'
  readonly socket: PipelineSocket
  readonly setSource: SetSource
  readonly file?: Blob | undefined
  readonly onMessage: (message: Message) => void
}

export async function playSource(
  play: SourcePlay,
  context: Context,
  stop: AbortSignal,
): Promise<{ ended: Promise<void> }> {
  const { kind, socket, setSource, file, onMessage } = play
  stop.throwIfAborted()
  const sourceOver = new AbortController()
  const answered = Promise.withResolvers<void>()
  const started = Promise.withResolvers<void>()
  const uploaded = Promise.withResolvers<void>()
  const sentInChunks = kind === 'media' && file !== undefined
  const uploader = sentInChunks ? newUploader(socket, setSource.id, file, uploaded.resolve) : undefined
  if (!uploader) uploaded.resolve()
  const advance = (event: UploadEvent) => {
    if (uploader) advanceUpload(uploader, event)
  }
  const stopSource = () => sendCommand(socket, { type: 'stopSource', id: setSource.id })
  stop.addEventListener(
    'abort',
    () => {
      advance({ type: 'stopped' })
      stopSource()
    },
    { signal: sourceOver.signal },
  )
  const sentWithCommand = sentInChunks ? undefined : file
  const ended = ask(
    socket,
    setSource,
    (message) => {
      answered.resolve()
      if (message.type === 'start') started.resolve()
      if (message.type === 'send' || message.type === 'credit' || message.type === 'end') advance(message)
      onMessage(message)
      return message.type === 'end'
    },
    sentWithCommand,
  ).finally(() => sourceOver.abort())
  const inOneTry = (work: Promise<unknown>) => {
    const workOrSourceEnd = Promise.race([work, ended])
    return within(context, workOrSourceEnd).catch((error: unknown) => {
      if (error instanceof EyePopError && error.code === 'timed_out') stopSource()
      throw error
    })
  }
  try {
    await inOneTry(answered.promise)
    if (kind === 'photo') {
      await Promise.race([started.promise, ended])
      await inOneTry(ended)
    } else {
      await Promise.race([started.promise, uploaded.promise, ended])
      await inOneTry(started.promise)
    }
  } catch (error) {
    sourceOver.abort()
    throw error
  }
  return { ended }
}
