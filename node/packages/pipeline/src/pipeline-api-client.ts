import { paths } from './constants.ts'
import type { Context } from './context.ts'
import { refusal } from './error.ts'
import { post } from './post.ts'
import type { Pop, PredictedObject, Prediction as ServerPrediction } from './protocol.ts'
import { createTokenSource } from './token.ts'

export type Photo = Blob | Uint8Array
export type Prediction = ServerPrediction & { objects: PredictedObject[] }

export function createPipelineApiClient(context: Context) {
  const { fetch, pipelineUrl } = context
  const currentToken = createTokenSource(context)

  return {
    async uploadPhoto(pop: Pop, photo: Photo): Promise<Prediction> {
      const url = new URL(paths.pipeline, pipelineUrl)
      const response = await post(fetch, url, await currentToken(), photoForm(pop, photo))
      if (!response.ok) {
        const { error, message } = (await response.json().catch(() => ({}))) as UploadRefusal
        throw refusal(response.status, error, message)
      }

      const { predictions } = (await response.json()) as UploadAnswer
      const [prediction] = predictions
      return { ...prediction, objects: prediction.objects ?? [] }
    },
  }
}

function photoForm(pop: Pop, photo: Photo): FormData {
  const form = new FormData()
  form.append('request', new Blob([JSON.stringify({ pop })], { type: 'application/json' }))
  form.append('image', new Blob([photo as Blob | Uint8Array<ArrayBuffer>], { type: 'image/*' }))
  return form
}

interface UploadAnswer {
  predictions: ServerPrediction[]
}

interface UploadRefusal {
  error?: string
  message?: string
}
