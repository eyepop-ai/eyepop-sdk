import { newTokenStore, type TokenStore } from './clients/compute-api.ts'
import { newPipelineApi, type PipelineApi, uploadPhoto } from './clients/pipeline-api.ts'
import { type Connection, newConnection } from './connection.ts'
import { type Context, createContext, type Dependencies } from './context.ts'
import { EyePopError } from './error.ts'
import { playList } from './list-run.ts'
import { type PlayableMedia, playMedia } from './media-run.ts'
import { playPhoto } from './photo-run.ts'
import { closePhotoSender, newPhotoSender, type PhotoSender, type PhotoTries, sendPhoto } from './photo-sender.ts'
import { type PlayableOverSocket, playableOf } from './playable.ts'
import { popFrom } from './pop.ts'
import type { Pop } from './protocol.generated.ts'
import { type Play, type Report, startAwaitableRun, startRun } from './run-stream.ts'
import type { Config, Media, Photo, Pipeline, Result, Run, Source } from './types.ts'

export type Started = Run | (Run & Promise<Result>) | (Run & Promise<Result[]>)

export interface Client {
  readonly dependencies: Dependencies
  readonly tokens: TokenStore
}

interface OpenedPipeline {
  readonly context: Context
  readonly tokens: TokenStore
  readonly pipelineApi: PipelineApi
  readonly pop: Pop
  readonly closing: AbortController
}

export function newClient(dependencies: Dependencies): Client {
  const tokens = newTokenStore()
  return { dependencies, tokens }
}

export function openPipeline({ dependencies, tokens }: Client, pop: string | Pop, config: Config = {}): Pipeline {
  const context = createContext(config, dependencies)
  const pipelineApi = newPipelineApi(context, tokens)
  const wholePop = popFrom(pop)
  const opened: OpenedPipeline = {
    context,
    tokens,
    pipelineApi,
    pop: wholePop,
    closing: new AbortController(),
  }

  function run(photo: Photo): Run & Promise<Result>
  function run(photos: Photo[]): Run & Promise<Result[]>
  function run(media: Media): Run
  function run(sources: Source[]): Run
  function run(source: Source): Run | (Run & Promise<Result>)
  function run(source: Source | Source[]): Started {
    return runOn(opened, source)
  }
  const close = () => closePipeline(opened)

  return { run, close }
}

export function failedRun(source: Source | Source[], error: unknown): Started {
  const fail = () => {
    throw error
  }
  if (Array.isArray(source)) return startList(source, (report, stop) => playList(source, fail, report, stop))
  const playable = playableOf(source)
  if (playable.kind === 'video' || playable.kind === 'livestream') return startRun(async () => fail())
  return startPhotoRun(async () => fail())
}

function runOn(opened: OpenedPipeline, source: Source | Source[]): Started {
  const pipelineClosing = opened.closing.signal
  if (pipelineClosing.aborted) {
    const refusal = new EyePopError('pipeline_closed')
    return failedRun(source, refusal)
  }
  const playable = playableOf(source)
  switch (playable.kind) {
    case 'photo': {
      const { pipelineApi, pop } = opened
      return startPhotoRun((tries) => uploadPhoto(pipelineApi, pop, playable, tries), pipelineClosing)
    }
    case 'asset':
    case 'group':
      return startAwaitableRun((report, stop) => playOverOwnSocket(opened, playable, report, stop), pipelineClosing)
    case 'video':
    case 'livestream':
      return startMediaRun(opened, playable)
    case 'list': {
      const { sources } = playable
      return startList(
        sources,
        (report, stop) => playListOverSharedSocket(opened, sources, report, stop),
        pipelineClosing,
      )
    }
  }
}

function startPhotoRun(upload: (tries: PhotoTries) => Promise<Result>, pipelineClosing?: AbortSignal) {
  return startAwaitableRun((report, stop) => playPhoto(upload, report, stop), pipelineClosing)
}

function startMediaRun(opened: OpenedPipeline, media: PlayableMedia): Run {
  return startRun((report, stop) => {
    const connection = connectionOf(opened)
    return playMedia(media, connection, report, stop)
  }, opened.closing.signal)
}

function startList(sources: Source[], play: Play<Result[]>, pipelineClosing?: AbortSignal) {
  const canBeAwaited = sources.every((source) => ['photo', 'asset', 'group'].includes(playableOf(source).kind))
  return canBeAwaited ? startAwaitableRun(play, pipelineClosing) : startRun(play, pipelineClosing)
}

async function playOverOwnSocket(opened: OpenedPipeline, photo: PlayableOverSocket, report: Report, stop: AbortSignal) {
  const connection = connectionOf(opened)
  const sender = newPhotoSender(connection)
  try {
    return await playPhoto((tries) => sendPhoto(sender, photo, tries), report, stop)
  } finally {
    closePhotoSender(sender)
  }
}

async function playListOverSharedSocket(opened: OpenedPipeline, sources: Source[], report: Report, stop: AbortSignal) {
  const connection = connectionOf(opened)
  const sharedSender = newPhotoSender(connection)
  const startItem = (source: Source) => startListItem(opened, sharedSender, source)
  try {
    return await playList(sources, startItem, report, stop)
  } finally {
    closePhotoSender(sharedSender)
  }
}

function startListItem(opened: OpenedPipeline, sharedSender: PhotoSender, source: Source): Run {
  const playable = playableOf(source)
  if (playable.kind === 'video' || playable.kind === 'livestream') return startMediaRun(opened, playable)
  return startPhotoRun((tries) => sendPhoto(sharedSender, playable, tries), opened.closing.signal)
}

function connectionOf({ context, tokens, pop }: OpenedPipeline): Connection {
  return newConnection(context, tokens, pop)
}

function closePipeline({ closing }: OpenedPipeline): void {
  const stopped = new EyePopError('stopped')
  closing.abort(stopped)
}
