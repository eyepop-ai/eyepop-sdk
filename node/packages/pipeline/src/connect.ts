import { createComputeApi } from './clients/compute-api.ts'
import { createPipelineApi, isMedia, type Media, type Photo } from './clients/pipeline-api.ts'
import { type Config, createContext, type Dependencies } from './context.ts'
import { EyePopError } from './error.ts'
import { runMedia } from './media-run.ts'
import { type PhotoRun, runPhoto } from './photo-run.ts'
import { popFrom } from './pop.ts'
import type { Pop } from './protocol.ts'
import type { Run } from './run-events.ts'
import { createConnection } from './socket.ts'

export interface Pipeline {
  run(photo: Photo): PhotoRun
  run(media: Media): Run
  close(): void
}

export function createConnect(dependencies: Dependencies) {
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

    async function upload(photo: Photo) {
      refuseWhenClosed()
      return pipelineApi.uploadPhoto(popFrom(pop), photo)
    }

    function openConnection() {
      refuseWhenClosed()
      return connection
    }

    function run(photo: Photo): PhotoRun
    function run(media: Media): Run
    function run(source: Photo | Media): Run {
      const forget = () => runs.delete(started)
      const started = isMedia(source)
        ? runMedia(source, openConnection, forget)
        : runPhoto(() => upload(source).finally(forget))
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
