# Architecture

A modular monolith. Arrows point at what a project depends on.

```text
Web ───────┐
Simulator ─┴─> Application ─> Engine ──┐
                    │───────> Players ─┤
                    │───────> AI ──────┼─> Core
                    └───────> Data ────┘
```

| Project | Holds |
| --- | --- |
| Core | Ruleset, immutable state, commands, observations, contracts, PCG32, canonical JSON, shared formulas |
| Engine | World generation, phase state machine, development, production, market, upkeep, events, turn coordinator, replay |
| Players | Balanced, Industrialist, Conservative and Random controllers; forecasts |
| AI | LM Studio client, strict parser, LLM and Hybrid controllers |
| Data | EF Core model, migrations, `GameStore` |
| Application | `GameSessionService`, simulation and batch runners, exports, controller factory |
| Web | MVC pages, JSON API, SignalR change notices, local CSS and JavaScript |
| Simulator | Command-line front end |

`Application` is an addition to the suggested layout so that Web and Simulator share one session
service instead of each orchestrating Engine and Data themselves.

## How a phase resolves

1. `GameSessionService` loads the latest snapshot and checks the expected revision.
2. `TurnCoordinator` asks every automatic seat for a decision from that same snapshot. It assigns
   seat, round, phase and decision id itself, so a controller cannot choose its identity.
3. `GameEngine.ResolvePhase` validates every envelope and returns the next state, events, outcomes,
   orders, trades, hub flows, metrics and a state hash. It does no I/O.
4. `GameStore.CommitAsync` writes all of it in one transaction, guarded by the revision. No
   transaction is open while anything is deciding.

A malformed envelope never advances the game. A legal envelope with an impossible command (parcel
taken, not enough credits) advances, records the refusal and charges nothing.

## Determinism

* Integer arithmetic only, with overflow checking enabled.
* PCG32 with separate streams for the world, events, the starting initiative and each seat. Stream
  state is part of the game state, so it is in every snapshot.
* Canonical JSON sorts object properties by name; the state hash is SHA-256 of that text.
* Replay applies recorded decisions to the recorded initial state. It never calls a controller.
* A controller sees only a `PlayerObservation`. Its `DecisionSeed` comes from the seat's own stream
  and reveals nothing about the game seed or future events.

Changing any rule or engine behaviour can change hashes. Saved games carry their ruleset, but not
the engine code, so an engine change can make an older game fail replay. Bump the ruleset version
and keep the old behaviour if old replays must keep verifying.

## Storage

One file, `Data/frontier.db` (override with `--db`, `Database:Path` or `IRIDIUM_DB`), in WAL mode
with foreign keys on and a 5 s busy timeout. Full state is stored as a snapshot per phase; the other
tables are append-only history. Inventory and map are not duplicated into writable tables.

Tables: Games, Players, GameSnapshots, PlayerDecisions, GameEvents, MarketOrders,
MarketTransactions, EconomicFlows, PriceHistory, RoundMetrics, Experiments, ExperimentRuns,
ModelCalls. Refused submissions are kept in PlayerDecisions with `Accepted = 0`.

A 20-round, 4-player game takes about 1.1 MB.

## Web security

Loopback only (the app refuses other addresses), host filtering, antiforgery on every
state-changing request, a `default-src 'self'` content security policy, no CDN assets. There are no
accounts. The browser only ever receives the human seat's view, or public data for a spectator.
The inference address comes from server configuration, never from a request.

## Learning between games

Model seats receive a `SeatBriefing` (recent moves and lessons) alongside the observation. It is built
by the session or simulation from the engine's own records and never enters game state, so replay is
unaffected. `LearningService` assigns lessons when a game is created, scores them by the seat's final
score relative to the table average, and asks `ILessonWriter` for new ones from facts computed from
the database. Lessons, assignments and reviews are three tables added by the `Learning` migration.
