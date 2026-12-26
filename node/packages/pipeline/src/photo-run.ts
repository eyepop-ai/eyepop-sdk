import { aborted } from './abort.ts'
import { EyePopError } from './error.ts'
import type { PhotoTries } from './photo-sender.ts'
import { handled, withEvents } from './run-events.ts'
import type { Result, Run } from './types.ts'

export function runPhoto(
  upload: (tries: PhotoTries) => Promise<Result>,
  whenOver: () => void = () => {},
): Run & Promise<Result> {
  const stopping = new AbortController()

  const { finished, on, emit } = withEvents(async (): Promise<Result> => {
    try {
      const result = await Promise.race([
        upload({
          stop: stopping.signal,
          onRetry: (error, retryInMs) => emit('status', { state: 'retrying', error, retryInMs }),
          onStatus: (status) => emit('status', status),
          onPreempted: (computeUnits) => {
            emit('end', { computeUnits, reason: 'preempted' })
            handled(finished)
          },
        }),
        aborted(stopping.signal).then(() => Promise.reject(stopping.signal.reason)),
      ])
      emit('result', result)
      emit('end', { computeUnits: result.computeUnits, reason: 'eos' })
      return result
    } finally {
      whenOver()
    }
  })

  function stop() {
    emit('end', { computeUnits: 0, reason: 'stopped' })
    handled(finished)
    stopping.abort(new EyePopError('stopped'))
  }

  return Object.assign(finished, { on, stop })
}
