import { EyePopError } from '../error.ts'

export async function post(fetch: typeof globalThis.fetch, url: URL, bearer: string, body?: FormData) {
  try {
    return await fetch(url, { method: 'POST', headers: { Authorization: `Bearer ${bearer}` }, body })
  } catch (cause) {
    throw new EyePopError('connection_failed', cause)
  }
}

export async function answerOf<Answer>(response: Response): Promise<Partial<Answer>> {
  const text = await response.text().catch((cause) => {
    throw new EyePopError('connection_failed', cause)
  })
  try {
    return JSON.parse(text) ?? {}
  } catch (cause) {
    throw new EyePopError('unexpected_answer', cause)
  }
}

export interface Refusal {
  code?: string
  message?: string
}

export async function refusalOf(response: Response): Promise<Refusal> {
  const text = await response.text().catch(() => '')
  try {
    const { error, message } = JSON.parse(text)
    return typeof error === 'string' ? { code: error, message } : { code: error.code, message: error.message }
  } catch {
    return { message: text }
  }
}
