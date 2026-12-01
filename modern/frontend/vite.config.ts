import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";

const api = process.env.JOURNEYOS_API ?? "http://localhost:5080";

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    // Pre-transform every source module at startup so the first click on any tab is not waiting on the dev compiler.
    warmup: { clientFiles: ["./src/main.tsx", "./src/**/*.tsx", "./src/**/*.ts"] },
    proxy: { "/api": api, "/redbus": api, "/health": api, "/hubs": { target: api, ws: true } },
  },
});
