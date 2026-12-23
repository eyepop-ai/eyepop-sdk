import { paths } from '../constants.ts'
import type { Context } from '../context.ts'
import { EyePopError } from '../error.ts'
import type { Pop, PredictedObject, Prediction as ServerPrediction } from '../protocol.ts'
import type { ComputeApi } from './compute-api.ts'
import { answerOf, post, refusalOf } from './http.ts'

export type Photo = Blob | Uint8Array
export type Prediction = ServerPrediction & { objects: PredictedObject[] }
export interface PhotoResult {
  predictions: Prediction[]
  milliComputeUnits?: number
}
export type PipelineApi = ReturnType<typeof createPipelineApi>

export function createPipelineApi({ fetch, pipelineUrl }: Context, computeApi: ComputeApi) {
  const url = new URL(paths.pipeline, pipelineUrl)

  async function send(form: FormData): Promise<Response> {
    const token = await computeApi.token()
    const response = await post(fetch, url, token, form)
    return response.status === 401 ? post(fetch, url, await computeApi.token(token), form) : response
  }

  async function uploadPhoto(pop: Pop, photo: Photo): Promise<PhotoResult> {
    const response = await send(photoForm(pop, photo))
    if (!response.ok) {
      const { code, message } = await refusalOf(response)
      throw new EyePopError(code ?? plainTextCodes[response.status] ?? 'internal_error', message)
    }

    const { predictions, ...rest } = await answerOf<UploadAnswer>(response)
    if (!predictions) throw new EyePopError('unexpected_answer')
    return { ...rest, predictions: predictions.map(withObjects) }
  }

  return { uploadPhoto }
}

const plainTextCodes: Record<number, string> = {
  401: 'unauthorized',
  403: 'forbidden',
}

function withObjects(prediction: ServerPrediction): Prediction {
  return { ...prediction, objects: prediction.objects ?? [] }
}

function photoForm(pop: Pop, photo: Photo): FormData {
  const form = new FormData()
  form.append('request', new Blob([JSON.stringify({ pop })], { type: 'application/json' }))
  form.append('image', new Blob([photo as Blob | Uint8Array<ArrayBuffer>], { type: 'image/*' }))
  return form
}

interface UploadAnswer {
  predictions: ServerPrediction[]
  milliComputeUnits?: number
}
