import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'

// https://vite.dev/config/
export default defineConfig({
  plugins: [react()],
  // Middleware-mode test servers run with configFile:false and a different
  // dependency graph. Keep their prebundles away from the live Canvas store.
  cacheDir: 'node_modules/.vite-client',
  optimizeDeps: { include: ['three', '@react-three/fiber', '@react-three/drei'] },
})
