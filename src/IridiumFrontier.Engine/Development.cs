using IridiumFrontier.Core;

namespace IridiumFrontier.Engine;

internal static class Development
{
    public static void Resolve(Draft draft, IReadOnlyDictionary<PlayerId, PlayerDecision> decisions)
    {
        foreach (var seat in draft.State.InitiativeOrder())
        {
            var id = draft.Players[seat].Id;
            if (!decisions.TryGetValue(id, out var decision))
            {
                continue;
            }

            var allowance = Economy.DevelopmentActions(draft.Rules, draft.Players[seat]);
            var used = 0;
            foreach (var command in decision.Commands)
            {
                string? refusal;
                if (used >= allowance)
                {
                    refusal = $"Development allowance for this round is used up ({allowance}).";
                }
                else
                {
                    used++; // An attempted action consumes its slot whether or not it succeeds.
                    refusal = Apply(draft, seat, command);
                }

                draft.Outcomes.Add(new CommandOutcome(id, command, refusal is null, refusal ?? "Accepted."));
                if (refusal is not null)
                {
                    draft.Log("CommandRejected", $"{command.Kind} rejected: {refusal}", id, command.TileId, isPrivate: true);
                }
            }
        }
    }

    /// <summary>Returns the reason for refusal, or null after applying the command.</summary>
    private static string? Apply(Draft draft, int seat, GameCommand command)
    {
        var player = draft.Players[seat];
        var tile = draft.Tiles[command.TileId!.Value];
        switch (command.Kind)
        {
            case CommandKind.BuyLand:
            {
                if (!tile.IsBuildable)
                {
                    return "The colony hub cannot be owned.";
                }

                if (tile.Owner is not null)
                {
                    return "That parcel is already owned.";
                }

                var price = Economy.LandPrice(draft.Rules, tile.Terrain);
                if (player.Cash < price)
                {
                    return $"Parcel costs {price} credits; {player.Cash} available.";
                }

                draft.Players[seat] = player with { Cash = player.Cash - price };
                draft.Tiles[tile.Id] = tile with { Owner = player.Id, PurchaseBasis = price };
                draft.Log("LandPurchased", $"{player.Name} bought parcel {tile.Id} for {price} credits.", player.Id, tile.Id);
                return null;
            }

            case CommandKind.Build:
            {
                if (tile.Owner != player.Id)
                {
                    return "You do not own that parcel.";
                }

                if (tile.Facility is not null)
                {
                    return "That parcel already has a facility.";
                }

                var spec = draft.Rules.Facility(command.Facility!.Value);
                if (player.Cash < spec.CreditCost)
                {
                    return $"{Names.Of(spec.Type)} costs {spec.CreditCost} credits; {player.Cash} available.";
                }

                if (player.Inventory.Alloy < spec.AlloyCost)
                {
                    return $"{Names.Of(spec.Type)} needs {spec.AlloyCost} Alloy; {player.Inventory.Alloy} available.";
                }

                draft.Players[seat] = player with
                {
                    Cash = player.Cash - spec.CreditCost,
                    Inventory = player.Inventory.Add(Commodity.Alloy, -spec.AlloyCost),
                };
                draft.Tiles[tile.Id] = tile with { Facility = spec.Type };
                draft.Log("FacilityBuilt", $"{player.Name} built on parcel {tile.Id}: {Names.Of(spec.Type)}.", player.Id, tile.Id);
                return null;
            }

            case CommandKind.Decommission:
            {
                if (tile.Owner != player.Id)
                {
                    return "You do not own that parcel.";
                }

                if (tile.Facility is not { } facility)
                {
                    return "There is no facility to decommission.";
                }

                draft.Tiles[tile.Id] = tile with { Facility = null };
                draft.Log("FacilityDecommissioned", $"{player.Name} decommissioned on parcel {tile.Id}: {Names.Of(facility)}.", player.Id, tile.Id);
                return null;
            }

            default:
                return "Not a development command.";
        }
    }
}
