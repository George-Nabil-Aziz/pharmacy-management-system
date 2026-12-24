import tailwindcss from '@tailwindcss/vite';
import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

// https://vite.dev/config/
export default defineConfig({
  plugins: [react(), tailwindcss()],
  // Same origin for the page and the API, so the SameSite=Strict refresh cookie works in development as in production.
  server: {
    proxy: { '/api': process.env.PHARMACY_API_URL ?? 'http://localhost:5080' },
    // serverCatalogs.test.ts compares the translations with lists in the C# source.
    fs: process.env.VITEST ? { allow: ['..'] } : {},
  },
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/vitest-setup.ts'],
    globals: false,
    testTimeout: 20_000,
  },
});
