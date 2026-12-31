# Removed components in item equality

**Status:** `ItemStack.Equals` compares an item's holder and its stored components, but not the components the stack
removes from its item's defaults. Vanilla's `isSameItemSameComponents` compares the whole patch, removals included.
Two stacks that differ only because one removes a default component therefore compare equal in Obsidian and unequal
in vanilla.

A mob's gear is compared with what clients were last sent together with the components it removes
(`Mob.RemovesSameComponents`). Taking one off a worn item is sent, whether it's the item's default or the stack's own,
and also when a plugin only adds it to `RemoveComponents`. Pick-block resolves the outer stack's defaults and
removals before comparing (`HasSameEffectiveComponents`). In both, the gap only shows for item stacks nested in a
component, such as a picked chest's contents. An inventory that merges stacks by `Equals` shows it without nesting:
a villager that picks up bread whose food component a command removed adds it to its plain bread
(`VillagerInventory.Add`). A nested stack that removes a
default component is matched as if it kept it. Vanilla compares nested stacks by their patch, so the fix is for
`Equals` to compare removals too. That changes equality everywhere items are compared (stacking, merging, equipment
checks), so it needs its own change and tests.
