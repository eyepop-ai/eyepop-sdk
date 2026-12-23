import { readFileSync } from 'node:fs'
import { defineConfig } from 'tsdown'

const { version } = JSON.parse(readFileSync('./package.json', 'utf8'))

export default defineConfig({
  entry: ['src/index.ts'],
  platform: 'neutral',
  target: 'es2024',
  dts: true,
  define: { __VERSION__: JSON.stringify(version) },
})
