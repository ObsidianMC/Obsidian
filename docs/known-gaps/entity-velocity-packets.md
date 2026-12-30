# Entity velocity packets

**Status:** open. The warden replay compares melee motion state and leaves the velocity packets out.

- **Two velocity packets for one hit.** Vanilla's `LivingEntity.dealDefaultKnockback` and
  `LivingEntity.causeExtraKnockback` accumulate both impulses. `ServerEntity.sendChanges` sends the marked
  final velocity to the player and tracking observers. Obsidian queues a range packet after each impulse
  during an unblocked warden hit on a grounded player. Capture the player, a watcher and a nearby non-watcher
  through the damage call and the next tracker pass.
- **Extra knockback on ordinary mob melee.** Vanilla's `Mob.doHurtTarget` calls
  `LivingEntity.causeExtraKnockback` after an accepted hit. Obsidian's shared ordinary mob melee path leaves
  that step out. The warden adds it in its override, and special attacks such as spears have their own paths.
  Capture an ordinary hit from another mob with a positive attack knockback attribute and compare the
  victim's motion and the attacker's horizontal slowdown.
- **A snowball's knockback on a blaze.** Vanilla's `Projectile.calculateHorizontalHurtKnockbackDirection` takes
  the snowball's own motion. Obsidian knocks the blaze away from the thrower, and not at all when the thrower
  stands in the same column. Throw a snowball at a blaze from the side of its path and from straight below.
- **A player's leftover motion.** Vanilla's `LivingEntity.aiStep` scales the motion of an entity the server
  doesn't move, such as a player, by 0.98 each tick, so a push fades before the next hit halves it and adds to
  it. Obsidian keeps a player's motion from the last push until a teleport, sleep or respawn clears it, so a
  later knockback or sonic boom on that player starts from the whole of it. Hit a player twice, 40 ticks apart,
  and compare the second velocity packet.
- **Overlap knockback for live players.** Vanilla's `LivingEntity.knockback` draws from the victim's own random
  stream when the horizontal direction is too small. Obsidian's ordinary player knockback uses `Random.Shared`
  by default. The warden replay supplies a per-player stream. Capture a fresh sonic hit on a player directly
  above the warden and compare the ordinary impulse and the random draws.
