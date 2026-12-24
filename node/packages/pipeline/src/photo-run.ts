import { EyePopError } from './error.ts'
import { handled, withEvents } from './run-events.ts'
import type { Result, Run } from './types.ts'

export function runPhoto(upload: (signal: AbortSignal) => Promise<Result>): Run & Promise<Result> {
  const stopping = new AbortController()
  const stopped = Promise.withResolvers<never>()

  const { finished, on, emit } = withEvents(async (): Promise<Result> => {
    const result = await Promise.race([upload(stopping.signal), stopped.promise])
    emit('result', result)
    emit('end', { computeUnits: result.computeUnits })
    return result
  })

  function stop() {
    emit('end', { computeUnits: 0 })
    handled(finished)
    stopping.abort()
    stopped.reject(new EyePopError('stopped'))
  }

  return Object.assign(finished, { on, stop })
}
