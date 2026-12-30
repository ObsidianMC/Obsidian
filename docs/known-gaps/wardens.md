# Wardens

**Status:** open. The first part of [the Warden brain work](../mob-ai-brains-plan.md) covers the listener,
anger, spawn, emerge, dig, investigate, sniff, touch and Darkness. `WardenBrainReplay` owns 36 of the
58 vanilla scenarios in `warden_ticks.json` in this part.

## Roar, targets, melee and sonic boom

- **Combat activities.** The brain chooses ROAR and FIGHT through their entry memories. Vanilla runs the
  combat behaviors in those activities. Obsidian leaves the activities empty and still uses the roar,
  target, melee and sonic timers and attacks in `Warden.cs`. Part 16b covers hurt-driven anger, roar,
  attack-target selection and loss, and melee, including shields. Part 16c covers sonic charge, sound,
  firing, damage and knockback, and recovery. The replay keeps 22 scenarios outside the 16a comparison
  for this later work.
- **Where the replay stops.** Four scenarios end their 16a comparison before the later combat behavior.
  `step_cooldown_and_investigation` compares through row 96 and `snowballs_and_owner_memory` through row 124.
  Both select a roar target on their last compared row and start roaring on the next. The first hurt in
  `saved_anger_merge_then_clamp` comes after its last compared row, row 2.
  `stale_anger_leader_and_valid_suspect` compares through row 22 and starts roaring on row 23; the creative
  suspect vanilla drops on its row 40 is among the rows left. Part 16b takes over the remaining comparisons.
- **Damage vibrations in combat.** Obsidian's current combat timing produces an extra `entity_damage`
  vibration in `hurt_near_and_melee_shield` and `mob_target_then_player_switch` compared with vanilla.
  Compare the accepted hits and emitted events in those scenarios with the 16b attack behaviors.
- **Starting shield use.** Vanilla emits `item_interact_start` when the player starts using a shield.
  Obsidian starts weapon use and updates the player's hand metadata without that game event. Compare
  events on row 1 of `hurt_near_and_melee_shield` for 16b.
- **Player effect packets.** Vanilla sends a player's effect update to that player. Obsidian's
  `Living.SendActivePotionEffect` queues it to the whole level, including for the 16a Darkness pulse.
  The fix stays with 16b. Compare the affected player's stream and a bystander's on `reload_two_suspects` row 46.

## What the replay leaves out

- **Construction.** The replay supplies vanilla's UUID and initial yaw draws, placement and grounded flag.
  Setting the head yaw also turns Obsidian's body, so the replay omits the constructed body yaw that vanilla
  leaves at zero. On reload a second, unspawned warden supplies the extra native constructor draws. A
  fresh spawn followed by an ordinary reload would compare the actual construction and load paths.
- **Fluid state before the first tick.** Vanilla's water contact, depth and lava contact start false or
  zero until sampled on a tick. Obsidian reads the terrain when asked. The comparison omits those three
  fields at construction, spawn and immediately after reload. Ask for them before the first tick in water
  and in lava to see the difference.
- **Removal reasons.** Vanilla records why the entity was removed. A removed Obsidian mob has no such
  reason for the replay to read, so the replay reports a living one as discarded and a dead one as killed.
  Compare captures of discard, death, unload and transfer to distinguish the lifecycle paths.
- **Metadata timing.** Obsidian sends metadata at once. Vanilla sends it on the next tracking pass.
  The replay holds Obsidian's updates until the pass after the row's actions and before the entity ticks.
  It compares changed fields, their values, arrival row and packet order after that adjustment. A client
  recording before and during the tracking pass would show the original timing.
- **Whole metadata packets.** Obsidian sends every field on each update. Vanilla's first tracking pass
  can repeat fields the client received on spawn. The replay removes values that client already has and
  drops any packet emptied by that step. Capture the complete packets from spawn through a later update.
- **Mob motion packets.** Vanilla sends velocity on some tracking passes once motion changes. Obsidian sends
  position and rotation for a mob moving on its own, without a velocity packet. The replay compares the
  warden's and actors' motion state each row. Record both packet streams during a change in speed.
- **Armour stands.** Vanilla's stand draws during construction and retains its next draw, zero hurt
  cooldown and resting Y motion of −0.0784 on the captured rows. Obsidian's stand has no random or hurt
  cooldown and stays at zero Y motion there. The replay still compares its UUID, position, horizontal
  motion, health and removal. A stand's construction and first grounded ticks would show the omitted fields.
- **Player motion after contact.** Vanilla adds horizontal push to a player on contact. Obsidian leaves
  it to the client. The replay omits that player's X and Z motion from the first Warden contact onward and
  still compares Y. A moving player under normal connection ticking would show the trajectory difference.
  See [Camels](camels.md) for shared pushing limits.
- **Tracking range.** At the capture's two-chunk view distance, vanilla stops tracking beyond 32 blocks.
  Obsidian's range broadcasts can reach 100 blocks. The replay drops packets about entities farther than
  32 blocks from the player. Move a client across that distance and compare which updates reach it.
- **Attached sounds.** Vanilla sends the warden's sounds at its position. Obsidian's `Mob.QueueSound`
  attaches them to the entity. The replay substitutes the position when it compares those sounds.
  Compare packet types while the warden moves between tracking updates.
- **Shrieker spawn sound range.** The positional agitated sound uses Obsidian's horizontal entity broadcast range.
  Vanilla's volume-five sound reaches players less than 80 blocks away in three dimensions. Capture recipients above the
  spawn and on either side of the sound's range.
- **Scripted block context.** Vanilla's usual step and landing producers supply the supporting state.
  Obsidian's event emitter can fill it in. The replay records the script's state for these events.
  An ordinary step or landing on thin or off-centre support would check the producer's actual context.
- **Player ticks and unload.** Both sides of the replay advance only the named player clocks, and the
  replay unloads a player without a disconnect. The last ten ticks of vanilla's hurt cooldown are
  normalized away because its repeat-hit window ends at 10 of 20, while Obsidian counts that window
  down from 10 to 0. The unload row omits removal packets. A connected player taking repeat hits
  and then disconnecting would cover the ordinary phases and packet delivery.
- **Other omitted fields.** `meleePathDelay` and `stillTimeout` belong to melee goals and happy ghasts and
  are always null here. The replay also skips the fixture's formatting settings, `inlineShortValues`
  and `indentedLevels`. Unknown Brain entries and projectile constructor draws are described below
  and in [Projectile block hits](projectile-block-hits.md#thrown-projectiles).

## Listening and anger

- **Hearing across a vertical section boundary.** Vanilla dispatches to the listener's registered section,
  which updates when the warden changes storage sections. Obsidian scans the entity grid and tests against
  the current listener position in a loaded chunk. Move the warden's listener from block Y 63 to 64 while its
  feet stay in the same section, then emit at Y 80 directly above it. Vanilla's search skips the old
  registration and Obsidian can hear the event at the inclusive 16-block limit. The downward crossing and
  chunk availability changes also need captures.
- **Projectile owners in another dimension.** Vanilla can resolve a projectile's current owner across
  dimensions before falling back to its saved owner UUID. Obsidian requires the owner to be in the hearing
  level. Send a projectile vibration and move its owner to another dimension before receipt. Compare owner
  resolution and the recent-projectile memory, even when that owner can no longer gain anger there.
- **Reasons for losing a suspect.** Vanilla retains anger by UUID for dimension transfer and unload reasons.
  Obsidian keeps it for any absent living suspect with positive health. Discard a live mob the warden is
  angry at and inspect the next decay and save. Obsidian keeps a UUID entry until its anger decays or resolves.
- **Missing event producers.** Vanilla wardens can receive `block_attach`, `block_detach`, `drink`,
  `elytra_glide`, `entity_mount`, `instrument_play`, `teleport` and the 15 `resonate` events.
  Obsidian has no Warden event kinds for those producers, and a restored event outside its event kinds
  has frequency zero. Start with a mount or teleport within hearing range, or restore competing same-distance
  selector events involving a resonate frequency.
- **Filter order and careful steps.** Vanilla reaches the listener through section dispatch, then filters
  in-flight offers, event type, spectators, careful steps, dampening sources and affected state. It can award
  the `avoid_vibration` advancement criterion to a player whose careful step it filters. Obsidian filters
  event and source before its per-listener checks and awards no criterion there. It uses the source's
  sneaking flag, leaving out vanilla's careful steps from crouching cats and ocelots. Compare a sneaking
  player with and without an idle listener in range, and a hunting cat or ocelot crossing the same floor.
- **Block event without a state.** Vanilla checks dampening on the supplied affected state. For block
  placement, destruction and change, Obsidian falls back to the cell at the event. Emit a block-change
  event over wool with the state omitted and compare whether it is heard.
- **Wool at ray corners.** Both check six rays and require wool on all six to block a vibration.
  Obsidian's shared sculk and allay traversal uses different offsets and chooses different cells at grid ties.
  Test from block (0, 0, 0) to listener block (1, 1, 1) with wool at (0, 1, 0), (1, 0, 0) and (1, 0, 1).
  Vanilla leaves a clear ray through the corner and Obsidian blocks all six.
- **Who can become a suspect.** Vanilla excludes temporary general invulnerability and entities marked dead,
  as well as checking an owner's team for a tamed animal that inherits it. Obsidian checks health, the player
  ability or saved invulnerability flag, and direct scoreboard membership. Offer a vibration from a mob
  with general invulnerability time, a dead-flagged actor with positive health, or a pet with no team of
  its own whose owner is on the warden's team.
- **Who gets the receipt cues.** Vanilla sends entity event 61 to tracking clients and the tendril-click and
  listening sounds within their positional sound radii. Obsidian uses range broadcasts and entity-attached
  sounds. Compare a nearby client that has no tracked warden or a client just outside the tracking boundary.
- **Tied suspects restored from UUIDs.** Vanilla's UUID map and Obsidian's immutable map can enumerate entries
  in different orders. Both keep the live order for equal-ranked suspects. Restore two equally angry
  suspects of the same player or non-player class on the same lookup tick and compare which is picked first.
- **Attributes when loading memories.** Vanilla loads attributes before rebuilding saved Brain memories.
  Obsidian loads the memories first. Warden flag memories are independent of attributes. A memory codec
  that reads a restored attribute during decode would see the difference.
- **Events from another thread.** Vanilla dispatches and ticks listeners on the server thread. Obsidian
  offers from the emitting thread while the warden ticks. An event emitted as a candidate is promoted can
  observe state or time from different ticks. Compare the selected event and arrival when an off-thread
  block or plugin action straddles a tick boundary.
- **An offer during a transfer.** Vanilla unregisters the listener as the level stops tracking the warden. Obsidian
  ignores an offer from a level the warden has left, by the warden's `Level`, which a transfer assigns after it
  takes the warden out of the old level's entities. An offer from the old level in between is still accepted and
  can arrive in the new one. Take the transfer lock for the offer's check, or clear the candidate on arrival.
- **Particle resend recipients.** Vanilla counts the recipients it sends to. Obsidian checks whether a player
  is in range before calling the particle broadcast. If a player moves, joins or leaves in between, the
  resend flag can reflect a different set from the actual delivery. Cross the particle's range during a
  reload resend and compare delivery and the flag on the next tick.
- **Clearing a target during receipt.** Vanilla erases the attack memory when a newly angry warden turns
  from a non-player target to a player. Obsidian clears through a cancellable target-change callback after
  adding anger. A plugin cancelling the clear can keep the old target, affecting subsequent sounds and
  disturbance. A target the callback sets in its place stays.
- **Movement during set-down.** A walking packet can move the player after Obsidian checks the old seat and before
  it takes the player movement lock. The set-down can overwrite that move and use stale coordinates for its region
  handoff. Check the seat and commit the set-down under the same movement lock.
- **Observer packets after set-down.** Obsidian builds the teleport packet and reads its broadcast level and
  position after releasing the transfer lock. A concurrent transfer can send old coordinates to observers in
  the new level. Capture the packet and its routing inputs together before releasing the lock.

## Touch and riding

- **Mobs in the capture's arena are never touched.** Vanilla pushes a mob other than a player only where the level
  ticks entities (`LivingEntity.isPushable`, `ServerLevel.isPositionEntityTicking`). The capture marks its arena's
  chunks for the entity storage alone and ticks each actor itself, so no mob there starts the warden's touch
  cooldown (the golem of `ridden_warden_and_force_unmount`, for one). The replay's level ticks no mob's position
  either (its `mobs the warden touches` exclusion), except in the snowball scenarios, which have no other mob. So
  the rows show a player's touch and a mob that isn't touched; a mob's touch where entities tick rests on the
  source. Capture a zombie walking into a warden in chunks with a ticket.
- **What counts as a touch.** The warden's touch counts players, the mobs the shared push step calls pushable, and
  every other living entity that is alive, off a climbable block and where the level ticks mobs, leaving out armour
  stands, bats, a creaking that is looked at and a warden in the ground. Vanilla also pushes boats and minecarts,
  which start the touch cooldown and set a disturbance; Obsidian's touch leaves them out. A player on a ladder still
  counts here, where vanilla's doesn't, and an open trapdoor above a ladder isn't treated as climbable. See
  [Camels](camels.md) for the shared push step's limits.
- **First touch in a crowd.** Obsidian spends the cooldown on the eligible overlap with the lowest entity ID.
  Vanilla spends it on the first eligible overlap in its entity storage query. Capture two overlapping players
  on opposite sides of a section boundary with IDs in reverse query order.
- **Cramming before touch.** When the roster reaches the enabled cramming limit, vanilla draws an integer below
  four and can apply six damage before touch. Obsidian's [shared push step](camels.md) has no cramming phase.
  Crowd a standing warden and compare health, touch and later draws.
- **Wide hitboxes.** Obsidian's extra living-entity touch query limits the distance between actors' feet before
  testing their boxes. Vanilla tests box intersections in the sections it visits. Capture a large slime whose
  box overlaps the warden from outside that distance, with both actors in the same ticking section.
- **Boarding and getting off.** A player who boards a mob that is no animal is seated at once, and one who gets off
  is set down on top of it in the ordinary case, as in vanilla. Animals, boats and minecarts have their own vanilla
  set-down spots and keep the older behaviour described in [Camels](camels.md).
- **What a boarding player is sent.** Vanilla stands the player up, sends it the seat's position with no speed and
  then the mount's active effects (`ServerPlayer.startRiding`), and takes those effects away when it gets off.
  Obsidian sends the rider no position, leaves a crouching, swimming or gliding pose as it is, and sends no
  effects. A rider whose client still has a position to confirm isn't moved to the seat, and doesn't follow its mount
  on the server until the client answers (`PositionFromVehicle`), which is also why the seat's position isn't sent:
  it would leave every rider waiting for that answer. Sending it needs the seat worked out and committed under one
  lock, with the rider's speed cleared on the server too. Record the rider's packets on boarding a mob that has an
  effect.
- **Non-forced rides.** The warden refuses to board anything unless forced, as vanilla's `Warden.canRide` has it.
  The captured ride is a forced one; an empty boat meeting a warden has no captured rows.
- **Riding replay coverage.** `ridden_warden_and_force_unmount` compares server positions and named events.
  It omits the rider's position confirmation and passenger-list packets, and drops horizontal motion checks once
  a rider overlaps the warden. Record both packets and check motion during the ride and set-down.
- **Dismount on removal or in a portal.** A player riding a mob that `Mob.RemoveAsync` removes, or whose plugin
  unloads, stays exactly where it sat. One whose mob a plugin takes out of the level with
  `ILevel.DestroyEntityAsync` alone, which doesn't mark the mob removed, gets off on its next tick and is put on top
  of where the mob stood, unless the mob is an animal. One getting off a live warden that stands in a portal is put
  on top of it too. In all three cases vanilla keeps the rider at its seat, no lower than the mount's feet, and moves
  a normal-sized rider up out of blocks (`LivingEntity.dismountVehicle`). Capture the dismounts with a low ceiling
  above the seat.

## Movement and summoning

- **Nearby warden at summon.** Vanilla checks for a nearby warden when raising the shrieker warning,
  then attempts its delayed summon without repeating that check. Obsidian also checks for a warden within
  48 blocks at summon time. Bring one into range after the warning and before the response.
- **Shrieker spawn clearance.** Obsidian checks the standing box against blocks and checks the candidate column
  against the border. Vanilla also checks the standing box for entity and border collisions. Capture retries
  with a boat above the emerging box and with the standing box crossing a fractional border.
- **Command summons in Peaceful.** Obsidian accepts and finalizes a bare `/summon` for a warden in Peaceful.
  Vanilla rejects types disallowed in Peaceful before loading or finalizing them. Apply the rule in the shared
  summon command and compare the result and spawn draws for a warden and an allowed type.
- **Follow-range bonus during spawn.** Obsidian always draws and installs the spawn bonus. Vanilla preserves an
  existing `minecraft:random_spawn_bonus` modifier, skips its two draws and still draws for handedness. Install
  the modifier before finalization and compare the bonus and draw order.
- **Standing box after emergence.** Obsidian expands the box at the old feet. Vanilla can move the enlarged
  box to a nearby free position when the warden stands. End emergence under a low ceiling with room below
  and compare the position and box.
- **Warden dimension transfer.** Obsidian carries the same warden, including running brain controls, listener
  and live anger references. Vanilla creates a replacement and restores saved state. Transfer during a dig
  with a pending vibration and compare the pose, dig timing, receipt and suspect resolution.
- **Path distance on slopes.** Vanilla measures the warden's node distance horizontally. Obsidian's
  shared pathfinder uses three dimensions. Capture a route with enough elevation change to alter its
  search range or node choice.
- **Swimming sound.** The warden emits a swim vibration in Obsidian, while vanilla also plays a swim sound.
  Move a warden through water far enough to cross its step-distance threshold. See
  [Mob step sounds](mob-step-sounds.md) for the shared swim-sound gap.
- **Steps on climbable support.** Obsidian counts horizontal travel and requires ground contact to step.
  Vanilla counts vertical travel on climbable support and can emit a step while off the ground. Move a warden
  vertically on a ladder and compare step sound, vibration and sound seed.
- **Swimming at small scale.** Obsidian requires water deeper than 0.4 for CORE Swim. Vanilla drops the threshold
  to zero when the warden's eye height is below 0.4. Capture a scaled-down warden in shallow water and compare the
  swim start and jump draws.
- **Last move while digging.** On a vertical collision, Obsidian replaces the departing warden's Y motion using
  fixed gravity and air drag. Vanilla skips collision restitution for the discarded warden and still applies its
  normal travel forces. Capture a final downward move that clips the floor with modified gravity.

## Rules without a captured comparison

- **Damage while digging or emerging.** Vanilla accepts damage types tagged to bypass invulnerability in
  those poses and skips hurt anger. Obsidian lets void damage bypass the pose guard, and outright
  kills use the shared outright-damage path. The warden skips its hurt-anger handler in either pose.
  Apply native out-of-world and generic-kill damage during both poses and compare damage and anger.
- **Darkness boundaries.** Both skip teammates and players exactly 20 blocks away. Obsidian refreshes
  eligible Darkness with 199 ticks left and skips refresh at 200 or with an infinite duration, as vanilla
  does. Compare players at 19.99 and 20 blocks with those three effect durations and a teammate control.
- **Current projectile owner at receipt.** Vanilla resolves the current owner before using the event's saved
  fallback. Obsidian reads a reloaded arrow's cached owner, which the arrow's tick fills periodically. Reload
  a pending arrow vibration without a fallback and bring the owner back before receipt and the arrow's lookup.
  Compare anger and recent-projectile memory. The existing reload captures cover the fallback.
- **A projectile's owner in another level.** Obsidian counts an owner only while it is in the level that hears the
  projectile, so a player who threw and then changed dimension leaves no recent-projectile memory. Vanilla asks the projectile for its owner, and whether that still finds a player who
  left for another dimension depends on the reference it keeps; it would then write the memory and add no anger.
  Throw, leave through a portal before the sound arrives, and compare the memory and the disturbance.
- **A living suspect leaves the level.** Vanilla can keep the grudge by UUID on a dimension transfer.
  Obsidian keeps a positive-health suspect by UUID when the old level can no longer find it. The test
  scripts reinsertion in the same level. Capture a real transfer and return and compare the remaining anger.
- **Malformed or unusual listener and anger data.** Obsidian keeps the first three values of an overlong position
  list. Vanilla drops the event through its lenient optional. Vanilla accepts numeric lists for UUIDs and int
  arrays for positions, and truncates fractional delay and anger toward zero. Obsidian requires int arrays for UUIDs
  and lists for positions, and floors those fractions. Reload each form separately and compare state and the next save.
- **One unreadable suspect.** Both discard the whole saved anger list when one entry can't be read. A suspect whose
  UUID is a numeric list is unreadable to Obsidian alone, so there it costs the whole list where vanilla keeps every
  suspect. Vanilla itself always saves an int array.
- **Saved anger for a suspect already known.** Both replace the live amount with the saved one when a UUID resolves
  to an entity the warden already holds anger against. Vanilla then lists that entity twice; Obsidian keeps one
  entry. Unload and reload a suspect, anger the new object before the next decay, and compare the amounts, the
  order of suspects and the next save.
- **Wind bursts while in the ground.** An explosion neither hurts nor pushes a digging or emerging warden, as
  vanilla's `Warden.ignoreExplosion` has it. A wind charge's burst (`AbstractLevel.WindCharge.cs`) still pushes one.
- **Legacy Warden saves.** Vanilla uses its saved anger, listener and Brain entries. Obsidian converts its
  old anger, vibration cooldown, recent-projectile, idle, sniff and touch tags, and an emergence in progress, when
  their replacements are absent.
  It consumes the old tags on read. Load an old save, let the migrated memories expire, then save and
  reload again to check that they stay gone.
- **Unknown Brain entries.** Vanilla drops an unrecognized key. Obsidian keeps its raw NBT tag, including
  non-compound types. Both the Warden and Breeze replays assert that an injected integer is saved unchanged
  by Obsidian, then remove it for the vanilla comparison. Other raw tag types have no captured row.

- **Idle despawn draw for a named warden.** In Obsidian a custom name alone suppresses the idle draw. Vanilla
  checks the persistence flag and passenger or leash state. With persistence cleared, capture a named warden
  that rides nothing and has no leash while its idle counter exceeds 600. Compare the draw as it stays alive.
- **Throwable rules.** Water drag, snowball damage before landing and launch behavior have source checks only.
  See [Projectile block hits](projectile-block-hits.md#thrown-projectiles).

## Other uncaptured cases

- **A single anger increase past the cap.** The native save scenario combines a hurt increase with
  the roar's increase. Obsidian clamps an existing live entry at 150 on increase. Capture after a
  single live increase from above 150, before any native ROAR increase, to isolate that write.
- **A fractional border and a vibration origin.** Both decide Warden admission from the event's block.
  Compare an origin just outside a fractional border edge with one inside it in the same block, with
  both offers in hearing range.
- **Vibration filters in isolation.** Capture matched silent, no-AI and dead wardens offered the same
  event. The no-AI case changes state after acceptance. A separate projectile case should let the
  recent-projectile memory expire before the next arrival to check the return to first-hit anger.
- **Natural movement and block events.** Capture ordinary footsteps with matched wool controls, a
  player placing a real block, and partial six-ray wool cover. Advance the warden and its listener
  across sections and record recipient changes as the players move too.
- **Player and connection phases.** Capture native player and connection ticks around a hit, recording
  the post-hit trajectory, exact client cadence, packet bytes and complete movement stream.
- **Visible roster.** The shared sensor in Obsidian takes the grown box and caches line of sight by
  actor until its next scan, as vanilla does. Use an actor inside the box but outside the sight sphere
  and change line of sight after the cache is populated.
- **Walk-target behavior.** Compare the shared walk behavior to vanilla's movement sink for a sealed
  destination with null or partial paths, a target moving exactly two blocks and then farther, and a
  stuck retry. Record path and unreachable memories along with the movement.
- **Melee geometry.** Part 16b still needs captures at the native hitbox edge and with no vertical overlap.
- **Emerge and dig entry.** The Obsidian brain waits for the walk target to clear before starting emerge.
  DIG waits when dry and airborne and can leave immediately in fluid when airborne. Compare vanilla
  in those cases, including shallow and deep water versus lava.
- **Shrieker warning and retry.** Capture the native warning participants and cooldown, the delayed
  response, failed placement and the random draws on each candidate before a successful retry. This
  would check the warning and summon paths in `AbstractLevel.GameEvents` together.
- **Client presentation.** The Warden replay compares server state and emissions. A client capture is
  needed to check vanilla's heartbeat, animations and debris during digging and emerging.
- **Anger conversion phase.** Obsidian draws the initial lookup delay from zero through two decays.
  Compare the distribution on native spawns and reloads without setting the phase in the harness.
