import { blobPartOf } from './bytes.ts'
import { type Connection, closeConnection, socketOf } from './connection.ts'
import type { Context } from './context.ts'
import { EyePopError } from './error.ts'
import { fileAt, pathOf } from './local-file.ts'
import { collect, noAnswer, resultOf } from './photo-answer.ts'
import type { Image, PlayablePhoto } from './playable.ts'
import type { GroupMember, SetSource } from './protocol.generated.ts'
import { retrying, type Tries, within } from './retry.ts'
import { newRoom, type Room, sendWhenRoom } from './room.ts'
import { statusOf } from './server-status.ts'
import { ask, sendCommand } from './socket.ts'
import type { Result } from './types.ts'

export interface PhotoSender {
  readonly connection: Connection
  readonly room: Room
  readonly state: { photosSent: number }
}

export interface PhotoTries extends Tries {
  onPreempted(computeUnits: number): void
}

interface Upload {
  origin: Pick<SetSource, 'upload' | 'group'>
  media?: Blob | undefined
}

interface Member {
  command: GroupMember
  file?: Blob
}

const contentType = 'image/*'

const blobOf = (image: Image) => new Blob([blobPartOf(image)])

const uploadMember = (file: Blob, contentType: string): Member => ({
  command: { upload: { contentType, bytes: file.size } },
  file,
})

async function memberOf(member: Image | string, readFile: Context['readFile']): Promise<Member> {
  if (typeof member !== 'string') {
    const memberBlob = blobOf(member)
    return uploadMember(memberBlob, contentType)
  }
  const path = pathOf(member)
  if (path === undefined) return { command: { url: member } }
  const file = await fileAt(path, readFile)
  const memberContentType = file.type.startsWith('image/') ? file.type : contentType
  return uploadMember(file, memberContentType)
}

async function uploadOf(photo: PlayablePhoto, readFile: Context['readFile']): Promise<Upload> {
  if (photo.kind === 'photo') return { origin: { upload: { contentType } }, media: blobOf(photo.file) }

  const membersBeingRead = photo.members.map((member) => memberOf(member, readFile))
  const members = await Promise.all(membersBeingRead)
  const files = members.flatMap(({ file }) => file ?? [])
  return {
    origin: { group: members.map(({ command }) => command) },
    media: files.length ? new Blob(files) : undefined,
  }
}

export function newPhotoSender(connection: Connection): PhotoSender {
  const room = newRoom()
  return { connection, room, state: { photosSent: 0 } }
}

export async function sendPhoto(sender: PhotoSender, photo: PlayablePhoto, tries: PhotoTries): Promise<Result> {
  const { connection, room } = sender
  const upload = await uploadOf(photo, connection.context.readFile)
  const attempt = () => sendWhenRoom(room, () => sendOnce(sender, photo, upload, tries))
  return retrying(attempt, connection.context, tries)
}

export function closePhotoSender({ connection }: PhotoSender): void {
  closeConnection(connection)
}

async function sendOnce(
  sender: PhotoSender,
  photo: PlayablePhoto,
  { origin, media }: Upload,
  { stop, onStatus, onPreempted }: PhotoTries,
): Promise<Result> {
  const { connection, state } = sender
  stop.throwIfAborted()
  const socket = await socketOf(connection)
  stop.throwIfAborted()
  state.photosSent++
  const id = `photo-${state.photosSent}`
  let answer = noAnswer()
  const answered = Promise.withResolvers<void>()
  const started = Promise.withResolvers<void>()
  const photoEnded = ask(
    socket,
    { ...photo.options, ...origin, type: 'setSource', id },
    (message) => {
      answered.resolve()
      if (message.type === 'start') started.resolve()
      answer = collect(answer, message)
      const status = statusOf(message)
      if (status) onStatus(status)
      return message.type === 'end'
    },
    media,
  )
  const stopSource = () => sendCommand(socket, { type: 'stopSource', id })
  const inOneTry = (work: Promise<unknown>) => {
    const workOrPhotoEnd = Promise.race([work, photoEnded])
    return within(connection.context, workOrPhotoEnd).catch((error: EyePopError) => {
      if (error.code === 'timed_out') stopSource()
      throw error
    })
  }
  stop.addEventListener('abort', stopSource)
  try {
    await inOneTry(answered.promise)
    await Promise.race([started.promise, photoEnded])
    await inOneTry(photoEnded)
  } finally {
    stop.removeEventListener('abort', stopSource)
  }
  const result = resultOf(photo.source, answer)
  if (answer.endReason === 'preempted') onPreempted(result.computeUnits)
  const endedEarly = answer.endReason === 'stopped' || answer.endReason === 'preempted'
  if (endedEarly) throw new EyePopError('stopped')
  return result
}
