import { runList } from './list-run.ts'
import { type Player, type Retries, runMedia } from './media-run.ts'
import { runPhoto } from './photo-run.ts'
import { type PhotoSender, type PhotoTries, sendPhoto } from './photo-sender.ts'
import { type Playable, type PlayableFile, playableOf } from './playable.ts'
import { retrying } from './retry.ts'
import type { Result, Run } from './types.ts'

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

const kinds: Kinds = {
  photo: (photo, { upload }) => runPhoto((tries) => upload(photo, tries)),
  group: (group, { openSender, closeSender, whenFinished }) => {
    let sender: PhotoSender | undefined
    return runPhoto(
      async (tries) => {
        sender = openSender()
        return sendPhoto(sender, group, tries)
      },
      () => {
        if (sender) closeSender(sender)
        whenFinished()
      },
    )
  },
  video: (video, means) => runMedia(video, untilStarted, means),
  livestream: (livestream, means) => runMedia(livestream, wholeRun, means),
  list: ({ sources }, { openSender, closeSender, connect, whenFinished }) => {
    let shared: PhotoSender | undefined
    const sharedSender = () => {
      shared ??= openSender()
      return shared
    }
    const item: Means = {
      upload: async (photo, tries) => {
        const sender = sharedSender()
        return sendPhoto(sender, photo, tries)
      },
      openSender: sharedSender,
      closeSender: () => {},
      connect,
      whenFinished: () => {},
    }
    return runList(
      sources,
      (source) => runPlayable(playableOf(source), item),
      () => {
        if (shared) closeSender(shared)
        whenFinished()
      },
    )
  },
}

export function runPlayable(playable: Playable, means: Means): Started {
  return (kinds[playable.kind] as Start<Playable>)(playable, means)
}
