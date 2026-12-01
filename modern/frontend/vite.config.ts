import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";
import { journeyOsRecolor } from "./build/recolor";

// 127.0.0.1, not "localhost": on Windows localhost resolves to ::1 first and each new connection waited ~300 ms for the IPv4 fallback.
const api = process.env.JOURNEYOS_API ?? "http://127.0.0.1:5080";

export default defineConfig({
  plugins: [journeyOsRecolor(), react()],
  server: {
    // Listen on IPv6 and IPv4 so a browser opening http://localhost:5173 connects immediately on either stack.
    host: "::",
    port: 5173,
    // Pre-transform every source module at startup so the first click on any tab is not waiting on the dev compiler.
    warmup: { clientFiles: ["./src/main.tsx", "./src/**/*.tsx", "./src/**/*.ts"] },
    proxy: { "/api": api, "/redbus": api, "/health": api, "/hubs": { target: api, ws: true } },
  },
});
