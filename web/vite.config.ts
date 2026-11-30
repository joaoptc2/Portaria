import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// O build vai direto para o wwwroot do Portal: um único processo serve API, hubs e o app.
export default defineConfig({
  plugins: [react()],
  build: {
    outDir: '../src/Portaria.Portal/wwwroot',
    emptyOutDir: true,
  },
  server: {
    port: 5173,
    proxy: {
      '/api': 'http://localhost:5080',
      '/hubs': { target: 'http://localhost:5080', ws: true },
    },
  },
})
