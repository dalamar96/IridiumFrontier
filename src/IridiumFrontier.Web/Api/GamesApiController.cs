using System.Text;
using IridiumFrontier.Application;
using IridiumFrontier.Core;
using IridiumFrontier.Data;
using IridiumFrontier.Web.Hubs;
using IridiumFrontier.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.SignalR;

namespace IridiumFrontier.Web.Api;

public sealed record CommandDto(
    CommandKind Kind, int? TileId, FacilityType? Facility, Commodity? Commodity, OrderSide? Side,
    int Quantity, int LimitPrice);

public sealed record DecisionDto(int Revision, Phase Phase, string? DecisionId, List<CommandDto?>? Commands);

public sealed record AdvanceDto(int Revision, string? Unit);

/// <summary>Turns domain failures into JSON errors with meaningful status codes.</summary>
public sealed class GameErrorFilterAttribute : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        var status = context.Exception switch
        {
            GameNotFoundException => StatusCodes.Status404NotFound,
            ConcurrencyException => StatusCodes.Status409Conflict,
            GameRuleException => StatusCodes.Status400BadRequest,
            Engine.ModelUnavailableException => StatusCodes.Status503ServiceUnavailable,
            _ => 0,
        };
        if (status != 0)
        {
            context.Result = new ObjectResult(new { error = context.Exception.Message }) { StatusCode = status };
            context.ExceptionHandled = true;
        }
    }
}

[ApiController]
[Route("api/games/{id}")]
[GameErrorFilter]
public sealed class GamesApiController(
    GameSessionService sessions, GameStore store, GameViewBuilder views, IHubContext<GameHub> hub) : ControllerBase
{
    [HttpGet("state")]
    public async Task<IActionResult> State(string id, CancellationToken cancellationToken) =>
        Ok(await views.BuildAsync(id, cancellationToken));

    /// <summary>Checks the human's scratch plan without changing anything.</summary>
    [HttpPost("preview")]
    public async Task<IActionResult> Preview(string id, DecisionDto dto, CancellationToken cancellationToken)
    {
        var game = await sessions.GetAsync(id, cancellationToken);
        if (game.Revision != dto.Revision)
        {
            throw new ConcurrencyException("The game has moved on.");
        }

        var preview = sessions.Preview(game.State, Envelope(game, dto));
        return Ok(new
        {
            outcomes = preview.Outcomes.Select(o => new { o.Command.Id, o.Accepted, o.Reason }),
            preview.Cash,
            preview.Inventory,
        });
    }

    [HttpPost("decisions")]
    public async Task<IActionResult> Submit(string id, DecisionDto dto, CancellationToken cancellationToken)
    {
        var game = await sessions.GetAsync(id, cancellationToken);
        var decision = Envelope(game, dto);
        var result = await sessions.AdvanceAsync(id, dto.Revision, decision, cancellationToken);
        await Notify(id, result.Next);
        return Ok(new
        {
            revision = result.Next.PhaseSequence,
            outcomes = result.Outcomes.Where(o => o.PlayerId == decision.PlayerId)
                .Select(o => new { o.Command.Id, o.Command.Kind, o.Accepted, o.Reason }),
        });
    }

    /// <summary>Observer control: only for games without a human seat.</summary>
    [HttpPost("advance")]
    public async Task<IActionResult> Advance(string id, AdvanceDto dto, CancellationToken cancellationToken)
    {
        var game = await sessions.GetAsync(id, cancellationToken);
        if (GameSessionService.HumanSeat(game.State) is not null)
        {
            throw new GameRuleException("This game has a human player; submit a decision instead.");
        }

        if (dto.Unit is not ("phase" or "round"))
        {
            throw new GameRuleException("Unit must be 'phase' or 'round'.");
        }

        var revision = dto.Revision;
        GameState next;
        do
        {
            next = (await sessions.AdvanceAsync(id, revision, null, cancellationToken)).Next;
            revision = next.PhaseSequence;
        }
        while (dto.Unit == "round" && next.Status == GameStatus.Active && next.Phase != Phase.Planning);

        await Notify(id, next);
        return Ok(new { revision });
    }

    [HttpGet("history")]
    public async Task<IActionResult> History(
        string id, int skip = 0, int take = 50, CancellationToken cancellationToken = default)
    {
        var game = await sessions.GetAsync(id, cancellationToken);
        var viewer = GameSessionService.HumanSeat(game.State)?.Value;
        var events = await store.EventsAsync(id, viewer, skip, take, cancellationToken);
        return Ok(events.Select(e => new { e.Round, e.Phase, e.Type, e.Message }));
    }

    [HttpGet("metrics")]
    public async Task<IActionResult> Metrics(string id, CancellationToken cancellationToken) =>
        Ok(await VisibleMetrics(id, cancellationToken));

    [HttpGet("export")]
    public async Task<IActionResult> Export(string id, string? format, CancellationToken cancellationToken)
    {
        var game = await sessions.GetAsync(id, cancellationToken);
        var names = game.State.Players.Select(p => p.Name).ToList();
        var metrics = await VisibleMetrics(id, cancellationToken);
        if (string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
        {
            var json = MetricsJson.Write(metrics, names);
            return File(Encoding.UTF8.GetBytes(json), "application/json", $"frontier-{game.Header.Seed}.json");
        }

        var csv = Csv.Metrics(metrics, names);
        return File(Encoding.UTF8.GetBytes(csv), "text/csv", $"frontier-{game.Header.Seed}.csv");
    }

    [HttpGet("replay")]
    public async Task<IActionResult> Replay(string id, CancellationToken cancellationToken) =>
        Ok(await sessions.ReplayAsync(id, cancellationToken));

    /// <summary>While a human game is running only the human's own figures are available.</summary>
    private async Task<IReadOnlyList<RoundMetricEntity>> VisibleMetrics(string id, CancellationToken cancellationToken)
    {
        var game = await sessions.GetAsync(id, cancellationToken);
        var metrics = await store.MetricsAsync(id, cancellationToken);
        var human = GameSessionService.HumanSeat(game.State);
        return game.State.Status == GameStatus.Active && human is { } seat
            ? [.. metrics.Where(m => m.Seat == seat.Value)]
            : metrics;
    }

    private static PlayerDecision Envelope(StoredGame game, DecisionDto dto)
    {
        var seat = GameSessionService.HumanSeat(game.State)
            ?? throw new GameRuleException("This game has no human seat.");
        var submitted = dto.Commands ?? [];
        if (submitted.Count > Engine.GameEngine.MaxCommandsPerDecision || submitted.Any(c => c is null))
        {
            throw new GameRuleException("Too many or empty commands.");
        }

        var commands = submitted.Select((c, i) => new GameCommand(
            $"c{i + 1}", c!.Kind, c.TileId, c.Facility, c.Commodity, c.Side, c.Quantity, c.LimitPrice));
        return new PlayerDecision(
            string.IsNullOrWhiteSpace(dto.DecisionId) ? $"{dto.Revision}-{seat.Value}" : dto.DecisionId,
            seat,
            game.State.Round,
            dto.Phase,
            dto.Revision,
            [.. commands],
            submitted.Count == 0 ? DecisionStatus.Passed : DecisionStatus.Submitted);
    }

    private Task Notify(string id, GameState state) =>
        hub.Clients.Group(id).SendAsync("changed", new { gameId = id, revision = state.PhaseSequence, status = state.Status.ToString() });
}
