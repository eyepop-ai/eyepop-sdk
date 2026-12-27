import { aborted } from './abort.ts'
import type { PhotoTries } from './photo-sender.ts'
import type { Played, Report } from './run-stream.ts'
import type { Result } from './types.ts'

export async function playPhoto(
  upload: (tries: PhotoTries) => Promise<Result>,
  report: Report,
  stop: AbortSignal,
): Promise<Played<Result>> {
  const endAsStopped = () => report('end', { computeUnits: 0, reason: 'stopped' })
  stop.addEventListener('abort', endAsStopped, { once: true })
  const tries: PhotoTries = {
    stop,
    onRetry: (error, retryInMs) => report('status', { state: 'retrying', error, retryInMs }),
    onStatus: (status) => report('status', status),
    onPreempted: (computeUnits) => report('end', { computeUnits, reason: 'preempted' }),
  }
  const uploading = upload(tries)
  const stoppedByUser = aborted(stop).then(() => Promise.reject(stop.reason))
  try {
    const result = await Promise.race([uploading, stoppedByUser])
    report('result', result)
    return { end: { computeUnits: result.computeUnits, reason: 'eos' }, value: result }
  } finally {
    stop.removeEventListener('abort', endAsStopped)
  }
}
