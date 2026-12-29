import { blobPartOf } from '../bytes.ts'
import { paths } from '../constants.ts'
import type { Context } from '../context.ts'
import { EyePopError } from '../error.ts'
import { answerOf, post, refusalOf } from '../http.ts'
import type { PlayableFile } from '../playable.ts'
import { withObjects } from '../prediction.ts'
import type { Prediction as FramePrediction, Pop } from '../protocol.generated.ts'
import { retrying, type Tries } from '../retry.ts'
import type { Result } from '../types.ts'
import { refuseToken, type TokenStore, tokenFor } from './compute-api.ts'

export interface PipelineApi {
  readonly context: Context
  readonly tokens: TokenStore
  readonly url: URL
}

export function newPipelineApi(context: Context, tokens: TokenStore): PipelineApi {
  const url = new URL(paths.pipeline, context.pipelineUrl)
  return { context, tokens, url }
}

export async function uploadPhoto(api: PipelineApi, pop: Pop, photo: PlayableFile, tries: Tries): Promise<Result> {
  const form = photoForm(pop, photo)
  const uploadOnce = () => uploadedOnce(api, form)
  const { predictions, milliComputeUnits = 0 } = await retrying(uploadOnce, api.context, tries)
  if (!Array.isArray(predictions)) throw new EyePopError('unexpected_answer')
  return { source: photo.source, predictions: predictions.map(withObjects), computeUnits: milliComputeUnits / 1000 }
}

async function uploadedOnce(api: PipelineApi, form: FormData): Promise<Partial<UploadAnswer>> {
  const response = await sent(api, form)
  if (!response.ok) throw await refusalOf(response)
  return answerOf<UploadAnswer>(response)
}

async function sent({ context, tokens, url }: PipelineApi, form: FormData): Promise<Response> {
  const token = await tokenFor(tokens, context)
  const response = await post(context, url, token, form)
  if (response.status !== 401) return response
  refuseToken(tokens, context, token)
  const renewedToken = await tokenFor(tokens, context)
  const renewedResponse = await post(context, url, renewedToken, form)
  if (renewedResponse.status === 401) refuseToken(tokens, context, renewedToken)
  return renewedResponse
}

function photoForm(pop: Pop, { file, options }: PlayableFile): FormData {
  const request = JSON.stringify({ ...options, pop })
  const requestBlob = new Blob([request], { type: 'application/json' })
  const imageBytes = blobPartOf(file)
  const imageBlob = new Blob([imageBytes], { type: 'image/*' })
  const form = new FormData()
  form.append('request', requestBlob)
  form.append('image', imageBlob)
  return form
}

interface UploadAnswer {
  predictions: FramePrediction[]
  milliComputeUnits?: number
}
