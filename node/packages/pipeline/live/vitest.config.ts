import { playwright } from '@vitest/browser-playwright'
import { defineConfig } from 'vitest/config'

const { EYEPOP_API_KEY = '', EYEPOP_URL = '' } = process.env

export default defineConfig({
  define: { __VERSION__: '"live"' },
  test: {
    root: import.meta.dirname,
    testTimeout: 180_000,
    env: { EYEPOP_API_KEY, EYEPOP_URL },
    projects: [
      { extends: true, test: { name: 'node' } },
      {
        extends: true,
        test: {
          name: 'browser',
          browser: {
            enabled: true,
            headless: true,
            provider: playwright(),
            instances: [{ browser: 'chromium' }],
            screenshotFailures: false,
          },
        },
      },
    ],
  },
})
