import { defineConfig, devices } from '@playwright/test';

/**
 * R04 Live-Backend Playwright Verification Configuration.
 * Connects to a real running ASP.NET Core WebApi + PostgreSQL 16 + Redis 7 instance
 * via Vite preview proxy (http://127.0.0.1:4174 -> http://127.0.0.1:5000).
 * Zero API mocks or route interceptions are permitted in e2e-live tests.
 */
export default defineConfig({
  testDir: './e2e-live',
  timeout: 120000,
  fullyParallel: false,
  retries: 0,
  workers: 1,
  reporter: process.env.CI
    ? [['list'], ['html', { open: 'never' }], ['github']]
    : [['list'], ['html', { open: 'never' }]],
  use: {
    baseURL: process.env.PLAYWRIGHT_LIVE_BASE_URL || 'http://127.0.0.1:4174',
    actionTimeout: 10000,
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
  },
  webServer: {
    command: 'npx vite preview --port 4174 --strictPort --host 127.0.0.1',
    port: 4174,
    reuseExistingServer: !process.env.CI,
    stdout: 'pipe',
    stderr: 'pipe',
    timeout: 120000,
  },
  projects: [
    {
      name: 'chromium',
      use: {
        ...devices['Desktop Chrome'],
        ...(process.env.CI ? {} : { channel: 'chrome' }),
      },
    },
  ],
});
