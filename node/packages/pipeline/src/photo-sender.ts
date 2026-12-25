import type { EyePopError } from './error.ts'
import { within } from './http.ts'
import { collect, noAnswer, resultOf } from './photo-answer.ts'
import { blobPartOf, type Image, type PlayablePhoto } from './playable.ts'
import type { GroupMember, SetSource } from './protocol.generated.ts'
import { retrying, type Tries } from './retry.ts'
import { createRoom } from './room.ts'
import type { Connection } from './socket.ts'
import type { Result } from './types.ts'

export interface PhotoSender {
  send(photo: PlayablePhoto, tries: Tries): Promise<Result>
  close(): void
}

interface Upload {
  command: SetSource
  media?: Blob | undefined
}

const contentType = 'image/*'

const blobOf = (image: Image) => new Blob([blobPartOf(image)])

function uploadOf(photo: PlayablePhoto, id: string): Upload {
  const command = { ...photo.options, type: 'setSource' as const, id }
  if (photo.kind === 'photo') return { command: { ...command, upload: { contentType } }, media: blobOf(photo.file) }

  const members = photo.members.map((member) => (typeof member === 'string' ? member : blobOf(member)))
  const group = members.map(
    (member): GroupMember =>
      typeof member === 'string' ? { url: member } : { upload: { contentType, bytes: member.size } },
  )
  const files = members.filter((member) => typeof member !== 'string')
  return { command: { ...command, group }, media: files.length ? new Blob(files) : undefined }
}

export function createPhotoSender(connection: Connection): PhotoSender {
  const room = createRoom()
  let sent = 0

  async function sendOnce(photo: PlayablePhoto, stop: AbortSignal): Promise<Result> {
    stop.throwIfAborted()
    const socket = await connection.socket()
    stop.throwIfAborted()
    const id = `photo-${++sent}`
    let answer = noAnswer()
    const { command, media } = uploadOf(photo, id)
    const ended = socket.ask(
      command,
      (message) => {
        answer = collect(answer, message)
        return message.type === 'end'
      },
      media,
    )
    const stopSource = () => socket.send({ type: 'stopSource', id })
    stop.addEventListener('abort', stopSource)
    try {
      await within(connection.context.requestTimeoutMs, ended).catch((error: EyePopError) => {
        if (error.code === 'timed_out') stopSource()
        throw error
      })
    } finally {
      stop.removeEventListener('abort', stopSource)
    }
    return resultOf(photo.source, answer)
  }

  function send(photo: PlayablePhoto, tries: Tries): Promise<Result> {
    const attempt = () => room.sendWhenRoom(() => sendOnce(photo, tries.stop))
    return retrying(attempt, connection.context, tries)
  }

  return { send, close: connection.close }
}
