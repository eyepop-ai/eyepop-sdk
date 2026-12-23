import { errorFrom } from './error.ts'
import type { Pop, PredictedObject, Prediction as ServerPrediction } from './protocol.ts'

export type Photo = Blob | Uint8Array<ArrayBuffer>
export type Prediction = ServerPrediction & { objects: PredictedObject[] }

export async function uploadPhoto(
  fetch: typeof globalThis.fetch,
  pipelineUrl: string,
  token: string,
  pop: Pop,
  photo: Photo,
): Promise<Prediction> {
  const response = await fetch(new URL('/api/v1/pipeline', pipelineUrl), {
    method: 'POST',
    headers: { Authorization: `Bearer ${token}` },
    body: photoForm(pop, photo),
  })
  if (!response.ok) throw await errorFrom(response)

  const { predictions } = await response.json()
  return { objects: [], ...predictions[0] }
}

function photoForm(pop: Pop, photo: Photo): FormData {
  const form = new FormData()
  form.append('request', new Blob([JSON.stringify({ pop })], { type: 'application/json' }))
  form.append('image', new Blob([photo], { type: 'image/*' }))
  return form
}
