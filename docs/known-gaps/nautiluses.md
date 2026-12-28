# Nautiluses

**Status:** open.

The nautilus and zombie nautilus run on vanilla's brains (`NautilusAi.cs`) instead of goals. Idle, they follow a player
holding food, look for a target and wander. A wild one in water goes for whoever angered it in the last 400 ticks, or
now and then for a pufferfish it sees. It swims at its target in a straight line (`ChargeAttackBehavior`), hits the
first living entity in its way and rests for 80 ticks. Only the nautilus panics and breeds. A tamed one picks no target
and keeps a home where it is: within 32 blocks, or 16 with a saddle or as a baby.

`NautilusBrainReplay` replays the 12 captured scenarios (`nautilus_ticks.json`):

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
| `tamed_nautilus_breeds` | Breeding, a child that has its tame parent's owner, and air running down out of water |
| `nautilus_reloads_while_angry` | A save and load keeping the anger and the cooldowns |

The replay matches every field of every tick except what its named exclusions leave out: step sounds
([mob step sounds](mob-step-sounds.md)), a dead mob's pose ([zoglins](zoglins.md)), the order of a death's event and
sound ([creakings](creakings.md)), the draws a fish makes as it spawns ([axolotls](axolotls.md)), and these three:

- **A mob's push doesn't move a player.** Vanilla adds it to the player's motion ([camels](camels.md)). In the three
  scenarios where a player hits the nautilus (both hit scenarios and the reload), the player's motion along X and Z
  isn't compared from the first tick they touch, at tick 20 or 21. Vanilla's push lands on the same tick as each hit,
  so this also leaves out the sideways throw of the ten charges that hit a player the nautilus has touched. The
  player's health and Y motion are compared on every tick. The replay compares the sideways throw of the charges
  that hit the cod and the pufferfish in `nautilus.actors[n].motion`.
- **Sounds reach too far.** Vanilla sends a sound at a volume of 1 or less to players within 16 blocks; Obsidian sends
  it further ([camels](camels.md)). That includes sounds played at a position, such as the saddle's as it's put on. The
  replay leaves out the ones vanilla's player was too far away to get.
- **A dying fish draws once more.** Obsidian rolls a fish's bone meal from the fish's own random as it dies; vanilla
  doesn't draw from it. The replay accepts exactly that one extra draw in a dead cod's or pufferfish's random, and
  nothing else.

What the replay can't show, because the capture works the same way:

- **Clicks.** The capture calls the mob's interaction directly, and so does the replay. No scenario shows how far a
  real click reaches: in the breeding scenario the taming click comes from about 31 blocks away.
- **Player fluid updates.** The capture runs vanilla's fluid update for a player on a `player_fluids` action. The
  replay checks the block at the player's feet then and keeps that answer until the next `player_fluids` action.
  The target search asks the level whether the player's box touches water each time.
- **The newborn.** The capture rebuilds a newborn's brain to seed its sensors, and the replay does the same, so the
  child is shown after that, not as breeding left it.
- **Fields a brain mob never fills.** The rows' `target`, `arrows`, `meleePathDelay` and `stillTimeout` are the same
  in every captured row, and the replay writes them as fixed values. The target itself is the `attack_target` memory,
  which is compared.

These differ from vanilla, and no capture covers them:

- **Baby sounds.** Vanilla's baby nautilus has its own (`baby_nautilus.*`); Obsidian's makes the adult's.
- **Sounds out of water.** Vanilla has `_land` versions of the hurt, death, dash and dash-ready sounds. In Obsidian only
  the ambient sound switches.
- **Bucket food.** Taming, healing or feeding with an item tagged `nautilus_bucket_food` leaves a water bucket in
  vanilla. In Obsidian the whole item is used up.
- **Eating sound.** Food that starts breeding or grows a baby plays none; vanilla plays the nautilus's. Taming and
  healing do play it.
- **Leads.** Vanilla refuses a lead on a nautilus that is angry or has a target, and on a zombie nautilus a mob rides.
  Obsidian checks none of these.
- **Whom a charge hits.** Vanilla takes the first living entity whose box overlaps the nautilus's, and leaves out one
  outside the level's world border. Obsidian looks only among entities standing within four blocks, players first,
  so it can miss a very large one, and it tests against the fixed world limit, not a border that was moved.
- **A charge's damage.** Vanilla's charge deals the attack-damage attribute and runs the weapon's after-hit effects
  whenever the hit is accepted. Obsidian's goes through its ordinary mob attack: an item in the main hand adds its
  damage, and the after-hit effects run only when health goes down.
- **An owner's allies.** Vanilla's tamed nautilus isn't angered by its owner or by anyone on its owner's team.
  Obsidian leaves out the owner and the nautilus's own teammates, not the owner's.
- **Feeding from afar.** Food for breeding or for growing a baby must come from within 4 blocks and in sight
  (`Animal.FeedAsync`); taming and healing have only the click's own reach. Vanilla has no such check for either.
- **Inventory and mounting.** Vanilla opens a tamed nautilus's inventory, and lets a player mount a tamed adult
  without a saddle. Obsidian opens no screen and asks for a saddle.
- **Poison.** Vanilla's nautiluses can't be poisoned. Obsidian's nautilus can.
- **Despawning.** Vanilla's untamed nautilus despawns far from players. Obsidian's never does.
- **The rider's effect.** Vanilla gives Breath of the Nautilus for 60 ticks, renewed every 40 ticks or when it's gone.
  Obsidian gives 200 ticks every 20 ticks, and only in water.
- **Air under water.** Vanilla gives no air back to a mob under water that has Breath of the Nautilus but neither
  Water Breathing nor Conduit Power. Obsidian's shared air step still adds 4 a tick.
- **A variant picked without its chunk.** A zombie nautilus a plugin spawns where the chunk isn't loaded is the
  temperate kind whatever the biome, and stays so once saved.
- **Daylight.** Vanilla's zombie nautilus burns on a random draw that depends on brightness, under open sky, and the
  armor that shields it wears down. Obsidian's ignites without a draw, and its armor never wears.

These follow vanilla's rules as we read them, or are Obsidian's own, but no capture shows whether they match:

- drying out: a nautilus loses 1 air a tick out of water, which a capture shows, and then takes 2 damage every 20 ticks,
  which none stays dry long enough to show; a zombie nautilus doesn't dry out, and gets its air back as any mob does;
- a warm zombie nautilus, which Obsidian picks by the biome it spawns in;
- riding, the rider's dash, and a mob riding a zombie nautilus;
- armor, and a zombie nautilus burning in daylight;
- leads, and Speed and Slowness changing how far a charge throws its target;
- how a baby behaves: the captured one is born four ticks before its scenario ends;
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
  `hurt_by_target` and `nearest_attackable_target`. A plugin that looked one up, removed or replaced it through
  `IGoalSet` no longer finds it, and can't remove or replace the brain's own behaviours.
- **Every target it picks is `TargetReason.NearestTarget`**, including a player that hit it. The hit itself raises no
  target event; the nautilus's next search does. The zombie nautilus used to give `HurtBy` for that, and alerted others
  of its kind, which it no longer does.
- **Cancelling a pick** leaves it without a target. It asks again at its next search: for prey, once the search cooldown
  is over; for an attacker, on every tick it searches while it's angry.
- **The end of a charge** clears the target with `TargetReason.Forgotten`, at most once a tick. A handler that cancels
  keeps the target. After a hit the charge stops twice, on that tick and the next, so a kept target is asked about on
  both.
- **A player removed during the hit is still pushed.** A handler that calls `RemoveAsync` on a player while the
  charge's hit is dealt takes the player out of their region, but the level's player list keeps them until they leave
  it, so the charge still finds them and throws them. A mob or an armor stand removed that way isn't pushed.
- **A held item's hook can run twice.** On an adult, the held item's `UseOnEntityAsync` runs before saddling and
  mounting. If it declines and the mount declines too, the general interaction path calls it again for the same click.

`NautilusMobTargetEvents` and `NautilusChargeEvents` check these target events.
