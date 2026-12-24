import type { TokenStore } from './clients/compute-api.ts'
import { createPipelineApi } from './clients/pipeline-api.ts'
import { createContext, type Dependencies } from './context.ts'
import { EyePopError } from './error.ts'
import { playableOf } from './playable.ts'
import { popFrom } from './pop.ts'
import type { Pop } from './protocol.generated.ts'
import type { Tries } from './retry.ts'
import { runPlayable } from './run-kinds.ts'
import { createConnection } from './socket.ts'
import type { Config, Media, Photo, Pipeline, Result, Run, Source } from './types.ts'

/** `once`: the pipeline closes itself when its video or livestream run ends. A photo opens nothing to close. */
export type OpenPipeline = (pop: string | Pop, config?: Config, options?: { once?: boolean }) => Pipeline

export function createPipelines(dependencies: Dependencies, tokens: TokenStore): OpenPipeline {
  return function open(pop: string | Pop, config: Config = {}, { once = false } = {}): Pipeline {
    const context = createContext(config, dependencies)
    const pipelineApi = createPipelineApi(context, tokens)
    const connection = createConnection(context, tokens, popFrom(pop))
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
        whenFinished: () => {
          forget()
          if (once) close()
        },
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
