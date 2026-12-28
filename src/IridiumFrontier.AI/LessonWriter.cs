using System.Text.Json;
using System.Text.Json.Nodes;
using IridiumFrontier.Core;

namespace IridiumFrontier.AI;

public sealed record LessonDraft(string Phase, string Text);

/// <summary>Turns the facts of a finished game into a few pieces of advice.</summary>
public interface ILessonWriter
{
    /// <summary>Returns null when the model could not be reached or gave nothing usable.</summary>
    Task<IReadOnlyList<LessonDraft>?> WriteAsync(
        string model, Ruleset rules, string factsJson, CancellationToken cancellationToken);
}

public sealed class LessonWriter(LmStudioClient client) : ILessonWriter
{
    public const int MaxLessons = 3;
    public const int MaxLength = 160;

    private sealed record Reply(List<LessonDraft?>? Lessons);

    public async Task<IReadOnlyList<LessonDraft>?> WriteAsync(
        string model, Ruleset rules, string factsJson, CancellationToken cancellationToken)
    {
        var system = Prompts.Rules(rules) + """

            You are now reviewing one finished game of yours. Write at most 3 short lessons, each under 25 words,
            that would have raised your score. Each must be a concrete instruction for any future game: say what
            to do and when. No parcel numbers, player names or scores. Never contradict the rules above.
            Reply with JSON only: {"lessons":[{"phase":"planning","text":"..."}]} where phase is planning, market or any.
            """;
        var (reply, _) = await ModelExchange.RunAsync(
            client, model, system, factsJson, Schema(), Parse, cancellationToken);
        return reply;
    }

    public static IReadOnlyList<LessonDraft> Parse(string content)
    {
        var start = content.IndexOf('{');
        var end = content.LastIndexOf('}');
        Reply? reply = null;
        try
        {
            if (start >= 0 && end > start && content.Length < 20_000)
            {
                reply = JsonSerializer.Deserialize<Reply>(content[start..(end + 1)], JsonSerializerOptions.Web);
            }
        }
        catch (JsonException)
        {
            // Reported below.
        }

        var lessons = (reply?.Lessons ?? [])
            .Where(l => l?.Phase is not null && !string.IsNullOrWhiteSpace(l.Text))
            .Select(l => new LessonDraft(
                l!.Phase is "planning" or "market" ? l.Phase : "any", DecisionParser.Clean(l.Text, MaxLength)))
            .Take(MaxLessons)
            .ToList();
        return lessons.Count > 0 ? lessons : throw new FormatException("No usable lessons in the reply.");
    }

    private static JsonObject Schema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["lessons"] = new JsonObject
            {
                ["type"] = "array",
                ["maxItems"] = MaxLessons,
                ["items"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["phase"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("planning", "market", "any") },
                        ["text"] = new JsonObject { ["type"] = "string" },
                    },
                    ["required"] = new JsonArray("phase", "text"),
                    ["additionalProperties"] = false,
                },
            },
        },
        ["required"] = new JsonArray("lessons"),
        ["additionalProperties"] = false,
    };
}
