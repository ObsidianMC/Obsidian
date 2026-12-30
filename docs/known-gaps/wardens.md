# Wardens

**Status:** open. Part 16a of [the Warden brain work](../mob-ai-brains-plan.md) covers the listener, anger,
spawn, emerge, dig, investigate, sniff, touch and Darkness. Part 16b runs the ROAR and FIGHT activities,
including hurt-driven anger, target acquisition and loss, pursuit and melee with stock shields. Part 16c adds
the sonic boom to FIGHT. Darkness updates go only to the affected player.

`WardenBrainReplay` runs all 58 scenarios in `warden_ticks.json` with no early row limits, and all of them match
vanilla. What is listed below is outside those scenarios.

## Roar, targets and melee

- **Combat during dimension transfer.** Vanilla's `Entity.teleportCrossDimension` creates a replacement from
  saved state, without the running roar, either target or melee cooling. Obsidian transfers the running brain,
  pose, roar target and melee cooling. Destination AI initialization clears the raw attack target, but a roar
  can finish and install its old-level target and sonic cooldown. Transfer mid-roar and mid-fight and compare
  those memories and the pose on arrival and after the next tick.
- **Melee reach with equipment or riders.** Vanilla's `Mob.isWithinMeleeAttackRange` uses the active item's range,
  widens the attack box to include the attacker's mount horizontally and uses the target's passenger-adjusted
  hitbox. Obsidian uses bare reach and each entity's own box for the warden. Capture a spear target inside the
  weapon's minimum range and mounted cases where the adjusted boxes change whether a strike lands.
- **Armed melee.** Vanilla's `Mob.doHurtTarget` uses the weapon's damage source and modifiers before player
  difficulty scaling, then applies enchanted knockback, weapon wear and enchantment effects on accepted hits.
  Obsidian scales before adding the weapon bonus, uses the ordinary melee source and skips weapon wear.
  It applies post-attack effects only on health loss, before the attribute-only extra knockback. Capture an
  Easy or Hard hit with a Knockback sword and a Fire Aspect hit taken entirely by absorption.
- **Invulnerability in FIGHT.** Vanilla's `Warden.canTargetEntity` and `WardenAi.onTargetInvalid` drop a target
  with general invulnerability time and clear its live anger. Obsidian checks the saved flag and player
  abilities. Its incoming mob damage path also lets a melee hit hurt a warden with the saved invulnerability
  flag, where vanilla's `LivingEntity.hurtServer` refuses damage and `Warden.hurtServer` still reacts.
  Capture both cases, sampling health, target and anger separately from the hurt cooldown.
- **Indirect hits from other producers.** Vanilla's `Warden.hurtServer` takes the attacker as its target at once
  only for a direct hit or an attacker closer than 5 blocks. Obsidian tells an indirect hit by the direct entity
  its producer names, as snowballs, splash potions, rockets and explosions do. The impact of a fireball, llama
  spit and evoker fangs hand over their owner alone (`MobProjectile.DamageTargetAsync`, `EvokerFangs`), so a
  warden they hit targets the owner from any distance; a fireball's blast names the fireball. Capture a ghast's
  fireball and an evoker's fangs hitting a warden from more than 5 blocks.
- **Damage types of owned explosions.** Vanilla's `DamageSources.explosion` and `DamageSources.fireworks` send
  `player_explosion` for a blast with both a direct and a causing entity, and `fireworks` for a rocket. Obsidian
  sends `explosion` for both, and names an ownerless TNT, rocket or potion as its own cause where vanilla has
  none. Compare the damage event of a player hit by another player's TNT and rocket, and by a dispensed one.
- **Hits that do no damage.** Vanilla's `LivingEntity.hurtServer` goes on with a hit of no damage: a fresh one
  starts the hurt cooldown and sends the damage event and the hurt sound. In Obsidian a snowball or egg that does
  no damage commits no hit on any mob (`Mob.TakeHitAsync` returns first). What it still does is anger the warden,
  run the species' own step for an attempted hit, and alert a mob to the snowball's thrower. Capture a snowball
  hitting a warden and another mob, and compare the cooldown, event and sound.
- **Anger on a lethal hit.** Vanilla's `Warden.hurtServer` still raises anger after ordinary death processing.
  It can refresh an existing dig cooldown and install the attack target and sonic cooldown. Obsidian's
  after-hit handler exits when the warden dies. Capture a lethal direct hit from a survival player and sample
  the dying warden before removal.
- **Fight look range without a Brain tag.** Vanilla's `LivingEntity.readAdditionalSaveData` retains the
  construction-time look cap from `WardenAi.initFightActivity` when the tag is absent. Obsidian replaces it with
  the loaded follow range. Load both with an increased follow range and no Brain tag, then check the look
  memory with a visible target between the two caps before pursuit can write it.
- **A cancelled target at the end of a roar.** Vanilla's `Roar.stop` installs the remembered target. Obsidian lets
  a plugin cancel that change after the roar memory has been cleared, so the still-angry warden can roar again.
  Cancel the first `Provoked` target event and check the next activity and target event.
- **A sonic boom at a mob.** The captures aim only at players. Vanilla's `LivingEntity.hurtServer` first knocks any
  victim back as a melee hit does, and `SonicBoom.tick` adds the push along the beam. Obsidian does both for a
  player, but `Mob.TakeHitAsync` leaves the first out for a mob, and the push doesn't count the knockback resistance
  of a mob's worn armour. A mob takes 10 damage at every difficulty in both. Capture a boom at a grounded cow and at
  a zombie in netherite, on Normal and Hard, and compare health and motion.
- **A baby mob's eye height in the beam.** Vanilla's `SonicBoom.tick` uses the target's eye position for the
  particles and the push. `Cow.getDefaultDimensions` gives a calf eyes 0.69 blocks above its feet. Obsidian's
  `Mob.EyeHeight` fallback uses 85% of the box height, about 0.595 blocks for a calf. Capture a boom at a calf
  and compare the particle positions and the direction of the beam push.
- **A sonic boom that is refused or absorbed.** As in vanilla, Obsidian sends the beam and its sound before the hit,
  pushes nobody when the hit is refused, and pushes a target whose absorption took all of it. Capture a target still
  in the hurt cooldown of a hit of 10 or more, one with 10 absorption hearts, and a player on Peaceful.
- **A sonic boom's target changing before it fires.** Both ask again, as the warden fires, whether it may attack its
  target, and go on to the end without firing when it has none. The captures cover only a target out of range.
  Capture a target that turns creative or dies during the charge, and one that does so earlier in the firing tick.
- **A scaled warden's sonic boom.** Obsidian raises the beam's origin with the scale attribute, as vanilla scales
  the chest attachment. Capture a boom with a scale of 2 and compare the particle positions.
- **A sonic boom during dimension transfer.** Vanilla's replacement warden has no running charge and no sonic
  cooldown. Obsidian transfers the running brain, ends the charge on its first tick in the new level without
  firing, and starts the sonic cooldown there. The memories the charge set keep counting down. Transfer mid-charge
  and compare the memories on arrival and 60 ticks later.
- **Velocity packets of a sonic boom.** Vanilla's `Entity.push` sets `needsSync` and `Entity.markHurt` sets
  `syncVelocity`. On a fresh hit with enough motion change, `ServerEntity.sendChanges` can send final motion
  twice to a tracking observer and once to the victim. Obsidian queues a packet after any ordinary knockback
  and again after the beam push. A stronger hit accepted during the hurt cooldown or a hit against full knockback
  resistance can queue just the beam packet. The replay compares motion. Capture the packets to a victim and a
  tracking observer for all three cases, including their timing and velocity values.
See [Shields](shields.md) for blocking, cooldown groups and feedback.
See [Brushing and armor stands](brushing-and-armor-stands.md#brushing) for missing weapon use vibrations.
See [Entity behavior beyond 26.3 metadata](entity-behavior-beyond-26-3-metadata.md) for repeat-hit voice cues.
See [Entity velocity packets](entity-velocity-packets.md) for melee knockback and packet timing.
See [Death protection](death-protection.md) for held protection items on lethal hits.
See [Status effect packets](status-effect-packets.md) for effect flags, riders and removal recipients.
See [Player damage](player-damage.md) for hurt animations, effect hooks and shoulder parrots.
See [Mob ambient sounds](mob-ambient-sounds.md#sound-delivery) for the sound range cap.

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
- **Tracking membership.** Vanilla's `ChunkMap.TrackedEntity.updatePlayer` pairs by range, tracked chunk and visibility.
  The script moves players without updating that pairing. For non-warden subjects, the replay infers membership from
  the distance at the first qualifying Obsidian packet. Spawn a golem 40 blocks away and move the player to 5 before
  its first damage packet, then reverse the distances and compare the paired recipients.
- **Tracking range.** At the capture's two-chunk view distance, vanilla stops tracking beyond 32 blocks.
  Obsidian's range broadcasts can reach 100 blocks. The replay drops packets about entities it takes to be farther
  than 32 blocks from the player. Move a client across that distance and compare which updates reach it.
- **Combat packet fields.** Vanilla's `ServerItemCooldowns` sends cooldown start and end packets,
  `ServerPlayer.onEffectAdded` sends the blend flag and `ServerEntity.sendChanges` sends marked velocity.
  The replay compares shield cooldown state and effect ID, amplifier and duration. Its packet comparison omits
  cooldown, effect flags and velocity. Capture the affected player and a watcher through a block, a new effect
  and an unblocked hit, then compare packet fields, recipients and timing.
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
- **Dismount on removal or in a portal.** A player riding a mob that is removed stays exactly where it sat. So does
  one whose mob a plugin takes out of the level with `ILevel.DestroyEntityAsync` alone, once its next tick finds the
  mob gone; getting off by itself before that tick, it is put on top of where the mob stood, unless the mob is an
  animal. One getting off a live warden that stands in a portal is put on top of it too. In each case vanilla keeps
  the rider at its seat, no lower than the mount's feet, and moves a normal-sized rider up out of blocks
  (`LivingEntity.dismountVehicle`). Capture the dismounts with a low ceiling above the seat.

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
- **A player leaves mid-roar.** Vanilla's `ServerPlayer.teleport` clears the removal reason as it transfers the
  player. At decay, `AngerManagement.tick` drops that out-of-level suspect. Obsidian keeps the absent player's
  anger by UUID while the player is alive. The replay scripts reinsertion in the same level. Transfer the player
  back after a decay pass and compare remaining anger and target selection, with a mob unloaded to a chunk as a
  UUID carryover control.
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

## Combat checks requiring a plugin or a second thread

- **Shield disable during another item use.** Vanilla's `BlocksAttacks.disable` stops the use in the same
  damage call. Obsidian can yield during wear, then cancel whichever use is active. The cooldown send to a
  connected player completes without waiting, so only a second thread can act during it. It also requests wear by
  slot without passing the stack that blocked. Pause a hit during wear, or act from a second thread during the
  send, swap the stack or raise a bow or replacement shield, and check wear, use state and finish vibrations.
- **Overlapping hits on an iron golem.** Vanilla's `IronGolem.hurtServer` keeps the pre-hit crack level local to
  each hit. Obsidian shares one field between attempts. Pause a hit that crosses 75% health before its
  after-hit callback, attempt a second hit rejected by the hurt cooldown, and check whether the first cue plays.
- **A candidate moved during the target event.** A hit whose plugin hook suspends while the warden or the attacker
  leaves the level no longer sets a target. A handler of the target event that accepts the change and moves the
  candidate to another level still has it installed, as the change isn't checked again after the event. Move the
  candidate from the handler and check the target and the sonic cooldown on the next tick.
- **A warden moved by another thread during a hit.** Vanilla's `Warden.hurtServer` runs in one server-thread
  call. Obsidian checks the warden's level before and after it adds the hit's anger and again before it commits
  the target. A second thread that moves the warden between those checks can leave the hit's anger written in the
  level it arrived in, and can have the target event raised there for a target that is then not taken. The
  target is still written when the move falls between that last check and the write, when the warden arrived in a
  level without a server, or when it already took the same attacker as its target in the new level, which
  restarts the sonic cooldown. Where a plugin gave the warden target goals, cancelling the event can restore a
  target one of them dropped in the new level. Move the warden from another thread during the anger write and
  during the target change, and check its anger, its target and the events in the new level.
- **Target state during callbacks.** Vanilla's `Roar.stop` and `Warden.setAttackTarget` change the memories
  in a single server-thread call, and `Warden.getTarget` filters the result through `Mob.getTargetFromBrain`.
  Obsidian clears the roar memory before the roar-end event. On direct hurt it commits the target first, and
  another thread can replace it before the remaining memory writes. Its public `Target` exposes raw references
  during the grace tick. Inspect both transitions from a callback, replace the target between the writes and
  check pursuit and melee after cancelling the clear of an out-of-border target.
- **A sonic target changed after validation.** Vanilla's `SonicBoom.tick` validates and fires in one server-thread
  call. Obsidian's `WardenSonicBoomBehavior.Tick` defers the shot with the validated target, and
  `Warden.FireSonicBoomAsync` reads that victim's position without checking the attack memory or range again.
  Between validation and the deferred shot, move the victim from 14 to 18 horizontal blocks away or replace the
  attack target. Check the beam, the damage recipient and the victim's motion. The check that a charge fires only
  in the level it began in reads the level the brain's tick started with, so a second thread that moves the warden
  and its target together during that tick can still have it fire in the level they arrived in.
- **A sonic victim transferred between the level check and the push.** Vanilla's `SonicBoom.tick` calls
  `Entity.push` on the server thread before a later transfer can run. Obsidian checks that the victim is still in
  the source level after the hit, then applies the push outside the transfer lock used by `Living.TryCommitDamage`.
  The velocity broadcast uses the victim's live level and position. Transfer the victim between the check
  and the push, then compare motion and velocity packets in the destination.
- **A queued sonic particle after an observer transfers.** Vanilla's `ServerLevel.sendParticles` checks the
  observer's level when sending. Obsidian's `AbstractLevel.SpawnParticles` queues the selected entity IDs without
  the source level, so the broadcaster looks them up among all online players. Transfer a selected observer
  before the queue drains and check for a source-level beam particle in the destination.

See [Mob ambient sounds](mob-ambient-sounds.md#sound-checks-requiring-a-plugin-or-a-second-thread) for a listener
moving between the two recipient scans for a player sound.
