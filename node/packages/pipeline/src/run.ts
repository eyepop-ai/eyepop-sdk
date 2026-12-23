import { type Config, pipelineUrl } from './config'
import { EyePopError } from './error'
import type { Pop, PredictedObject, Prediction as ServerPrediction } from './protocol'
import { post } from './request'
import { tokenFor } from './token'

/** A photo to upload: a file, or its bytes. */
export type Photo = Blob | Uint8Array<ArrayBuffer>

/** What was found. `objects` is empty when nothing was. */
export type Prediction = ServerPrediction & { objects: PredictedObject[] }

/** Looks at one photo. `pop` is the name of an ability, such as `eyepop.person:latest`, or a whole Pop. */
export async function run(pop: string | Pop, photo: Photo, config: Config = {}): Promise<Prediction> {
  const form = new FormData()
  form.append('request', new Blob([JSON.stringify({ pop: popOf(pop) })], { type: 'application/json' }))
  form.append('image', imageOf(photo))

  const response = await post(new URL('/api/v1/pipeline', pipelineUrl()), await tokenFor(config), form)
  if (!response.ok) throw await refusal(response)

  const { predictions } = await response.json()
  return { ...predictions[0], objects: predictions[0]?.objects ?? [] }
}

const popOf = (pop: string | Pop): Pop =>
  typeof pop === 'string' ? { components: [{ type: 'inference', ability: pop }] } : pop

// The server refuses an image without an `image/` label, then finds its real type from the bytes.
function imageOf(photo: Photo): Blob {
  return photo instanceof Blob && photo.type ? photo : new Blob([photo], { type: 'image/*' })
}

async function refusal(response: Response): Promise<EyePopError> {
  const text = await response.text()
  try {
    const { error, message } = JSON.parse(text)
    return new EyePopError(error, message ?? error)
  } catch {
    return new EyePopError(`http_${response.status}`, text || response.statusText)
  }
}
