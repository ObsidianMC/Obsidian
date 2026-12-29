# Loot random sequences

**Status:** open. Each loot table with a named random sequence draws from its own stream, as in vanilla, but the streams
don't last as long or reach as far.

- **One set per level, not saved.** Vanilla keeps one set of sequences for the whole server and saves it with the world.
  `BlockLoot.SequencesFor` keeps one per level and starts it from the seed each time the level is created. Rolled
  in two dimensions, a table goes through the same rolls in each, where vanilla goes on with one stream. After a restart
  it starts over with the rolls it began with last time.

**Where to start:** `BlockLoot.SequencesFor` and `RandomSequences`; vanilla saves them as `random_sequences`.
