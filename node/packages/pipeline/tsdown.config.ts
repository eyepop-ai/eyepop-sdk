import { readFileSync } from 'node:fs'
import { defineConfig, type UserConfig } from 'tsdown'

const { version } = JSON.parse(readFileSync('./package.json', 'utf8'))

const config: UserConfig = defineConfig({
  entry: ['src/index.ts', 'src/index.node.ts'],
  platform: 'neutral',
  deps: { neverBundle: /^node:/ },
  target: 'es2024',
  dts: true,
  define: { __VERSION__: JSON.stringify(version) },
})

export default config
