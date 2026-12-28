namespace IridiumFrontier.Core;

public enum Commodity { Provisions = 0, Power = 1, Alloy = 2, Catalyst = 3 }

public enum FacilityType { HydroponicFarm = 0, GeneratorArray = 1, OreRefinery = 2, ExtractionStation = 3 }

public enum Terrain { Steppe = 0, Delta = 1, Ridge = 2, SaltFlats = 3, GeothermalField = 4, Hub = 5 }

/// <summary>Decision phases. Production, upkeep and events resolve automatically between them.</summary>
public enum Phase { Planning = 0, Market = 1, Finished = 2 }

public enum GameStatus { Active = 0, Completed = 1, Collapsed = 2 }

public enum ControllerKind { Human = 0, Deterministic = 1, Llm = 2, Hybrid = 3, Random = 4 }

public enum CommandKind { BuyLand = 0, Build = 1, Decommission = 2, PlaceOrder = 3 }

public enum OrderSide { Buy = 0, Sell = 1 }

public enum OrderStatus { Filled = 0, PartiallyFilled = 1, Expired = 2, Rejected = 3 }

public enum EventType { QuietRound = 0, SupplyConvoy = 1, SoilBloom = 2, DustVeil = 3, EquipmentWear = 4 }

public enum DecisionStatus { Submitted = 0, Passed = 1, TimedOut = 2, Invalid = 3 }

public enum FlowKind
{
    /// <summary>Goods brought into the colony by the hub and sold to a player.</summary>
    HubImport = 0,
    /// <summary>Goods bought by the hub from a player and shipped off-world.</summary>
    HubExport = 1,
    /// <summary>Credits created by the hub paying a player.</summary>
    HubPayment = 2,
    /// <summary>Credits removed by a player paying the hub.</summary>
    HubReceipt = 3,
}
