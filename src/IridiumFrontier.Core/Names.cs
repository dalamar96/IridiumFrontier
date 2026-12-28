namespace IridiumFrontier.Core;

/// <summary>Display names used in history and summaries.</summary>
public static class Names
{
    public static string Of(FacilityType facility) => facility switch
    {
        FacilityType.HydroponicFarm => "Hydroponic Farm",
        FacilityType.GeneratorArray => "Generator Array",
        FacilityType.OreRefinery => "Ore Refinery",
        FacilityType.ExtractionStation => "Extraction Station",
        _ => facility.ToString(),
    };
}
