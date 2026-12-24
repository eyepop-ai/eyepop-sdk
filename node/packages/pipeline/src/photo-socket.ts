import type { EyePopError } from './error.ts'
import { type Effect, type Event, newPhotoQueue, onEvent } from './photo-queue.ts'
import { retrying, type Tries } from './retry.ts'
import type { Connection, Socket } from './socket.ts'
import type { Photo, Result } from './types.ts'

export interface PhotoSocket {
  upload(photo: Photo, tries: Tries): Promise<Result>
  close(): void
}

type Perform = { [Type in Effect['type']]: (effect: Extract<Effect, { type: Type }>) => void }

export function createPhotoSocket(connect: () => Connection): PhotoSocket {
  let queue = newPhotoQueue

  function dispatch(event: Event): void {
    const step = onEvent(queue, event)
    queue = step.queue
    for (const effect of step.effects) (perform[effect.type] as (effect: Effect) => void)(effect)
  }

  async function open(idle: Connection | undefined): Promise<void> {
    let connection = idle
    let socket: Socket
    try {
      connection ??= connect()
      socket = await connection.socket()
    } catch (error) {
      return dispatch({ type: 'openFailed', connection, error })
    }
    socket.closed.then(() => dispatch({ type: 'socketClosed' }))
    dispatch({ type: 'opened', connection, socket })
  }

  const perform: Perform = {
    open: ({ connection }) => void open(connection),
    send: ({ socket, id, photo }) => {
      socket
        .ask(
          { type: 'setSource', id, upload: { contentType: 'image/*' } },
          (message) => {
            if (message.type === 'result') dispatch({ type: 'taken', id })
            else dispatch({ type: 'heard', id, message })
            return message.type === 'end'
          },
          new Blob([ArrayBuffer.isView(photo) ? new Uint8Array(photo) : photo]),
        )
        .then(
          () => dispatch({ type: 'ended', id }),
          (error: EyePopError) => dispatch({ type: error.code === 'queue_full' ? 'queueFull' : 'failed', id, error }),
        )
    },
    limit: ({ connection, id }) => {
      const oneTry = AbortSignal.timeout(connection.context.requestTimeoutMs)
      oneTry.addEventListener('abort', () => dispatch({ type: 'timedOut', id }))
    },
    stop: ({ socket, id }) => socket.send({ type: 'stopSource', id }),
    close: ({ connection }) => connection.close(),
    resolve: ({ job, result }) => job.resolve(result),
    reject: ({ job, error }) => job.reject(error),
  }

  async function upload(photo: Photo, tries: Tries): Promise<Result> {
    let attempts = 0
    const attempt = () => {
      const retried = attempts++ > 0
      return new Promise<Result>((resolve, reject) =>
        dispatch({ type: 'added', job: { photo, resolve, reject }, retried }),
      )
    }
    return retrying(attempt, connect().context, { ...tries, countsFromFirstFailure: true })
  }

  return { upload, close: () => dispatch({ type: 'closed' }) }
}
