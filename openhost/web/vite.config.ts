import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// `npm run build` writes into the panel's wwwroot, so the panel serves the UI itself.
// `npm run dev` proxies API calls to a panel started with `dotnet run` (https://localhost:5001).
export default defineConfig({
  plugins: [react()],
  build: { outDir: '../src/OpenHost.Panel/wwwroot', emptyOutDir: false, chunkSizeWarningLimit: 1600 },
  server: {
    proxy: { '/api': { target: 'https://localhost:5001', secure: false } },
  },
})
