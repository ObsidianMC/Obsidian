# Species-specific mob speeds

These species still use Obsidian's float `MovementSpeed` overrides. Their move controls inherit the same fallback
through subclasses. The vanilla references below are paths within the 26.3 decompile.

| Species | Obsidian override | Vanilla 26.3 speed |
|---|---|---|
| Ravager | [Ravager.cs:27](../../Obsidian/Entities/Ravager.cs#L27) | The base attribute is set to zero while immobile or interpolated in double toward 0.30 or 0.35 in `world/entity/monster/Ravager.java:139–144`. |
| Zombie | [Zombie.cs:40](../../Obsidian/Entities/Zombie.cs#L40) | The baby adds 0.5 times the modified base through an attribute modifier in `world/entity/monster/zombie/Zombie.java:75–76,199–207`. |
| Piglin | [Piglin.cs:28](../../Obsidian/Entities/Piglin.cs#L28) | The baby adds 0.2f times the modified base through an attribute modifier in `world/entity/monster/piglin/Piglin.java:69–70,241–245`. |
| Zombified Piglin | [ZombifiedPiglin.cs:20](../../Obsidian/Entities/ZombifiedPiglin.cs#L20) | Anger in an adult adds 0.05 to the attribute as an additive modifier in `world/entity/monster/zombie/ZombifiedPiglin.java:52–54,98–108`. |
| Witch | [Witch.cs:25](../../Obsidian/Entities/Witch.cs#L25) | Drinking applies a −0.25 additive attribute modifier in `world/entity/monster/Witch.java:48–50,132,169–171`. |
| Strider | [Strider.cs:48](../../Obsidian/Entities/Strider.cs#L48) | Cold applies a −0.34f multiplied-base modifier in `world/entity/monster/Strider.java:80–82,164–172`. |
| Copper Golem | [CopperGolem.cs:66](../../Obsidian/Entities/CopperGolem.cs#L66) | The 0.2f base is stored as a double. Weathering changes state and eventually turns the golem into a statue in `world/entity/animal/golem/CopperGolem.java:101–103,264–284`. |
| Frog | [Frog.cs:33](../../Obsidian/Entities/Frog.cs#L33) | A double base of 1.0 feeds the swimming control, which then applies its in-water and land factors in `world/entity/animal/frog/Frog.java:92,270–273` and `world/entity/ai/control/SmoothSwimmingMoveControl.java:45–60`. |
| Phantom | [Phantom.cs:35](../../Obsidian/Entities/Phantom.cs#L35) | The flight control approaches a turn-dependent target speed and updates motion directly in `world/entity/monster/Phantom.java:378–421`. |
| Vex | [Vex.cs:34](../../Obsidian/Entities/Vex.cs#L34) | The flight control scales its double motion by the move request and distance in `world/entity/monster/Vex.java:299–313`. |
| Warden | [Warden.cs:97](../../Obsidian/Entities/Warden.cs#L97) | The 0.3f base is stored as a double. Brain activities select or stop movement in `world/entity/monster/warden/Warden.java:185–188`, `world/entity/monster/warden/WardenAi.java:85,125–149`, and `world/entity/ai/behavior/warden/Roar.java:40–43`. |
