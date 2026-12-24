import { paths } from '../constants.ts'
import type { Context } from '../context.ts'
import { EyePopError } from '../error.ts'
import { answerOf, post, refusalOf } from '../http.ts'
import type { Prediction as FramePrediction, Pop } from '../protocol.generated.ts'
import type { Media, Photo, Prediction, Result, Source } from '../types.ts'
import type { ComputeApi } from './compute-api.ts'

export interface PipelineApi {
  uploadPhoto(pop: Pop, photo: Photo): Promise<Result>
}

export function createPipelineApi(context: Context, computeApi: ComputeApi): PipelineApi {
  const url = new URL(paths.pipeline, context.pipelineUrl)

  async function send(form: FormData): Promise<Response> {
    const token = await computeApi.token(context)
    const response = await post(context, url, token, form)
    return response.status === 401 ? post(context, url, await computeApi.token(context, token), form) : response
  }

  async function uploadPhoto(pop: Pop, photo: Photo): Promise<Result> {
    const response = await send(photoForm(pop, photo))
    if (!response.ok) {
      const { code, message } = await refusalOf(response)
      throw new EyePopError(code ?? plainTextCodes[response.status] ?? 'internal_error', message)
    }

    const { predictions, milliComputeUnits = 0 } = await answerOf<UploadAnswer>(response)
    if (!predictions) throw new EyePopError('unexpected_answer')
    return { source: photo, predictions: predictions.map(withObjects), computeUnits: milliComputeUnits / 1000 }
  }

  return { uploadPhoto }
}

const plainTextCodes: Record<number, string> = {
  401: 'unauthorized',
  403: 'forbidden',
}

export function isMedia(source: Source): source is Media {
  return typeof source === 'string'
}

export function withObjects(prediction: FramePrediction): Prediction {
  return { ...prediction, objects: prediction.objects ?? [] }
}

function photoForm(pop: Pop, photo: Photo): FormData {
  const form = new FormData()
  form.append('request', new Blob([JSON.stringify({ pop })], { type: 'application/json' }))
  form.append('image', new Blob([ArrayBuffer.isView(photo) ? new Uint8Array(photo) : photo], { type: 'image/*' }))
  return form
}

interface UploadAnswer {
  predictions: FramePrediction[]
  milliComputeUnits?: number
}
