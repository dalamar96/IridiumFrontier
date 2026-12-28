# Iridium Frontier — Game Rules (ruleset `frontier-1.0`)

All values live in `src/IridiumFrontier.Core/Ruleset.cs`. A copy is stored inside every game, so
saved games and replays keep the rules they started with. All arithmetic is integer with floor rounding.

## Setup

| Setting | Value |
| --- | --- |
| Players | 2–8 (default 4) |
| Rounds | 8–60 (default 20) |
| Map | 10 × 8, generated from the seed; one neutral Hub near the centre |
| Start | 1,000 credits, 6 Provisions, 6 Power, 2 Alloy, one Steppe parcel |

**Starter fairness.** Every seat gets a Steppe parcel with identical survey grades at one of eight
mirrored positions; the seed decides which seat gets which. The seed also decides which seat leads
round 1.

**Map validity.** At least 3 unowned sites per facility type with a 1.2× yield or better, and at
least four unowned buildable parcels per player. After 50 failed attempts a fixed stripe pattern is used.

## Round sequence

1. **Planning** (you decide): buy land, build, decommission. Up to 2 actions.
2. **Production** (automatic): Generators first, then other facilities in parcel order.
3. **Market** (you decide): sealed limit orders.
4. **Upkeep** (automatic): each enterprise eats up to 3 Provisions.
5. **Event and accounting** (automatic): one event is drawn for the next round.

**Initiative** rotates by one seat each round. It decides land conflicts and market ties. In
planning, each seat's whole plan resolves before the next seat's.

**Action slots.** An attempted action uses a slot even if it is refused. Actions beyond the
allowance are refused. A refused action never costs money or materials.

## Land and facilities

Land costs 120 plus a terrain premium: Steppe 20, Delta 45, Ridge 40, Salt Flats 30, Geothermal 60.
Land cannot be sold. Decommissioning returns nothing; you keep the land.

| Facility | Credits | Alloy | Base output | Power used |
| --- | ---: | ---: | --- | ---: |
| Hydroponic Farm | 140 | 2 | 4 Provisions | 1 |
| Generator Array | 160 | 2 | 5 Power | 0 |
| Ore Refinery | 180 | 2 | 3 Alloy | 1 |
| Extraction Station | 230 | 3 | 2 Catalyst | 2 |

Output = floor(base × terrain multiplier × event multiplier). Multipliers (per thousand):

| Terrain | Farm | Generator | Refinery | Extraction |
| --- | ---: | ---: | ---: | ---: |
| Steppe | 1200 | 1000 | 800 | 800 |
| Delta | 1500 | 800 | 600 | 700 |
| Ridge | 700 | 900 | 1500 | 1100 |
| Salt Flats | 600 | 1300 | 900 | 1400 |
| Geothermal | 850 | 1500 | 1000 | 900 |

A facility without enough Power idles and consumes nothing. New facilities produce the same round.

Parcels also carry **survey grades** (fertility, energy, mineral). In this ruleset they are
information only and do not change output or price.

## Market

* Orders: commodity, buy or sell, quantity, limit price (1–500). Up to 2 orders per commodity.
* Orders are admitted in initiative order. Sells reserve stock; buys reserve quantity × limit.
  An order that does not fit is refused. Same-round sale proceeds cannot fund purchases.
* Highest bid matches the lowest compatible ask that is not your own. Ties: initiative, then
  order position; the Hub goes last.
* Trade price = floor((bid + ask) / 2). Unfilled quantity expires.
* The Hub offers up to 8 units of each basic commodity at reference +15% and buys up to 8 of each
  (6 Catalyst) at reference −15%. It never sells Catalyst.
* Reference price after trading: floor((3 × old + volume-weighted price) / 4), clamped to 1–500.
  With no trade: ±5% (at least 1 credit) toward the side with more funded player quantity.

Opening reference prices: Provisions 22, Power 18, Alloy 32, Catalyst 55.

## Upkeep, health and events

Each missing Provisions unit is a shortage: you get one fewer development action next round, and
settlement health drops by 2. A round with no shortage anywhere restores 2 (maximum 100). At 0 the
match ends as a **collective failure**.

Events (weight): quiet round (40); supply convoy (15, +4 hub units of each basic commodity); soil
bloom (15, farms ×1.25); dust veil (15, generators ×0.75); equipment wear (15, one facility idles).
Each is announced a round ahead and lasts one round.

## Scoring

Net worth = cash + inventory at final reference prices + land purchase price paid (starter land
counts 0) + half of each facility's credit cost.

Score = floor(net worth × (50 + floor(health / 2)) / 100). Equal scores share a rank.

## What you can see

Your own cash and stock, the whole map and its facilities, public prices and volumes, everyone's
score and shortages, and settlement health. Rival cash, stock and pending decisions are hidden.
