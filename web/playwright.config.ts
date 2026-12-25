import { defineConfig, devices } from '@playwright/test';
import { API_URL, WEB_URL } from './tests/e2e/environment.ts';

/**
 * End-to-end journeys (docs/test-plans/E2E-TEST-PLAN.md): `npm run e2e`. They use the built web application, the real API and
 * a database of their own that is created again for every run. PHARMACY_E2E_BUILT=1 uses the web application and API that are already built. The PostgreSQL server must be running (tools/db-local).
 */
export default defineConfig({
  testDir: './tests/e2e',
  testMatch: '*.e2e.ts', // not *.test.ts, which belongs to vitest
  globalSetup: './tests/e2e/setup.ts',
  outputDir: './node_modules/.tmp/e2e',
  workers: 2,
  forbidOnly: true,
  timeout: 60_000,
  expect: { timeout: 10_000 },
  use: { ...devices['Desktop Chrome'], baseURL: WEB_URL, trace: 'retain-on-failure', screenshot: 'only-on-failure' },
  projects: [
    { name: 'ar', use: { locale: 'ar-EG' } },
    { name: 'en', use: { locale: 'en-GB' } },
  ],
  webServer: [
    { command: 'node tests/e2e/start-api.ts', url: `${API_URL}/health/live`, timeout: 300_000, reuseExistingServer: false },
    { command: `${process.env.PHARMACY_E2E_BUILT ? '' : 'npm run build && '}npx vite preview --port ${new URL(WEB_URL).port} --strictPort`, url: WEB_URL, timeout: 180_000, reuseExistingServer: false, env: { PHARMACY_API_URL: API_URL } },
  ],
});
