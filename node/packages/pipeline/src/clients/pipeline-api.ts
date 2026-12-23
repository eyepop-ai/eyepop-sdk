import { paths } from '../constants.ts'
import type { Context } from '../context.ts'
import { EyePopError } from '../error.ts'
import type { Pop, PredictedObject, Prediction as ServerPrediction } from '../protocol.ts'
import type { ComputeApi } from './compute-api.ts'
import { answerOf, post, refusalOf } from './http.ts'

export type Photo = Blob | Uint8Array
export type Prediction = ServerPrediction & { objects: PredictedObject[] }
export type PipelineApi = ReturnType<typeof createPipelineApi>

export function createPipelineApi({ fetch, pipelineUrl }: Context, computeApi: ComputeApi) {
  const url = new URL(paths.pipeline, pipelineUrl)

  async function send(form: FormData): Promise<Response> {
    const response = await post(fetch, url, await computeApi.token(), form)
    if (response.status !== 401) return response

    computeApi.forgetToken()
    return post(fetch, url, await computeApi.token(), form)
  }

  async function uploadPhoto(pop: Pop, photo: Photo): Promise<Prediction> {
    const response = await send(photoForm(pop, photo))
    if (!response.ok) {
      const { code, message } = await refusalOf(response)
      throw new EyePopError(code ?? plainTextCodes[response.status] ?? 'internal_error', message)
    }

    const { predictions } = await answerOf<UploadAnswer>(response)
    const prediction = predictions[0]
    if (!prediction) throw new EyePopError('unexpected_answer')
    return { ...prediction, objects: prediction.objects ?? [] }
  }

  return { uploadPhoto }
}

const plainTextCodes: Record<number, string> = {
  401: 'unauthorized',
  403: 'forbidden',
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
