import { defineConfig, devices } from '@playwright/test';

const RUN_ID = process.env.VISUAL_QA_RUN_ID || 'latest';
const VIDEO_MODE = (process.env.VISUAL_QA_VIDEO_MODE || 'retain-on-failure') as 'off' | 'retain-on-failure' | 'on';

/**
 * Phase 7.7.2 — Dedicated Automated Visual QA Playwright Configuration.
 * Kept strictly separate from functional e2e/ (playwright.config.ts) and
 * live regression e2e-live/ (playwright.live.config.ts).
 *
 * Uses pinned Chromium as the deterministic visual comparison browser.
 * Never intercepts or mocks live business APIs in specs/.
 */
export default defineConfig({
  testDir: './e2e-visual',
  outputDir: `visual-qa-results/${RUN_ID}/playwright-artifacts`,
  timeout: 120000,
  fullyParallel: false,
  retries: 0,
  workers: 1,
  reporter: [['list']],
  use: {
    baseURL: process.env.VISUAL_QA_BASE_URL || 'http://127.0.0.1:3001',
    actionTimeout: 10000,
    trace: 'retain-on-failure',
    video: VIDEO_MODE === 'on' ? 'on' : VIDEO_MODE === 'off' ? 'off' : 'retain-on-failure',
    screenshot: 'off', // Managed explicitly by e2e-visual capture helpers
    colorScheme: 'light',
    reducedMotion: 'reduce',
    locale: 'en-US',
    timezoneId: 'UTC',
  },
  projects: [
    {
      name: 'visual-selftest',
      testDir: './e2e-visual/self-tests',
      use: {
        ...devices['Desktop Chrome'],
        ...(process.env.CI ? {} : { channel: 'chrome' }),
        video: 'off',
        trace: 'off',
      },
    },
    {
      name: 'visual-pilot',
      testDir: './e2e-visual/specs',
      use: {
        ...devices['Desktop Chrome'],
        ...(process.env.CI ? {} : { channel: 'chrome' }),
      },
    },
  ],
});
