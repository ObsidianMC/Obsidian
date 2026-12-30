# Camels

**Status:** open.

The camel and the camel husk run on vanilla's camel brain (`CamelAi.cs`): swimming, panic, looking and walking, the
temptation and gaze cooldowns, glancing at players, breeding, following temptation or an adult, looking around, and
strolling, sitting, standing or waiting. Pose changes, refusal to move while sitting or changing pose (a steered camel
that refuses keeps its rotation and gets no input), the stand-up when hurt or asked to walk, and the aging, love and
horse steps after the move and push follow vanilla's code. `CamelBrainReplay` replays seventeen whole-camel captures
(`camel_ticks.json`) and matches every field of every tick except what its six named exclusions leave out. These parts
are still Obsidian's own, or not covered by those captures:

- **Mob sounds reach farther than vanilla's.** Vanilla sends a mob's sound to the players within 16 blocks, or 16
  times the volume for a sound louder than 1. Obsidian sends it to every player in entity broadcast range.
  `CamelBrainReplay` keeps only the sounds vanilla's rule would let the player hear (its `SoundRange` exclusion,
  from where each camel was as the tick began). The gap is in how every mob's sound is sent, not in the camel.
- **A player who gets off an animal, boat or minecart stays where it sat.** Vanilla's `getDismountLocationForPassenger`
  sets the player down beside the mount where there's room (`DismountHelper`). `Entity.LeaveVehicle` leaves the player
  at the seat, inside the camel's box, so its push moves the camel. `CamelBrainReplay` puts the player where vanilla's
  is after a dismount (its `PlayerDismount` exclusion). A mob that is no animal sets the player down on top of it, and
  seats a boarding player at once, as vanilla's general rule does (`Entity.Riding.cs` `PlacesPlayers`; captured for
  the warden, see [Wardens](wardens.md)).
- **A dying horse stops its AI step.** Vanilla's `AbstractHorse.isImmobile` is false for a dead horse unless a rider
  sits on its saddle, so a dying camel keeps its brain, walking and draws until it's removed (`AbstractHorse.java`
  `isImmobile`, `LivingEntity.java` `aiStep`). Obsidian's dead mob counts its death ticks and runs only the species'
  steps after the move (`Mob.AI.cs` `TickAsync`). It falls and slides with a lethal hit's knockback, but doesn't walk.
  Vanilla drops the experience as the mob dies (`LivingEntity.dropAllDeathLoot`); Obsidian drops it when the mob
  is removed. For a player-killed adult
  horse with mob drops on, vanilla draws the experience reward before the rearing `nextInt(3)`
  (`LivingEntity.java:1515`, `AbstractHorse.java:322`), and Obsidian draws it at the removal, after the rearing draw
  (`Mob.AI.cs` `TickAsync`, `ApplyDamageAsync`). From the tick the camel dies, `CamelBrainReplay` compares only its
  health, the sounds, sound seeds and entity events, and the killing hit's own draws (its `DyingHorses` exclusion):
  Obsidian's hit draws against as many of vanilla's first, with vanilla's action phase exactly one draw longer, the
  experience reward's. That allowance (`CamelBrainReplay.cs:283`, `CompareActionDraws`) assumes vanilla draws the
  reward; a case that kills a baby, which drops no experience (`shouldDropExperience`), would need an allowance of
  zero.
- **Only horses are pushed.** `Mob.PushEntities` runs vanilla's `LivingEntity.pushEntities` after a mob moves, but
  `Mob.IsPushable` is false except for the horse family, which overrides it as vanilla's `AbstractHorse.isPushable`
  (pushable while no one rides it). Vanilla's `LivingEntity.isPushable` makes any living mob pushable where entities
  tick (`ServerLevel.isPositionEntityTicking`). The goal captures in `mob_ai_ticks.json` were made in chunks with no
  ticket, where vanilla pushes no other mob, and match only while other mobs stay unpushable. Further:
  - A mob's push doesn't move a player. Vanilla adds it to the player's motion.
  - A player counts as pushable while alive and not spectating or asleep; vanilla also leaves out a player on a
    climbable block (`Player.isPushable`, `LivingEntity.onClimbable`).
  - Boats, minecarts and other entities that aren't mobs or players aren't pushed in this step.
  - Vanilla's `maxEntityCramming` damage, which counts the entities a mob touches and hurts it when there are too
    many, isn't modeled. The [Warden touch entry](wardens.md#touch-and-riding) covers the missing draw before touch.
  - A push writes the other mob's `Motion` after the level's entity grid lock is released (`EntityGrid`
    `PushablesTouching`, `Mob.PushApart`), so it can reach a horse a plugin just moved to another level. Vanilla's
    push runs on the level's one thread.
- **Scoreboard teams.** The captures check how the teams' members and collision rules decide a push. They don't record
  team packets, and the two-team cases give both teams the same rule, so a push between teams with different rules
  isn't checked. Known differences from vanilla, accepted for now:
  - A joining client can get a membership change before the teams that existed when it joined:
    `FinishConfigurationPacket.cs:28` registers the player for broadcasts before `:98` queues each team's creation
    packet, so a change made in between reaches the client before the team it changes.
  - The team packets send no friendly flags (0); vanilla's teams default to friendly fire and seeing invisible
    teammates (3). `ITeam` has no setting for either.
  - `AddEntities` and `RemoveEntities` send one packet for all the names they change; vanilla sends one per name.
  - Adding a name already on the team sends nothing; vanilla's `addPlayerToTeam` takes it off and adds it again,
    sending a leave and a join.
  - `/team add` gives the team the colour white; vanilla leaves it unset (reset).
  - A team broadcasts its packets while it holds the scoreboard's lock, as it did before. A custom
    `IPacketBroadcaster` that calls back into a team on the same thread can re-enter a move part-way through, between
    the leave and the join. The fix is to queue the packets under the lock and send them once it's released.
- **Breeding's ending isn't vanilla's order.** `Animal.SpawnChildFromBreeding` publishes the calf to the level before
  the parents' cooldowns, the love event and the experience (`Animal.java` `finalizeSpawnChildFromBreeding`). A roll
  of 6 experience makes two orbs where vanilla's `ExperienceOrb.award` makes one. Damage doesn't end an animal's love
  (`Animal.java:88`, `hurtServer`), and a player who fed a parent gets no breeding credit: no statistic, advancement
  trigger or `LOVE_CAUSE` (`Animal.java:221`). The breeding case starts both camels' love from no player and hurts
  neither.
- **Camels don't walk over fences.** The camel's navigation can float, as vanilla's, but
  `GroundPathNavigation.setCanWalkOverFences` isn't modeled (see [mob navigation](mob-navigation.md)).
- **The dash is Obsidian's own.** The charged dash, its cooldown and its exchange with the rider's jump keys keep
  Obsidian's earlier approximation. No case dashes.
- **The captures tick the camels by hand.** `MobAiTickFixtures.java:1137` (`tickEntities`, `:1328`) runs each camel's
  despawn check, `commonTick` and `tick` in the order they joined the level instead of running `ServerLevel.tick`, and
  `CamelBrainReplay` does the same with `Mob.TickAsync` (`CamelBrainReplay.cs:189`). The level's own steps between
  entity ticks (block and fluid ticks, random ticks, chunk ticket updates, the tick list's order after a removal) are
  in neither.
- **What the captures don't reach.** The seventeen cases stand camels on a sand floor: sitting down, refusing to move,
  temptation by a cactus and standing up; a land stroll and panic after a hit; a baby following an adult; a baby
  growing up beside an adult it pushes; two camels breeding, with the baby that results; riding unsaddled and saddled,
  unsaddling and getting off; a steered camel that refuses to move while it sits and stands when the player walks;
  shallow water that's too low to swim in; hits taken whole by absorption and a lethal hit; whole-mob reloads of a
  camel and a camel husk through the entity save and load, one with an extra time to live and an unknown memory; a
  sleeping player, put to sleep without a bed, inside a camel's box; two camels on a team whose collision rule is
  never, then push own team, then always; two camels on two teams that join them after they're made, whose rule
  is never, then push other teams, then push own team, or always; and a camel that moves from one of those teams to
  the other's, with push other teams.
  Nothing checks deep water, leashing, feeding and healing, a baby growing by feeding, two passengers, a mob riding a
  camel husk, the husk's natural rider group, burning, a spawner's camel or step sounds (see
  [mob step sounds](mob-step-sounds.md)).

**Where to start:** keep a dying horse's AI step and drop experience as a mob dies; send mob sounds
to the players vanilla's range reaches; set a dismounting player down where `DismountHelper` would; then make every
mob pushable where entities tick, and recapture `mob_ai_ticks.json` with ticking chunks so its cases check the pushes.
