import { defineConfig } from 'vitest/config';

export default defineConfig({
  server: {
    port: 3001,
    strictPort: true,
    proxy: {
      '/api': {
        target: 'http://127.0.0.1:5000',
        changeOrigin: true
      }
    }
  },
  preview: {
    port: 4173,
    strictPort: true,
    proxy: {
      '/api': {
        target: process.env.VITE_API_TARGET || 'http://127.0.0.1:5000',
        changeOrigin: true
      }
    }
  },
  test: {
    environment: 'jsdom',
    restoreMocks: true,
    globals: true,
    exclude: ['e2e/**', 'e2e-live/**', 'e2e-visual/**', 'visual-qa-results/**', 'node_modules/**', 'dist/**']
  }
});
