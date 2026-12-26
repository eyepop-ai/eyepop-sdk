import { aborted } from './abort.ts'
import { EyePopError } from './error.ts'
import type { PhotoTries } from './photo-sender.ts'
import { emit, type Listeners, listenerFor, newListeners, reported } from './run-events.ts'
import type { Result, Run } from './types.ts'

interface PhotoRun {
  readonly upload: (tries: PhotoTries) => Promise<Result>
  readonly whenOver: () => void
  readonly listeners: Listeners
  readonly state: { readonly stopping: AbortController }
}

export function runPhoto(
  upload: (tries: PhotoTries) => Promise<Result>,
  whenOver: () => void = () => {},
): Run & Promise<Result> {
  const photoRun: PhotoRun = {
    upload,
    whenOver,
    listeners: newListeners(),
    state: { stopping: new AbortController() },
  }
  const uploading = uploaded(photoRun)
  const finished = reported(photoRun.listeners, uploading)
  const on = listenerFor(photoRun.listeners, finished)
  const stop = () => stopPhoto(photoRun)
  return Object.assign(finished, { on, stop })
}

async function uploaded({ upload, whenOver, listeners, state }: PhotoRun): Promise<Result> {
  const { stopping } = state
  const tries: PhotoTries = {
    stop: stopping.signal,
    onRetry: (error, retryInMs) => emit(listeners, 'status', { state: 'retrying', error, retryInMs }),
    onStatus: (status) => emit(listeners, 'status', status),
    onPreempted: (computeUnits) => emit(listeners, 'end', { computeUnits, reason: 'preempted' }),
  }
  try {
    const uploading = upload(tries)
    const stoppedByUser = aborted(stopping.signal).then(() => Promise.reject(stopping.signal.reason))
    const result = await Promise.race([uploading, stoppedByUser])
    emit(listeners, 'result', result)
    emit(listeners, 'end', { computeUnits: result.computeUnits, reason: 'eos' })
    return result
  } finally {
    whenOver()
  }
}

function stopPhoto({ listeners, state }: PhotoRun): void {
  emit(listeners, 'end', { computeUnits: 0, reason: 'stopped' })
  const stopped = new EyePopError('stopped')
  state.stopping.abort(stopped)
}
