# Player attribute packets

**Status:** partial. A player is sent all of its attributes once after joining and once after each respawn, and its
changed attributes as they change. None of this is captured from vanilla.

- **What a player is sent about itself.** Vanilla has no full attributes packet at join or respawn. Its
  `ServerEntity.sendDirtyEntityData` sends the client-syncable attributes that changed to the player and to those
  tracking it, then empties the changed set, so what the first packet holds depends on the player: its saved
  abilities, its equipment, its effects. Obsidian sends every syncable attribute the player has on its first
  equipment update ([`PlayerBase.Attributes.cs`](../../Obsidian/Entities/PlayerBase.Attributes.cs)), untouched
  defaults such as gravity and scale included. That packet doesn't empty the changed set, so the changed-attributes
  packet of the same tick can repeat its values. Repeats don't stack on the client. Capture the attribute packets of
  a join and of a death respawn, with and without equipment and effects.
- **Creative reach.** Vanilla's `ServerPlayer.updatePlayerAttributes` puts creative mode's modifiers on the block and
  entity interaction ranges, so they reach the client with the attributes. Obsidian adds the bonus where the server
  measures reach ([`PlayerBase.Helpers.cs`](../../Obsidian/Entities/PlayerBase.Helpers.cs)) and never puts it on the
  attributes, so the client is sent the unmodified ranges.
- **A packet in flight across a respawn.** A full packet owed from the join or an earlier respawn can still be in the
  packet broadcaster's queue when the next respawn starts, and reach the client before or after that respawn's
  packet. The packet the new respawn owes always follows it. A plugin's packet handler can also cancel either one.
  Ordering these would change how cancellation works, so it is left.
- **Attributes outside vanilla's player set.** A plugin or an edited save can give a player an attribute vanilla's
  player supplier doesn't create, such as `flying_speed`. Obsidian sends it; vanilla refuses to create it.
