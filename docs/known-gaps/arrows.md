# Arrows

**Status:** partial. These differences affect arrows from players, mobs and dispensers unless a case names a
specific shooter. See [Projectile block hits](projectile-block-hits.md) for the block-reaction replay.

## Not captured

- **Piercing.** Vanilla hits eligible targets along the same clipped segment before applying air drag and gravity,
  checks the piercing cap before dealing damage, and clears piercing when an arrow embeds. Obsidian can damage
  one extra target, handles one entity collision per tick, and keeps piercing if a block releases an embedded arrow.
- **Overlapping hitboxes.** Vanilla orders eligible targets by distance to their entity positions. Obsidian chooses the
  first hitbox the arrow reaches, so a wider target can take the hit ahead of a closer, narrower one.
- **Owner, vehicle and teammate eligibility.** Vanilla excludes the shooter's root vehicle and its riders until the
  arrow leaves them and skips players the owner cannot harm. Obsidian always excludes the owner, can hit a co-rider
  on launch, and lets a protected teammate intercept the arrow.
- **Enderman avoidance.** Vanilla resolves which target the arrow hits before applying the hit or deflection effects.
  Obsidian can trigger a farther Enderman's avoidance while selecting a nearer target.
- **Grazes at custom hitboxes and the world border.** Vanilla checks the target's live bounding box and clips against
  the world border. Obsidian derives a box from the target's position and dimensions and clips the graze against blocks.
- **Water drag.** Vanilla applies water inertia before resolving a submerged arrow's hit. Obsidian applies drag
  afterward based on the final block, so an arrow can deal damage using its undamped speed.
- **Random draws.** Vanilla creates the arrow's random stream at construction and uses it for critical damage, hit
  pitch and deflection. Obsidian can create that stream as late as the first hit and still uses the global random
  stream for critical damage and bounce.
- **Player hit confirmation.** Vanilla sends a confirmation when an arrow fired by a player hits another player.
  Obsidian plays the arrow's impact sound without sending that confirmation.

## Breeze deflection

- **Projectile types.** `Arrow.TickAsync` and `MobProjectile.TickAsync` call `Breeze.TurnBack` on contact. Eggs,
  ender pearls and thrown experience bottles take their ordinary hit paths. Vanilla checks for breeze deflection
  in `Projectile.hitTargetOrDeflectSelf`, including for these thrown projectiles. Start at their `TickAsync`
  entity-hit branches and capture one contact for each.
- **Mob projectile coverage.** The `arrow_deflection` scenario exercises an arrow. No breeze capture exercises
  `MobProjectile.TickAsync` turning back a projectile. Add a mob projectile to compare the flight, sound and
  ownership across the deflection.
- **Contact with the last deflector.** `Breeze.TurnBack` checks `Entity.LastDeflectedBy` before it reverses motion
  or plays the sound, but `MobProjectile.TickAsync` still reverses and halves acceleration on that contact.
  Vanilla's `Projectile.hitTargetOrDeflectSelf` skips the deflection call itself for the same deflector. Start at
  the `TurnBack` call and capture a second contact after the first deflection.
