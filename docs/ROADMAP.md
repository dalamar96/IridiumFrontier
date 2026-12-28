# Roadmap

Delivered: the deterministic game, SQLite persistence, MVC solo play, headless simulator, and an
optional LM Studio / hybrid adapter.

## Suggested next: tune the economy

The measured problem with the current rules is that the hub's quotes follow the reference price, so
a lasting surplus walks prices down (see TESTING.md). Candidate experiments, each comparable with
paired batches:

1. Anchor hub quotes partly to the opening price (an off-world price).
2. Scale hub export demand with settlement size.
3. Add upkeep sinks for Power and Alloy (facility wear and repair).
4. Make survey grades affect yield, so land choice matters more.

## Later, per the specification (not implemented)

| Version | Focus |
| --- | --- |
| 2 | Board visuals, tuning, stronger deterministic strategies, richer market and scenarios |
| 3 | AI personalities, planning, episodic memory, SQLite FTS5 |
| 4 | Negotiation, contracts, ventures, relationships |
| 5 | Research dashboard, paired experiment UI, model comparisons, scenario injection |
| 6 | Branching replay timeline, state cloning, spectator takeover |
| 7 | Larger persistent colonies, manufacturing chains, logistics |
| 8 | Optional FORGE integration |
| 9+ | Authorised LAN multiplayer, multiple colonies |
