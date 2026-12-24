import { EyePopError } from './error.ts'
import { handled, withEvents } from './run-events.ts'
import type { Result, Run } from './types.ts'

export function runPhoto(upload: () => Promise<Result>): Run & Promise<Result> {
  const stopping = Promise.withResolvers<never>()

  const { finished, on, emit } = withEvents(async (): Promise<Result> => {
    const result = await Promise.race([upload(), stopping.promise])
    emit('result', result)
    emit('end', { computeUnits: result.computeUnits })
    return result
  })

  function stop() {
    emit('end', { computeUnits: 0 })
    handled(finished)
    stopping.reject(new EyePopError('stopped'))
  }

  return Object.assign(finished, { on, stop })
}
