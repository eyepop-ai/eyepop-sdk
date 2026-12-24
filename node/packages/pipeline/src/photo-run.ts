import { EyePopError } from './error.ts'
import type { Tries } from './retry.ts'
import { handled, withEvents } from './run-events.ts'
import type { Result, Run } from './types.ts'

export function runPhoto(upload: (tries: Tries) => Promise<Result>): Run & Promise<Result> {
  const stopping = new AbortController()

  const { finished, on, emit } = withEvents(async (): Promise<Result> => {
    const result = await Promise.race([
      upload({
        stop: stopping.signal,
        onRetry: (error, retryInMs) => emit('status', { state: 'retrying', error, retryInMs }),
      }),
      rejectedWhen(stopping.signal),
    ])
    emit('result', result)
    emit('end', { computeUnits: result.computeUnits, reason: 'eos' })
    return result
  })

  function stop() {
    emit('end', { computeUnits: 0, reason: 'stopped' })
    handled(finished)
    stopping.abort(new EyePopError('stopped'))
  }

  return Object.assign(finished, { on, stop })
}

function rejectedWhen(signal: AbortSignal): Promise<never> {
  return new Promise((_, reject) => signal.addEventListener('abort', () => reject(signal.reason), { once: true }))
}
