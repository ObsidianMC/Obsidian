# Copper golems

## Pending block event keys

The copper golem replay checks the count of queued block events at all three phase
boundaries. The level keeps each queued event's key private. The replay checks the
delivered packets, including their block, position, action and data, once the
level drains the queue.

## Hurt sound packet origin

Vanilla sends the golem's hurt sound at a fixed position. Obsidian uses its
shared mob hurt sound path and sends an entity ID. The replay compares the
received sound ID, category, volume, pitch, seed and broadcast order. It
excludes the origin fields for the ordinary copper golem hurt sound.
