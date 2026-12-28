using IridiumFrontier.Application;
using IridiumFrontier.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace IridiumFrontier.Web.Controllers;

public sealed record CompletedRun(
    string Id, string Name, string Seed, string Status, int Rounds, int Health, string Controllers,
    string Leader, long LeaderScore, int Shortages);

public sealed record ExperimentRow(string Id, DateTime CreatedUtc, string Status, int Runs, int Collapsed);

public sealed record ResearchModel(IReadOnlyList<CompletedRun> Runs, IReadOnlyList<ExperimentRow> Experiments, IReadOnlyList<LessonRow> Lessons);

public sealed class ResearchController(GameStore store, LearningService learning) : Controller
{
    [HttpGet("/research")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        await using var db = store.Open();
        var games = await db.Games.AsNoTracking().Include(g => g.Players)
            .Where(g => g.Status != "Active")
            .OrderByDescending(g => g.UpdatedUtc).Take(100)
            .ToListAsync(cancellationToken);
        var ids = games.Select(g => g.Id).ToList();
        var final = (await db.RoundMetrics.AsNoTracking()
                .Where(m => ids.Contains(m.GameId) && m.Round == db.RoundMetrics.Where(x => x.GameId == m.GameId).Max(x => x.Round))
                .ToListAsync(cancellationToken))
            .ToLookup(m => m.GameId);

        var runs = games.Select(g =>
        {
            var rows = final[g.Id].OrderByDescending(m => m.Score).ThenBy(m => m.Seat).ToList();
            var leaders = rows.Where(m => m.Score == rows[0].Score)
                .Select(m => g.Players.Single(p => p.Seat == m.Seat).Name);
            return new CompletedRun(
                g.Id, g.Name, g.Seed, g.Status, g.Round, g.Health, g.Controllers,
                rows.Count > 0 ? string.Join(" = ", leaders) : "", rows.Count > 0 ? rows[0].Score : 0,
                rows.Sum(m => m.TotalShortages));
        }).ToList();

        var experiments = await db.Experiments.AsNoTracking()
            .OrderByDescending(e => e.CreatedUtc).Take(25)
            .Select(e => new ExperimentRow(
                e.Id, e.CreatedUtc, e.Status,
                db.ExperimentRuns.Count(r => r.ExperimentId == e.Id),
                db.ExperimentRuns.Count(r => r.ExperimentId == e.Id && r.Outcome == "Collapsed")))
            .ToListAsync(cancellationToken);
        return View(new ResearchModel(runs, experiments, await learning.ListAsync(cancellationToken)));
    }
}
