using System.Collections.Immutable;
using IridiumFrontier.Core;

namespace IridiumFrontier.Engine;

internal static class UpkeepAndEvents
{
    /// <summary>Consumes Provisions, records shortages and returns the round's shortage per seat.</summary>
    public static int[] Upkeep(Draft draft)
    {
        var shortages = new int[draft.Players.Length];
        for (var seat = 0; seat < draft.Players.Length; seat++)
        {
            var player = draft.Players[seat];
            var eaten = Math.Min(draft.Rules.UpkeepProvisions, player.Inventory.Provisions);
            var missing = draft.Rules.UpkeepProvisions - eaten;
            shortages[seat] = missing;
            draft.Players[seat] = player with
            {
                Inventory = player.Inventory.Add(Commodity.Provisions, -eaten),
                TotalShortages = checked(player.TotalShortages + missing),
                DevelopmentPenalty = missing,
            };
            if (missing > 0)
            {
                draft.Log("Shortage", $"{player.Name} was short {missing} Provisions and loses development time next round.", player.Id);
            }
        }

        var total = shortages.Sum();
        var health = total > 0
            ? draft.Health - (total * draft.Rules.HealthLossPerMissingProvision)
            : draft.Health + draft.Rules.HealthRecovery;
        health = Math.Clamp(health, 0, draft.Rules.StartingHealth);
        if (health != draft.Health)
        {
            draft.Log("Health", $"Settlement health moved from {draft.Health} to {health}.");
        }

        draft.Health = health;
        return shortages;
    }

    /// <summary>Draws the event that will be in force next round.</summary>
    public static ImmutableArray<ActiveEffect> NextEvent(Draft draft, Pcg32 rng)
    {
        var weights = draft.Rules.EventWeights;
        var roll = rng.NextInt(weights.Sum());
        var type = EventType.QuietRound;
        for (var i = 0; i < weights.Length; i++)
        {
            roll -= weights[i];
            if (roll < 0)
            {
                type = (EventType)i;
                break;
            }
        }

        int? target = null;
        if (type == EventType.EquipmentWear)
        {
            var facilities = draft.Tiles.Where(t => t.Facility is not null).OrderBy(t => t.Id).ToList();
            if (facilities.Count == 0)
            {
                type = EventType.QuietRound;
            }
            else
            {
                target = facilities[rng.NextInt(facilities.Count)].Id;
            }
        }

        var round = draft.Round + 1;
        var message = type switch
        {
            EventType.SupplyConvoy => $"A supply convoy is due: the hub offers {draft.Rules.ConvoyExtraUnits} extra units of each basic commodity in round {round}.",
            EventType.SoilBloom => $"Soil bloom forecast: farms yield more in round {round}.",
            EventType.DustVeil => $"Dust veil forecast: generators yield less in round {round}.",
            EventType.EquipmentWear => $"Equipment wear: the facility on parcel {target} will be idle in round {round}.",
            _ => $"Round {round} looks quiet.",
        };
        draft.Log(type.ToString(), message, tileId: target);
        return [new ActiveEffect(type, round, target)];
    }
}
