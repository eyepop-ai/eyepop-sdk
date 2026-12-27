import { runList } from './list-run.ts'
import { type Player, type Retries, runMedia } from './media-run.ts'
import { runPhoto } from './photo-run.ts'
import { type PhotoSender, type PhotoTries, sendPhoto } from './photo-sender.ts'
import { type Playable, type PlayableFile, type PlayableOverSocket, playableOf } from './playable.ts'
import { retrying } from './retry.ts'
import type { Result, Run, Source } from './types.ts'

export interface Means extends Player {
  upload(photo: PlayableFile, tries: PhotoTries): Promise<Result>
  openSender(): PhotoSender
  closeSender(sender: PhotoSender): void
}

export type Started = Run | (Run & Promise<Result>) | (Run & Promise<Result[]>)
type Start<Kind extends Playable> = (playable: Kind, means: Means) => Started
type Kinds = { [Name in Playable['kind']]: Start<Extract<Playable, { kind: Name }>> }

const untilStarted: Retries = async (start, context, tries) => {
  const { ended } = await retrying(start, context, tries)
  return ended
}

const wholeRun: Retries = (start, context, tries) =>
  retrying(async () => (await start()).ended, { ...context, timeoutMs: Infinity }, tries)

function runOverOwnSocket(photo: PlayableOverSocket, { openSender, closeSender, whenFinished }: Means) {
  const sender = openSender()
  return runPhoto(
    (tries) => sendPhoto(sender, photo, tries),
    () => {
      closeSender(sender)
      whenFinished()
    },
  )
}

const kinds: Kinds = {
  photo: (photo, { upload }) => runPhoto((tries) => upload(photo, tries)),
  asset: runOverOwnSocket,
  group: runOverOwnSocket,
  video: (video, means) => runMedia(video, untilStarted, means),
  livestream: (livestream, means) => runMedia(livestream, wholeRun, means),
  list: ({ sources }, { openSender, closeSender, connect, whenFinished }) => {
    const sharedSender = openSender()
    const item: Means = {
      upload: (photo, tries) => sendPhoto(sharedSender, photo, tries),
      openSender: () => sharedSender,
      closeSender: () => {},
      connect,
      whenFinished: () => {},
    }
    return runList(
      sources,
      (source) => {
        const playable = playableOf(source)
        return runPlayable(playable, item)
      },
      () => {
        closeSender(sharedSender)
        whenFinished()
      },
    )
  },
}

export function runPlayable(playable: Playable, means: Means): Started {
  return (kinds[playable.kind] as Start<Playable>)(playable, means)
}

export function failedRun(source: Source | Source[], error: unknown): Started {
  const fail = () => {
    throw error
  }
  if (Array.isArray(source)) return runList(source, fail, () => {})
  const playable = playableOf(source)
  if (playable.kind === 'video' || playable.kind === 'livestream') {
    return runMedia(playable, untilStarted, { connect: fail, whenFinished: () => {} })
  }
  return runPhoto(async () => fail())
}
