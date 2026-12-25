import { paths } from '../constants.ts'
import type { Context } from '../context.ts'
import { EyePopError } from '../error.ts'
import { answerOf, post, refusalOf } from '../http.ts'
import { blobPartOf, type PlayablePhoto } from '../playable.ts'
import { withObjects } from '../prediction.ts'
import type { Prediction as FramePrediction, Pop } from '../protocol.generated.ts'
import { retrying, type Tries } from '../retry.ts'
import type { Result } from '../types.ts'
import type { TokenStore } from './compute-api.ts'

type SinglePhoto = Extract<PlayablePhoto, { kind: 'photo' }>

export interface PipelineApi {
  uploadPhoto(pop: Pop, photo: SinglePhoto, tries: Tries): Promise<Result>
}

export function createPipelineApi(context: Context, tokens: TokenStore): PipelineApi {
  const url = new URL(paths.pipeline, context.pipelineUrl)

  async function send(form: FormData): Promise<Response> {
    const token = await tokens.token(context)
    const response = await post(context, url, token, form)
    return response.status === 401 ? post(context, url, await tokens.token(context, token), form) : response
  }

  async function uploadOnce(form: FormData): Promise<Partial<UploadAnswer>> {
    const response = await send(form)
    if (!response.ok) throw await refusalOf(response)
    return answerOf<UploadAnswer>(response)
  }

  async function uploadPhoto(pop: Pop, photo: SinglePhoto, tries: Tries): Promise<Result> {
    const form = photoForm(pop, photo)
    const { predictions, milliComputeUnits = 0 } = await retrying(() => uploadOnce(form), context, tries)
    if (!Array.isArray(predictions)) throw new EyePopError('unexpected_answer')
    return { source: photo.source, predictions: predictions.map(withObjects), computeUnits: milliComputeUnits / 1000 }
  }

  return { uploadPhoto }
}

function photoForm(pop: Pop, { file, options }: SinglePhoto): FormData {
  const form = new FormData()
  form.append('request', new Blob([JSON.stringify({ ...options, pop })], { type: 'application/json' }))
  form.append('image', new Blob([blobPartOf(file)], { type: 'image/*' }))
  return form
}

interface UploadAnswer {
  predictions: FramePrediction[]
  milliComputeUnits?: number
}
