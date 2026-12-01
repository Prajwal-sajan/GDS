# Regenerates (or verifies) the CI visual baselines inside the same Linux Playwright image CI uses, so font rasterisation matches.
# Prereqs: API running on :5080 against a DB seeded with `import-legacy data/db.json demo 2026-11-18` (see modern-ci.yml visual-regression).
# Usage:  pwsh modern/scripts/visual-baselines.ps1            -> verify
#         pwsh modern/scripts/visual-baselines.ps1 -Update    -> rewrite e2e/visual-baselines.spec.ts-snapshots/*-linux.png
param([switch]$Update, [int]$ApiPort = 5080)
$img = "mcr.microsoft.com/playwright:v1.55.1-noble"
$fe = (Resolve-Path "$PSScriptRoot/../frontend").Path
$upd = if ($Update) { "--update-snapshots" } else { "" }
$cmd = "npm ci --no-audit --no-fund && npm run build && JOURNEYOS_API=http://host.docker.internal:$ApiPort npx playwright test -c playwright.visual.config.ts $upd"
# node_modules lives in an anonymous volume so the Linux install never clobbers the Windows one.
docker run --rm --add-host=host.docker.internal:host-gateway -v "${fe}:/work" -v /work/node_modules -w /work --ipc=host $img bash -lc $cmd
exit $LASTEXITCODE
