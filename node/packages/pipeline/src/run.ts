import { type Client, openPipeline } from './connect.ts'
import type { Pop } from './protocol.generated.ts'
import { failedRun, type Started } from './run-kinds.ts'
import type { Config, Source } from './types.ts'

export function runOnce(client: Client, pop: string | Pop, source: Source | Source[], config?: Config): Started {
  try {
    const pipeline = openPipeline(client, pop, config)
    return pipeline.run(source as Source)
  } catch (error) {
    return failedRun(source, error)
  }
}
