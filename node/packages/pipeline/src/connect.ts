import { createComputeApi } from './clients/compute-api.ts'
import { createPipelineApi, isMedia, type Media, type Photo, type Result } from './clients/pipeline-api.ts'
import { type Config, createContext, type Dependencies } from './context.ts'
import { EyePopError } from './error.ts'
import { type Run, runMedia } from './media-run.ts'
import { popFrom } from './pop.ts'
import type { Pop } from './protocol.ts'
import { createConnection } from './socket.ts'

export interface Pipeline {
  run(photo: Photo): Promise<Result>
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

    function run(photo: Photo): Promise<Result>
    function run(media: Media): Run
    function run(source: Photo | Media): Promise<Result> | Run {
      if (closed) throw new EyePopError('pipeline_closed')
      if (!isMedia(source)) return pipelineApi.uploadPhoto(popFrom(pop), source)

      const mediaRun = runMedia(source, connection, context.timeoutMs, () => runs.delete(mediaRun))
      runs.add(mediaRun)
      return mediaRun
    }

    function close() {
      closed = true
      for (const mediaRun of runs) mediaRun.stop()
      connection.close()
    }

    return { run, close }
  }
}
