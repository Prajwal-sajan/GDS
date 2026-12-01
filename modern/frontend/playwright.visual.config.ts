import { defineConfig } from "@playwright/test";

// CI visual regression. Baselines are Linux-rendered (pinned image mcr.microsoft.com/playwright:v1.55.1-noble, the same
// container the `visual-regression` CI job runs in) and committed under e2e/visual-baselines.spec.ts-snapshots.
// Serves the production build (npm run build) via e2e/visual-server.mjs; the API must be on JOURNEYOS_API.
// Regenerate intentionally: modern/scripts/visual-baselines.ps1 (Docker) — never from a Windows/macOS host.
export default defineConfig({
  testDir: "./e2e",
  testMatch: "visual-baselines.spec.ts",
  timeout: 60_000,
  expect: { toHaveScreenshot: { maxDiffPixelRatio: 0.01, animations: "disabled", caret: "hide" } },
  use: { baseURL: `http://127.0.0.1:${process.env.VISUAL_PORT ?? 4173}`, viewport: { width: 1366, height: 768 }, deviceScaleFactor: 1, locale: "en-IN", timezoneId: "Asia/Kolkata" },
  webServer: { command: "node e2e/visual-server.mjs", url: `http://127.0.0.1:${process.env.VISUAL_PORT ?? 4173}`, reuseExistingServer: false, timeout: 30_000 },
  projects: [{ name: "chromium", use: { browserName: "chromium" } }],
  reporter: [["line"]],
});
