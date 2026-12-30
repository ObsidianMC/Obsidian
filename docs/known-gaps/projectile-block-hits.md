# Projectile block hits

**Status:** partial. Every projectile that hits a block goes through one path (`ProjectileBlockHits`), at the point
of its tick where vanilla's `onHitBlock` runs: the block reacts, then the projectile's own block reaction, then
`projectile_land`, then what the projectile does on any hit. Target blocks (power, the `target_hit` statistic and
criterion), campfires, candles and candle cakes lit by burning projectiles, TNT primed by them, chorus flowers and
pointed dripstone or sulfur spikes broken by projectiles, Channeling's lightning on a lightning rod (the rod powered
and sparking, the strike, the bolt's whole life; see [lightning](lightning.md)), wooden buttons pressed by arrows,
and big dripleaves tilted fully by arrows and snowballs (including powered leaves and the scheduled reset)
are checked against vanilla by `projectile_block_hits.json` (see [scenario captures](../scenario-captures.md)). `VanillaProjectileHits` pins each difference below by case and field,
and fails once one goes.

## Differences the replay pins

- **Arrows press wooden buttons after they hit.** Vanilla's arrow presses a button it moves through during its move,
  before its own hit, so the click and `block_activate` come before the arrow's sound and `projectile_land`. Obsidian's
  contact pass (#723) runs straight after the arrow's tick, so the press follows the hit. Touching the blocks along a
  projectile's move, before it hits, is where that changes (`arrow_oak_button`, `spectral_arrow_oak_button`,
  `trident_oak_button`).
- **Water doesn't put out a burning arrow,** so vanilla's extinguish sound as a flaming arrow enters a waterlogged
  campfire is missing (`flaming_arrow_waterlogged_campfire`).
- **Experience orbs don't emit `hit_ground`** as they land (`experience_bottle_target`).
- **Shulker bullets fly as arrows.** Obsidian's bullet stops at the block it hits; vanilla's moves on into it before
  it's destroyed, so its `entity_damage` comes from a block lower (`shulker_bullet_target`).
- **A grounded bobber rests.** Vanilla's bobber, lying on the block it hit, hits it again on its second and fourth
  ticks (a zero-length hit test on its surface), counting `target_hit` each time; Obsidian's rests
  (`fishing_bobber_target`).

## Not captured

- **Other projectile coverage.** This fixture omits player wind charges and lingering potions. The ominous trial
  release probes cover their flight, bursts and potion break events; lingering area-effect clouds remain a gap.
- **Firework rockets** don't take the path: their flight ends on any collision.
- **Projectile flight.** The cases start each projectile just above the block, falling straight at it. This checks
  block reactions with hits on the same tick. Longer flights need their own captures.
- **Explosion fire.** With `mob_griefing` on, a ghast's fireball sets one fire where it lands instead of vanilla's
  explosion fires. The cases run with it off, as explosions' random drops would otherwise differ.
- **Projectiles hitting entities** keep their own paths, which this change didn't touch.

## Thrown projectiles

- **Bubble columns.** Vanilla applies bubble-column contact on a throwable's first tick and applies block
  effects during flight before the base projectile tick. Obsidian moves snowballs and thrown potions through
  its throwable path without those effects. Launch a snowball from inside a column and compare its first move.
- **Water bubbles.** Vanilla's throwable water drag also emits four bubble particles. Obsidian applies
  the water drag without those particles. Follow a snowball or potion for a tick underwater.
- **Water drag and current.** Obsidian reads the terrain for drag, so a throw starting submerged uses 0.8 on its
  first move. Vanilla starts with air drag and samples water after movement. Flowing water also pushes the vanilla
  projectile during that sample. Obsidian applies drag alone. Capture the first moves in still and flowing water.
- **Flight lifetime.** Obsidian removes a throwable after 600 ticks or below Y −128. Vanilla has no such
  throwable cutoff. Follow a long-lived throw in ticking chunks without an impact or a world removal.
- **Leaving the owner.** Vanilla excludes the owner's vehicle group until the projectile clears it.
  Obsidian excludes only the owner for the first 25 ticks. Turn a throw back toward its owner after it
  clears the group, or throw it through another member of the same vehicle group before it clears.
- **Non-living collisions.** Vanilla checks projectile-pickable entities. Obsidian's throwable entity
  query only accepts living entities. Throw at a pickable non-living entity, such as an empty boat,
  and compare the hit and landing event.
- **Creative player collisions.** Obsidian's snowballs and splash potions pass through creative players.
  Vanilla can stop the projectile on them even when they reject damage. Put a creative player in front of
  a survival target and compare the landing position and splash.
- **Launch position and aim.** Vanilla starts snow golem and witch throws 0.1 blocks below their eyes and aims
  1.1 blocks below the target's eyes before arc compensation. Obsidian starts at the thrower's eyes. The golem aims
  at 85% of the target's height, and the witch aims from its own eyes and leads vertically. For player splash potions,
  Obsidian offsets the pitch on every axis. Vanilla offsets only the vertical component. Capture each launch vector.
- **Witch throws at close range.** Vanilla uses speed 0.45 at two blocks or closer. Obsidian uses the usual
  potion speed of 0.75 there. Compare the launch motion against the same target just inside and just
  outside two blocks.
- **Motion inherited from a player.** Vanilla adds the thrower's horizontal motion, and adds vertical
  motion only while airborne. Obsidian adds the player's full `CombatMotion` to snowballs and thrown
  potions. Compare the first tick of a throw on the ground with nonzero vertical movement and an airborne control.
- **Projectile UUID draws.** Vanilla draws the UUID from the projectile's own random before the launch
  draws. Obsidian assigns a separate GUID. `WardenBrainReplay` takes the missing UUID draws itself.
  A seeded throw through the ordinary item or mob attack would compare the launch stream from construction.
- **Dispenser and trial-spawner launch draws.** Obsidian draws a dispenser snowball's or trial potion's spread
  before constructing the projectile, outside the random it uses for deflection. Vanilla uses the projectile's
  random for both. Capture a seeded shot through either launcher and compare the yaw after a Breeze deflects it.
- **Llama spit gravity.** Vanilla applies drag and then subtracts 0.06 per tick. Obsidian subtracts 0.03
  before drag in `MobProjectile`. Compare the height on successive ticks in open air.
- **Fireball flight order.** Vanilla applies acceleration and drag before tracing and moving. Obsidian's
  `MobProjectile` fireball moves and checks hits before that update. Compare a ghast fireball launched
  several blocks from a target, recording position, motion and the impact tick. The block-hit fixture
  lacks a flight row that checks this order.

### Throwable rules without a captured comparison

- **Snowball damage and landing.** Vanilla and Obsidian apply the hit's damage before the
  `projectile_land` event. The Warden launch rows hit blocks. Hit a blaze to compare damage and landing
  event order on the same tick.
- **Launch spread.** Obsidian passes vanilla's uncertainty values to the launch helper for snow golems
  (12), witches (8) and players (1). The scripted launch checks zero spread. Record each ordinary throw
  with its random draws and initial motion to check the production values.

## Wind charge hits and bursts

- **World border.** `BreezeWindCharge.FindBlockHit` clamps the endpoint when a charge crosses out of the border,
  and `TickAsync` uses the block-hit burst path. Vanilla's border clip supplies a marked border hit to the
  projectile's hit handling. The breeze captures have no border hit. Start with an oblique hit to compare the
  impact face, burst position and removal at the border.
- **Boats, minecarts and creative players.** `BreezeWindCharge.CanHit` and `HitEntityAsync` admit vehicles and
  creative players. A vehicle receives one point of projectile damage, and a creative player rejects the damage
  while the burst still runs. Vanilla's `AbstractWindCharge.onHitEntity` also attempts the hit before the burst.
  The breeze capture leaves these direct hits out. Start with a boat, a minecart and a creative player in separate
  shots to check collision, damage and burst knockback.
- **Items and armour stands.** `AbstractLevel.BurstWindChargeAsync` skips both, as vanilla's explosion does for
  wind charges. The breeze capture has no row with either inside a burst. Place both in unobstructed range to
  compare their motion and survival.
- **Above the build limit.** `BreezeWindCharge.TickAsync` bursts and removes the charge when its block Y is more
  than 30 above the top buildable block, as vanilla's `AbstractWindCharge.tick` does. The breeze capture has no
  high-altitude burst. Check either side of that threshold for the burst and removal.
- **Fire and campfires.** `AbstractLevel.TriggerWindChargeBlockAsync` clears fire and soul fire and unlights
  campfires and soul campfires. The vanilla wind-charge explosion dispatches block explosion callbacks, and no
  corresponding extinguish callback was found for these blocks. Capture a burst that reaches each of them before
  changing the block reactions.
- **Tied entity hits.** `BreezeWindCharge.FindEntityHit` clips rebuilt boxes and keeps the first candidate at the
  nearest distance in `AbstractLevel.GetEntitiesInRange` order. Vanilla queries the charge's swept box and clips
  the candidates' current boxes in its own query order. Overlapping candidates can tie and receive a different
  direct hit. Start with two eligible targets at the same clip distance.
- **Redirectable projectiles.** `AbstractLevel.BurstWindChargeAsync` pushes fireballs without changing their owner
  and skips other wind charges. Vanilla assigns the explosion's indirect source as owner of redirectable
  projectiles, including charges that ignore the push. Compare ownership and motion separately in a burst.
- **Enchantment effects.** `BreezeWindCharge.HitEntityAsync` attempts direct damage before the burst. Vanilla also
  runs post-attack enchantment effects when a living victim accepts that damage. Start at the accepted-hit path
  with an enchantment that acts after a hit.
- **Owner in another dimension.** `BreezeWindCharge.Owner` retries the UUID lookup in the charge's level after an
  owner disappears. Vanilla's projectile owner reference looks across dimensions. Capture an owner that leaves
  and returns in another dimension while the charge remains active.
- **First tick into an unloaded region.** `BreezeWindCharge.TickAsync` discards a charge whose move ends in a
  region that isn't loaded, before it emits `projectile_shoot`. Vanilla moves it, emits the event on that first
  tick and discards it on the next, so a sculk sensor near the loaded edge hears the shot.
- **Water current.** `BreezeWindCharge.UpdateWaterContact` handles entry and the splash. The flight never adds
  fluid flow to its motion. Vanilla's fluid interaction can push the charge even though water does not slow it.
  Capture a charge crossing flowing water and compare the drift.
- **Block event positions.** `AbstractLevel.TriggerWindChargeBlockAsync` emits door, trapdoor, fence gate and bell
  events at block centres. The breeze replay has a fence gate row. Capture the other block reactions to check
  their event positions and context.
