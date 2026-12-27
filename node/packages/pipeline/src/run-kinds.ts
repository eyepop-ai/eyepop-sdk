import { playList } from './list-run.ts'
import { type Player, playMedia, type Retries } from './media-run.ts'
import { playPhoto } from './photo-run.ts'
import { type PhotoSender, type PhotoTries, sendPhoto } from './photo-sender.ts'
import { type Playable, type PlayableFile, type PlayableOverSocket, playableOf } from './playable.ts'
import { retrying } from './retry.ts'
import { type Play, type Report, startAwaitableRun, startRun } from './run-stream.ts'
import type { Result, Run, Source } from './types.ts'

export interface Means extends Player {
  upload(photo: PlayableFile, tries: PhotoTries): Promise<Result>
  openSender(): PhotoSender
  closeSender(sender: PhotoSender): void
  readonly pipelineClosing: AbortSignal
}

export type Started = Run | (Run & Promise<Result>) | (Run & Promise<Result[]>)
type PlayableMedia = Extract<Playable, { kind: 'video' | 'livestream' }>
type Start<Kind extends Playable> = (playable: Kind, means: Means) => Started
type Kinds = { [Name in Playable['kind']]: Start<Extract<Playable, { kind: Name }>> }

const untilStarted: Retries = async (start, context, tries) => {
  const { ended } = await retrying(start, context, tries)
  return ended
}

const wholeRun: Retries = (start, context, tries) =>
  retrying(async () => (await start()).ended, { ...context, timeoutMs: Infinity }, tries)

async function playOverOwnSocket(
  photo: PlayableOverSocket,
  { openSender, closeSender }: Means,
  report: Report,
  stop: AbortSignal,
) {
  const sender = openSender()
  try {
    return await playPhoto((tries) => sendPhoto(sender, photo, tries), report, stop)
  } finally {
    closeSender(sender)
  }
}

function startOverOwnSocket(photo: PlayableOverSocket, means: Means) {
  return startAwaitableRun((report, stop) => playOverOwnSocket(photo, means, report, stop), means.pipelineClosing)
}

function startMedia(media: PlayableMedia, retries: Retries, player: Player, pipelineClosing: AbortSignal): Run {
  return startRun((report, stop) => playMedia(media, retries, player, report, stop), pipelineClosing)
}

function startList(sources: Source[], play: Play<Result[]>, pipelineClosing: AbortSignal) {
  const canBeAwaited = sources.every((source) => ['photo', 'asset', 'group'].includes(playableOf(source).kind))
  return canBeAwaited ? startAwaitableRun(play, pipelineClosing) : startRun(play, pipelineClosing)
}

async function playListOverSharedSocket(sources: Source[], means: Means, report: Report, stop: AbortSignal) {
  const { openSender, closeSender, connect, pipelineClosing } = means
  const sharedSender = openSender()
  const item: Means = {
    upload: (photo, tries) => sendPhoto(sharedSender, photo, tries),
    openSender: () => sharedSender,
    closeSender: () => {},
    connect,
    pipelineClosing,
  }
  const startItem = (source: Source) => {
    const playable = playableOf(source)
    return runPlayable(playable, item)
  }
  try {
    return await playList(sources, startItem, report, stop)
  } finally {
    closeSender(sharedSender)
  }
}

const kinds: Kinds = {
  photo: (photo, { upload, pipelineClosing }) =>
    startAwaitableRun((report, stop) => playPhoto((tries) => upload(photo, tries), report, stop), pipelineClosing),
  asset: startOverOwnSocket,
  group: startOverOwnSocket,
  video: (video, means) => startMedia(video, untilStarted, means, means.pipelineClosing),
  livestream: (livestream, means) => startMedia(livestream, wholeRun, means, means.pipelineClosing),
  list: ({ sources }, means) =>
    startList(sources, (report, stop) => playListOverSharedSocket(sources, means, report, stop), means.pipelineClosing),
}

export function runPlayable(playable: Playable, means: Means): Started {
  return (kinds[playable.kind] as Start<Playable>)(playable, means)
}

export function failedRun(source: Source | Source[], error: unknown): Started {
  const fail = () => {
    throw error
  }
  const neverClosing = new AbortController().signal
  if (Array.isArray(source)) {
    return startList(source, (report, stop) => playList(source, fail, report, stop), neverClosing)
  }
  const playable = playableOf(source)
  if (playable.kind === 'video' || playable.kind === 'livestream') {
    return startMedia(playable, untilStarted, { connect: fail }, neverClosing)
  }
  return startAwaitableRun((report, stop) => playPhoto(async () => fail(), report, stop), neverClosing)
}
