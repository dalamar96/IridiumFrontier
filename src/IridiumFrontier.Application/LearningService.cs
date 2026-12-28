using System.Collections.Immutable;
using System.Text.Json;
using IridiumFrontier.AI;
using IridiumFrontier.Core;
using IridiumFrontier.Data;
using Microsoft.EntityFrameworkCore;

namespace IridiumFrontier.Application;

public sealed record LessonRow(long Id, string Model, string Phase, string Text, int Uses, double? AverageScore, bool Retired);

/// <summary>
/// Learning across games without changing the model: finished games become short lessons, a few are
/// given to model seats in later games, and lessons that go with poor results are retired.
/// </summary>
public sealed class LearningService(GameStore store, ILessonWriter writer)
{
    public const int PerGame = 5;
    private const int ExplorationSlots = 2;
    private const int TrialUses = 4;
    private const int RetireMargin = 5;
    private const int ActiveCap = 30;

    private static bool IsModel(ControllerKind kind) => kind is ControllerKind.Llm or ControllerKind.Hybrid;

    /// <summary>
    /// The best-performing lessons for a model, with room left for some that have barely been tried.
    /// </summary>
    public async Task<ImmutableArray<Lesson>> PickAsync(string model, CancellationToken cancellationToken = default)
    {
        await using var db = store.Open();
        var active = await db.Lessons.AsNoTracking()
            .Where(l => l.Model == model && !l.Retired)
            .ToListAsync(cancellationToken);

        // Two imaginary average games keep one lucky result from deciding the ranking.
        static double Rank(LessonEntity l) => (l.TotalRelativeScore + 200) / (l.Uses + 2);
        var untried = active.Where(l => l.Uses < 2).OrderBy(l => l.Uses).ThenByDescending(l => l.Id)
            .Take(ExplorationSlots).ToList();
        var rest = active.Except(untried).OrderByDescending(Rank).ThenByDescending(l => l.Id);
        return [.. untried.Concat(rest).Take(PerGame).OrderBy(l => l.Id).Select(l => new Lesson(l.Id, l.Phase, l.Text))];
    }

    /// <summary>Chooses lessons for a new game's model seats and records the choice.</summary>
    public async Task AssignAsync(
        string gameId, GameConfiguration configuration, CancellationToken cancellationToken = default)
    {
        for (var seat = 0; seat < configuration.Players.Length; seat++)
        {
            var setup = configuration.Players[seat];
            if (IsModel(setup.Kind) && setup.Learns && setup.Model is { Length: > 0 } model)
            {
                await RecordAsync(gameId, seat, await PickAsync(model, cancellationToken), cancellationToken);
            }
        }
    }

    public async Task RecordAsync(
        string gameId, int seat, IEnumerable<Lesson> lessons, CancellationToken cancellationToken = default)
    {
        await using var db = store.Open();
        db.GameLessons.AddRange(lessons.Select(l => new GameLessonEntity { GameId = gameId, Seat = seat, LessonId = l.Id }));
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<ImmutableArray<Lesson>> ForSeatAsync(
        string gameId, int seat, CancellationToken cancellationToken = default)
    {
        await using var db = store.Open();
        var rows = await db.Lessons.AsNoTracking()
            .Where(l => db.GameLessons.Any(g => g.GameId == gameId && g.Seat == seat && g.LessonId == l.Id))
            .OrderBy(l => l.Id)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(l => new Lesson(l.Id, l.Phase, l.Text))];
    }

    /// <summary>
    /// Scores the lessons a finished game used and writes new ones. Safe to call again: each seat is
    /// reviewed once, and a seat whose review fails is left for later. Returns the number of new lessons.
    /// </summary>
    public async Task<int> ReviewAsync(string gameId, CancellationToken cancellationToken = default)
    {
        var game = await store.LoadAsync(gameId, cancellationToken);
        var state = game.State;
        if (state.Status == GameStatus.Active)
        {
            return 0;
        }

        var standings = Economy.Standings(state);
        var mean = Math.Max(1, standings.Average(s => (double)s.Score));
        var added = 0;
        for (var seat = 0; seat < game.Configuration.Players.Length; seat++)
        {
            var setup = game.Configuration.Players[seat];
            if (!IsModel(setup.Kind) || !setup.Learns || setup.Model is not { Length: > 0 } model)
            {
                continue;
            }

            await using (var check = store.Open())
            {
                if (await check.Reviews.AnyAsync(r => r.GameId == gameId && r.Seat == seat, cancellationToken))
                {
                    continue;
                }
            }

            var facts = await FactsAsync(game, seat, standings, cancellationToken);
            var drafts = await writer.WriteAsync(model, state.Ruleset, facts, cancellationToken);
            if (drafts is null)
            {
                continue;
            }

            var relative = 100 * standings.Single(s => s.PlayerId.Value == seat).Score / mean;
            added += await SaveAsync(gameId, seat, model, relative, drafts, cancellationToken);
        }

        return added;
    }

    /// <summary>Reviews every finished game that has a model seat not yet learned from.</summary>
    public async Task<(int Games, int Lessons)> CatchUpAsync(CancellationToken cancellationToken = default)
    {
        List<string> pending;
        await using (var db = store.Open())
        {
            pending = await db.Games.AsNoTracking()
                .Where(g => g.Status != nameof(GameStatus.Active)
                    && g.Players.Any(p => (p.ControllerKind == nameof(ControllerKind.Llm) || p.ControllerKind == nameof(ControllerKind.Hybrid))
                        && !db.Reviews.Any(r => r.GameId == g.Id && r.Seat == p.Seat)))
                .OrderBy(g => g.CreatedUtc)
                .Select(g => g.Id)
                .ToListAsync(cancellationToken);
        }

        var added = 0;
        foreach (var id in pending)
        {
            added += await ReviewAsync(id, cancellationToken);
        }

        return (pending.Count, added);
    }

    public async Task<IReadOnlyList<LessonRow>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var db = store.Open();
        var rows = await db.Lessons.AsNoTracking()
            .OrderBy(l => l.Retired).ThenBy(l => l.Model).ThenBy(l => l.Id)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(l => new LessonRow(
            l.Id, l.Model, l.Phase, l.Text, l.Uses, l.Uses > 0 ? l.TotalRelativeScore / l.Uses : null, l.Retired))];
    }

    /// <summary>Deletes one lesson, or all of them with their review history when no id is given.</summary>
    public async Task<int> ForgetAsync(long? id, CancellationToken cancellationToken = default)
    {
        await using var db = store.Open();
        if (id is { } one)
        {
            return await db.Lessons.Where(l => l.Id == one).ExecuteDeleteAsync(cancellationToken);
        }

        await db.GameLessons.ExecuteDeleteAsync(cancellationToken);
        return await db.Lessons.ExecuteDeleteAsync(cancellationToken);
    }

    private async Task<int> SaveAsync(
        string gameId, int seat, string model, double relative, IReadOnlyList<LessonDraft> drafts,
        CancellationToken cancellationToken)
    {
        await using var db = store.Open();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        db.Reviews.Add(new ReviewEntity
        {
            GameId = gameId, Seat = seat, Model = model, RelativeScore = relative, CreatedUtc = DateTime.UtcNow,
        });

        var lessons = await db.Lessons.Where(l => l.Model == model).ToListAsync(cancellationToken);
        var used = await db.GameLessons.AsNoTracking()
            .Where(g => g.GameId == gameId && g.Seat == seat).Select(g => g.LessonId).ToListAsync(cancellationToken);
        foreach (var lesson in lessons.Where(l => used.Contains(l.Id)))
        {
            lesson.Uses++;
            lesson.TotalRelativeScore += relative;
        }

        var earlier = await db.Reviews.AsNoTracking()
            .Where(r => r.Model == model).Select(r => r.RelativeScore).ToListAsync(cancellationToken);
        var baseline = earlier.Append(relative).Average();
        foreach (var lesson in lessons.Where(l => l.Uses >= TrialUses && l.TotalRelativeScore / l.Uses < baseline - RetireMargin))
        {
            lesson.Retired = true;
        }

        // Retired lessons count here too, so advice that already failed is not learned again.
        var known = lessons.Select(l => Words(l.Text)).ToList();
        var added = 0;
        foreach (var draft in drafts)
        {
            var words = Words(draft.Text);
            if (words.Count == 0 || known.Any(k => Similar(k, words)))
            {
                continue;
            }

            known.Add(words);
            var entity = new LessonEntity
            {
                Model = model, Phase = draft.Phase, Text = draft.Text, SourceGameId = gameId, CreatedUtc = DateTime.UtcNow,
            };
            db.Lessons.Add(entity);
            lessons.Add(entity);
            added++;
        }

        var surplus = lessons.Where(l => !l.Retired && l.Uses >= 2)
            .OrderBy(l => l.TotalRelativeScore / l.Uses)
            .Take(Math.Max(0, lessons.Count(l => !l.Retired) - ActiveCap));
        foreach (var lesson in surplus)
        {
            lesson.Retired = true;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return added;
    }

    private static HashSet<string> Words(string text) =>
    [
        .. new string(text.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries),
    ];

    private static bool Similar(HashSet<string> a, HashSet<string> b) =>
        a.Intersect(b).Count() >= 0.6 * a.Union(b).Count();

    /// <summary>What happened, worked out from the records rather than left to the model to recall.</summary>
    private async Task<string> FactsAsync(
        StoredGame game, int seat, ImmutableArray<Standing> standings, CancellationToken cancellationToken)
    {
        var metrics = await store.MetricsAsync(game.Header.Id, cancellationToken);
        List<PlayerDecisionEntity> decisions;
        List<MarketOrderEntity> orders;
        List<GameEventEntity> idle;
        await using (var db = store.Open())
        {
            decisions = await db.PlayerDecisions.AsNoTracking()
                .Where(d => d.GameId == game.Header.Id && d.Accepted).OrderBy(d => d.PhaseSequence)
                .ToListAsync(cancellationToken);
            orders = await db.MarketOrders.AsNoTracking()
                .Where(o => o.GameId == game.Header.Id && o.Seat == seat).ToListAsync(cancellationToken);
            idle = await db.GameEvents.AsNoTracking()
                .Where(e => e.GameId == game.Header.Id && e.Type == "FacilityIdle").ToListAsync(cancellationToken);
        }

        var winner = standings[0].PlayerId.Value;
        var outcomes = decisions.Where(d => d.Phase == nameof(Phase.Planning))
            .SelectMany(d => Canonical.Deserialize<List<CommandOutcome>>(d.ResultJson).Select(o => (d.Round, o)))
            .ToList();

        string[] Development(int who) =>
        [
            .. outcomes.Where(x => x.o.PlayerId.Value == who && x.o.Accepted).Take(14).Select(x => x.o.Command.Kind == CommandKind.Build
                ? $"round {x.Round}: built {x.o.Command.Facility}"
                : $"round {x.Round}: {x.o.Command.Kind}"),
        ];

        var mine = metrics.Where(m => m.Seat == seat).ToList();
        var idleForPower = idle.Select(e => Canonical.Deserialize<GameEvent>(e.PayloadJson))
            .Where(e => e.Player?.Value == seat && e.Message.Contains("not enough Power", StringComparison.Ordinal)).ToList();
        var player = game.State.Players[seat];
        return JsonSerializer.Serialize(new
        {
            yourRank = standings.Single(s => s.PlayerId.Value == seat).Rank,
            players = standings.Length,
            yourScore = standings.Single(s => s.PlayerId.Value == seat).Score,
            winningScore = standings[0].Score,
            colony = game.State.Status.ToString(),
            yourProvisionsShortTotal = player.TotalShortages,
            firstShortageRound = mine.FirstOrDefault(m => m.Shortage > 0)?.Round,
            timesAFacilityStoodIdleWithoutPower = idleForPower.Count,
            emptyParcelsAtEnd = game.State.Tiles.Count(t => t.Owner?.Value == seat && t.Facility is null),
            yourDevelopment = Development(seat),
            winnersDevelopment = winner == seat ? null : Development(winner),
            refusedMostOften = outcomes.Where(x => x.o.PlayerId.Value == seat && !x.o.Accepted).Select(x => x.o.Reason)
                .Concat(orders.Where(o => o.Status == nameof(OrderStatus.Rejected)).Select(o => o.Reason))
                .GroupBy(r => r).OrderByDescending(g => g.Count()).Take(3).Select(g => new { reason = g.Key, times = g.Count() }),
            unitsBought = orders.Where(o => o.Side == nameof(OrderSide.Buy)).GroupBy(o => o.Commodity).ToDictionary(g => g.Key, g => g.Sum(o => o.Filled)),
            unitsSold = orders.Where(o => o.Side == nameof(OrderSide.Sell)).GroupBy(o => o.Commodity).ToDictionary(g => g.Key, g => g.Sum(o => o.Filled)),
            yourCashAndNetWorthByRound = mine.Where(m => m.Round == 1 || m.Round % 4 == 0).Select(m => new { m.Round, m.Cash, m.NetWorth }),
        }, JsonSerializerOptions.Web);
    }
}
