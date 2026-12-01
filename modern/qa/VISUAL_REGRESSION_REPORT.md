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
- CI-enforced visual regression with committed baselines: **Not started**. The baselines are too large for the repository, so they need an artefact store.
- The regions above 1% need individual review before they can be accepted as intended differences.
