# Camels

**Status:** open.

The camel and the camel husk run on vanilla's camel brain (`CamelAi.cs`): swimming, panic, looking and walking, the
temptation and gaze cooldowns, glancing at players, breeding, following temptation or an adult, looking around, and
strolling, sitting, standing or waiting. Pose changes, refusal to move while sitting or changing pose, the stand-up
when hurt or asked to walk, and the love and aging countdowns after the AI step follow vanilla's code.
`CamelBrainReplay` replays seven whole-camel captures (`camel_ticks.json`) and matches every field of every tick
except what its four named exclusions leave out. These parts are still Obsidian's own, or not covered by those
captures:

- **Mob sounds reach farther than vanilla's.** Vanilla sends a mob's sound to the players within 16 blocks, or 16
  times the volume for a sound louder than 1. Obsidian sends it to every player in entity broadcast range.
  `CamelBrainReplay` keeps only the sounds vanilla's rule would let the player hear (its `SoundRange` exclusion,
  from where each camel was as the tick began). The gap is in how every mob's sound is sent, not in the camel.
- **A player who gets off a mount stays where it sat.** Vanilla's `getDismountLocationForPassenger` sets the player
  down beside the mount where there's room (`DismountHelper`). `Entity.LeaveVehicle` leaves the player at the seat,
  inside the camel's box, so its push moves the camel. `CamelBrainReplay` puts the player where vanilla's is after a
  dismount (its `PlayerDismount` exclusion).
- **Only horses are pushed.** `Mob.PushEntities` runs vanilla's `LivingEntity.pushEntities` after a mob moves, but
  `Mob.IsPushable` is false except for the horse family, which overrides it as vanilla's `AbstractHorse.isPushable`
  (pushable while no one rides it). Vanilla's `LivingEntity.isPushable` makes any living mob pushable where entities
  tick (`ServerLevel.isPositionEntityTicking`). The goal captures in `mob_ai_ticks.json` were made in chunks with no
  ticket, where vanilla pushes no other mob, and match only while other mobs stay unpushable. Further:
  - A mob's push doesn't move a player. Vanilla adds it to the player's motion.
  - A player counts as pushable while alive and not spectating; vanilla also leaves out a player on a climbable block.
  - Boats, minecarts and other entities that aren't mobs or players aren't pushed in this step.
  - Vanilla's `maxEntityCramming` damage, which counts the entities a mob touches and hurts it when there are too
    many, isn't modeled.
- **Swimming starts in any water.** `SwimBehavior` swims whenever the camel is in water or lava. Vanilla's `Swim` asks
  for water deeper than the mob's fluid jump threshold. No case puts a camel in water.
- **Camels don't walk over fences.** The camel's navigation can float, as vanilla's, but
  `GroundPathNavigation.setCanWalkOverFences` isn't modeled (see [mob navigation](mob-navigation.md)).
- **The dash is Obsidian's own.** The charged dash, its cooldown and its exchange with the rider's jump keys keep
  Obsidian's earlier approximation. No case dashes.
- **What the captures don't reach.** The seven cases stand camels on a sand floor: sitting down, refusing to move,
  temptation by a cactus and standing up; a land stroll and panic after a hit; a baby following an adult; two camels
  breeding, with the baby that results; riding unsaddled and saddled, unsaddling and getting off; two brain reloads;
  and a camel husk tempted by a rabbit's foot and hit. Nothing checks sitting in water, leashing, feeding and healing,
  a baby growing by feeding, two passengers, a mob riding a camel husk, the husk's natural rider group, burning or
  step sounds (see [mob step sounds](mob-step-sounds.md)).

**Where to start:** send mob sounds to the players vanilla's range reaches; set a dismounting player down where
`DismountHelper` would; then make every mob pushable where entities tick, and recapture `mob_ai_ticks.json` with
ticking chunks so its cases check the pushes.
