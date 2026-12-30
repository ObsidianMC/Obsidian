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

- **Projectile types.** Arrows and `MobProjectile` kinds (large and small fireballs, snowballs, llama spit,
  splash and lingering potions) use `Breeze.TurnBack`. Eggs, ender pearls and thrown experience bottles have
  separate tick paths and process an ordinary hit. Vanilla checks for deflection for those projectiles too.
  Start at their entity-hit branches and capture a contact for each.
- **Mob projectile coverage.** `MobProjectile.TickAsync` keeps its own random and finishes the flight tick after
  a turn. It changes acceleration only for a new deflector. Arrows, wind charges and `MobProjectile` save
  `LeftOwner` and `HasBeenShot` through `Entity.WriteProjectileState`. The breeze replay covers an arrow turn.
  Add a mob projectile and a second contact with the same deflector to check flight, sound and ownership.
- **Flight through the turn.** `MobProjectile.TickAsync` clips the incoming motion before gravity and inertia.
  Vanilla applies them first, so a turned horizontal snowball leaves rising. A vanilla fireball halves scalar
  thrust and syncs it to clients, while Obsidian changes an acceleration vector and sends flight motion and
  angles. Vanilla llama spit uses the original motion to finish the tick after the turn. Obsidian continues with
  the reversed motion. Start with each kind's flight order around the clip and then capture the turn.
- **A turned wither skull.** `WitherSkull.TickAsync` reverses and halves its acceleration vector when a breeze
  turns it, as the fireball's is; vanilla halves one scalar thrust that follows the skull's motion. No capture
  has a breeze turn a skull, so its flight after the turn is unchecked. Capture that contact and the ticks
  after it.

## Leaving the owner

`Entity.CheckLeftOwner` uses `VehicleItems.IsPickable` on members of the owner's riding group. That predicate
counts the Ender Dragon body and marker armour stands, which vanilla excludes. It excludes dying mobs, which
`CheckLeftOwner` adds back for the projectile check. Start with the individual entity pickability rules before
using this predicate for more projectile collision checks.
