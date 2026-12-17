import react from '@vitejs/plugin-react'
import { defineConfig } from 'vite'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
  build: {
    // The C# server (UDrive.csproj in the parent folder) serves this directory.
    outDir: '../wwwroot',
    emptyOutDir: true,
    // Readable output: plain file names (no content hashes) and unminified CSS.
    cssMinify: false,
    rolldownOptions: {
      output: {
        entryFileNames: 'assets/[name].js',
        chunkFileNames: 'assets/[name].js',
        assetFileNames: 'assets/[name][extname]',
      },
    },
  },
  server: {
    // `npm run dev`: forward API calls to the C# server started with `dotnet run`.
    proxy: {
      '/api': 'http://localhost:5000',
    },
  },
})
