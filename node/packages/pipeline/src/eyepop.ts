import { newClient, openPipeline } from './connect.ts'
import type { Dependencies } from './context.ts'
import type { Pop } from './protocol.generated.ts'
import { openRecording } from './recording.ts'
import { runOnce } from './run.ts'
import type { Started } from './run-kinds.ts'
import type { Config, EyePop, Media, Photo, Pipeline, Recording, Result, Run, Source } from './types.ts'

declare const __VERSION__: string

export function createEyePop(dependencies: Dependencies): EyePop {
  const client = newClient(dependencies)

  function run(pop: string | Pop, photo: Photo, config?: Config): Run & Promise<Result>
  function run(pop: string | Pop, photos: Photo[], config?: Config): Run & Promise<Result[]>
  function run(pop: string | Pop, media: Media, config?: Config): Run
  function run(pop: string | Pop, sources: Source[], config?: Config): Run
  function run(pop: string | Pop, source: Source, config?: Config): Run | (Run & Promise<Result>)
  function run(pop: string | Pop, source: Source | Source[], config?: Config): Started {
    return runOnce(client, pop, source, config)
  }
  const connect = (pop: string | Pop, config?: Config): Pipeline => openPipeline(client, pop, config)

  const recording = (mediaId: string, config?: Config): Recording => openRecording(client, mediaId, config)

  return { run, connect, recording, version: () => __VERSION__ }
}
