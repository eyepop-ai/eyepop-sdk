import { EyePopError } from './error'

export async function post(url: URL, token: string, body?: BodyInit): Promise<Response> {
  try {
    return await fetch(url, { method: 'POST', headers: { Authorization: `Bearer ${token}` }, body })
  } catch (cause) {
    throw new EyePopError('connection_failed', `could not reach ${url.host}`, { cause })
  }
}
