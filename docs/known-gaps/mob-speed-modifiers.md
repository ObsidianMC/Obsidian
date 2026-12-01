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
- Disabling AI clears the attack target in [Mob.AI.cs](../../Obsidian/Entities/Mob.AI.cs#L1209), so a NoAI ravager with a target blends toward 0.30. Vanilla keeps the target and blends toward 0.35 (`Mob.java:1307`, `Ravager.java:136–145`).
- The witch decides whether to drink before hazards apply damage in [Mob.AI.cs](../../Obsidian/Entities/Mob.AI.cs#L1196). Vanilla's decision uses health after that tick's hazards (`LivingEntity.java:410–453`, `Witch.java:112–180`).
- The strider checks the current box's lava contact and skips the check on death ticks in [Strider.cs](../../Obsidian/Entities/Strider.cs#L75). Vanilla checks the stored fluid height before the base tick refreshes it (`Strider.java:302–321`, `Entity.java:553–556`).
- The ravager breaks leaves from projected motion every five AI ticks in [Ravager.cs](../../Obsidian/Entities/Ravager.cs#L99). Vanilla reacts to horizontal collision after movement and can jump if it breaks no leaves (`Ravager.java:147–164`).
- The zombified piglin counts down `AngerTicks`, and the loader reads the legacy anger duration in [Mob.Persistence.cs](../../Obsidian/Entities/Mob.Persistence.cs#L465). Vanilla saves and reads the absolute `anger_end_time` deadline (`NeutralMob.java:39–54,112–119`).
- A custom zombie subclass that adds the movement attribute after setting `IsBaby` misses the baby modifier because [SetModifier](../../Obsidian/Entities/Entity.Attributes.cs#L112) skips missing attributes (`Zombie.java:199–207`).
- Mob armour knockback resistance is summed outside the attribute map, so a total multiplier on armour is evaluated against zero ([CombatEffects.cs](../../Obsidian/Entities/CombatEffects.cs)).
- Default damage knockback skips vanilla's direction reroll for non-melee hits, such as a vertical projectile ([Mob.AI.cs](../../Obsidian/Entities/Mob.AI.cs)).
- Converting a mob to another type, such as shearing a mooshroom into a cow, loses active effects that vanilla copies.
- The freeze counter samples the feet before travel and can add only one frozen tick per tick. Vanilla can add two while a mob crosses into a powder-snow block ([Mob.Hazards.cs](../../Obsidian/Entities/Mob.Hazards.cs)).
- A potion effect tick that updates a hidden effect can reinsert an entry that a concurrent clear removed. That
  reinsertion skips the attribute and invisibility refreshes. A non-spectator can stay visible with Invisibility
  active, Speed and Slowness can stay active without their speed modifiers, and Jump Boost can stay active without
  its safe fall distance modifier. An infinite effect never expires to reconcile the stale state
  ([Living.cs](../../Obsidian/Entities/Living.cs#L442)).
- Frost can drop a tick early when a grounded mob steps fully off a lone block. Vanilla retries the support lookup
  using the footprint from before the horizontal move (`world/entity/Entity.java:710`), while `SupportAt` checks the
  final footprint ([EntityContacts.cs](../../Obsidian/WorldData/EntityContacts.cs#L358)).
- Speed and Slowness modifiers settle without a lock, because changing a modifier can call plugin code
  (`OnAttributeChanged`). With effects changing on several threads at once, a plugin observer can see a passing value
  (Speed II, then I, then II again while the effect stays II), and a refresh retries for as long as another thread
  keeps adding and clearing the effect between its reads ([Mob.AI.cs](../../Obsidian/Entities/Mob.AI.cs)).
- Jump Boost's safe fall distance modifier settles the same way. Concurrent changes can expose intermediate modifier
  values to a plugin and keep the refresh retrying while the amplifier keeps changing. If `OnAttributeChanged`
  synchronously changes the active Jump Boost amplifier, the outer refresh calls `SetModifier` again. This reads the
  overridable `Attributes` getter before finding the modifier already matches
  ([Living.Effects.cs](../../Obsidian/Entities/Living.Effects.cs#L46)).
- Invisibility refreshes call the virtual accessors without a lock. Overlapping refreshes can briefly write an older
  flag, call the getter again after a write, or queue an extra metadata update.
- After one retry an invisibility refresh stops and relies on the overlapping refresh to reconcile the flag
  ([Living.cs](../../Obsidian/Entities/Living.cs#L520)).
- An earlier silent refresh can write between the broadcasting refresh's revision and flag reads. Neither sends
  metadata, so watchers keep the old flag until another metadata update, potentially indefinitely with infinite
  Invisibility ([Living.cs](../../Obsidian/Entities/Living.cs#L518)).
- Removal between the active-effect check and the update enqueue can put `RemoveMobEffectPacket` first, leaving the
  client showing a cleared effect ([Living.Effects.cs](../../Obsidian/Entities/Living.Effects.cs#L132),
  [Living.cs](../../Obsidian/Entities/Living.cs#L667)).
- An effect add sends the data it applied, after its refresh callbacks. If a callback synchronously adds the same
  effect again (Jump Boost amplifier 0, then 2 from `OnAttributeChanged`), the outer add's amplifier 0 update follows
  the inner add's amplifier 2, and the client shows 0 while the server keeps 2. The earlier locked version did the same.
- A hit's knockback direction is taken from the attacker's position before the hit commits. Vanilla reads it after
  the damage is applied, from the direct source, so a projectile pushes along its own path. An attacker that moves
  while the hit waits for its level, and a projectile hit, can push the mob a different way than vanilla. Reading it
  after the commit instead would let an attacker that changed level reverse it ([Mob.AI.cs](../../Obsidian/Entities/Mob.AI.cs)).
