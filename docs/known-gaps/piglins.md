# Piglins

## Replay exclusions

### Inert wither skeleton navigation speed

In `piglin_target_priority`, the wither skeleton (actor 2010) has no navigation path at spawn or on ticks 1 to 125.
Vanilla initializes its unused navigation speed to 0 and Obsidian initializes it to 1. The replay leaves out only
`actors[0].spawnState.navigationSpeed` and `actors[0].navigationSpeed` when both paths are absent and the two speeds
are 0 and 1. This is the same initial speed gap described for the wither skeleton in [Piglin brutes](piglin-brutes.md).

### Player cooldown tail

Vanilla counts a player's damage cooldown from 20 and lets a hit through when it reaches 10. Obsidian counts the
10 ticks that protect the player. The replay compares the protected portion of `players[].damageCooldown` in these
windows where the discrepancy appeared. This is the same cooldown gap described in [Piglin brutes](piglin-brutes.md)
and [Hoglins](hoglins.md).

| Scenario | Player | Ticks |
| --- | --- | --- |
| `piglin_retaliation_and_alerts` | 2001 | 26 to 45 and 47 to 85 |
| `piglin_retaliation_and_alerts` | 2002 | 107 to 110 |
| `piglin_universal_anger` | 2002 | 16 to 75 |
