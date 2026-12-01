# Visual Regression Report (Legacy vs React)

- **Method.** Playwright captures the same region in the legacy app and the React app at the same viewport, then counts differing pixels.
- **Evidence.** `docs/modernization/qa/parity/results.json`, plus per-region `*.legacy.png`, `*.react.png`, `*.diff.png` and `*.side-by-side.png`.
  - This evidence is a **local artefact and is not committed**: binary churn, over 600 images.

## Results (288 regions)
| Measure | Count | Share |
|---|---|---|
| Pixel-identical | 236 | 81.9% |
| ≤ 1% differing pixels | 283 | 98.3% |
| ≤ 5% differing pixels | 286 | 99.3% |
| Size mismatch | 1 | |

## Largest differences
| Region | Diff |
|---|---|
| `page-V013` viewport | 7% |
| `route-editor-view` pickup card info | 5% |
| `shell-settings-menu` menu | 3% |
| `page-V014`, `page-V001` viewport | 2% |

## Status
- Parity measurement: **Verified (local)**.
- CI-enforced visual regression of the React app: **Implemented; locally Verified, CI run not yet observed**. See below.

## CI visual regression (React self-baselines)
This guards against layout and styling regressions in the React app. It says nothing about legacy parity, which is the section above.

- **Spec:** `frontend/e2e/visual-baselines.spec.ts`. It covers 15 screens: sign-in, trips, schedules, routes, CRM, vehicles, coaches, staff, accounts analytics/reports/receivables, daily ops, settings about/configuration/team-access.
- **Config:** `frontend/playwright.visual.config.ts`. 1366×768, `Asia/Kolkata`, `en-IN`, animations off, tolerance 1% of pixels. It serves the production build (`dist/`) through `e2e/visual-server.mjs`.
- **Determinism:**
  - Data comes from `import-legacy data/db.json demo 2026-11-18` into a fresh database.
  - The browser clock is frozen at 2026-11-20 09:00 IST.
  - The signed-in user, `<time>` elements, `[data-volatile]` and relative timestamps are masked.
- **Platform:** baselines are rendered in the pinned image `mcr.microsoft.com/playwright:v1.55.1-noble`. They are committed under `e2e/visual-baselines.spec.ts-snapshots/*-linux.png`: 15 files, about 2.6 MB.
- **Regenerate:** `pwsh modern/scripts/visual-baselines.ps1 -Update -ApiPort <port>`. Do this deliberately, and only after reviewing the diff.
- **CI:** job `visual-regression` in `.github/workflows/modern-ci.yml`. It uses Postgres and Redis service containers, migrates, imports, starts the API, then runs the same container image. Diffs are uploaded as `visual-diffs` on failure.
- **Evidence:**
  - Generation run: 15 written.
  - Immediate verify run against the committed baselines: **15/15 passed**, showing the result is reproducible.
- **Residual risk:**
  - The CI job has not yet been observed green on GitHub.
  - Server-side "today" is not frozen. Screens whose API defaults to the server date could drift. The verify run did not show this, but a run on a later date might.
  - If drift appears, mask the region or pin the date in the URL. Don't widen the tolerance.
- The regions above 1% need individual review before they can be accepted as intended differences.
