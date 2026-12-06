# Changelog

## 1.0.0

First release.

- A key (K by default) deposits the backpack into storage that already holds the same kind of item.
- With nothing or the backpack open: storage within a radius, nearest first, overflow to the next. With a storage open: that storage only.
- Storage is the storage crate, both tiers of locker storage, the locker, the fridge and both countertops. More can be added by ID.
- Machines that hold items are never deposited into.
- Food, drink and oxygen stay in the backpack by default; an ignore list keeps other items.
- On screen: a pop-up for each kind stored, the game's "Inventory full" when matching storage has no room, "No matching storage" when storage is there but holds none of the same kinds, and "No storage nearby" when there is no storage in range. Can be switched off.
- With Craft from Storage for Xbox GamePass for PC installed as well: a locker emptied by crafting or building from storage still counts as holding the kind of its last item while it stays empty, also after a restart.
- Co-op: for the host, and for guests. A guest's deposit into an opened storage needs nothing from the host; a guest's deposit into nearby storage is carried out by the host, which then needs the mod too.
- Each part of the mod switches itself off without affecting the others when it cannot work, for example after a game update.
