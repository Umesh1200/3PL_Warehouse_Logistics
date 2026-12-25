import { defineConfig } from 'vitest/config';

export default defineConfig({
  server: {
    port: 3001,
    strictPort: true,
    watch: {
      ignored: ['**/visual-qa-results/**', '**/playwright-report/**', '**/test-results/**'],
    },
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
  build: {
    rollupOptions: {
      output: {
        manualChunks(id) {
          const normalized = id.replace(/\\/g, '/');
          if (
            normalized.includes('/node_modules/react/') ||
            normalized.includes('/node_modules/react-dom/') ||
            normalized.includes('/node_modules/scheduler/')
          ) {
            return 'vendor-react';
          }
          if (normalized.includes('/node_modules/@radix-ui/')) {
            return 'vendor-radix';
          }
          if (normalized.includes('/node_modules/lucide-react/')) {
            return 'vendor-lucide';
          }
          return undefined;
        },
      },
    },
  },
  test: {
    environment: 'jsdom',
    restoreMocks: true,
    globals: true,
    exclude: ['e2e/**', 'e2e-live/**', 'e2e-visual/**', 'visual-qa-results/**', 'node_modules/**', 'dist/**']
  }
});
