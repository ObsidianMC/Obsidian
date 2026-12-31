# Mob parity gaps — Java Edition 26.3

See the [2026-11-10 follow-up](mob-parity-follow-up.md) for subsequent localized fixes, deferred work and corrections to stale entries below.

This document inventories missing and approximate mob behavior in the current source, including shared systems and older mobs. A concrete factory implementation does not imply vanilla parity. **Missing** means no corresponding behavior was found in the audited implementation; **approximate** means behavior exists but uses a reduced model; **unverified** means equivalence still needs a targeted comparison or runtime validation. Shared gaps apply to every relevant mob, even when not repeated in its entry.

The audit covers `Obsidian/Entities`, mob spawning/storage, village/raid systems, game events, explosions and End-fight
handling. The gameplay audit is retained from the previous baseline (checked against 1.21.11). It is not an exhaustive
comparison of every vanilla code path. Focused automated checks cover the implemented changes below; in-game equivalence
is still unverified. Unknown defects and unlisted edge cases remain possible.

## Implemented corrections

- Deep-water surface paths, shore collision boosts and navigation through surface bobbing, including a chicken escaping onto a bank. Movement checks account for waterlogged blocks and fluid surface heights. Water/lava currents use vanilla fluid gradients and aquatic pushing exceptions.
- Ground movement speed, direct flight commands and rounded relative movement packet deltas.
- Constructor chunk status, so explicitly complete chunks tick their mobs/projectiles. Species step-height attributes now drive stepping, jump decisions and allowed path rises.
- Entity tag generation, including underwater breathing, freeze immunity and Wither-friendly entities.
- Hidden potion-effect stacking, concurrent hidden durations, infinite durations, saved visibility flags and late-tracker flags.
- Mob absorption grants, consumption, expiry and fractional save restoration; fire immunity/resistance rejects contact damage before armor wear and hurt cooldowns.
- Suffocation, cactus, powder-snow freezing and wearable immunity, wither roses, dimension-relative void damage, and fire-contact armor rules.
- `mob_griefing` checks for sheep, foxes, Endermen, silverfish, snow golems and equipment pickup.
- Wither spawn-charge targeting, gravity, chase acceleration and main-head firing delay. Boss bars follow tracked Withers and fight-controlled dragons, update custom names, and retain dragon death-animation health.
- Dragon hover initialization, flying death approach, multipart orientation/history, flight graph, flight steering, takeoff route and seated scanning transitions. Remaining phase and fight gaps are listed below.
- Typed guardian beam, dragon cloud, explosion and Warden sonic damage. An accepted sonic hit pushes the victim
  along the beam. A fresh hit on a player applies ordinary hurt knockback first, subject to knockback resistance.
  A mob receives the beam push alone.
- Iron-golem ingot repair, death-drop quantities and attack launch. Wolf armor equip/removal/repair and damage absorption; wolf food healing uses twice the food nutrition.
- Direct projectile positions for shields, armored Wither projectile rejection and guardian thorns damage context.
- Cat owner-follow teleport thresholds and sleeping-owner relaxation; parrot imitation selection, sounds and owner-follow timing; bee nectar crop growth and saved growth counters.
- Older mob saves without `TicksFrozen` load with zero frozen ticks.

## Shared systems

### AI, movement and targeting

- **Approximate:** Brain-driven mobs use goals and local timers rather than the complete vanilla activities, memories and sensors. Work, social behavior, hunting, retreat, group coordination and interruption rules are reduced.
- **Approximate:** Ground paths use a common node evaluator with fixed step/drop constraints; swimming and flying use a common volume movement model. Species-specific path costs, water entry/exit, obstacle avoidance, landing selection, door handling and stuck recovery are not fully equivalent.
- **Approximate:** Movement uses common gravity, friction and a reduced collision-step model. Climbing, block movement effects and exact species-specific steering need parity work.
- **Missing/incomplete:** General entity pushing, crowd collision and entity cramming are not part of the mob movement collision model. Target predicates frequently use explicit type lists rather than the complete vanilla tags and context rules.
- **Unverified:** Goal priority, target visibility/retention, difficulty scaling, attack reach and `NoAI` handling across every species/state.

Source: `Entities/Mob.AI.cs`, `Entities/AI/*`, `Entities/PathfinderMob.cs`, individual goal registrations.

### Damage, effects and equipment

- **Missing:** A complete typed damage-source model. The attacker entity cannot represent all direct/indirect owners, projectile/magic/explosion distinctions and bypass tags, so immunities, retaliation and kill attribution cannot consistently match vanilla.
- **Incomplete:** Exhaustive shield, enchantment, absorption, equipment attribute, durability and damage/knockback ordering equivalence. Player armor/shield/protection calculations exist; mob armor still uses a material-name lookup.
- **Approximate:** Equipment selection scores item names, armor values and durability rather than the complete component/enchantment/preference rules. Spawn armor is randomized without complete enchantment initialization. Melee weapon values are a limited item-name calculation.
- **Incomplete:** The complete environmental damage matrix, collision-shape edge cases and special species exceptions need comparison beyond the implemented common hazards.
- **Incomplete:** Only selected effects have server-side gameplay handling; living metadata writes an empty effect-particle list. Hidden-effect stacking and saved ambient/icon/particle flags are implemented.
- **Unverified:** Invulnerability windows, resistance/protection exceptions, potion interactions and special damage behavior across all mobs. Dedicated sonic/magic helpers do not resolve the shared damage model.

Source: `Entities/Living.cs`, `Entities/Mob.AI.cs`, `Entities/Mob.Environment.cs`, `Entities/Mob.Equipment.cs`, `Entities/Player.Combat.cs`.

### Spawning and despawning

- **Approximate:** Initial worldgen creature packs save minimal NBT and approximate age; initialization draws such
  as follow range, handedness and independently randomized appearance are not replayed from the region random.

- **Approximate:** Natural spawning uses common category caps and placement checks. Per-player local caps, spawn-cost budgets, biome generation probabilities, pack initialization and all species-specific placement predicates are not fully represented.
- **Incomplete:** Structure overrides beyond the explicit fortress path, specialized spawns, jockey creation, equipment/enchantment distributions and biome/variant probabilities. Trial-spawner and ominous-trial spawning behavior is not covered by the ordinary mob-spawner path.
- **Incomplete:** The 1.21.11 hostile mount groups lack general mob passenger support: Zombie Horse/Zombie, Camel Husk/Husk/Parched and Zombie Nautilus/Drowned spawning and rider-controlled combat need implementation.
- **Approximate:** Common persistence/despawn rules do not capture every species' interaction-based persistence, distance policy and cap classification. The generic animal exemption is unsuitable for mobs whose vanilla despawn rules differ.
- **Approximate:** Village-cat spawning counts nearby beds/cats around a villager instead of the complete village spawning rules. Patrol and trader placement use a common ground search rather than their complete biome/POI/placement checks.

Source: `WorldData/MobSpawner*.cs`, `WorldData/AbstractLevel.Raids.cs`, `Entities/Mob.AI.cs`, `Entities/Factories/EntitySpawner.cs`.

### Loot, XP and explosions

- **Incomplete:** Mob drops use explicit code rather than full vanilla loot tables and damage context. Looting, rare/conditional drops, equipment-drop eligibility/damage, player or pet kill attribution and XP rewards are not universally equivalent.
- **Incomplete:** Breeding, trades and combat do not cover all advancement/statistic/criterion hooks. Breeding tracks love time but lacks a general responsible-player context.
- **Approximate:** Explosion drops create the block's matching item with a decay probability, bypassing full block loot/container contents and explosion-specific callbacks. Exposure, knockback and typed damage exceptions also need parity work.
- **Unverified:** Special item lifetimes/immunities and death presentation across reloads and special kills.

Source: individual `OnDeathAsync` methods, `Entities/Animal.cs`, `Entities/MerchantTrading.cs`, `WorldData/AbstractLevel.Explosion.cs`.

### Interactions and riding

- **Missing:** A general leash system, lead physics, fence knots, leash synchronization/restoration and multiple-lead transport behavior.
- **Incomplete:** Shared passengers are players only; mob jockeys use isolated special cases. Arbitrary passenger trees, correct seat placement, safe dismount selection and passenger/vehicle restoration are not generally supported.
- **Missing:** Functional horse-family chest inventories and inventory screens in `ChestedHorse`; equipping a chest currently supplies a flag rather than usable storage. Complete saddle/body-equipment inventory management is also absent from the horse/Nautilus interaction paths.
- **Approximate:** Mount inputs, charged jumps/dashes, braking, interaction reach and owner permissions vary from vanilla. Equipment removal/replacement and every creative/offhand/item-component combination need parity work.
- **Unverified:** Breeding, taming, bucket capture/release, conversion and cross-dimension passenger behavior for every state combination.

Source: `Entities/Mob.Riding.cs`, `Entities/AbstractHorse.cs`, `Entities/ChestedHorse.cs`, `Entities/Mob.Buckets.cs`, mount/pet interaction methods.

### Persistence and presentation

- **Incomplete:** Vanilla save interoperability. Equipment and effects use `ObsidianEquipment`/`ObsidianEffects`; many memories and timers use custom fields. Preserving unknown NBT does not make it drive behavior. Complete vanilla Brain, attribute modifiers, equipment/effect and passenger data are not interpreted.
- **Incomplete:** Numerous goal-local timers, targets, animation states and cross-references reset on reload. Generic conversion copies selected fields rather than the complete vanilla transfer policy; gossip, offers, effects and passenger relationships require explicit handling.
- **Unverified:** Owner/rider/projectile-reference restoration when entities load in different chunks/orders or dimensions.
- **Unverified:** Client position reconstruction across movement, teleports, mount changes and late tracking; ordinary mob relative movement uses rounded-position deltas.
- **Incomplete:** Full sounds, particles, status events and animations. Common sound naming/volume/pitch omits species- and state-specific cases. Packet payloads, metadata indexes, late tracking and movement/animation synchronization require client validation.

Source: `Entities/Mob.Persistence.cs`, `Entities/EntityNbt.cs`, `WorldData/MobStorage.cs`, mob metadata/sound methods and tracking packets.

### Gamerules and world events

- **Incomplete:** Exhaustive coverage of spawn/drop/griefing rules and specialized event contexts. Existing checks in bosses, raids and egg systems do not establish compliance for every mob action.
- **Incomplete:** Full vibration event coverage and calibrated-sensor frequency filtering. Warning escalation, pending vibrations and active sensor/shrieker timing are transient rather than a complete saved vanilla listener state.
- **Approximate:** Hive occupant timing/release runs through the player-nearby spawning loop; hives outside that loop and exact release conditions need parity work. Frogspawn hatches on its own scheduled block tick, captured from vanilla (`frogspawn.json`).

Source: `Entities/Sheep.cs`, `Entities/Fox.cs`, `Entities/Enderman.cs`, `Entities/Silverfish.cs`, `Entities/SnowGolem.cs`, `Entities/Mob.Equipment.cs`, `WorldData/AbstractLevel.GameEvents.cs`, `WorldData/MobSpawner.Lifecycles.cs`.

## Bosses

| Mob/system | Missing or approximate behavior |
| --- | --- |
| Wither | Captures cover its wandering, its paths and its construction from a dispenser. No whole-mob tick capture covers the fight, so combat flight, targeting and shots are unproven. Read against vanilla, these differ: the goal priorities and when targets are chosen; the chase, which steers from the live target and not the main-head metadata; how the main-head shot handles lost sight and its wait; the side heads, which search by range and fire from swapped positions; the idle blue-skull count and aim; block breaking, which starts only on an accepted hit and uses a fixed box; regeneration, which runs before the heads; and the boss bar, which shows health during the construction charge. At construction the wither joins the level before its charge starts, where vanilla charges it first; the blast is at its feet, not eye height, and its event is always sent, where vanilla sends it only when audible. Vanilla decides wither immunity and what bypasses the charge by damage-type tags; Obsidian checks the attacker and projectile, and its mob damage path lets void through. The save keeps the block-break countdown, head timers and idle counts, which vanilla doesn't save, so a fight differs after a reload. The side heads have no server-side rotation, smoke, armoured particles or charge particles, and a shot's cue is a mob sound where vanilla sends a level event. The armoured projectile rule is built, with entity IDs where vanilla tests classes. The charge's 220 ticks, the one-third starting health, the charge healing and the uncharged summon follow vanilla's rules. See [Bosses](known-gaps/bosses.md#wither). |
| Ender Dragon | Approximate flight graph, steering, phase decisions, multipart transforms and collision attacks. Full crystal/phase/damage exceptions, breath presentation and fight recovery need validation. |
| End fight, exit portal and gateways | Simplified remote-island destination search; portal transport is player-oriented rather than general entity transport. The exit portal is placed with the 26.3 `end_podium` feature, which matches vanilla's capture. A new portal goes where vanilla's does: one below the centre's `MOTION_BLOCKING_NO_LEAVES` surface, down through bedrock above y 63. The first fight scan finds an existing portal like vanilla: a bedrock fountain holding an end portal block entity near the island, or else one reaching the centre column below its `MOTION_BLOCKING` surface. It takes "previously killed" from any end portal and "killed" from that plus no dragon being alive. It keeps the spikes and crystals decoration placed (only a resurrection rebuilds them) and builds an inactive portal only where no fountain stands. Unlike vanilla, it keeps a living dragon when no end portal is active instead of discarding it. It also matches the fountain only upright, in its four horizontal orientations, where vanilla's pattern search tries all 24, so a fountain of bedrock built on its side or upside down is found by vanilla and missed by Obsidian. Gateways save their `Age`, but it doesn't count up yet, and the cooldown animation and complete vanilla save interoperability are incomplete. Resurrection/death interruption still needs runtime comparison. |
| Warden | `WardenAi` runs the whole brain, with roar, targeting, melee and sonic boom as brain behaviours and with saved anger, listener state and Brain memories. See [Wardens](known-gaps/wardens.md) for the captured behavior and remaining gaps. |

Source: `Entities/Wither.cs`, `Entities/EnderDragon.cs`, `Entities/Warden.cs`, `Entities/WardenAi.cs`, their projectiles/clouds, `WorldData/AbstractLevel.EndFight.cs` and `WorldData/AbstractLevel.GameEvents.cs`.

## Villagers, traders and raids

| Mob/system | Missing or approximate behavior |
| --- | --- |
| Villager | Explorer-map trades find structures with the live 26.3 worldgen. Gossip/reputation/cure/Hero discounts; full schedules, POI competition, food inventory/sharing, farming, breeding, village golem spawning, social behavior and hero gifts. Restock/work/sleep behavior uses a reduced model. |
| Zombie Villager | Full gossip/offer/discount transfer through infection and cure; cure-player reputation and complete equipment/conversion rules. Copying villager data and XP does not restore the full merchant state. |
| Wandering Trader | Vanilla wander/avoid/drink/despawn interaction rules. |
| Trader Llama | Actual trader leash, detachment/lead drops and caravan behavior; full trader-linked despawn/taming/loading rules. |
| Raids | Exact wave bonuses, mounted raiders, equipment progression, captain banner components/replacement, witch support, celebration and village/raid-center rules. Nearby loaded raiders determine wave completion, so unloaded or distant raiders are not tracked with vanilla semantics. |
| Patrols | Full patrol leader/follower navigation, recruitment, biome exclusions and placement rules. Captain equipment is a plain white banner rather than the full ominous banner. |
| Merchant interface | Complete container click modes, input-order handling and component matching; exact trade XP/reward rules. Current handling covers pickup and quick-move paths, with a fixed player XP reward per completed trade. |

Source: `Entities/Villager*.cs`, `Entities/ZombieVillager.cs`, `Entities/WanderingTrader*.cs`, `Entities/TraderLlama.cs`, `Entities/Merchant*.cs`, `WorldData/AbstractLevel.Villages.cs` and `WorldData/AbstractLevel.Raids.cs`.

## Animals, pets and mounts

| Mob(s) | Missing or approximate behavior |
| --- | --- |
| Allay | Runs on vanilla's brain, checked fetching items, filling its slot, throwing to its player or note block, flying idle, panicking, dancing, duplicating and reloaded (`AllayBrainReplay`). It drops a held item with Curse of Vanishing on death, which vanilla doesn't; potion matching, swimming and a song that plays to its end aren't captured (see [allays](known-gaps/allays.md)). |
| Armadillo | Explicit threat list instead of full threat tags/context; exact shell timing, sounds and damage exceptions remain incomplete. Riding-player checks exist, but full mounted/leashed/environment and brushing/baby interaction parity is unverified. |
| Axolotl | Runs vanilla's brain and matches its captures; buckets don't keep the hunting cooldown, and rain, guardians and group spawns aren't captured (see [axolotls](known-gaps/axolotls.md)). |
| Bat | Approximate flight/roost selection, support checks and wake-up rules; full ambient presentation and spawn predicate equivalence unverified. |
| Bee | Missing crop growth while carrying nectar; reduced hive/flower search, pollination and anger/sting timing. Complete smoke/fire/hive harvesting/release interactions and saved anger targets need parity work. |
| Cat | Missing bed/chest/furnace sitting, owner-sleep relaxation and morning gifts. Lying/relaxation metadata is always false; owner following lacks the distant teleport behavior. Full village/moon/variant selection is incomplete. |
| Ocelot | Simplified temptation/trust checks, avoidance and prey stalking; complete feeding movement constraints and spawn-group behavior need comparison. |
| Wolf | Complete pack/owner-defense targeting, prey/tag rules, anger and follow/teleport conditions remain incomplete. Armor crack particles/sounds and custom equipment-component interactions need comparison. |
| Parrot | Missing shoulder landing/release and jukebox dancing behavior. Imitation is limited to an explicit older mob list, omitting the 1.21.11 additions; following lacks full teleport/perching behavior. |
| Fox | Missing full trusted-player defense, held-food eating and glow-berry interaction; simplified sleep/pounce/prey behavior. Metadata only exposes sleeping, omitting the full crouch/pounce/sit/faceplant presentation. |
| Frog | Runs on vanilla's brain, checked idling, croaking, jumping, swimming, tempted, panicking, eating with its tongue, breeding, laying spawn and reloaded (`FrogBrainReplay`). The save keys every mob shares differ, as do the follow range's precision and what a tadpole hands its frog; landing in a trapdoor's own cell isn't captured (see [frogs](known-gaps/frogs.md)). |
| Tadpole | One that is spawned or released from a bucket takes vanilla's spawn draws, and one hatched from frogspawn takes none. Turning into a frog is checked (`FrogBrainReplay`): the frog gets a new frog's spawn setup. A burning tadpole doesn't look for water, and bucket transfer needs validation (see [tadpoles](known-gaps/tadpoles.md)). |
| Goat | Runs on vanilla's brain, checked jumping, ramming, losing a horn, panicking, tempted, breeding, following an adult and reloaded (`GoatBrainReplay`). A ram's damage type and its knockback through a shield differ, as do fall damage and the milking and eating sounds; ramming a player and passing on a screaming voice aren't captured (see [goats](known-gaps/goats.md)). |
| Panda | Reduced personality activities, rolling, sneezing, resting and aggression. Breeding uses a fixed nearby bamboo count; full social/unhappy/thunder behavior and animation state are incomplete. |
| Pig, Cow, Chicken, Sheep | Shared breeding, temptation, spawn-group and loot limitations. A spawning cow draws its coat, sound variant and base spawn values from the level's random in vanilla's order. Breeding and shearing a mooshroom skip those spawn draws. A cow plays and saves its sound variant. Calves start with the classic sound. For the coat, vanilla uses the breeding cow's random and chooses that cow on a true draw. Obsidian chooses that cow on the equivalent of false. Sheep color mixing uses a hard-coded subset of recipes. Exact biome distributions, egg and jockey behavior, and interaction presentation need validation. |
| Mooshroom | Spawn uses the level's random for the base draws. Lightning switches the red and brown coats. A calf consumes an unused cow-coat draw before drawing its own coat. Vanilla checks mutation first when both parents have the same color. Complete flower, stew and conversion state and presentation need validation. |
| Rabbit | Approximate jumps/navigation/avoidance and crop interactions; full spawn variants, killer-rabbit behavior and conditional/looting drops need comparison. |
| Polar Bear | Approximate cub/parent defense, anger and standing/attack decisions; full target retention and presentation need comparison. |
| Horse, Donkey, Mule | Missing functional inventories and complete armor/saddle management. Horse offspring inherit a whole variant from one parent rather than full coat/marking selection; attribute inheritance/randomization and food-specific growth/healing need parity work. Charged jumping and taming/rearing are reduced. |
| Llama | Shared chest-inventory gap; missing leash caravans and complete feeding/defense/spitting context. Strength, variant, carpet and breeding probabilities need comparison. |
| Skeleton Horse | Approximate trap placement, equipment/enchantments and rider loading/steering; complete lightning/trap presentation and underwater mount behavior need validation. |
| Zombie Horse | Missing mushroom feeding/temptation, rotten-flesh drops and hostile jockey integration. Spawn attribute randomization, interaction persistence and hostile-cap/despawn semantics are incomplete. |
| Camel | Runs on vanilla's brain, checked by whole-camel captures (`CamelBrainReplay`): sitting and standing, strolls, temptation, panic, following an adult, breeding and riding. Approximate charged dash, step height, rider dismount placement and player-steered movement; complete saddle/interaction state matrix unverified (see [camels](known-gaps/camels.md)). |
| Camel Husk | Runs on the camel's brain, checked tempted, hit and panicking. Missing natural two-mob rider group and rider-directed combat; interaction persistence and the inherited camel/baby/saddle state matrix need parity work. |
| Happy Ghast | Approximate flight/braking, seat placement and standing-player stabilization; missing multiple-lead transport. Complete harness, home, healing/growth and environment rules need comparison. |
| Nautilus | Runs on vanilla's brain, checked swimming, charging, tempted, tamed, breeding, hit by a player and reloaded. Missing shell loot and equipment screen; food buckets and some sounds differ, and riding dash scaling and effect duration need parity work (see [nautiluses](known-gaps/nautiluses.md)). |
| Zombie Nautilus | Runs on vanilla's brain, checked ignoring a player and hit by one. Missing Drowned rider integration and rotten-flesh drops; the warm variant isn't captured (see [nautiluses](known-gaps/nautiluses.md)). |
| Sniffer | Approximate sniff/search/navigation/dig timing and explored-site memory; complete animation/sound/event behavior and egg/snifflet lifecycle conditions need comparison. |
| Strider | Approximate lava pathfinding, cold movement and riding/boost rules; missing full jockey spawning and interaction combinations. |
| Turtle | Approximate home/migration/egg-laying navigation, breeding and conditional drops; complete egg hatching/trampling predicates and presentation need comparison. |

The mount and imitation requirements above use the [official Java Edition 1.21.11 release notes](https://www.minecraft.net/en-us/article/minecraft-java-edition-1-21-11) as their original version baseline. Other entries follow the species implementation and the shared source references above.

## Aquatic mobs and golems

| Mob(s) | Missing or approximate behavior |
| --- | --- |
| Cod, Salmon, Tropical Fish | Reduced schooling/navigation/group data; full tropical-fish distribution and bucket/component preservation, Salmon size distributions and exact spawn predicates need comparison. |
| Pufferfish | Approximate inflation threat filtering/timing and contact behavior; complete bucket/poison interactions need validation. |
| Squid, Glow Squid | Approximate movement/tentacle rotation, fleeing/ink effects and environmental behavior; glow/dark timing and full presentation unverified. |
| Dolphin | Treasure following uses short waypoints toward a structure position rather than full search/navigation; item play only pushes a nearby item. Complete breathing, swimmer-following, jumping and group retaliation behavior is reduced. |
| Guardian, Elder Guardian | Approximate beam targeting, movement and thorns damage; exact mining-fatigue selection/timing/presentation and home restrictions need parity work. |
| Iron Golem | Missing flower offering. Reduced village defense without full reputation and village patrol/home behavior; anger and attack context need comparison. |
| Snow Golem | Approximate target selection, temperature/snow-placement rules and projectile behavior. |
| Copper Golem | Runs on vanilla's brain, checked carrying items between chests, retrying full, blocked and unreachable ones, queueing at a double chest, panicking, weathering, waxed, scraped, turning into a statue and reloaded (`CopperGolemBrainReplay`). Shearing, building one and reviving a statue are missing, and death drops differ; opening doors, looking at players, locked chests and chests with a loot table aren't captured (see [copper golems](known-gaps/copper-golems.md)). |

Source: `Entities/Fish.cs`, `Entities/Squid.cs`, `Entities/GlowSquid.cs`, `Entities/Dolphin.cs`, `Entities/Guardian.cs`, `Entities/IronGolem.cs`, `Entities/SnowGolem.cs`, `Entities/CopperGolem.cs` and their shared systems.

## Hostile and neutral combat mobs

| Mob(s) | Missing or approximate behavior |
| --- | --- |
| Breeze | Approximate jump destinations, trajectory, attack decisions and Brain state. Missing full projectile deflection and wind-triggered button/lever/door/bell interactions; complete wind particles and spawn context need parity work. |
| Creaking | Missing natural heart spawning, resin production and the full heart lifecycle; home restrictions, damage exceptions and teardown presentation remain incomplete. A creaking without a heart runs vanilla's brain and matches its captures (see [creakings](known-gaps/creakings.md)). |
| Zombie, Husk, Drowned | Missing full jockey and spear attack behavior; reduced reinforcement, equipment/enchantment and conversion context. Drowned water/day-night hunting, beach navigation, equipment/loot probabilities and owner attribution remain approximate. |
| Skeleton, Stray, Bogged, Parched | Approximate bow aiming/strafe/target behavior, equipment/enchantments and environmental conversion. Full tipped-arrow conditional drops and shearing/presentation need comparison. |
| Wither Skeleton | Incomplete skull/conditional loot and Looting rules, equipment/enchantment initialization and structure-specific spawn context. |
| Creeper | Missing lingering effect cloud after explosion and full charged-creeper head-drop rules; exact fuse/cat avoidance, lightning charging and skeleton-kill disc context are incomplete. |
| Spider, Cave Spider | Approximate wall climbing, light/target decisions and leaps; missing full jockey and group spawn-effect initialization. Complete poison/damage immunity and cobweb behavior need parity work. |
| Slime, Magma Cube | Approximate hopping/contact attacks and split placement/state inheritance; complete spawn initialization, fluid behavior and particles need comparison. |
| Enderman | Approximate staring, anger, teleport and block-placement predicates; block pickup/placement ignores `mob_griefing`. Full indirect-damage, endermite-origin and carried-block behavior is incomplete. |
| Endermite | Missing complete player-ender-pearl origin attribution and corresponding Enderman attraction rules. |
| Silverfish | Approximate wake-up scan/infestation and damage trigger; infestation/wake-up ignores `mob_griefing`. Complete infested-block break, Silk Touch and explosion context needs parity work. |
| Blaze | Approximate hover height, burst aim/spread and navigation; full water/damage/particle and spawn-group behavior needs comparison. |
| Ghast | Approximate flight/target/fireball behavior and explosion context; full projectile deflection/owner semantics, particles and spawn constraints need comparison. |
| Zombified Piglin | Reduced group anger propagation, forgiveness, target retention and sound timing. |
| Piglin | Missing complete Brain hunting/retreat/celebration/home/group memories. Simplified admiration, inventory, bartering/provocation and equipment selection; complete conversion and loot context unverified. |
| Piglin Brute | Runs on vanilla's brain, checked spawning and idling, strolling home, opening doors and holding one for another brute, choosing a target and melee, retaliating and telling nearby brutes, the anger game rules, reloaded and zombifying (`PiglinBruteBrainReplay`). It doesn't tell piglins, keeps the default fire path costs and never despawns (see [piglin brutes](known-gaps/piglin-brutes.md)). |
| Hoglin | Runs on vanilla's brain, checked spawning as an adult and a baby, calming near a repellent and walking away, herd attack and retreat, adult and baby melee, reloaded, breeding and turning into a zoglin (`HoglinBrainReplay`). A blocked attack doesn't throw the defender, breeding experience drops as several orbs and a baby drops none (see [hoglins](known-gaps/hoglins.md)). |
| Zoglin | Runs on vanilla's brain (`ZoglinBrainReplay`; see [zoglins](known-gaps/zoglins.md)). |
| Pillager, Vindicator | Shared raid/patrol limitations; exact crossbow/melee targeting, doors, captain behavior, wave equipment and Johnny targeting rules need comparison. |
| Evoker | Approximate spell decisions, fang placement and Vex summons; incomplete raid coordination and spell particles/animations. |
| Vex | Approximate charging, owner targeting, limited-life/summoner behavior and no-collision movement; complete lifecycle/state transfer unverified. |
| Ravager | Incomplete riders, block destruction, raid context and exact attack/stun/roar sequencing. |
| Witch | Approximate drink/splash selection, effect strength and timing; incomplete raid healing and typed damage exceptions. |
| Phantom | Approximate flight/swoop/target decisions and insomnia spawning conditions; full cat avoidance, group spawning and presentation need comparison. |
| Shulker | Approximate attachment/teleport checks and bullet homing; missing full bullet-hit reproduction/duplication rules. |
| Illusioner | Incomplete visual duplicate positions and illusion/spell presentation; combat/spell target rules need comparison. |
| Giant | No attack AI is expected for vanilla Java; remaining gaps are the shared damage, physics, interaction and presentation limitations. |

Source: the corresponding classes in `Entities`, `Entities/AI/MobGoals.cs`, mob projectiles, `WorldData/MobSpawner*.cs`, `WorldData/AbstractLevel.Raids.cs` and `WorldData/AbstractLevel.Explosion.cs`.

