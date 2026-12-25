import type { EyePopError } from './error.ts'
import { within } from './http.ts'
import { collect, noAnswer, resultOf } from './photo-answer.ts'
import { retrying, type Tries } from './retry.ts'
import { createRoom } from './room.ts'
import type { Connection } from './socket.ts'
import type { Photo, Result } from './types.ts'

export interface PhotoSender {
  send(photo: Photo, tries: Tries): Promise<Result>
  close(): void
}

export function createPhotoSender(connection: Connection): PhotoSender {
  const room = createRoom()
  let sent = 0

  async function sendOnce(photo: Photo, stop: AbortSignal): Promise<Result> {
    stop.throwIfAborted()
    const socket = await connection.socket()
    stop.throwIfAborted()
    const id = `photo-${++sent}`
    const started = Promise.withResolvers<void>()
    let answer = noAnswer()
    const ended = socket.ask(
      { type: 'setSource', id, upload: { contentType: 'image/*' } },
      (message) => {
        if (message.type === 'start') started.resolve()
        answer = collect(answer, message)
        return message.type === 'end'
      },
      new Blob([ArrayBuffer.isView(photo) ? new Uint8Array(photo) : photo]),
    )
    const stopSource = () => socket.send({ type: 'stopSource', id })
    stop.addEventListener('abort', stopSource)
    try {
      await Promise.race([started.promise, ended])
      await within(connection.context.requestTimeoutMs, ended).catch((error: EyePopError) => {
        if (error.code === 'timed_out') stopSource()
        throw error
      })
    } finally {
      stop.removeEventListener('abort', stopSource)
    }
    return resultOf(photo, answer)
  }

  function send(photo: Photo, tries: Tries): Promise<Result> {
    const attempt = () => room.sendWhenRoom(() => sendOnce(photo, tries.stop))
    return retrying(attempt, connection.context, tries)
  }

  return { send, close: connection.close }
}
