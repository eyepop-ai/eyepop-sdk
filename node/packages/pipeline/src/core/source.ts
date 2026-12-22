import type { Camera, ComponentParams, GroupMember, Roi, SetSource, SetSourceMode } from '../protocol'
import { unreachable } from './unreachable'

export type UploadContent =
  | { readonly kind: 'bytes'; readonly bytes: Uint8Array }
  /** The core never calls open; the shell does, once for each time the upload is sent. */
  | { readonly kind: 'stream'; readonly open: () => unknown; readonly length?: number }

export interface UrlMedia {
  readonly kind: 'url'
  readonly url: string
}

export interface UploadMedia {
  readonly kind: 'upload'
  readonly contentType: string
  readonly content: UploadContent
}

export type MediaMember = UrlMedia | UploadMedia

export type Media =
  | MediaMember
  | { readonly kind: 'asset'; readonly assetUuid: string }
  | { readonly kind: 'group'; readonly members: readonly MediaMember[] }

export interface SourceOptions {
  readonly params?: readonly ComponentParams[]
  readonly roi?: Roi
  readonly camera?: Camera
  readonly fps?: string
  readonly live?: boolean
  readonly mode?: SetSourceMode
}

export interface Source {
  readonly media: Media
  readonly options: SourceOptions
}

const streamUrl = /^(rtsps?|rtmps?):\/\//i

/** A stream url is live by itself, as on the server, and false is never sent. A group is never live. */
export function isLive({ media, options }: Source): boolean {
  if (media.kind === 'group') return false
  return options.live === true || (media.kind === 'url' && streamUrl.test(media.url))
}

export function preempts(source: Source): boolean {
  return source.options.mode === 'preempt'
}

export function contentLength(content: UploadContent): number | undefined {
  return content.kind === 'bytes' ? content.bytes.length : content.length
}

export function toSetSource(id: string, source: Source): SetSource {
  const { params, roi, camera, fps, live } = source.options
  return {
    type: 'setSource',
    id,
    ...mediaFields(source.media),
    params,
    roi,
    camera,
    fps,
    live: live === true ? true : undefined,
    mode: preempts(source) ? 'preempt' : undefined,
    raw: {},
  }
}

function mediaFields(media: Media): Pick<SetSource, 'url' | 'assetUuid' | 'upload' | 'group'> {
  switch (media.kind) {
    case 'url':
      return { url: media.url }
    case 'asset':
      return { assetUuid: media.assetUuid }
    case 'upload':
      return { upload: { contentType: media.contentType, raw: {} } }
    case 'group':
      return { group: media.members.map(toGroupMember) }
    default:
      return unreachable(media)
  }
}

// The members of a group are sent in chunks, so none states its length.
function toGroupMember(member: MediaMember): GroupMember {
  return member.kind === 'url'
    ? { url: member.url, raw: {} }
    : { upload: { contentType: member.contentType, raw: {} }, raw: {} }
}
