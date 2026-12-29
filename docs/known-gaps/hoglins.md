# Hoglins

**Status:** open.

The hoglin runs vanilla's brain (`HoglinAi`): its sensors, its core, idle, fight and avoid activities, how it calms
down near a repellent and walks away from it, how it reacts to a hit, and how it calls the hoglins it sees to attack or
to retreat. These parts are missing:

- **Blocked attacks.** An adult's attack that a shield blocks doesn't throw the defender.
- **Who fed it.** Vanilla saves the player who last made an animal ready to breed (`LoveCause`). Obsidian keeps it only
  while the animal is loaded.
- **A baby's experience.** Vanilla's baby drops 3 experience, Obsidian's none.
- **Breeding credit.** Vanilla counts the bred pair for the player who fed one of them (the `animals_bred` statistic and
  the `bred_animals` advancement trigger). Obsidian counts it for no animal.
- **Ending love.** In vanilla a hit ends the love of every animal. In Obsidian it ends only the hoglin's.
- **Peaceful difficulty.** Vanilla removes hoglins on Peaceful, even persistent ones. Obsidian keeps them.
- **Natural spawning.** Vanilla spawns no hoglin on a nether wart block. Obsidian doesn't check the block below.
- **Turning into a zoglin.** The zoglin takes over the hoglin's place, motion, name, equipment, hurt time, effects,
  silence, lack of gravity, portal cooldown and team, but not its riders, vehicle or leash, nor its fire, fall distance,
  entity tags or custom data. In vanilla it takes over all of these. The effects are copied and the hoglin's
  immunity checked just before the swap, outside the level's lock, so a change in that instant is missed: an effect a
  command gives or takes then isn't carried over, and a hoglin made immune then still turns. There is a second
  gap after the swap: a plugin that removes the zoglin once it has joined the level, but before its spawn is sent, can
  have its removal reach players first.
- **A threat that leaves during a herd call.** A hoglin told to retreat drops its target first, which a plugin can
  handle. If that handler moves the threat to another level, the hoglin has dropped its target for nothing; it then
  neither flees nor spends the retreat draw.
- **Entities at the same distance.** The brain's senses list living entities nearest first. At the same distance vanilla
  keeps the order the entities joined their section in. Obsidian lists them by entity ID within a section
  (`NearestLivingEntitiesSensor`), so a hoglin can pick another of two equally near ones.
- **Silent hoglins.** Vanilla draws the pitch of an attack, activity or zombification sound from the mob's random even
  when the mob is silent. Obsidian's silent mob draws nothing (`Mob.PlayMobSound`), so its later random choices differ.

`HoglinBrainReplay` compares the hoglin with the ten captured scenarios (`hoglin_ticks.json`). This page lists
what the replay leaves out.

Vanilla applies a held weapon's attack damage to every mob as its tick begins. In Obsidian the hoglin and the zoglin do
the same, but each species that counts its weapon does so on its own, and the others hit without it. What they count is
a number added to their own damage, worked out from the main hand alone (`Mob.GetWeaponDamage`):

- A modifier that multiplies damage doesn't multiply the mob's own. With an item that adds 100% of the total, a
  hoglin's attack damage stays 6, where vanilla's becomes 12.
- Attack damage from the off hand or from armour doesn't count.
- Enchantments that act after a hit, such as the defender's Thorns, don't act on their hits.

## What the replay leaves out

- **Step sounds.** Obsidian doesn't play a mob's step sounds, so they and their seed draws aren't compared.
- **Sound range.** Vanilla sends a mob's sound to players within 16 blocks, more for a louder one. Obsidian sends it to
  every player in entity broadcast range. Sounds vanilla wouldn't send are counted, not compared. For the sound of
  turning into a zoglin the replay measures from the packet's position, which is cut to an eighth of a block, so a
  listener that close to the edge of the range could be counted on the wrong side. No captured listener is.
- **Constructor draws.** Vanilla draws a mob's UUID and starting yaw from its random. Obsidian doesn't, so the replay
  takes those five draws itself.
- **Player tick count.** Obsidian's players have none; the capture's is always 0.
- **Player pushes.** Vanilla's server moves a player a mob touches. Obsidian leaves that push to the player's client. In
  `hoglin_baby_follow_attack_and_retreat` the replay leaves out the player's sideways motion on ticks 24 to 44. The
  capture records one motion per tick, which there adds up the push, the knockback of the hit on tick 26 and the motion
  the player kept, so that knockback isn't compared either: after the hit vanilla's player moves at 0.438
  along Z, kept motion included, and Obsidian's at 0.4. The player's vertical motion is compared, and so is all player
  motion in the other scenarios.
- **Feeding.** The breeding scenario feeds the hoglins through `Animal.FeedInReachAsync`, not through the player's use
  of the item, so the replay doesn't cover how that use reaches the hoglin.
- **Player damage cooldown.** Vanilla counts it from 20 and lets a hit through at 10. Obsidian counts only those first
  10 ticks, so the last 10 aren't compared.
- **Ordinary piglins.** Obsidian's piglin still runs on goals and spawns with its own draws and gear. The replay leaves
  out its spawn draws and gear, its age and size at the spawn, and on every tick its loot pickup, follow range, attack
  damage and navigation speed. It then gives the piglin its captured age and gear, moves its random and the level's to
  where vanilla's spawn left them, and takes the level draw vanilla's piglin makes for its hunting cooldown when a hoglin
  hurts it. It prints each of these steps. The piglin's position, motion, health, hurt state, sounds, other draws and,
  after the spawn, its equipment (item, count and drop chance) are compared.
- **Navigation speed.** Vanilla's navigation has a speed of 0 until its first path. Obsidian's starts at 1 for the
  zombie, as for most mobs. The replay leaves it out for the zombie while it has no path. The hoglin's and the zoglin's
  start at 0.
- **The discarded hoglin's last move.** Vanilla finishes the tick of a hoglin that turned into a zoglin, so the discarded
  hoglin moves once more. No player sees it. Obsidian ends a mob's tick once it has left the level (`Mob.CanGoOnIn`). The
  replay leaves out that hoglin's position and motion while Obsidian's stays where the zoglin was born.
- **Sound packets.** Vanilla plays a mob's voice at the spot the mob is at. Obsidian sends a mob's voice from the mob, so
  it follows it. It sends by position only the sound of turning into a zoglin and the hurt sound of a fall or a
  damaging block. For a sound sent from the mob, the replay compares where the mob was as the action or its step began
  with where vanilla's sound was.
