# Copper golems

## Hurt sound packet origin

Vanilla sends the golem's hurt sound at a fixed position. Obsidian uses its
shared mob hurt sound path and sends an entity ID. The replay compares the
received sound ID, category, volume, pitch, seed and broadcast order. It
excludes the origin fields for the ordinary copper golem hurt sound.
