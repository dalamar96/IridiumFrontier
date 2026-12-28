using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using IridiumFrontier.Core;

namespace IridiumFrontier.AI;

public sealed record ParsedPlan(IReadOnlyList<GameCommand> Commands, string Summary);

/// <summary>
/// Strict reading of model output. Unknown members, unknown commands, wrong types and
/// out-of-range values all reject the whole reply; nothing from it reaches the game.
/// The only leniency is removing a leading think block or a surrounding code fence.
/// </summary>
public static partial class DecisionParser
{
    public const int MaxCommands = 8;
    public const int MaxSummaryLength = 200;
    private const int MaxReplyLength = 20_000;

    private static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        AllowDuplicateProperties = false,
    };

    private sealed record CommandReply(
        string? Kind, int? TileId, string? Facility, string? Commodity, string? Side, int? Quantity, int? LimitPrice);

    private sealed record PlanReply(List<CommandReply?>? Commands, string? Summary);

    private sealed record ChoiceReply(int? Choice, string? Summary);

    [GeneratedRegex(@"^\s*<think>.*?</think>", RegexOptions.Singleline)]
    private static partial Regex Thinking();

    [GeneratedRegex(@"^```[a-zA-Z]*\s*(.*?)\s*```$", RegexOptions.Singleline)]
    private static partial Regex Fence();

    /// <summary>Throws <see cref="FormatException"/> with a reason when the reply is unacceptable.</summary>
    public static ParsedPlan Parse(string content, PlayerObservation observation)
    {
        var reply = Read<PlanReply>(content);
        if (reply.Commands is null)
        {
            throw new FormatException("The 'commands' array is missing.");
        }

        if (reply.Commands.Count > MaxCommands)
        {
            throw new FormatException($"At most {MaxCommands} commands are allowed.");
        }

        var rules = observation.Rules;
        var commands = reply.Commands.Select((c, i) =>
        {
            var id = $"c{i + 1}";
            if (c is null)
            {
                throw new FormatException("A command is null.");
            }

            int Tile() => c.TileId is { } t && t >= 0 && t < observation.Tiles.Length
                ? t
                : throw new FormatException("tileId is missing or unknown.");

            if (observation.Phase == Phase.Planning)
            {
                if (c.Commodity is not null || c.Side is not null || c.Quantity is not null || c.LimitPrice is not null)
                {
                    throw new FormatException("Order fields are not allowed while planning.");
                }

                return c.Kind switch
                {
                    nameof(CommandKind.BuyLand) => GameCommand.BuyLand(Tile(), id),
                    nameof(CommandKind.Build) => GameCommand.Build(Tile(), Named<FacilityType>(c.Facility, "facility"), id),
                    nameof(CommandKind.Decommission) => GameCommand.Decommission(Tile(), id),
                    _ => throw new FormatException($"Unknown planning command '{Clean(c.Kind, 30)}'."),
                };
            }

            if (c.Kind != nameof(CommandKind.PlaceOrder))
            {
                throw new FormatException("Only PlaceOrder is allowed during the market phase.");
            }

            if (c.TileId is not null || c.Facility is not null)
            {
                throw new FormatException("Parcel fields are not allowed in the market.");
            }

            if (c.Quantity is not { } quantity || quantity < 1 || quantity > rules.MaxOrderQuantity)
            {
                throw new FormatException($"quantity must be 1 to {rules.MaxOrderQuantity}.");
            }

            if (c.LimitPrice is not { } price || price < rules.MinPrice || price > rules.MaxPrice)
            {
                throw new FormatException($"limitPrice must be {rules.MinPrice} to {rules.MaxPrice}.");
            }

            return GameCommand.Order(
                Named<Commodity>(c.Commodity, "commodity"), Named<OrderSide>(c.Side, "side"), quantity, price, id);
        }).ToList();

        return new ParsedPlan(commands, Clean(reply.Summary, MaxSummaryLength));
    }

    public static (int Choice, string Summary) ParseChoice(string content, int candidates)
    {
        var reply = Read<ChoiceReply>(content);
        return reply.Choice is { } choice && choice >= 1 && choice <= candidates
            ? (choice, Clean(reply.Summary, MaxSummaryLength))
            : throw new FormatException($"choice must be a number from 1 to {candidates}.");
    }

    public static string Clean(string? text, int length)
    {
        var cleaned = new string((text ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return cleaned.Length <= length ? cleaned : cleaned[..length];
    }

    private static T Read<T>(string content)
    {
        if (content.Length > MaxReplyLength)
        {
            throw new FormatException("The reply is far too long.");
        }

        var text = Thinking().Replace(content, "").Trim();
        var fenced = Fence().Match(text);
        if (fenced.Success)
        {
            text = fenced.Groups[1].Value;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(text, Strict) ?? throw new FormatException("The reply is empty.");
        }
        catch (JsonException ex)
        {
            throw new FormatException($"The reply is not the required JSON ({ex.Path ?? "syntax"}).");
        }
    }

    private static TEnum Named<TEnum>(string? name, string field)
        where TEnum : struct, Enum =>
        Enum.GetNames<TEnum>().Contains(name, StringComparer.Ordinal)
            ? Enum.Parse<TEnum>(name!)
            : throw new FormatException($"Unknown or missing {field}.");
}
