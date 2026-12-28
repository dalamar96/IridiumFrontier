using IridiumFrontier.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace IridiumFrontier.Data;

public sealed class ConcurrencyException(string message) : Exception(message);

public sealed class GameNotFoundException(string id) : Exception($"Game '{id}' was not found.");

public sealed record GameHeader(
    string Id, string Name, string Seed, DateTime CreatedUtc, DateTime UpdatedUtc, int Round, int RoundLimit,
    string Phase, string Status, int Health, string Controllers, int Revision);

public sealed record StoredGame(GameHeader Header, GameConfiguration Configuration, GameState State, string Hash)
{
    public int Revision => Header.Revision;
}

public sealed record StoredSnapshot(int PhaseSequence, string StateJson, string Hash);

/// <summary>A decision the service refused; kept for audit and ignored by replay.</summary>
public sealed record AuditRejection(PlayerDecision Decision, string Reason);

/// <summary>Repository for games, snapshots and audit rows. Each call uses its own context.</summary>
public sealed class GameStore(string databasePath)
{
    private readonly DbContextOptions<FrontierDbContext> options = FrontierDbContext.OptionsFor(databasePath);

    public string DatabasePath => databasePath;

    public FrontierDbContext Open() => new(options);

    /// <summary>Applies pending migrations. Never drops or recreates an existing database.</summary>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        await using var db = Open();
        await db.Database.MigrateAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = WAL;", cancellationToken);
    }

    public async Task CreateAsync(
        string id, string name, GameConfiguration configuration, GameState initial,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        await using var db = Open();
        db.Games.Add(new GameEntity
        {
            Id = id,
            Name = name,
            ConfigJson = Canonical.Serialize(configuration),
            Seed = configuration.Seed.ToString(System.Globalization.CultureInfo.InvariantCulture),
            CreatedUtc = now,
            UpdatedUtc = now,
            RoundLimit = configuration.RoundLimit,
            Round = initial.Round,
            Phase = initial.Phase.ToString(),
            Status = initial.Status.ToString(),
            Health = initial.Health,
            Controllers = string.Join(", ", configuration.Players.Select(p =>
                p.Kind == ControllerKind.Human ? "Human" : $"{p.Kind}:{p.Strategy}")),
            Revision = initial.PhaseSequence,
            Players =
            [
                .. configuration.Players.Select((p, seat) => new PlayerEntity
                {
                    GameId = id,
                    Seat = seat,
                    Name = p.Name,
                    ControllerKind = p.Kind.ToString(),
                    ControllerConfigJson = Canonical.Serialize(p),
                    Color = p.Color,
                }),
            ],
        });
        db.GameSnapshots.Add(Snapshot(id, initial, Canonical.Serialize(initial)));
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Writes one phase transition atomically, or nothing at all.</summary>
    public async Task CommitAsync(
        string gameId, int expectedRevision, PhaseResult result, IReadOnlyList<AuditRejection> rejections,
        CancellationToken cancellationToken = default)
    {
        var next = result.Next;
        var sequence = next.PhaseSequence;
        var phase = result.Decisions.Length > 0 ? result.Decisions[0].Phase : next.Phase;
        var round = result.Decisions.Length > 0 ? result.Decisions[0].Round : next.Round;

        await using var db = Open();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var updated = await db.Games
            .Where(g => g.Id == gameId && g.Revision == expectedRevision)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(g => g.Revision, sequence)
                    .SetProperty(g => g.Round, next.Round)
                    .SetProperty(g => g.Phase, next.Phase.ToString())
                    .SetProperty(g => g.Status, next.Status.ToString())
                    .SetProperty(g => g.Health, next.Health)
                    .SetProperty(g => g.UpdatedUtc, DateTime.UtcNow),
                cancellationToken);
        if (updated != 1)
        {
            throw new ConcurrencyException("The game changed since this request was prepared. Reload and try again.");
        }

        db.GameSnapshots.Add(Snapshot(gameId, next, Canonical.Serialize(next)));
        db.PlayerDecisions.AddRange(result.Decisions.Select(d => Decision(
            gameId, sequence, d, accepted: true,
            Canonical.Serialize(result.Outcomes.Where(o => o.PlayerId == d.PlayerId).ToList()))));
        db.PlayerDecisions.AddRange(rejections.Select(r =>
            Decision(gameId, sequence, r.Decision, accepted: false, Canonical.Serialize(r.Reason))));
        db.ModelCalls.AddRange(result.Decisions.Concat(rejections.Select(r => r.Decision))
            .Where(d => d.ModelCall is not null)
            .Select(d => new ModelCallEntity
            {
                GameId = gameId,
                PhaseSequence = sequence,
                Seat = d.PlayerId.Value,
                Model = d.ModelCall!.Model,
                ElapsedMilliseconds = d.ModelCall.ElapsedMilliseconds,
                Status = d.ModelCall.Status,
                PromptTokens = d.ModelCall.PromptTokens,
                CompletionTokens = d.ModelCall.CompletionTokens,
                Attempts = d.ModelCall.Attempts,
                Detail = d.ModelCall.Detail,
            }));
        db.GameEvents.AddRange(result.Events.Select(e => new GameEventEntity
        {
            GameId = gameId,
            PhaseSequence = sequence,
            Sequence = e.Sequence,
            Round = e.Round,
            Type = e.Type,
            PayloadJson = Canonical.Serialize(e),
            PrivateSeat = e.Private ? e.Player?.Value : null,
        }));
        db.MarketOrders.AddRange(result.Orders.Select(o => new MarketOrderEntity
        {
            GameId = gameId,
            Round = o.Round,
            OrderId = o.OrderId,
            Seat = o.PlayerId.Value,
            Commodity = o.Commodity.ToString(),
            Side = o.Side.ToString(),
            LimitPrice = o.LimitPrice,
            Requested = o.Requested,
            Filled = o.Filled,
            Status = o.Status.ToString(),
            Reason = o.Reason,
        }));
        db.MarketTransactions.AddRange(result.Trades.Select(t => new MarketTransactionEntity
        {
            GameId = gameId,
            Round = t.Round,
            Sequence = t.Sequence,
            BuyerSeat = t.Buyer?.Value,
            SellerSeat = t.Seller?.Value,
            Commodity = t.Commodity.ToString(),
            Units = t.Units,
            Price = t.Price,
        }));
        db.EconomicFlows.AddRange(result.Flows.Select(f => new EconomicFlowEntity
        {
            GameId = gameId,
            Round = f.Round,
            Kind = f.Kind.ToString(),
            Seat = f.PlayerId.Value,
            Commodity = f.Commodity.ToString(),
            Amount = f.Amount,
        }));
        if (phase == Phase.Market)
        {
            var history = next.PriceHistory[^1];
            db.PriceHistory.AddRange(Enum.GetValues<Commodity>().Select(c => new PriceHistoryEntity
            {
                GameId = gameId,
                Round = round,
                Commodity = c.ToString(),
                ReferencePrice = history.Prices[(int)c],
                Volume = history.Volumes[(int)c],
            }));
        }

        db.RoundMetrics.AddRange(result.Metrics.Select(m => new RoundMetricEntity
        {
            GameId = gameId,
            Round = m.Round,
            Seat = m.PlayerId.Value,
            Cash = m.Cash,
            Provisions = m.Inventory.Provisions,
            Power = m.Inventory.Power,
            Alloy = m.Inventory.Alloy,
            Catalyst = m.Inventory.Catalyst,
            InventoryValue = m.InventoryValue,
            AssetValue = m.AssetValue,
            NetWorth = m.NetWorth,
            Score = m.Score,
            Shortage = m.Shortage,
            TotalShortages = m.TotalShortages,
            Health = m.Health,
        }));

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Records a refused submission without advancing the game.</summary>
    public async Task RecordRejectionAsync(
        string gameId, int revision, AuditRejection rejection, CancellationToken cancellationToken = default)
    {
        await using var db = Open();
        db.PlayerDecisions.Add(Decision(
            gameId, revision, rejection.Decision, accepted: false, Canonical.Serialize(rejection.Reason)));
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<GameHeader>> ListAsync(
        int take = 200, CancellationToken cancellationToken = default, bool includeExperiments = true)
    {
        await using var db = Open();
        var games = await db.Games.AsNoTracking()
            .Where(g => includeExperiments || !db.ExperimentRuns.Any(r => r.GameId == g.Id))
            .OrderByDescending(g => g.UpdatedUtc).ThenBy(g => g.Id).Take(take).ToListAsync(cancellationToken);
        return [.. games.Select(Header)];
    }

    public async Task<StoredGame> LoadAsync(string gameId, CancellationToken cancellationToken = default)
    {
        await using var db = Open();
        // One read transaction, so the header and snapshot belong to the same commit.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var game = await db.Games.AsNoTracking().SingleOrDefaultAsync(g => g.Id == gameId, cancellationToken)
            ?? throw new GameNotFoundException(gameId);
        var snapshot = await db.GameSnapshots.AsNoTracking()
            .SingleAsync(s => s.GameId == gameId && s.PhaseSequence == game.Revision, cancellationToken);
        return new StoredGame(
            Header(game),
            Canonical.Deserialize<GameConfiguration>(game.ConfigJson),
            Canonical.Deserialize<GameState>(snapshot.StateJson),
            snapshot.Hash);
    }

    public async Task<bool> DeleteAsync(string gameId, CancellationToken cancellationToken = default)
    {
        await using var db = Open();
        return await db.Games.Where(g => g.Id == gameId).ExecuteDeleteAsync(cancellationToken) > 0;
    }

    public async Task<IReadOnlyList<StoredSnapshot>> SnapshotsAsync(string gameId, CancellationToken cancellationToken = default)
    {
        await using var db = Open();
        return await db.GameSnapshots.AsNoTracking()
            .Where(s => s.GameId == gameId)
            .OrderBy(s => s.PhaseSequence)
            .Select(s => new StoredSnapshot(s.PhaseSequence, s.StateJson, s.Hash))
            .ToListAsync(cancellationToken);
    }

    /// <summary>Accepted decisions grouped by the phase sequence they produced.</summary>
    public async Task<IReadOnlyDictionary<int, IReadOnlyList<PlayerDecision>>> DecisionsAsync(
        string gameId, CancellationToken cancellationToken = default)
    {
        await using var db = Open();
        var rows = await db.PlayerDecisions.AsNoTracking()
            .Where(d => d.GameId == gameId && d.Accepted)
            .OrderBy(d => d.PhaseSequence).ThenBy(d => d.Seat)
            .ToListAsync(cancellationToken);
        return rows.GroupBy(r => r.PhaseSequence).ToDictionary(
            g => g.Key,
            g => (IReadOnlyList<PlayerDecision>)[.. g.Select(r => Canonical.Deserialize<PlayerDecision>(r.DecisionJson))]);
    }

    /// <summary>Events visible to one seat (or to a spectator), newest first.</summary>
    public async Task<IReadOnlyList<GameEvent>> EventsAsync(
        string gameId, int? viewerSeat, int skip, int take, CancellationToken cancellationToken = default)
    {
        await using var db = Open();
        var rows = await db.GameEvents.AsNoTracking()
            .Where(e => e.GameId == gameId && (e.PrivateSeat == null || e.PrivateSeat == viewerSeat))
            .OrderByDescending(e => e.PhaseSequence).ThenByDescending(e => e.Sequence)
            .Skip(Math.Max(0, skip)).Take(Math.Clamp(take, 1, 500))
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => Canonical.Deserialize<GameEvent>(r.PayloadJson))];
    }

    public async Task<IReadOnlyList<RoundMetricEntity>> MetricsAsync(string gameId, CancellationToken cancellationToken = default)
    {
        await using var db = Open();
        return await db.RoundMetrics.AsNoTracking()
            .Where(m => m.GameId == gameId)
            .OrderBy(m => m.Round).ThenBy(m => m.Seat)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<MarketOrderEntity>> OrdersAsync(
        string gameId, int seat, int take, CancellationToken cancellationToken = default)
    {
        await using var db = Open();
        return await db.MarketOrders.AsNoTracking()
            .Where(o => o.GameId == gameId && o.Seat == seat)
            .OrderByDescending(o => o.Round).ThenBy(o => o.OrderId)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    /// <summary>What a seat tried in its latest phases, oldest first.</summary>
    public async Task<IReadOnlyList<PastMove>> RecentMovesAsync(
        string gameId, int seat, int take, CancellationToken cancellationToken = default)
    {
        await using var db = Open();
        var decisions = await db.PlayerDecisions.AsNoTracking()
            .Where(d => d.GameId == gameId && d.Seat == seat && d.Accepted)
            .OrderByDescending(d => d.PhaseSequence).Take(take)
            .ToListAsync(cancellationToken);
        if (decisions.Count == 0)
        {
            return [];
        }

        var since = decisions[^1].Round;
        var orders = await db.MarketOrders.AsNoTracking()
            .Where(o => o.GameId == gameId && o.Seat == seat && o.Round >= since)
            .OrderBy(o => o.OrderId)
            .ToListAsync(cancellationToken);
        var moves = Enumerable.Reverse(decisions).SelectMany(row => MoveHistory.Of(
            Canonical.Deserialize<PlayerDecision>(row.DecisionJson),
            Canonical.Deserialize<List<CommandOutcome>>(row.ResultJson),
            orders.Where(o => o.Round == row.Round).Select(o => new OrderRecord(
                o.Round, o.OrderId, new PlayerId(o.Seat), Enum.Parse<Commodity>(o.Commodity), Enum.Parse<OrderSide>(o.Side),
                o.LimitPrice, o.Requested, o.Filled, Enum.Parse<OrderStatus>(o.Status), o.Reason))));
        return [.. moves.TakeLast(MoveHistory.Kept)];
    }

    /// <summary>Consistent copy through SQLite's online backup API; safe while the database is in use.</summary>
    public void Backup(string destinationPath)
    {
        var destination = Path.GetFullPath(destinationPath);
        if (File.Exists(destination))
        {
            throw new IOException($"Refusing to overwrite '{destination}'.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using var source = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString());
        using var target = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = destination, Pooling = false,
        }.ToString());
        source.Open();
        target.Open();
        source.BackupDatabase(target);
    }

    private static GameHeader Header(GameEntity g) =>
        new(g.Id, g.Name, g.Seed, DateTime.SpecifyKind(g.CreatedUtc, DateTimeKind.Utc),
            DateTime.SpecifyKind(g.UpdatedUtc, DateTimeKind.Utc), g.Round, g.RoundLimit,
            g.Phase, g.Status, g.Health, g.Controllers, g.Revision);

    private static GameSnapshotEntity Snapshot(string gameId, GameState state, string json) => new()
    {
        GameId = gameId,
        PhaseSequence = state.PhaseSequence,
        StateJson = json,
        Hash = Canonical.HashJson(json),
        RngStateJson = Canonical.Serialize(new { events = state.EventRng, players = state.PlayerRngs }),
    };

    private static PlayerDecisionEntity Decision(
        string gameId, int sequence, PlayerDecision decision, bool accepted, string resultJson) => new()
    {
        GameId = gameId,
        PhaseSequence = sequence,
        Round = decision.Round,
        Phase = decision.Phase.ToString(),
        Seat = decision.PlayerId.Value,
        DecisionId = decision.DecisionId,
        DecisionJson = Canonical.Serialize(decision),
        ResultJson = resultJson,
        Accepted = accepted,
        Fallback = decision.Fallback,
        Status = decision.Status.ToString(),
    };
}
