import { blobPartOf } from './bytes.ts'
import { type Connection, closeConnection, socketOf } from './connection.ts'
import type { Context } from './context.ts'
import { EyePopError } from './error.ts'
import { type ListSoFar, newListSoFar, noteFailure, noteWorked, throwIfListFailed } from './list-run.ts'
import { fileAt, pathOf } from './local-file.ts'
import type { Player } from './media-run.ts'
import { collect, noAnswer, resultOf } from './photo-answer.ts'
import type { Image, PlayablePhoto } from './playable.ts'
import type { GroupMember, SetSource } from './protocol.generated.ts'
import { retrying, type Tries } from './retry.ts'
import { newRoom, type Room, sendWhenRoom } from './room.ts'
import { statusOf } from './server-status.ts'
import { playSource, type SourcePlay } from './source-play.ts'
import type { Result } from './types.ts'

export interface PhotoSender {
  readonly connection: Connection
  readonly room: Room
  readonly listSoFar: ListSoFar
  readonly state: { photosSent: number }
}

export interface PhotoTries extends Tries {
  onFailure?: Player['onFailure']
  onPreempted(computeUnits: number): void
}

interface Upload {
  origin: Pick<SetSource, 'upload' | 'assetUuid' | 'group'>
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
  if (photo.kind === 'asset') return { origin: { assetUuid: photo.assetUuid } }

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
  const listSoFar = newListSoFar()
  return { connection, room, listSoFar, state: { photosSent: 0 } }
}

export async function sendPhoto(sender: PhotoSender, photo: PlayablePhoto, tries: PhotoTries): Promise<Result> {
  const { connection, room } = sender
  const upload = await uploadOf(photo, connection.context.readFile)
  const sendAndNoteFailure = () =>
    sendOnce(sender, photo, upload, tries).catch((error) => {
      noteFailure(sender.listSoFar, error)
      throw error
    })
  const attempt = () => sendWhenRoom(room, sendAndNoteFailure)
  return retrying(attempt, connection.context, tries)
}

export function closePhotoSender({ connection }: PhotoSender): void {
  closeConnection(connection)
}

async function sendOnce(
  sender: PhotoSender,
  photo: PlayablePhoto,
  { origin, media }: Upload,
  { stop, onStatus, onPreempted, onFailure }: PhotoTries,
): Promise<Result> {
  const { connection, state, listSoFar } = sender
  stop.throwIfAborted()
  throwIfListFailed(listSoFar)
  const socket = await socketOf(connection)
  throwIfListFailed(listSoFar)
  state.photosSent++
  let answer = noAnswer()
  const play: SourcePlay = {
    kind: 'photo',
    socket,
    setSource: { ...photo.options, ...origin, type: 'setSource', id: `photo-${state.photosSent}` },
    file: media,
    onMessage: (message) => {
      answer = collect(answer, message)
      const answeredInFull = message.type === 'end' && answer.endReason === 'eos'
      if (message.type === 'prediction' || answeredInFull) noteWorked(listSoFar)
      const status = statusOf(message)
      if (status) onStatus(status)
    },
  }
  try {
    await playSource(play, connection.context, stop)
  } catch (error) {
    const { computeUnits } = resultOf(photo.source, answer)
    onFailure?.({ computeUnits })
    throw error
  }
  const result = resultOf(photo.source, answer)
  if (answer.endReason === 'preempted') onPreempted(result.computeUnits)
  const endedEarly = answer.endReason === 'stopped' || answer.endReason === 'preempted'
  if (endedEarly) throw new EyePopError('stopped')
  return result
}
