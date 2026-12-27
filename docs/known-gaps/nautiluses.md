# Nautiluses

**Status:** open.

The nautilus and zombie nautilus run on vanilla's brains (`NautilusAi.cs`) instead of goals. Idle, they follow a player
holding food, look for a target and wander. A wild one in water goes for whoever angered it in the last 400 ticks, or
now and then for a pufferfish it sees. It swims at its target in a straight line (`ChargeAttackBehavior`), hits the
first living entity in its way and rests for 80 ticks. Only the nautilus panics and breeds. A tamed one picks no target
and keeps a home where it is: within 32 blocks, or 16 with a saddle or as a baby.

`NautilusBrainReplay` replays 10 of the 12 captured scenarios (`nautilus_ticks.json`):

| Scenario | What it shows |
|---|---|
| `nautilus_swims_alone` | Strolling, and the bubbles' random draws |
| `nautilus_skips_a_pufferfish` | A search whose coin flip fails, which starts the search cooldown again |
| `nautilus_charges_pufferfish_twice` | Picking, charging and killing a pufferfish, and the wait before the next charge |
| `nautilus_charge_hits_a_cod_in_the_way` | A charge that ends on the cod in front of its target |
| `nautilus_hit_by_player_in_water` | Anger, panic and repeated charges at the player |
| `zombie_nautilus_ignores_player` | A zombie nautilus leaving a player alone |
| `zombie_nautilus_hit_by_player` | Anger and repeated charges, without panic |
| `nautilus_tamed_keeps_a_home` | Taming, the home and its radius, saddling, healing with food, no revenge once tamed |
| `nautilus_follows_held_cod` | Temptation and its cooldown |
| `nautilus_tempted_does_not_charge` | Temptation holding a charge back |

`tamed_nautilus_breeds` and `nautilus_reloads_while_angry` are captured but don't replay yet, so nothing proves breeding,
the child's owner, or what a save keeps of a nautilus's anger and cooldowns.

The replay matches every field of every tick except what its named exclusions leave out: step sounds
([mob step sounds](mob-step-sounds.md)), a dead mob's pose ([zoglins](zoglins.md)), the order of a death's event and
sound ([creakings](creakings.md)), the draws a fish makes as it spawns ([axolotls](axolotls.md)), and these two:

- **A mob's push doesn't move a player.** Vanilla adds it to the player's motion ([camels](camels.md)). In the two
  scenarios where a player hits the nautilus, the player's motion along X and Z isn't compared from the first tick they
  touch. Its Y motion, and everything else, still is.
- **Sounds reach too far.** Vanilla sends a sound at a volume of 1 or less to players within 16 blocks; Obsidian sends
  it further ([camels](camels.md)). That includes sounds played at a position, such as the saddle's as it's put on. The
  replay leaves out the ones vanilla's player was too far away to get.

These differ from vanilla, and no capture covers them:

- **Drying out.** Vanilla's nautilus has 300 ticks of air, loses one each tick out of water, and then takes 2 damage
  every 20 ticks. The zombie nautilus doesn't dry out. In Obsidian both take 1 damage every 20 ticks from the moment
  they leave the water, and their air stays at 300.
- **Baby sounds.** Vanilla's baby nautilus has its own (`baby_nautilus.*`); Obsidian's makes the adult's.
- **Sounds out of water.** Vanilla has `_land` versions of the hurt, death, dash and dash-ready sounds. In Obsidian only
  the ambient sound switches.
- **Bucket food.** Taming, healing or feeding with an item tagged `nautilus_bucket_food` leaves a water bucket in
  vanilla. In Obsidian the whole item is used up.
- **Eating sound.** Food that starts breeding or grows a baby plays none; vanilla plays the nautilus's. Taming and
  healing do play it.
- **Leads.** Vanilla refuses a lead on a nautilus that is angry or has a target, and on a zombie nautilus a mob rides.
  Obsidian checks none of these.

These follow vanilla's rules as we read them, or are Obsidian's own, but no capture shows whether they match:

- a warm zombie nautilus, which Obsidian picks by the biome it spawns in;
- riding, the rider's dash, and a mob riding a zombie nautilus;
- armor, and a zombie nautilus burning in daylight;
- leads, and Speed and Slowness changing how far a charge throws its target;
- a baby;
- a charge that misses: 12 blocks from its start, its target 11 blocks away, or out of sight;
- an armor stand or a passenger in a charge's way, and a pufferfish that swims;
- an owner hitting its nautilus, and an attacker out of water;
- anger running out: its 400 ticks are longer than any scenario;
- whether an interaction makes it persistent: every captured mob already was.

## Old saves

Nothing is migrated. `Owner` and `ObsidianDashCooldown` are read as before. An older save has no brain memories, so:

- a wild nautilus has no search cooldown, and may look for a pufferfish as soon as it's in water, where a new one waits
  2400 to 3600 ticks first;
- a tamed one without a home makes one where it is on its first tick that nobody rides or leads it.

No test loads such a save.

## Plugins

- **The goals are gone.** `NautilusFollowOwnerGoal` (`minecraft:nautilus_follow_owner`) was removed: vanilla's nautilus
  doesn't follow its owner, and a tamed one keeps a home instead. The other goals of both kinds went too, such as the
  nautilus's `minecraft:panic`, `breed` and `tempt`, and the zombie nautilus's `minecraft:melee_attack`,
  `hurt_by_target` and `nearest_attackable_target`. A plugin that looked one up, removed or replaced it through `IGoalSet` no longer finds
  it, and can't remove or replace the brain's own behaviours.
- **Every target it picks is `TargetReason.NearestTarget`**, including a player that hit it. The hit itself raises no
  target event; the nautilus's next search does. The zombie nautilus used to give `HurtBy` for that, and alerted others
  of its kind, which it no longer does.
- **Cancelling a pick** leaves it without a target. It asks again at its next search: for prey, once the search cooldown
  is over; for an attacker, on every tick it searches while it's angry.
- **The end of a charge** clears the target with `TargetReason.Forgotten`, at most once a tick. A handler that cancels
  keeps the target. After a hit the charge stops twice, on that tick and the next, so a kept target is asked about on
  both.

`NautilusMobTargetEvents` checks these events, except that an attacker is asked about again after a cancel.
