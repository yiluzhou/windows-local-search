/// <reference types="vitest/config" />
import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";
import tailwindcss from "@tailwindcss/vite";
import { fileURLToPath, URL } from "node:url";

// Dev: `pnpm dev` serves on 5173 and proxies /api to the .NET host (default 127.0.0.1:47800).
const hostUrl = process.env.LOCALSEARCH_HOST_URL ?? "http://127.0.0.1:47800";

export default defineConfig({
  plugins: [react(), tailwindcss()],
  resolve: {
    alias: { "@": fileURLToPath(new URL("./src", import.meta.url)) },
  },
  server: {
    host: "127.0.0.1",
    port: 5173,
    strictPort: true,
    proxy: {
      "/api": { target: hostUrl, changeOrigin: true },
      "/auth": { target: hostUrl, changeOrigin: true },
    },
  },
  build: {
    outDir: fileURLToPath(new URL("../LocalSearch.App/wwwroot", import.meta.url)),
    emptyOutDir: true,
    sourcemap: false,
    chunkSizeWarningLimit: 1200,
  },
  test: {
    environment: "jsdom",
    globals: false,
  },
});
