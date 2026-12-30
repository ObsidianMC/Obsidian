# Shields

**Status:** partial. The warden replay covers stock shield use, blocking and disable feedback.

## Blocking and feedback

- **Stack components and cooldown groups.** Vanilla's `LivingEntity.applyItemBlocking` uses the stack's
  `blocks_attacks` for living entities, including partial blocks and wear based on blocked damage.
  `BlocksAttacks.disable` scales the disable time and uses the stack's cooldown group, which
  `ServerItemCooldowns.onCooldownEnded` clears on the client. Obsidian blocks by shield item ID for players only
  and takes the whole hit on the shield. A warden disables the stock shield group for 100 ticks without an expiry
  packet. Capture a shield with the component removed, a shield that blocks 15 of 30 damage, a half-scale
  disable for 50 ticks in a custom group and a mob using a blocking item.
- **Use vibrations.** Vanilla's `ItemStack.causeUseVibration` checks `use_effects` for both ends of a shield use.
  Obsidian emits both for a nonempty shield by item ID. Start and release a shield with the component removed
  and one with interaction vibrations disabled, and compare the game events.
- **Sound recipients and statistics.** Vanilla's `BlocksAttacks.onBlocked` and `BlocksAttacks.disable` play the
  stock sounds to players less than 16 blocks away in three dimensions. Obsidian uses the entity broadcast
  range. Vanilla's `BlocksAttacks.hurtBlockingItem` and `LivingEntity.hurtServer` also award shield use and
  blocked-damage statistics. Obsidian omits both. Block a fresh 30-damage hit with observers inside and outside
  16 blocks, and compare their packets and the holder's statistics, including the 300 blocked-damage units.
- **Which way the holder faces.** Vanilla's `LivingEntity.applyItemBlocking` takes the head rotation, which
  `Player.aiStep` copies from the body's on the player's own tick. Obsidian takes the yaw of the last movement
  packet. A player who turns around and is hit before their next tick blocks in Obsidian and not in vanilla.
  Send a half turn and land a hit from behind in the same tick.
- **Splash potions.** Vanilla's splash damage is indirect magic, which shields and armor don't reduce. Obsidian
  deals it to anyone but the thrower as a melee hit from where the thrower stands, or from the bottle when a
  dispenser fired it, so a shield facing that way blocks it and armor reduces it. A player's damage event for the hit
  also carries that position, where vanilla's `ClientboundDamageEventPacket` has a position only for a source made
  with one. The thrower's own share is magic damage as in vanilla. Throw a Harming potion at a player with a raised
  shield and compare the damage, the shield's wear and the damage event.

See [Wardens](wardens.md#combat-checks-requiring-a-plugin-or-a-second-thread) for a disable overlapping another use.
