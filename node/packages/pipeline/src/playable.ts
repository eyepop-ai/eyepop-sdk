import type { Media, Photo, Source, SourceOptions } from './types.ts'

export type Image = Blob | Uint8Array

interface Single {
  source: Photo
  options: SourceOptions
}

interface Address {
  source: Media
  url: string
  options: SourceOptions
}

export type PlayableFile = Single & { kind: 'photo'; file: Image }

export type PlayablePhoto = PlayableFile | (Single & { kind: 'group'; members: (Image | string)[] })

export type Playable =
  | PlayablePhoto
  | (Address & { kind: 'video' })
  | (Address & { kind: 'livestream' })
  | { kind: 'list'; sources: Source[] }

export function playableOf(source: Source | Source[]): Playable {
  if (Array.isArray(source)) return { kind: 'list', sources: source }
  if (typeof source === 'string') return addressOf(source, source, {})
  if ('media' in source) {
    const { media, ...options } = source
    return addressOf(source, media, options)
  }
  if ('file' in source) {
    const { file, ...options } = source
    return { kind: 'photo', source, file, options }
  }
  if ('group' in source) {
    const { group, ...options } = source
    return { kind: 'group', source, members: group, options }
  }
  return { kind: 'photo', source, file: source, options: {} }
}

export function blobPartOf(image: Image): Blob | Uint8Array<ArrayBuffer> {
  return ArrayBuffer.isView(image) ? new Uint8Array(image) : image
}

function addressOf(source: Media, url: string, options: SourceOptions): Playable {
  const isLivestream = options.live === true || /^(rtsp|rtmp)s?:/i.test(url)
  return { kind: isLivestream ? 'livestream' : 'video', source, url, options }
}
