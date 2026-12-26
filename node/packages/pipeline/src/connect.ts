import type { TokenStore } from './clients/compute-api.ts'
import { createPipelineApi } from './clients/pipeline-api.ts'
import { newConnection } from './connection.ts'
import { createContext, type Dependencies } from './context.ts'
import { EyePopError } from './error.ts'
import { closePhotoSender, newPhotoSender } from './photo-sender.ts'
import { type PlayableFile, playableOf } from './playable.ts'
import { popFrom } from './pop.ts'
import type { Pop } from './protocol.generated.ts'
import type { Tries } from './retry.ts'
import { runPlayable, type Started } from './run-kinds.ts'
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

    async function upload(photo: PlayableFile, tries: Tries) {
      refuseWhenClosed()
      return pipelineApi.uploadPhoto(wholePop, photo, tries)
    }

    function openConnection() {
      refuseWhenClosed()
      return newConnection(context, tokens, wholePop)
    }

    function run(photo: Photo): Run & Promise<Result>
    function run(photos: Photo[]): Run & Promise<Result[]>
    function run(media: Media): Run
    function run(sources: Source[]): Run
    function run(source: Source): Run | (Run & Promise<Result>)
    function run(source: Source | Source[]): Started {
      const forget = () => runs.delete(started)
      const playable = playableOf(source)
      const started = runPlayable(playable, {
        upload: (photo, tries) => upload(photo, tries).finally(forget),
        openSender: () => {
          const connection = openConnection()
          return newPhotoSender(connection)
        },
        closeSender: closePhotoSender,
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
