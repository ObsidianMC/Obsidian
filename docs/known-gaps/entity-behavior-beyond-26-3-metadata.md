# Entity behavior beyond 26.3 metadata


**Status:** metadata layouts match the 26.3 fixture; the following behavior remains open.

- Sulfur cubes expose the ageable flags, size, fuse and bucket flag, but have no archetype selection, AI, bounce
  physics, fuse/explosion behavior or bucket interactions. Cushions expose their color but have no seating,
  movement or item placement/drop behavior. Their type-specific state is not persisted yet.
- Age locking is sent to clients, but golden dandelion interactions, stopping aging and saving the lock remain
  unimplemented. Cat and pig sound variants default to the classic registry entry. A spawning cow draws a sound
  variant and plays and saves it. Calves start with the classic sound. Chickens draw a sound variant when spawned as
  jockeys. Playing and saving the cat, pig and chicken sound variants remain unimplemented.
- Block and item displays write vanilla's default transformation and empty contents, but have no editing or
  type-specific persistence. Interaction entities expose width, height and response metadata, but do not apply
  those dimensions on the server or record attacks/uses. Ominous item spawners expose their item but do not time
  or release it. Markers and player wind charges use the nonliving entity layout; marker data and wind-charge
  projectile/impact behavior remain unimplemented.
- Villagers and wandering traders send an inactive unhappy counter; villagers send an unfinalized data flag.
  Those animation/finalization transitions are not modeled yet.
- **Zombie reinforcements on a lethal hit.** Vanilla's `Zombie.hurtServer` rolls for a reinforcement once the whole hit
  is done, the zombie's death sound, loot and death event included. `Zombie.OnHurtAsync` runs before the death. When a
  hit kills a zombie on Hard, the called zombie appears before the death is heard, and the roll and its position take
  their draws from the zombie's random before the death sound's pitch.
- **A sniffer's dug seed.** Vanilla draws the item from the `gameplay/sniffer_digging` table's own random sequence,
  drops it at the block its head is over and plays `entity.sniffer.drop_seed`. `Sniffer.DropSeed` seeds the
  roll from the sniffer's random, drops the item where the mob drops any other, and plays no sound. A player sees the
  seed come out of the sniffer's body in silence, and a world seed doesn't give vanilla's order of seeds.

Poplar boats and chest boats use the existing boat implementation, including its item mapping and inventory.

**Where to start:** `Obsidian/Entities` and its factory; `EntityMetadataParity` checks every entity type and all 44
serializer ids, requires complete layouts for ageable mobs and the metadata implementations above, and checks
representative holder and primitive payloads against the captured serializer bytes.
