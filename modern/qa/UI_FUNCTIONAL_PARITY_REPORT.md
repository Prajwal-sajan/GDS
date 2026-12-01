# UI Functional Parity Report

| Measure | Value | Source |
|---|---|---|
| Interactive controls inventoried | 986 | `COMPLETE_UI_TEST_INVENTORY.csv` (`ui-inventory.mjs`) |
| Controls referenced by an e2e spec | 162 (16.4%) | same |
| E2E scenarios | 31, all passing | `qa/evidence/test-runs.csv` |
| API endpoints exercised by at least one test | see `REQUIREMENTS_TEST_TRACEABILITY_MATRIX.csv` | `traceability.mjs` |
| Visual parity regions within 1% | 283 / 288 | `VISUAL_REGRESSION_REPORT.md` |

## Covered end to end in the browser
- Login
- Schedules: Block workspace, seat block/unblock with confirmation (DEF-006)
- Trips deep links (DEF-008)
- Team access create (DEF-002)
- Integrations
- Agent sell flow
- Concurrent agents
- Daily ops performance
- Accounts screens

## Status
- **Implemented-unverified for 83.6% of controls.**
  - Most of these controls are backed by API endpoints that are now tested at API level.
  - They are not clicked in a browser test.
- The gap is reported, not hidden. Raising browser coverage is a follow-up item.
