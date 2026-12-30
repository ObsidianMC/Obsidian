# Hit attribution in plugin overrides and levels

**Status:** open, by design for now. Each hit `Living.DamageCombatAsync` deals keeps its own attacker, kind, weapon
and direct source in an async-local scope. The scope is handed to the entity's public `DamageAsync`, which plugin
subclasses may override, and the death the hit causes is handed to `KillAsync` the same way. Only the base
implementation claims a hand-off, once, and only the kind it was handed: damage claims damage, a kill claims a death.
Every other call opens an empty scope (see `Living.HandOff` and `Living.EnterDispatched`). What follows is still
narrower than it could be.

- **Damage started before the base `DamageAsync`.** A plugin override of `DamageAsync` that, before calling `base`,
  starts damage on the same entity (directly, or from a task it starts) lets that damage claim the hit's hand-off. It
  then takes the hit's attacker, kind, weapon and projectile, and the base call made afterwards takes none. A child
  task shares its parent's async-local scope, so nothing tells the two calls apart. Overrides that call `base` first,
  or don't deal damage to the entity themselves, aren't affected.
- **Plugin levels.** In a plugin's own `ILevel` (one travel admits entities to through `TryAddEntity`), a hit lands
  while the entity's `Level` is still that level. A removal there that doesn't go through `RemoveAsync`, and so
  doesn't mark a mob removed, isn't seen; in Obsidian's levels the entity grid tells.
- **Wear before a hit settles.** A hit settles its hurt cooldown under the level's transfer lock, as it commits. Its
  armour, and a wolf's body armour, wear before that, after a first look at the cooldown; vanilla wears them only
  once its cooldown lets the hit through. So a hit that overlaps another on another thread, and that the cooldown then
  takes all of, has already worn them.

**Where to start:** the hand-off would need an identity for the call it was handed to, such as a token the base
`DamageAsync` receives through an internal overload, rather than one shared through the async flow.

## Wind charge hits and mob damage events

- **The charge owner's last target hit.** `BreezeWindCharge.HitEntityAsync` passes the owner to damage handling
  and bursts after the hit. Vanilla's `AbstractWindCharge.onHitEntity` also updates the living owner's last-hurt
  mob before attempting damage, recording a living target or clearing the field for another kind of entity.
  Obsidian has no such update on the charge path. Start before the damage call, including a target that rejects
  damage, since vanilla updates the owner even then.
- **Damage packets.** `Mob.SendDamageEvent` sends on full hits, including lethal hits. `EnderDragon.DamageAsync`
  uses its own path and sends a hurt animation without a damage event. Vanilla's `EnderDragon.reallyHurt` calls
  the shared living damage path. The breeze replay observes damage packets, but there is no equivalent mob-hit
  coverage for other species. Start with a damageable dragon part and a lethal hit on an ordinary mob.
- **Who a mob's damage packet names.** A mob hit by its own returned projectile is named no cause:
  `Living.DamageCombatAsync` drops an attacker that is the victim before `Mob.SendDamageEvent` sees it, where
  vanilla keeps the owner, as the player's packet does. `MobProjectile.DamageTargetAsync` passes no projectile
  to the damage path, so a fireball's or llama spit's hit is sent with the melee type and the shooter as the
  direct entity; vanilla sends `fireball` or `spit` with both entities. Start by carrying the projectile and its
  owner through the hit.
- **Packet order on a mob's hit.** A health-taking hit sends the mob's `HurtAnimationPacket` and then the damage
  event; vanilla sends only the damage event for a mob, and keeps the directional animation for players. On a
  lethal hit Obsidian emits `entity_die` before the damage event, where vanilla emits it in `die`, after the
  event and the death sound.
- **Damage credit after reload.** `Mob.WriteSave` and `ReadSave` do not persist the last-hurt player and mob or their
  timers. Vanilla saves and restores them separately from brain memories. Reloading a recently hurt mob can change
  its loot or XP credit. The breeze capture compares only the brain's saved data. Capture a reload within the
  credit window and compare those fields and the credit awarded if the mob dies.
- **Player damage sources.** `AbstractLevel.ExplodeAsync` and `FireworkRocket.TickAsync` omit the direct entity
  when calling the damage path. `PlayerBase.QueueDamageEvent` then has no direct entity to send for the player's
  own explosion or rocket. Vanilla's damage source can carry the explosive entity and its owner separately.
  The returned-arrow case checks the separate owner and projectile fields for an ordinary arrow. The same rule
  applies to a self-hit by a spectral arrow or trident, with neither case captured. Capture those projectile
  packets and an owned explosion with a direct entity.
