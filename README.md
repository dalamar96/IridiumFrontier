# Iridium Frontier

A local, single-player science-fiction economic strategy game and simulation lab. You run a frontier
enterprise against computer opponents, or watch them play each other. ASP.NET Core MVC, SQLite and a
command-line simulator on .NET 10. No accounts, cloud services or AI model needed.

* Rules: [docs/GAME_RULES.md](docs/GAME_RULES.md)
* Design: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)
* Test and balance results: [docs/TESTING.md](docs/TESTING.md)
* Next work: [docs/ROADMAP.md](docs/ROADMAP.md)

## Requirements

Windows 11 and the .NET 10 SDK (a newer SDK also works as long as the ASP.NET Core 10 runtime is
installed). PowerShell for the scripts.

## Play

```powershell
.\scripts\Start-Frontier.ps1            # builds, starts on http://127.0.0.1:5150 and opens it
.\scripts\Start-Frontier.ps1 -Port 5200 -NoBrowser
```

Stop with Ctrl+C. If PowerShell blocks the script, run it with
`pwsh -ExecutionPolicy Bypass -File .\scripts\Start-Frontier.ps1`.

### A first game

1. **New colony**: keep the defaults (you against Balanced, Industrialist and Conservative) and
   press *Land the settlers*.
2. **Planning**: click your parcel (outlined, badge 1), choose *Plan: Hydroponic Farm* in the
   inspector, then *Check plan* and *Submit plan*.
3. **Market**: you now have surplus. Add orders (for example buy Alloy at the hub's asking price,
   sell spare Power at its bid), then *Submit orders*.
4. From round 2, buy a parcel and build on it in the same plan. Keep at least 3 Provisions each
   round, and keep your facilities powered.
5. Close the page whenever you like. **Colonies** lists saved games with *Resume*.
6. After round 20 the results show rank, net worth, adjusted score, shortages and market summary.
   *Verify replay* re-runs the recorded decisions and compares every state hash.

Choose no human seat to watch a game with *Step phase*, *Step round* or *Run*.

## Build and test

```powershell
dotnet restore
dotnet build --no-restore
dotnet test --no-build
```

## Simulate

```powershell
dotnet run --project src/IridiumFrontier.Simulator -- run --seed 12345 --players 4 --rounds 20
dotnet run --project src/IridiumFrontier.Simulator -- batch --seed 1000 --games 100 --rounds 20 --output ./Data/experiments
dotnet run --project src/IridiumFrontier.Simulator -- batch --seed 5000 --games 50 --paired --no-persist
dotnet run --project src/IridiumFrontier.Simulator -- list
dotnet run --project src/IridiumFrontier.Simulator -- replay --game-id <game-id>
dotnet run --project src/IridiumFrontier.Simulator -- export --game-id <game-id> --output ./Data/game.csv    # or .json

.\scripts\Run-Simulation.ps1 -Seed 1000 -Games 100 -OutputDirectory .\Data\experiments
```

`--strategies` takes a comma list of `balanced`, `industrialist`, `conservative`, `random`, `llm`,
`hybrid`. `--paired` plays each seed once per seat rotation, which removes starting-position bias;
use it to compare strategies. Exit codes: 0 ok, 1 failure, 2 bad arguments, 3 replay mismatch,
130 cancelled. Exports are `config.json`, `summary.json`, `runs.csv`, `players.csv`, `rounds.csv`.

## Data, backup and restore

The database is `Data/frontier.db` in the repository (or set `--db`, `Database:Path`, or the
`IRIDIUM_DB` variable). Migrations apply automatically at start and never reset data. Persisted games
take about 1 MB each, so use `--no-persist` for large batches.

```powershell
# Safe while the app is running (uses SQLite's backup API; will not overwrite)
dotnet run --project src/IridiumFrontier.Simulator -- backup --output D:\Backups\frontier-backup.db
```

To restore: stop the app, move `frontier.db`, `frontier.db-wal` and `frontier.db-shm` aside, copy the
backup to `Data/frontier.db`, and start again. Do not copy a live database file by hand.

To change the schema:

```powershell
dotnet tool restore
dotnet ef migrations add <Name> --project src/IridiumFrontier.Data -o Migrations
```

## Local model (optional)

Off by default. To enable it, start LM Studio's server, then copy the example for your machine from
[docs/settings](docs/settings) to `src/IridiumFrontier.Web/appsettings.Local.json` (ignored by Git)
and set `Model` to an id from `http://127.0.0.1:1234/v1/models`.

| Setting | Meaning |
| --- | --- |
| `Enabled` | Allows LLM and Hybrid seats |
| `BaseUrl` | OpenAI-compatible endpoint. Loopback only unless the host is in `AllowedHosts` |
| `Model` | Model id |
| `TimeoutSeconds` | Per request (default 45) |
| `MaxTokens` | Default 1024. **Reasoning models count their thinking against this; use 4096** |
| `Temperature`, `MaxConcurrentRequests` | Defaults 0.2 and 1 |
| `ApiKey` | Only if your server needs one. Use a `LocalInference__ApiKey` environment variable |

For the simulator:

```powershell
$env:LocalInference__MaxTokens = 4096
$env:LocalInference__TimeoutSeconds = 120
dotnet run --project src/IridiumFrontier.Simulator -- run --seed 12345 --rounds 8 --strategies llm,hybrid,balanced,conservative --model google/gemma-4-e4b
```

* **LLM** seats ask the model for commands. **Hybrid** seats ask it to pick one of the plans the
  deterministic policies propose.
* A bad or late reply gets at most one repair attempt, then a fallback to a deterministic plan. The
  player list and the database say when that happened. With *pause on model failure* the phase is
  not advanced instead.
* Replay uses recorded decisions and never calls the model. Running a live game again may differ.

## Learning from past games

Model players cannot be retrained by playing, so the app remembers for them:

* **Within a game** they see their last moves, including what was refused and why.
* **After a game** the model reviews the facts of it and writes up to three short lessons.
* **In later games** each model player is given up to five, fixed for that game. A lesson used in four
  or more games whose players scored clearly below average is retired.

Untick **Let model players learn from past games** on the New colony page to turn this off for a game.
The **Research** page lists the lessons. Finishing a game takes a little longer while it is reviewed.
From the command line (run from the repository folder, with the model options shown above):

```powershell
$sim = "src/IridiumFrontier.Simulator"
dotnet run --project $sim -- learn      --model google/gemma-4-e4b               # learn from games already finished
dotnet run --project $sim -- train      --model google/gemma-4-e4b --seed 200 --games 4   # practice games
dotnet run --project $sim -- compare    --model google/gemma-4-e4b --seed 100 --games 3   # with and without lessons
dotnet run --project $sim -- lessons                                             # list them
dotnet run --project $sim -- lessons --forget 3                                  # or --forget all
```

Lessons are the model's own advice and can be wrong. Use `compare` to see whether they help.

## Known limitations

* **Economy balance:** a lasting surplus pushes reference prices down, because the hub's quotes
  follow them. The built-in strategies hold stock below a price floor; a human who keeps dumping
  will still move prices. See [docs/TESTING.md](docs/TESTING.md).
* The Conservative strategy trails the others. Random often starves, which can collapse a colony.
* Survey grades are shown but do not affect yield or price in this ruleset.
* One human per game. No network play, accounts, authentication or remote hosting.
* The replay feature verifies hashes; there is no visual step-through replay.
* The web request that submits a turn waits for model seats, so a turn can take a while.
* Saved games are not guaranteed to replay after engine rule changes.

## License

[MIT](LICENSE). The bundled SignalR client script is Microsoft's, also MIT licensed.
