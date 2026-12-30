# Entity behavior beyond 26.3 metadata


**Status:** metadata layouts match the 26.3 fixture; the following behavior remains open.

- Sulfur cubes expose the ageable flags, size, fuse and bucket flag, but have no archetype selection, AI, bounce
  physics, fuse/explosion behavior or bucket interactions. Cushions expose their color but have no seating,
  movement or item placement/drop behavior. Their type-specific state is not persisted yet.
- Age locking is sent to clients, but golden dandelion interactions, stopping aging and saving the lock remain
  unimplemented. Cat and pig sound variants default to the classic registry entry. A spawning cow draws a sound
  variant and plays and saves it. Calves start with the classic sound. Chickens draw a sound variant when spawned as
  jockeys. Playing and saving the cat, pig and chicken sound variants remain unimplemented.
- Block and item displays write vanilla's default transformation and empty contents, but have no editing or
  type-specific persistence. Interaction entities expose width, height and response metadata, but do not apply
  those dimensions on the server or record attacks/uses. Ominous item spawners expose their item but do not time
  or release it. Markers and player wind charges use the nonliving entity layout; marker data and wind-charge
  projectile/impact behavior remain unimplemented.
- Villagers and wandering traders send an inactive unhappy counter; villagers send an unfinalized data flag.
  Those animation/finalization transitions are not modeled yet.
- **Zombie reinforcements on a lethal hit.** Vanilla's `Zombie.hurtServer` rolls for a reinforcement once the whole hit
  is done, the zombie's death sound, loot and death event included. `Zombie.OnHurtAsync` runs before the death. When a
  hit kills a zombie on Hard, the called zombie appears before the death is heard, and the roll and its position take
  their draws from the zombie's random before the death sound's pitch.
- **The vibration of a mob's death.** Vanilla sends the `entity_die` game event as the mob dies, after its death sound
  and the credit for the kill. Obsidian queues it with an ordinary lethal hit (`Living.ShowDamageAsync`), before both.
  Direct kills of ordinary AI mobs emit it in `Mob.DieAsync`. Catalysts are told of mob deaths separately.
- **The vibration of an ender dragon's death.** Vanilla's dragon emits `entity_die` on a direct kill or at the end
  of its death animation. `Mob.DieAsync` in `Mob.AI.cs` skips the game event for a dragon, and
  `EnderDragon.TickDeathAsync` in `EnderDragon.cs` sends none. The villager replay leaves dragon deaths out.
  Start by recording the event for a direct kill and for the completed death animation after a lethal hit.
- **Repeat-hit voice cues.** Vanilla's `LivingEntity.hurtServer` applies just the difference for a stronger hit
  during the hurt cooldown and skips the hurt or death voice cue. Obsidian still plays it for mobs that leave
  `Mob.ShowsFullHitsOnly` at its default, including the warden, consuming the voice-pitch draws and sound seed.
  Capture hits for 1 and 4 inside the window, with living and lethal follow-up cases, and compare cues and draws.
- **The dying pose.** Vanilla sets the pose after entity event 3 and sends it after that. Obsidian sets it then too, but
  a lethal hit has already queued the mob's metadata, which is only read as the packet is written
  (`SetEntityDataPacket`). If the death is through by then, a client gets the dying pose before the death sound, the
  drops and event 3.
- **A reaction to a deadly hit.** Vanilla's hoglin reacts to a hit after the hit is through, its death and loot
  included (`Hoglin.hurtServer`). Obsidian runs every mob's reaction before it dies (`Mob.OnHurtAsync`). So a
  `MobTargetEvent` handler sees a hoglin that the hit killed at zero health, before its dying pose and its loot, and can
  move it before it drops anything.
- **A corpse without AI.** Vanilla skips only the travel of a dead mob without AI, and still settles its slow motion and
  pushes it and the mobs that touch it (`LivingEntity.aiStep`). Obsidian skips all three (`Mob.MoveCorpse`).
- **A sitting wolf in fire.** In vanilla, fire damage makes a wolf that was told to sit stand up, even if Fire Resistance
  then refuses the damage. In Obsidian Fire Resistance refuses it first (`Mob.ApplyDamageAsync`), so a tamed wolf with
  the effect stays sitting in the fire.
- **A sitting wolf when its owner is hurt.** Vanilla's `LivingEntity.resolveMobResponsibleForDamage` records
  the attacker, and `OwnerHurtByTargetGoal.canUse` leaves a wolf ordered to sit out of the fight. Obsidian's
  `Wolf.AlertOwnedWolves` clears the sit order and supplies the attacker as the nearby wolf's next target when
  the owner loses health. Capture a player losing health to a warden's boom with a nearby sitting tame wolf,
  and compare the sit order and target on the wolf's next tick.

Poplar boats and chest boats use the existing boat implementation, including its item mapping and inventory.

**Where to start:** `Obsidian/Entities` and its factory; `EntityMetadataParity` checks every entity type and all 44
serializer ids, requires complete layouts for ageable mobs and the metadata implementations above, and checks
representative holder and primitive payloads against the captured serializer bytes.
