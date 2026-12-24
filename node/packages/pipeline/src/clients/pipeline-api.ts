import { paths } from '../constants.ts'
import type { Context } from '../context.ts'
import { EyePopError } from '../error.ts'
import { answerOf, HttpRefusal, post, refusalOf } from '../http.ts'
import type { Prediction as FramePrediction, Pop } from '../protocol.generated.ts'
import { retrying } from '../retry.ts'
import type { Media, Photo, Prediction, Result, Source } from '../types.ts'
import type { ComputeApi } from './compute-api.ts'

export interface PipelineApi {
  uploadPhoto(pop: Pop, photo: Photo, signal: AbortSignal): Promise<Result>
}

export function createPipelineApi(context: Context, computeApi: ComputeApi): PipelineApi {
  const url = new URL(paths.pipeline, context.pipelineUrl)

  async function send(attempt: Context, form: FormData): Promise<Response> {
    const token = await computeApi.token(attempt)
    const response = await post(attempt, url, token, form)
    return response.status === 401 ? post(attempt, url, await computeApi.token(attempt, token), form) : response
  }

  async function answerTo(attempt: Context, form: FormData): Promise<Partial<UploadAnswer>> {
    const response = await send(attempt, form)
    if (!response.ok) {
      const { code, message } = await refusalOf(response)
      throw new HttpRefusal(code ?? plainTextCodes[response.status] ?? 'internal_error', message, response)
    }
    return answerOf<UploadAnswer>(response)
  }

  async function uploadPhoto(pop: Pop, photo: Photo, signal: AbortSignal): Promise<Result> {
    const form = photoForm(pop, photo)
    const { predictions, milliComputeUnits = 0 } = await retrying(context, signal, (remainingMs) =>
      answerTo({ ...context, timeoutMs: remainingMs }, form),
    )
    if (!predictions) throw new EyePopError('unexpected_answer')
    return { source: photo, predictions: predictions.map(withObjects), computeUnits: milliComputeUnits / 1000 }
  }

  return { uploadPhoto }
}

const plainTextCodes: Record<number, string> = {
  401: 'unauthorized',
  403: 'forbidden',
  429: 'rate_limited',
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
