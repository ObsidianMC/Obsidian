# Species-specific mob speeds

These species still use Obsidian's float `MovementSpeed` overrides. Their move controls inherit the same fallback
through subclasses. The vanilla references below are paths within the 26.3 decompile.

| Species | Obsidian override | Vanilla 26.3 speed |
|---|---|---|
| Copper Golem | [CopperGolem.cs:66](../../Obsidian/Entities/CopperGolem.cs#L66) | The 0.2f base is stored as a double. Weathering changes state and eventually turns the golem into a statue in `world/entity/animal/golem/CopperGolem.java:101–103,264–284`. |
| Frog | [Frog.cs:33](../../Obsidian/Entities/Frog.cs#L33) | A double base of 1.0 feeds the swimming control, which then applies its in-water and land factors in `world/entity/animal/frog/Frog.java:92,270–273` and `world/entity/ai/control/SmoothSwimmingMoveControl.java:45–60`. |
| Phantom | [Phantom.cs:35](../../Obsidian/Entities/Phantom.cs#L35) | The flight control approaches a turn-dependent target speed and updates motion directly in `world/entity/monster/Phantom.java:378–421`. |
| Vex | [Vex.cs:34](../../Obsidian/Entities/Vex.cs#L34) | The flight control scales its double motion by the move request and distance in `world/entity/monster/Vex.java:299–313`. |
| Warden | [Warden.cs:97](../../Obsidian/Entities/Warden.cs#L97) | The 0.3f base is stored as a double. Brain activities select or stop movement in `world/entity/monster/warden/Warden.java:185–188`, `world/entity/monster/warden/WardenAi.java:85,125–149`, and `world/entity/ai/behavior/warden/Roar.java:40–43`. |

## Other movement and knockback gaps

- Obsidian saves a witch's drink progress and a strider's last cold state in entity tags. Those tags rebuild the
  transient modifiers during load. Vanilla determines both states anew during gameplay after load.
- Mob armour knockback resistance is summed outside the attribute map, so a total multiplier on armour is evaluated against zero ([CombatEffects.cs](../../Obsidian/Entities/CombatEffects.cs)).
- Default damage knockback skips vanilla's direction reroll for non-melee hits, such as a vertical projectile ([Mob.AI.cs](../../Obsidian/Entities/Mob.AI.cs)).
- Converting a mob to another type, such as shearing a mooshroom into a cow, loses active effects that vanilla copies.
- The freeze counter samples the feet before travel and can add only one frozen tick per tick. Vanilla can add two while a mob crosses into a powder-snow block ([Mob.Hazards.cs](../../Obsidian/Entities/Mob.Hazards.cs)).
- A potion effect tick can restore an entry that a concurrent clear removed, leaving the effect active without its
  speed modifier. Restoring a cleared effect is an existing race in the effect tick ([Living.cs](../../Obsidian/Entities/Living.cs#L445)).
- Frost can drop a tick early when a grounded mob steps fully off a lone block. Vanilla retries the support lookup
  using the footprint from before the horizontal move (`world/entity/Entity.java:710`), while `SupportAt` checks the
  final footprint ([EntityContacts.cs](../../Obsidian/WorldData/EntityContacts.cs#L358)).
- Speed and Slowness modifiers settle without a lock, because changing a modifier can call plugin code
  (`OnAttributeChanged`). With effects changing on several threads at once, a plugin observer can see a passing value
  (Speed II, then I, then II again while the effect stays II), and a refresh retries for as long as another thread
  keeps adding and clearing the effect between its reads ([Mob.AI.cs](../../Obsidian/Entities/Mob.AI.cs)).
- A hit's knockback direction is taken from the attacker's position before the hit commits. Vanilla reads it after
  the damage is applied, from the direct source, so a projectile pushes along its own path. An attacker that moves
  while the hit waits for its level, and a projectile hit, can push the mob a different way than vanilla. Reading it
  after the commit instead would let an attacker that changed level reverse it ([Mob.AI.cs](../../Obsidian/Entities/Mob.AI.cs)).
