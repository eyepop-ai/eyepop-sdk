import { createTokenStore } from './clients/compute-api.ts'
import { createPipelines } from './connect.ts'
import type { Dependencies } from './context.ts'
import { createRun } from './run.ts'
import type { EyePop } from './types.ts'

declare const __VERSION__: string

export function createEyePop(dependencies: Dependencies): EyePop {
  const open = createPipelines(dependencies, createTokenStore())
  return {
    run: createRun(open),
    connect: open,
    version: () => __VERSION__,
  }
}
