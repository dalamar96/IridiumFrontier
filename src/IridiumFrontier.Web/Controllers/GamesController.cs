using System.Globalization;
using IridiumFrontier.Application;
using IridiumFrontier.Core;
using IridiumFrontier.Data;
using Microsoft.AspNetCore.Mvc;

namespace IridiumFrontier.Web.Controllers;

public sealed class SeatForm
{
    public string Name { get; set; } = "";
    public string Controller { get; set; } = "balanced";
}

public sealed class NewGameForm
{
    public string Name { get; set; } = "";
    public string? Seed { get; set; }
    public int PlayerCount { get; set; } = 4;
    public int Rounds { get; set; } = 20;
    public bool PauseOnModelFailure { get; set; }
    public bool Learn { get; set; } = true;
    public List<SeatForm> Seats { get; set; } = [];

    public static NewGameForm Default() => new()
    {
        Seats =
        [
            new() { Name = "Chad", Controller = "human" },
            new() { Name = "Balanced", Controller = "balanced" },
            new() { Name = "Industrialist", Controller = "industrialist" },
            new() { Name = "Conservative", Controller = "conservative" },
            new() { Name = "Pioneer 5", Controller = "balanced" },
            new() { Name = "Pioneer 6", Controller = "industrialist" },
            new() { Name = "Pioneer 7", Controller = "conservative" },
            new() { Name = "Pioneer 8", Controller = "balanced" },
        ],
    };
}

public sealed record NewGameModel(NewGameForm Form, bool InferenceEnabled);

public sealed class GamesController(GameSessionService sessions, GameStore store, IConfiguration configuration) : Controller
{
    private bool InferenceEnabled => configuration.GetValue<bool>("LocalInference:Enabled");

    [HttpGet("/")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken) =>
        View(await store.ListAsync(200, cancellationToken, includeExperiments: false));

    [HttpGet("/games/new")]
    public IActionResult New() => View(new NewGameModel(NewGameForm.Default(), InferenceEnabled));

    [HttpPost("/games")]
    public async Task<IActionResult> Create(NewGameForm form, CancellationToken cancellationToken)
    {
        try
        {
            var id = await sessions.CreateAsync(form.Name ?? "", Configure(form), cancellationToken);
            return RedirectToAction(nameof(Play), new { id });
        }
        catch (GameRuleException ex)
        {
            ModelState.AddModelError("", ex.Message);
            var defaults = NewGameForm.Default();
            while (form.Seats.Count < defaults.Seats.Count)
            {
                form.Seats.Add(defaults.Seats[form.Seats.Count]);
            }

            return View(nameof(New), new NewGameModel(form, InferenceEnabled));
        }
    }

    [HttpGet("/games/{id}")]
    public async Task<IActionResult> Play(string id, CancellationToken cancellationToken)
    {
        try
        {
            return View((await sessions.GetAsync(id, cancellationToken)).Header);
        }
        catch (GameNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpGet("/games/{id}/delete")]
    public async Task<IActionResult> Delete(string id, CancellationToken cancellationToken)
    {
        try
        {
            return View((await sessions.GetAsync(id, cancellationToken)).Header);
        }
        catch (GameNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpPost("/games/{id}/delete")]
    public async Task<IActionResult> DeleteConfirmed(string id, CancellationToken cancellationToken)
    {
        await store.DeleteAsync(id, cancellationToken);
        return RedirectToAction(nameof(Index));
    }

    private static GameConfiguration Configure(NewGameForm form)
    {
        var rules = Ruleset.Default;
        if (form.PlayerCount < rules.MinPlayers || form.PlayerCount > rules.MaxPlayers || form.Seats.Count < form.PlayerCount)
        {
            throw new GameRuleException($"Choose {rules.MinPlayers} to {rules.MaxPlayers} players.");
        }

        ulong seed;
        if (string.IsNullOrWhiteSpace(form.Seed))
        {
            seed = GameSessionService.NewSeed();
        }
        else if (!ulong.TryParse(form.Seed.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out seed))
        {
            throw new GameRuleException("The seed must be a non-negative whole number.");
        }

        var players = form.Seats.Take(form.PlayerCount).Select((seat, index) =>
        {
            var setup = seat.Controller == "human"
                ? new PlayerSetup("", ControllerKind.Human, "", SeatSpec.ColorFor(index))
                : SeatSpec.Parse(seat.Controller ?? "").ToSetup(index);
            return setup with
            {
                Name = string.IsNullOrWhiteSpace(seat.Name) ? $"Pioneer {index + 1}" : seat.Name.Trim(),
                Learns = form.Learn,
            };
        });
        return new GameConfiguration(seed, form.Rounds, [.. players], rules, form.PauseOnModelFailure);
    }
}
