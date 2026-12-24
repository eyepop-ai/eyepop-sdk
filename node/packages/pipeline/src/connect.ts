import { createComputeApi } from './clients/compute-api.ts'
import { createPipelineApi } from './clients/pipeline-api.ts'
import { createContext, type Dependencies } from './context.ts'
import { EyePopError } from './error.ts'
import { playableOf } from './playable.ts'
import { popFrom } from './pop.ts'
import type { Pop } from './protocol.generated.ts'
import type { Tries } from './retry.ts'
import { runPlayable } from './run-kinds.ts'
import { createConnection } from './socket.ts'
import type { Config, EyePop, Media, Photo, Pipeline, Result, Run, Source } from './types.ts'

export function createConnect(dependencies: Dependencies): EyePop['connect'] {
  return function connect(pop: string | Pop, config: Config = {}): Pipeline {
    const context = createContext(config, dependencies)
    const computeApi = createComputeApi()
    const pipelineApi = createPipelineApi(context, computeApi)
    const connection = createConnection(context, computeApi, popFrom(pop))
    const runs = new Set<Run>()
    let closed = false

    function refuseWhenClosed() {
      if (closed) throw new EyePopError('pipeline_closed')
    }

    async function upload(photo: Photo, tries: Tries) {
      refuseWhenClosed()
      return pipelineApi.uploadPhoto(popFrom(pop), photo, tries)
    }

    function openConnection() {
      refuseWhenClosed()
      return connection
    }

    function run(photo: Photo): Run & Promise<Result>
    function run(media: Media): Run
    function run(source: Source): Run | (Run & Promise<Result>)
    function run(source: Source): Run | (Run & Promise<Result>) {
      const forget = () => runs.delete(started)
      const started = runPlayable(playableOf(source), {
        upload: (photo, tries) => upload(photo, tries).finally(forget),
        connect: openConnection,
        whenFinished: forget,
      })
      runs.add(started)
      return started
    }

    function close() {
      closed = true
      for (const started of runs) started.stop()
      connection.close()
    }

    return { run, close }
  }
}
