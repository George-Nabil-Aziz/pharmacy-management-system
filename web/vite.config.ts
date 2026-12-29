import { Agent } from 'node:http';
import tailwindcss from '@tailwindcss/vite';
import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

// Only files of our own origin (SECURITY-ARCHITECTURE §10.1). In the page itself, so it holds whatever web server serves it;
// that server adds the headers a page cannot set (DEPLOYMENT-ARCHITECTURE §4.1). Pictures and PDF files of prescriptions are blobs.
const CONTENT_SECURITY_POLICY =
  "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data: blob:; font-src 'self'; connect-src 'self'; frame-src blob:; object-src 'none'; base-uri 'none'; form-action 'self'";

// https://vite.dev/config/
export default defineConfig({
  plugins: [
    react(),
    tailwindcss(),
    {
      name: 'content-security-policy',
      apply: 'build', // the development server needs scripts inside the page
      transformIndexHtml: (html) => html.replace('<meta charset="UTF-8" />', (charset) => `${charset}\n    <meta http-equiv="Content-Security-Policy" content="${CONTENT_SECURITY_POLICY}" />`),
    },
  ],
  // Same origin for the page and the API, so the SameSite=Strict refresh cookie works in development as in production.
  server: {
    // The Host header stays that of the page, because the API compares it with the origin (ADR-005 §4.4).
    // Connections are kept, because Node 24.15 on Windows sometimes crashes when it opens thousands of them (E2E-TEST-PLAN §5.1).
    proxy: {
      '/api': { target: process.env.PHARMACY_API_URL ?? 'http://localhost:5080', changeOrigin: false, agent: new Agent({ keepAlive: true }) },
      '/hubs': { target: process.env.PHARMACY_API_URL ?? 'http://localhost:5080', changeOrigin: false, ws: true }, // the open line for notifications; also for `vite preview`
    },
    // serverCatalogs.test.ts compares the translations with lists in the C# source.
    fs: process.env.VITEST ? { allow: ['..'] } : {},
  },
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/vitest-setup.ts'],
    css: true, // contrast.test.ts reads the colours
    globals: false,
    testTimeout: 20_000,
  },
});
