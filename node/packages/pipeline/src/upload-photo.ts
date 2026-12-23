import { refusal } from './error.ts'
import type { Pop, PredictedObject, Prediction as ServerPrediction } from './protocol.ts'

export type Photo = Blob | Uint8Array<ArrayBuffer>
export type Prediction = ServerPrediction & { objects: PredictedObject[] }

export interface Upload {
  pipelineUrl: string
  token: string
  pop: Pop
  photo: Photo
}

export async function uploadPhoto(fetch: typeof globalThis.fetch, upload: Upload): Promise<Prediction> {
  const { pipelineUrl, token, pop, photo } = upload
  const response = await fetch(new URL('/api/v1/pipeline', pipelineUrl), {
    method: 'POST',
    headers: { Authorization: `Bearer ${token}` },
    body: photoForm(pop, photo),
  })
  if (!response.ok) {
    const { error, message } = await response.json().catch(() => ({}))
    throw refusal(response.status, error, message)
  }

  const { predictions } = await response.json()
  const [prediction] = predictions
  return { ...prediction, objects: prediction.objects ?? [] }
}

function photoForm(pop: Pop, photo: Photo): FormData {
  const form = new FormData()
  form.append('request', new Blob([JSON.stringify({ pop })], { type: 'application/json' }))
  form.append('image', new Blob([photo], { type: 'image/*' }))
  return form
}
