# Player damage

**Status** — Open. The shared player damage path leaves out some responses to hits.

- **Hurt animation when absorption takes the whole hit.** Vanilla's `LivingEntity.dealDefaultKnockback` calls
  `ServerPlayer.indicateDamage` for a fresh, unblocked sonic hit even if absorption takes all of it. Obsidian's
  player damage path sends the directional hurt animation only on health loss. Capture the victim's packets on
  a fresh Normal boom with at least 10 absorption points.
- **On-hurt effect hooks.** Vanilla's `LivingEntity.hurtServer` calls the active effects' on-hurt hooks on a
  successful hit even when absorption takes it all. `InfestedMobEffect.onMobHurt` draws from the victim's random
  for a chance to spawn silverfish. Obsidian's shared player and mob damage paths omit these effect hooks.
  Capture a fresh Normal boom on an Infested player, with and without enough absorption to take the whole hit,
  and compare the random draw and any silverfish spawns.
- **Releasing shoulder parrots on a hit.** Vanilla's `Player.hurtServer` calls `ServerPlayer.removeEntitiesOnShoulder`
  before applying difficulty scaling or checking the living hurt cooldown. The release can happen once the parrot
  has been on the shoulder for more than 20 ticks. Obsidian's player damage path leaves the shoulder state in place.
  Set up a player with a parrot already on their shoulder, then capture an accepted hit and a cooldown-refused hit
  and compare the shoulder state and the parrot's return to the level.
- **Resistance on damage near the float limit.** Vanilla's `LivingEntity.getDamageAfterMagicAbsorb` multiplies
  the damage before it divides, and Obsidian does the same. A plugin's hit of about 1e38 on a target with
  Resistance overflows to infinity there, and Obsidian's health commit then takes no health for an amount that
  isn't finite (`Living.TryCommitDamage`). No stock damage is that large. Compare a hit of that size in vanilla.

See [Sleeping and spawn points](sleeping-and-spawn-points.md) for waking on a hit and
[Progress parity](progress-parity.md) for mitigation statistics.
