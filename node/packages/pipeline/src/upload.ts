import type { Credit, Send } from './protocol.generated.ts'
import { type Socket, sendChunk, sendCommand } from './socket.ts'

export interface Upload {
  readonly size: number
  readonly sent: number
  readonly credit: number
  readonly over: boolean
}

export type UploadEvent =
  Pick<Send, 'type' | 'credit'> | Pick<Credit, 'type' | 'bytes'> | { type: 'chunkSent' | 'end' | 'stopped' }

export interface Step {
  upload: Upload
  action?: { type: 'chunk'; from: number; to: number } | { type: 'uploaded' }
}

export function newUpload(size: number): Upload {
  return { size, sent: 0, credit: 0, over: false }
}

export function onUpload(upload: Upload, event: UploadEvent): Step {
  if (upload.over) return { upload }
  switch (event.type) {
    case 'send':
      return nextStep({ ...upload, credit: event.credit })
    case 'credit':
      return nextStep({ ...upload, credit: upload.credit + event.bytes })
    case 'chunkSent':
      return nextStep(upload)
    default:
      return { upload: { ...upload, over: true } }
  }
}

function nextStep(upload: Upload): Step {
  const { size, sent, credit } = upload
  if (sent === size) return { upload: { ...upload, over: true }, action: { type: 'uploaded' } }
  const bytes = Math.min(credit, size - sent)
  if (bytes === 0) return { upload }
  return {
    upload: { ...upload, sent: sent + bytes, credit: credit - bytes },
    action: { type: 'chunk', from: sent, to: sent + bytes },
  }
}

export function createUploader(
  socket: Socket,
  id: string,
  file: Blob,
  whenUploaded: () => void,
): (event: UploadEvent) => void {
  let upload = newUpload(file.size)

  function advance(event: UploadEvent) {
    const step = onUpload(upload, event)
    upload = step.upload
    if (step.action?.type === 'uploaded') {
      sendCommand(socket, { type: 'uploaded', id })
      whenUploaded()
    }
    if (step.action?.type === 'chunk') {
      const fileSlice = file.slice(step.action.from, step.action.to)
      sendChunk(socket, fileSlice)
      advance({ type: 'chunkSent' })
    }
  }

  return advance
}
