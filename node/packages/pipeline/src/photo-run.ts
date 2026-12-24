import { EyePopError } from './error.ts'
import { handled, withEvents } from './run-events.ts'
import type { Result, Run } from './types.ts'

export function runPhoto(upload: (stop: AbortSignal) => Promise<Result>): Run & Promise<Result> {
  const stopping = new AbortController()

  const { finished, on, emit } = withEvents(async (): Promise<Result> => {
    const result = await Promise.race([upload(stopping.signal), rejectedWhen(stopping.signal)])
    emit('result', result)
    emit('end', { computeUnits: result.computeUnits })
    return result
  })

  function stop() {
    emit('end', { computeUnits: 0 })
    handled(finished)
    stopping.abort(new EyePopError('stopped'))
  }

  return Object.assign(finished, { on, stop })
}

function rejectedWhen(signal: AbortSignal): Promise<never> {
  return new Promise((_, reject) => signal.addEventListener('abort', () => reject(signal.reason), { once: true }))
}
