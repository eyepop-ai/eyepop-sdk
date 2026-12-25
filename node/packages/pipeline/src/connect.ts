import type { TokenStore } from './clients/compute-api.ts'
import { createPipelineApi } from './clients/pipeline-api.ts'
import { createContext, type Dependencies } from './context.ts'
import { EyePopError } from './error.ts'
import { createPhotoSender } from './photo-sender.ts'
import { type PlayablePhoto, playableOf } from './playable.ts'
import { popFrom } from './pop.ts'
import type { Pop } from './protocol.generated.ts'
import type { Tries } from './retry.ts'
import { runPlayable, type Started } from './run-kinds.ts'
import { createConnection } from './socket.ts'
import type { Config, Media, Photo, Pipeline, Result, Run, Source } from './types.ts'

export type OpenPipeline = (pop: string | Pop, config?: Config) => Pipeline

export function createPipelines(dependencies: Dependencies, tokens: TokenStore): OpenPipeline {
  return function open(pop: string | Pop, config: Config = {}): Pipeline {
    const context = createContext(config, dependencies)
    const pipelineApi = createPipelineApi(context, tokens)
    const wholePop = popFrom(pop)
    const runs = new Set<Run>()
    let closed = false

    function refuseWhenClosed() {
      if (closed) throw new EyePopError('pipeline_closed')
    }

    async function upload(photo: Extract<PlayablePhoto, { kind: 'photo' }>, tries: Tries) {
      refuseWhenClosed()
      return pipelineApi.uploadPhoto(popFrom(pop), photo, tries)
    }

    function openConnection() {
      refuseWhenClosed()
      return createConnection(context, tokens, wholePop)
    }

    function run(photo: Photo): Run & Promise<Result>
    function run(photos: Photo[]): Run & Promise<Result[]>
    function run(media: Media): Run
    function run(sources: Source[]): Run
    function run(source: Source): Run | (Run & Promise<Result>)
    function run(source: Source | Source[]): Started {
      const forget = () => runs.delete(started)
      const started = runPlayable(playableOf(source), {
        upload: (photo, tries) => upload(photo, tries).finally(forget),
        openSender: () => createPhotoSender(openConnection()),
        connect: openConnection,
        whenFinished: forget,
      })
      runs.add(started)
      return started
    }

    function close() {
      closed = true
      for (const started of runs) started.stop()
    }

    return { run, close }
  }
}
