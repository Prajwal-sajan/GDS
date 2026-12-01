# Performance Test Report

Tool: `qa/scripts/load.mjs` (Node 20, closed-loop workers, no dependencies). Raw results: `qa/evidence/performance.csv`.
Target: **a single local dev instance**: the Windows workstation running the API (Development build via `dotnet run`), PostgreSQL and Redis, with the load generator on the same host.
These numbers are a regression baseline. They are **not** a production capacity statement, which is Not verified: it needs a
production-shaped environment (Release build, separate DB host, network latency, multiple API replicas).

## Run 2026-12-01: 16 workers × 20 s (write flow: 8 workers × 15 s)
| Scenario | Requests | RPS | P50 ms | P95 ms | P99 ms | Max ms | 5xx | 429 |
|---|---|---|---|---|---|---|---|---|
| OTA search | 53,439 | 2,672 | 5.0 | 9.4 | 25.5 | 62 | 0 | 0 |
| OTA seat layout | 49,130 | 2,457 | 5.8 | 9.1 | 11.8 | 11,120* | 0 | 0 |
| Admin trips list (`/legacy/trips`) | 29,082 | 1,454 | 10.6 | 16.0 | 19.1 | 58 | 0 | 0 |
| Admin trip sheets list | 29,829 | 1,492 | 10.1 | 15.3 | 22.6 | 71 | 0 | 0 |
| OTA block → confirm → cancel (same trip, contended) | 234 | 15.6 | 516 | 621 | 1,251 | 1,307 | 0 | 0 |

\* There was one outlier of about 11 s, consistent with a first-request cache/JIT warm-up in the Development build. It was not reproduced in other scenarios. **Open item:** confirm with a warm-up phase.

Write flow: 219 bookings were confirmed and cancelled. 15 blocks were correctly rejected with 409 because another worker took the seat. There were no 5xx.

## Method notes (honest scope)
- **Rate limiting.** The first run hit the production partner limit (`RedBus:RatePerMinute` = 600/min per IP), and **99% of OTA calls were 429**. Those latencies were discarded as invalid.
  - The run above raised the limit **on the local load-test instance only**.
  - The script now excludes 429s from the percentiles and reports them separately.
  - Production configuration is unchanged.
- **Write path.** Each iteration is 4 sequential calls: layout, block, confirm, cancel. All 8 workers contend for one trip, so they serialize on the trip row lock (`FOR UPDATE`). The ~0.5 s per iteration is therefore a contention figure for a single hot departure, not an aggregate throughput limit.
- **Test data.** The write scenario leaves cancelled "Load Test" bookings in the target database. Never point it at production.

## Not done
- Soak test (≥1 h), memory/GC profile, DB connection-pool saturation, Redis-down degradation under load.
- Multi-trip write throughput.
- Frontend Web Vitals.
