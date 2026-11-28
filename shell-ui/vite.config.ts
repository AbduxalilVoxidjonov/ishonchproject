import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// Natija IshonchDesktop/Shell/wwwroot ga yoziladi va exe ichiga joylanadi (EmbeddedResource).
// Fayl nomlari doimiy (hash'siz): C# tomoni ularni aniq nom bilan topadi, internet kerak emas.
export default defineConfig({
  plugins: [react()],
  base: './',
  build: {
    outDir: '../IshonchDesktop/Shell/wwwroot',
    emptyOutDir: true,
    assetsInlineLimit: 0,
    rollupOptions: {
      output: {
        entryFileNames: 'app.js',
        chunkFileNames: 'app-[name].js',
        assetFileNames: 'app[extname]',
      },
    },
  },
  server: { port: 5180 },
  test: { environment: 'node' },
});
