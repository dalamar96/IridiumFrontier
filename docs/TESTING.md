# Testing and measured results

Figures below were measured on 2026-12-24, on one Windows 11 machine with .NET SDK 11.0.101 targeting
`net10.0` (runtime 10.0.16). Timings will differ on other hardware.

## Automated tests

```powershell
dotnet restore
dotnet build --no-restore
dotnet test --no-build
```

| Project | Passed | Failed | Covers |
| --- | --- | --- | --- |
| `IridiumFrontier.Engine.Tests` | 77 | 0 | Random streams, world generation, draft, development, production, market, upkeep, events, scoring, determinism, ledger conservation, invariants |
| `IridiumFrontier.Integration.Tests` | 56 | 0 | SQLite migration and persistence, revision conflicts, replay, simulator command line, web pages and API, model client and parser with a fake server |

The build had 0 warnings and 0 errors. `dotnet list package --vulnerable --include-transitive`
reported no vulnerable packages. No automated test needs a live model.

## Manual and end-to-end checks

* **Fresh install:** a copy without build output or data, with an empty NuGet cache, restored, built,
  passed all 133 tests, created a new database on first start and served the new-colony page.
* **`Start-Frontier.ps1`:** readiness check, custom port, custom database, `-NoBrowser`, loopback-only
  listener, a clear error when the port is busy, and a clean script exit when the server stops.
  Ctrl+C itself and automatic browser opening were not exercised.
* **`Run-Simulation.ps1`:** single game, batch with exports, exit code 0 on success and 2 for an
  unknown strategy.
* **Browser play-through** (headless Edge, real mouse and keyboard input): a full 20-round game
  including plan, check, submit, market orders, buy and build, leave and resume, results and replay
  verification; observer controls; research page; a 420 px wide layout without horizontal scrolling.
  Problems found and fixed along the way are not repeated here.
* **Persistence:** 5 games sampled from the 100-game batch replayed with matching hashes (40 phases
  each). CSV and JSON exports had the same row count. A backup opened and listed its games.

## Live model

LM Studio on `127.0.0.1:1234` with `google/gemma-4-e4b`, seed 2026 or 12345, 8 rounds.

| Run | MaxTokens / timeout | LLM calls (fallbacks) | Hybrid calls (fallbacks) | Mean latency |
| --- | --- | --- | --- | --- |
| Command line | 1024 / 45 s | 16 (14) | 12 (2) | 12.5 s / 9.0 s |
| Web UI: human, Balanced, LLM, Hybrid | 4096 / 120 s | 16 (0) | 12 (0) | 14.1 s / 9.1 s |

The first run's fallbacks were replies cut off at the token limit: this model's reasoning counts
against `max_tokens`. The second run completed with no fallbacks, no refused model commands, no
browser errors and a matching replay (16 phases). Final scores were Balanced 1951, Hybrid 1836,
LLM 1424 and the scripted human seat 1080. One or two games do not show which controller is stronger.

## Balance observations

Policy version 1.2, ruleset `frontier-1.0`, 20 rounds, 4 seats.

**Persisted batch**, seeds 1000–1099, not paired: 91 completed, 9 collapsed, 0 failed; 46 s of game
time (16 ms mean in memory per game); database 93 MB.

| Strategy | Mean score | Median | Outright wins | Mean shortages |
| --- | --- | --- | --- | --- |
| Industrialist | 2839 | 2822 | 65 | 0 |
| Balanced | 2536 | 2524 | 26 | 0 |
| Conservative | 1098 | 1066 | 0 | 0 |
| Random | 490 | 484 | 0 | 45.2 |

**Paired**, 50 seeds × 4 seat rotations (seeds from 5000), so 200 games each:

| Line-up | Completed / collapsed | Mean score |
| --- | --- | --- |
| balanced, industrialist, conservative, random | 172 / 28 | Industrialist 2830, Balanced 2564, Conservative 1095, Random 493 |
| balanced, industrialist, conservative, balanced | 200 / 0 | Industrialist 4687, Balanced 4059, Conservative 2063 |

* Every collapse seen in these runs included a random seat; the line-up without one had none.
* A random seat lowers everyone else's scores considerably.
* Conservative never won. Industrialist beats Balanced on average.
* Mean round-20 reference prices in the persisted batch (99 games that played round 20): Provisions
  11.1 (opening 22), Power 8.0 (18), Alloy 16.4 (32), Catalyst 37.9 (55). Sustained surplus still
  pushes prices down.

Two changes came out of earlier measurements: a seeded starting initiative and varied parcel choice
(one seat had been winning far more often with identical policies), and sell floors in the strategies
(prices had fallen close to 1). Neither changed the rules in [GAME_RULES.md](GAME_RULES.md) beyond
who leads the first round.

## Not verified

* Building with a .NET 10 SDK, or opening the solution in Visual Studio.
* `meta/muse-glimmer`, or any model other than `google/gemma-4-e4b`.
* The Titan and Leviathan machines. The settings files are examples.
* Screen-reader use and browsers other than Edge.
* The **Download JSON** button and the "LLM" controller label were added after the browser runs.
  The JSON endpoint has an automated test; neither was looked at in a browser.

## Checking a model on Titan or Leviathan

1. In LM Studio load the model and start the server.
2. Copy `docs/settings/appsettings.<machine>.example.json` to
   `src/IridiumFrontier.Web/appsettings.Local.json` and set `Model` from
   `http://127.0.0.1:1234/v1/models`.
3. Start the app, open **New colony** and press **Test model connection**.
4. Play an 8-round game with an LLM and a Hybrid seat. The player list marks any fallback.
5. If replies are cut off, raise `MaxTokens`. If they time out, raise `TimeoutSeconds`.
