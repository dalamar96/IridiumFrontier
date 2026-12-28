using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using IridiumFrontier.Core;
using IridiumFrontier.Players;

namespace IridiumFrontier.AI;

/// <summary>One request, at most one repair, then a clearly labelled fallback.</summary>
internal static class ModelExchange
{
    public static async Task<(T? Value, ModelCallInfo Call)> RunAsync<T>(
        LmStudioClient client, string model, string system, string user, JsonObject schema,
        Func<string, T> parse, CancellationToken cancellationToken)
        where T : class
    {
        var watch = Stopwatch.StartNew();
        var messages = new List<ChatMessage> { new("system", system), new("user", user) };
        int? prompt = null, completion = null;
        var attempts = 0;
        var status = "invalid_output";
        var detail = "";
        var budget = TimeSpan.FromSeconds(client.Options.TimeoutSeconds);

        while (attempts < 2)
        {
            attempts++;
            ChatReply reply;
            try
            {
                reply = await client.ChatAsync(model, messages, schema, cancellationToken);
            }
            catch (InferenceException ex)
            {
                status = ex.Status;
                detail = ex.Message;
                break;
            }

            if (reply.PromptTokens is { } p)
            {
                prompt = (prompt ?? 0) + p;
            }

            if (reply.CompletionTokens is { } c)
            {
                completion = (completion ?? 0) + c;
            }

            try
            {
                var value = parse(reply.Content);
                return (value, Info(attempts == 1 ? "ok" : "repaired", detail));
            }
            catch (FormatException ex)
            {
                status = reply.Truncated ? "truncated" : "invalid_output";
                detail = ex.Message;

                // A repair only if there is latency budget left and the reply was not cut off.
                if (reply.Truncated || watch.Elapsed > budget / 2)
                {
                    break;
                }

                messages.Add(new("assistant", DecisionParser.Clean(reply.Content, 2000)));
                messages.Add(new("user", $"That reply was rejected: {ex.Message} Send only the corrected JSON object."));
            }
        }

        return (null, Info(status, detail));

        ModelCallInfo Info(string result, string why) => new(
            model, watch.ElapsedMilliseconds, result, prompt, completion, attempts, DecisionParser.Clean(why, 300));
    }
}

/// <summary>The model proposes commands from the same vocabulary every player uses.</summary>
public sealed class LlmController(LmStudioClient client, string model, SeatBriefing? briefing = null) : IPlayerController
{
    public async ValueTask<PlayerDecision> DecideAsync(PlayerObservation observation, CancellationToken cancellationToken)
    {
        var (plan, call) = await ModelExchange.RunAsync(
            client, model, Prompts.System(observation, briefing), Prompts.User(observation, briefing), Prompts.PlanSchema(observation),
            content => DecisionParser.Parse(content, observation), cancellationToken);

        if (plan is not null)
        {
            return PlayerDecision.For(observation, plan.Commands, plan.Summary) with { ModelCall = call };
        }

        var fallback = new StrategyController(StrategyProfile.Balanced).Decide(observation);
        return fallback with
        {
            Fallback = true,
            ModelCall = call,
            Summary = $"Model failed ({call.Status}); balanced policy used. {fallback.Summary}",
        };
    }
}

/// <summary>
/// Deterministic policies propose legal candidate plans with estimates; the model only picks one.
/// Without a usable answer the best-scored candidate is taken.
/// </summary>
public sealed class HybridController(LmStudioClient client, string model, SeatBriefing? briefing = null) : IPlayerController
{
    public sealed record Candidate(string Name, PlayerDecision Decision, long Score);

    public static IReadOnlyList<Candidate> Candidates(PlayerObservation observation)
    {
        var proposals = new[] { StrategyProfile.Balanced, StrategyProfile.Industrialist, StrategyProfile.Conservative }
            .Select(profile => (profile.Name, Decision: new StrategyController(profile).Decide(observation)))
            .Append(("hold", PlayerDecision.For(observation, [], "Hold.")));
        return
        [
            .. proposals
                .DistinctBy(p => string.Join('|', p.Item2.Commands.Select(c => c with { Id = "" })))
                .Select(p => new Candidate(p.Item1, p.Item2, Forecast.PlanScore(observation, p.Item2.Commands))),
        ];
    }

    public async ValueTask<PlayerDecision> DecideAsync(PlayerObservation observation, CancellationToken cancellationToken)
    {
        var candidates = Candidates(observation);
        if (candidates.Count == 1)
        {
            return candidates[0].Decision; // Nothing to choose, so the model is not asked.
        }

        var system = """
            You advise one enterprise in a turn-based colony economy game. Choose exactly one of the numbered candidate
            plans; you cannot change them. Reply with JSON only: {"choice":1,"summary":"under 25 words"}.
            """ + Prompts.Advice(observation, briefing);
        var user = JsonSerializer.Serialize(new
        {
            situation = JsonDocument.Parse(Prompts.User(observation, briefing)).RootElement,
            candidates = candidates.Select((c, i) => new
            {
                choice = i + 1,
                style = c.Name,
                estimate = c.Score,
                commands = c.Decision.Commands.Select(x => new
                {
                    kind = x.Kind.ToString(), x.TileId, facility = x.Facility?.ToString(),
                    commodity = x.Commodity?.ToString(), side = x.Side?.ToString(), x.Quantity, x.LimitPrice,
                }),
            }),
        }, JsonSerializerOptions.Web);

        var (pick, call) = await ModelExchange.RunAsync(
            client, model, system, user, Prompts.ChoiceSchema(candidates.Count),
            content =>
            {
                var (choice, summary) = DecisionParser.ParseChoice(content, candidates.Count);
                return Tuple.Create(choice, summary);
            },
            cancellationToken);

        if (pick is not null)
        {
            var chosen = candidates[pick.Item1 - 1];
            return chosen.Decision with { ModelCall = call, Summary = $"Chose the {chosen.Name} plan. {pick.Item2}" };
        }

        var best = candidates.Select((c, i) => (c, i)).OrderByDescending(x => x.c.Score).ThenBy(x => x.i).First().c;
        return best.Decision with
        {
            Fallback = true,
            ModelCall = call,
            Summary = $"Model failed ({call.Status}); best-scored {best.Name} plan used.",
        };
    }
}
