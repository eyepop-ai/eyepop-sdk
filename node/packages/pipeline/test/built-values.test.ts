import { expect, test } from 'vitest'
import type { Camera, ComponentParams, Roi, SourceDefaults } from '../src/index'
import { encodeCamera, encodeComponentParams, encodeRoi, encodeSourceDefaults } from '../src/protocol'

// Each value is typed as a caller writes it, with no `raw`: the typecheck fails if one is required.

test('a rectangle encodes to its typed members', () => {
  const roi: Roi = { type: 'rectangle', x: 1.5, y: 2, width: 30, height: 40 }

  expect(encodeRoi(roi)).toEqual({ type: 'rectangle', x: 1.5, y: 2, width: 30, height: 40 })
})

test('a contour encodes to its points', () => {
  const roi: Roi = { type: 'contour', points: [{ x: 1.5, y: 2 }] }

  expect(encodeRoi(roi)).toEqual({ type: 'contour', points: [{ x: 1.5, y: 2 }] })
})

test('a camera encodes to its typed members at every level', () => {
  const camera: Camera = {
    intrinsics: { fx: 0.75, fy: 1.25, cx: 0.5, cy: 0.5 },
    distortion: { k1: 0.125 },
    extrinsics: { rotation: { w: 1, x: 0, y: 0, z: 0 }, translation: { x: 0, y: 0, z: 2.5 } },
  }

  expect(encodeCamera(camera)).toEqual({
    intrinsics: { fx: 0.75, fy: 1.25, cx: 0.5, cy: 0.5 },
    distortion: { k1: 0.125 },
    extrinsics: { rotation: { w: 1, x: 0, y: 0, z: 0 }, translation: { x: 0, y: 0, z: 2.5 } },
  })
})

test('source defaults encode to the members that are set', () => {
  const defaults: SourceDefaults = {
    camera: { hfovDegrees: 90 },
    fps: '1/2',
    roi: { type: 'rectangle', x: 0, y: 0, width: 30, height: 40 },
  }

  expect(encodeSourceDefaults(defaults)).toEqual({
    camera: { hfovDegrees: 90 },
    fps: '1/2',
    roi: { type: 'rectangle', x: 0, y: 0, width: 30, height: 40 },
  })
})

test('component params encode to their id and values', () => {
  const params: ComponentParams = { componentId: 1, values: { prompt: 'a dog' } }

  expect(encodeComponentParams(params)).toEqual({ componentId: 1, values: { prompt: 'a dog' } })
})
