import { EyePopError } from './error.ts'

export async function post(fetch: typeof globalThis.fetch, url: URL, bearer: string, body?: FormData) {
  try {
    return await fetch(url, { method: 'POST', headers: { Authorization: `Bearer ${bearer}` }, body })
  } catch (cause) {
    throw new EyePopError('connection_failed', `the request to ${url.host} failed`, { cause })
  }
}
