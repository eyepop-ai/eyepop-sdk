import type { OpenPipeline } from './connect.ts'
import { playableOf } from './playable.ts'
import type { Pop } from './protocol.generated.ts'
import { runPlayable } from './run-kinds.ts'
import type { Config, EyePop, Media, Photo, Result, Run, Source } from './types.ts'

export function createRun(open: OpenPipeline): EyePop['run'] {
  function run(pop: string | Pop, photo: Photo, config?: Config): Run & Promise<Result>
  function run(pop: string | Pop, media: Media, config?: Config): Run
  function run(pop: string | Pop, source: Source, config?: Config): Run | (Run & Promise<Result>)
  function run(pop: string | Pop, source: Source, config?: Config): Run | (Run & Promise<Result>) {
    try {
      return open(pop, config, { closeWhenRunEnds: true }).run(source)
    } catch (error) {
      return failedRun(source, error)
    }
  }

  return run
}

function failedRun(source: Source, error: unknown): Run | (Run & Promise<Result>) {
  const fail = () => {
    throw error
  }
  return runPlayable(playableOf(source), { upload: async () => fail(), connect: fail, whenFinished: () => {} })
}
