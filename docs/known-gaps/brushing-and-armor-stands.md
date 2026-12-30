# Brushing and armor stands

**Status:** partial. Brushing suspicious sand and gravel and using armor stands work and are checked against vanilla
by `brushing.json` and `armor_stand_use.json` (see [scenario captures](../scenario-captures.md)). What's left:

## Brushing

- **Item entities and falling blocks don't emit `hit_ground`.** Vanilla's item entity, landing on the sand a brushed
  block became, and a falling suspicious block landing before it breaks, both emit `minecraft:hit_ground`. Obsidian's
  item entities and falling blocks emit nothing when they land. The brushing replay pins exactly those two events
  (`sand_top_completes_with_loot` tick 101, `falls_after_a_stroke` tick 19) and fails once either is sent. Fixing it
  belongs to entity movement's game events, not to brushing.
- **Entities in the brush's way.** Vanilla aims with `ProjectileUtil.getHitResultOnViewVector`, which also hits
  pickable entities (an armor stand, a falling block, another player) and lets go of the use when it does.
  `PlayerBase.BrushTarget` only clips block collision shapes, so a brush keeps stroking the block behind an entity.
  No case covers it.
- **A busy inventory skips a stroke.** A stroke changes the block and wears the brush under the level's tick lock
  with the player's inventory tried, never waited for (see [inventory and world locking](inventory-world-locking.md)).
  When the inventory is busy (a click being applied at that moment), the whole stroke is skipped, sound included,
  and the next one ten ticks later tries again. Vanilla has no such case. The same applies when, between rolling the
  block's loot (outside the locks, since a plugin's table could load chunks) and the stroke, the table changed, the
  block or its block entity was replaced, or the brush's count or components changed.
- **Another brush in the same hand.** Vanilla's `updatingUsingItem` keeps a use going when the hand holds another stack
  of the same item, so swapping one brush for another mid-brush carries on with the new one. Obsidian's held use
  follows the stack it started with and stops when it's replaced. Not captured.
- **The use's start and end game events for other items.** Vanilla's `LivingEntity.startUsingItem` and
  `LivingEntity.stopUsingItem` use the stack's `use_effects` to emit `item_interact_start` and
  `item_interact_finish`. Obsidian emits these for brushes and shields in its weapon-use paths, and omits
  them for bows, crossbows and tridents. Capture starting and ending a use of each weapon near a listener.
- **Container loot doesn't fire `player_generates_container_loot`.** Brushing fires it with the loot table rolled;
  chests, barrels and chest vehicles opening their loot don't yet.
- **Loot rolled from the level's sequence.** A brushable block with no `LootTableSeed` rolls from the level's random
  sequence for its table, as vanilla does, but the capture only uses fixed seeds: the sequence depends on the world
  seed, which the capture's world and the replay's don't share.
- **Rotation lag.** Vanilla aims with the last tick's head rotation (`getViewVector(0)`); Obsidian aims with the current
  one. The probe sets both to the same value, so the capture can't show the difference; a client turning between
  ticks could see a stroke land one tick earlier on the new target than vanilla.

## Armor stands

- **Hitting and breaking stands.** Only using a stand is modelled on `ArmorStand`: hitting it (the wobble, two hits to
  break it, creative breaking), dropping what it wears and holds, and fire and explosions breaking it aren't, and
  haven't been checked against vanilla.
- **Other entities' interactions.** Armor stand use and mob shearing each handle the success swing and
  `player_interacted_with_entity` trigger. Equipment shearing also awards `player_sheared_equipment`.
  Ordinary mob use returns whether the mob used the click and emits `entity_interact` on success.
- **Busy inventory on a mob click.** When the inventory is busy at event-time capture, the click follows ordinary
  mob use. Only direct dispatch tries to capture the hand at dispatch time.
- **Outgoing leads at region boundaries.** The scan can miss a leashed mob crossing a region boundary. The lead
  stays attached and the holder's equipment can be sheared.
- **Sneak flags in queued packets.** A sneak change from an interaction queues the shared flags at once, and the
  player's next tick queues them again when the change moves the pose, without the player itself. Vanilla packs
  the change once per tracker flush. Both packets carry the live state when they're sent, so trackers can get two
  packets with the same flags and pose, and two opposite changes before the queue drains can do the same.
- **Equipment packets come sooner.** Vanilla sends a stand's changed equipment from its next tick; Obsidian sends the
  changed slot when the use commits. The packets are the same.
- **Renaming with a name tag.** A name tag passes the stand's own use, as vanilla's does, and goes to the held item's
  use on a living entity, whose renaming isn't covered by this capture.
