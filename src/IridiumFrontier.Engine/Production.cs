using IridiumFrontier.Core;

namespace IridiumFrontier.Engine;

internal static class Production
{
    /// <summary>Generators first, then every other facility, each group in tile id order.</summary>
    public static void Resolve(Draft draft)
    {
        var produced = new int[draft.Players.Length, 4];
        var idle = new int[draft.Players.Length];
        var facilities = draft.Tiles.Where(t => t.Owner is not null && t.Facility is not null).ToList();

        foreach (var tile in facilities
            .OrderBy(t => t.Facility == FacilityType.GeneratorArray ? 0 : 1)
            .ThenBy(t => t.Id))
        {
            var seat = tile.Owner!.Value.Value;
            var player = draft.Players[seat];
            var spec = draft.Rules.Facility(tile.Facility!.Value);

            if (draft.State.Effects.Any(e => e.Round == draft.Round && e.Type == EventType.EquipmentWear && e.TileId == tile.Id))
            {
                draft.Log("FacilityIdle", $"{player.Name}'s {Names.Of(spec.Type)} on parcel {tile.Id} is idle: equipment wear.", player.Id, tile.Id);
                continue;
            }

            if (player.Inventory.Power < spec.PowerInput)
            {
                idle[seat]++;
                draft.Log("FacilityIdle", $"{player.Name}'s {Names.Of(spec.Type)} on parcel {tile.Id} is idle: not enough Power.", player.Id, tile.Id);
                continue;
            }

            var permille = Economy.EffectPermille(draft.Rules, draft.State.Effects, draft.Round, spec.Type);
            var output = Economy.Output(draft.Rules, tile.Terrain, spec.Type, permille);
            draft.Players[seat] = player with
            {
                Inventory = player.Inventory.Add(Commodity.Power, -spec.PowerInput).Add(spec.Output, output),
            };
            produced[seat, (int)spec.Output] += output;
        }

        for (var seat = 0; seat < draft.Players.Length; seat++)
        {
            var parts = Enum.GetValues<Commodity>()
                .Where(c => produced[seat, (int)c] > 0)
                .Select(c => $"{produced[seat, (int)c]} {c}")
                .ToList();
            var text = parts.Count > 0 ? string.Join(", ", parts) : "nothing";
            draft.Log("Production", $"{draft.Players[seat].Name} produced {text}.", draft.Players[seat].Id);
        }
    }
}
