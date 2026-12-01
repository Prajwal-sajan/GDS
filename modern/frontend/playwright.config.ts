import { defineConfig } from "@playwright/test";

// Requires the API on JOURNEYOS_API (default http://localhost:5080). For certification evidence use the isolated,
// anonymised stack: modern/scripts/cert-env.ps1, then JOURNEYOS_API=http://127.0.0.1:5081 E2E_PORT=5174.
const port = Number(process.env.E2E_PORT ?? 5173);
export default defineConfig({
  testDir: "./e2e",
  testIgnore: ["parity/**", "visual-baselines.spec.ts"], // parity needs the legacy server; visual baselines run in Linux CI (playwright.visual.config.ts)
  timeout: 30_000,
  use: { baseURL: `http://localhost:${port}`, trace: "retain-on-failure" },
  webServer: { command: `npm run dev -- --strictPort --port ${port}`, url: `http://localhost:${port}`, reuseExistingServer: true, timeout: 60_000 },
  projects: [{ name: "chromium", use: { browserName: "chromium" } }],
});
