import { type PipelineSocket, sendChunk, sendCommand } from './pipeline-socket.ts'
import type { Credit, Send } from './protocol.generated.ts'

export interface Upload {
  readonly size: number
  readonly sent: number
  readonly credit: number
  readonly over: boolean
}

export type UploadEvent =
  Pick<Send, 'type' | 'credit'> | Pick<Credit, 'type' | 'bytes'> | { type: 'chunkSent' | 'end' | 'stopped' }

export interface UploadStep {
  upload: Upload
  action?: { type: 'chunk'; from: number; to: number } | { type: 'uploaded' }
}

export function newUpload(size: number): Upload {
  return { size, sent: 0, credit: 0, over: false }
}

export function onUpload(upload: Upload, event: UploadEvent): UploadStep {
  if (upload.over) return { upload }
  switch (event.type) {
    case 'send':
      return nextStep({ ...upload, credit: event.credit ?? 0 })
    case 'credit':
      return nextStep({ ...upload, credit: upload.credit + (event.bytes ?? 0) })
    case 'chunkSent':
      return nextStep(upload)
    default:
      return { upload: { ...upload, over: true } }
  }
}

function nextStep(upload: Upload): UploadStep {
  const { size, sent, credit } = upload
  if (sent === size) return { upload: { ...upload, over: true }, action: { type: 'uploaded' } }
  const bytes = Math.min(credit, size - sent)
  if (bytes === 0) return { upload }
  return {
    upload: { ...upload, sent: sent + bytes, credit: credit - bytes },
    action: { type: 'chunk', from: sent, to: sent + bytes },
  }
}

export interface Uploader {
  readonly socket: PipelineSocket
  readonly id: string
  readonly file: Blob
  readonly whenUploaded: () => void
  readonly state: { upload: Upload }
}

export function newUploader(socket: PipelineSocket, id: string, file: Blob, whenUploaded: () => void): Uploader {
  const upload = newUpload(file.size)
  return { socket, id, file, whenUploaded, state: { upload } }
}

export function advanceUpload(uploader: Uploader, event: UploadEvent): void {
  const { socket, id, file, whenUploaded, state } = uploader
  const step = onUpload(state.upload, event)
  state.upload = step.upload
  if (step.action?.type === 'uploaded') {
    sendCommand(socket, { type: 'uploaded', id })
    whenUploaded()
  }
  if (step.action?.type === 'chunk') {
    const fileSlice = file.slice(step.action.from, step.action.to)
    sendChunk(socket, fileSlice)
    advanceUpload(uploader, { type: 'chunkSent' })
  }
}
