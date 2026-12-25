import type { Dependencies } from './context.ts'
import { EyePopError } from './error.ts'
import { blobPartOf } from './playable.ts'

export const untypedVideo = 'video/*'

const contentTypes = new Map([
  ['jpg', 'image/jpeg'],
  ['jpeg', 'image/jpeg'],
  ['png', 'image/png'],
  ['webp', 'image/webp'],
  ['gif', 'image/gif'],
  ['bmp', 'image/bmp'],
  ['tif', 'image/tiff'],
  ['tiff', 'image/tiff'],
  ['heic', 'image/heic'],
  ['heif', 'image/heif'],
  ['avif', 'image/avif'],
  ['mp4', 'video/mp4'],
  ['m4v', 'video/x-m4v'],
  ['mov', 'video/quicktime'],
  ['mkv', 'video/x-matroska'],
  ['webm', 'video/webm'],
  ['avi', 'video/x-msvideo'],
  ['ts', 'video/mp2t'],
  ['mpg', 'video/mpeg'],
  ['mpeg', 'video/mpeg'],
  ['3gp', 'video/3gpp'],
  ['flv', 'video/x-flv'],
])

export function pathOf(source: string): string | undefined {
  const path = source.replace(/^file:\/\//i, '')
  const isAddress = path === source && /^[a-z][a-z0-9+.-]+:/i.test(source)
  return isAddress ? undefined : path
}

export async function fileAt(path: string, readFile: Dependencies['readFile']): Promise<Blob> {
  if (!readFile) throw new EyePopError('path_unsupported')
  const bytes = await readFile(path).catch((error: Error) => {
    throw new EyePopError('file_unreadable', error, error.message)
  })
  return new Blob([blobPartOf(bytes)], { type: contentTypeOf(path) })
}

function contentTypeOf(path: string): string {
  const extension = path.slice(path.lastIndexOf('.') + 1).toLowerCase()
  return (path.includes('.') && contentTypes.get(extension)) || untypedVideo
}
