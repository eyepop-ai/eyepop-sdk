import type { OpenPipeline } from './connect.ts'
import { runList } from './list-run.ts'
import { playableOf } from './playable.ts'
import type { Pop } from './protocol.generated.ts'
import { runPlayable, type Started } from './run-kinds.ts'
import type { Config, EyePop, Media, Photo, Result, Run, Source } from './types.ts'

export function createRun(open: OpenPipeline): EyePop['run'] {
  function run(pop: string | Pop, photo: Photo, config?: Config): Run & Promise<Result>
  function run(pop: string | Pop, photos: Photo[], config?: Config): Run & Promise<Result[]>
  function run(pop: string | Pop, media: Media, config?: Config): Run
  function run(pop: string | Pop, sources: Source[], config?: Config): Run
  function run(pop: string | Pop, source: Source, config?: Config): Run | (Run & Promise<Result>)
  function run(pop: string | Pop, source: Source | Source[], config?: Config): Started {
    try {
      return open(pop, config).run(source as Source)
    } catch (error) {
      return failedRun(source, error)
    }
  }

  return run
}

function failedRun(source: Source | Source[], error: unknown): Started {
  const fail = () => {
    throw error
  }
  if (Array.isArray(source)) return runList(source, fail, () => {})
  return runPlayable(playableOf(source), {
    upload: async () => fail(),
    openSender: fail,
    closeSender: () => {},
    connect: fail,
    whenFinished: () => {},
  })
}
