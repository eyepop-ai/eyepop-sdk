import type { TokenStore } from './clients/compute-api.ts'
import { createConnect } from './connect.ts'
import type { Dependencies } from './context.ts'
import { playableOf } from './playable.ts'
import type { Pop } from './protocol.generated.ts'
import { runPlayable } from './run-kinds.ts'
import type { Config, EyePop, Media, Photo, Pipeline, Result, Run, Source } from './types.ts'

export function createRun(dependencies: Dependencies, tokens: TokenStore): EyePop['run'] {
  const connect = createConnect(dependencies, tokens)

  function run(pop: string | Pop, photo: Photo, config?: Config): Run & Promise<Result>
  function run(pop: string | Pop, media: Media, config?: Config): Run
  function run(pop: string | Pop, source: Source, config?: Config): Run | (Run & Promise<Result>)
  function run(pop: string | Pop, source: Source, config?: Config): Run | (Run & Promise<Result>) {
    let pipeline: Pipeline
    try {
      pipeline = connect(pop, config, () => pipeline.close())
    } catch (error) {
      return failedRun(source, error)
    }
    return pipeline.run(source)
  }

  return run
}

function failedRun(source: Source, error: unknown): Run | (Run & Promise<Result>) {
  const fail = () => {
    throw error
  }
  return runPlayable(playableOf(source), { upload: async () => fail(), connect: fail, whenFinished: () => {} })
}
