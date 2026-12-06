# Quick Store Xbox

![Quick Store Xbox](images/cover.jpg)

Version 1.0.0. A BepInEx mod for The Planet Crafter.

> [!WARNING]
> **Only for the Xbox version of The Planet Crafter on PC** (Xbox GamePass for PC or Microsoft Store on Windows). It does **not** work with the Steam version or on Xbox consoles.

## Features

- **One key puts your backpack away.** Press the deposit key (K by default) and every item in your backpack goes into storage that already holds the same kind of item. Storage is searched within a radius around you; the default is 100 meters.
- **Or into one storage only.** With a storage open, the key deposits only into that one, and only the kinds it already holds.
- **Your supplies stay.** Food, drink and oxygen stay in the backpack, and so does anything you put on the ignore list.
- **Multiplayer.** For the host and for guests in co-op on Xbox GamePass for PC. See [Co-op](#co-op).

### Good to know

- **Which storage counts.** What you built on the planet you are on: storage crates, locker storage of both tiers, lockers, fridges and countertops. Machines that hold items (beehives, water collectors, growers and the like) are never deposited into, and neither are the containers found in the world. The trash can is left out on purpose: like the shredder machine, it destroys what is put into it. Other buildings can be added by ID with a setting; with detailed logging on (see [Reporting a problem](#reporting-a-problem)) the log lists every building's ID beside its name the first time the key is pressed.
- **"The same kind" means the same item.** Iron goes where Iron already is. An empty locker receives nothing, with the one exception in the next point.
- **A locker that crafting emptied keeps its purpose.** With the mod Craft from Storage for Xbox GamePass for PC installed as well: when crafting or building from storage takes the last item out of a locker, the locker still counts as holding that kind of item for as long as it stays empty, so the next deposit of that kind goes back into it. A locker you emptied yourself is not remembered. What is remembered is kept by the host, for each save, in `BepInEx\config\QuickStoreXbox.remembered.txt`, so it is still there after a restart.
- **Order.** The nearest storage that holds the item is filled first; what does not fit goes to the next one that holds it.
- **When the key works.** With no window open, with the backpack open, or with a storage open. At a crafting station or a machine it does nothing.
- **What you see.** A pop-up for each kind stored; the game's "Inventory full" when matching storage has no room left; "No matching storage" when there is storage but none of it holds a kind you carry; "No storage nearby" when there is no storage within the radius. All of them can be switched off.
- **Moving is done by the game.** The mod asks the game for the same move a Ctrl+click on an item makes, so locked items stay, and storage that only accepts certain items still refuses the others.

## Requirements

- The Planet Crafter from Xbox PC Game Pass. Tested on game version 2.103.
- BepInEx 6 for IL2CPP games, 64-bit. Tested with build 6.0.0-be.793.

## Install

You need two things: **BepInEx**, which loads mods into the game, and **this mod's file**. Allow a few minutes.

### Step 1: Find the game folder

The game is usually here:

```
C:\XboxGames\The Planet Crafter\Content
```

Installed somewhere else? In the Xbox app, right-click the game, then **Manage** > **Files** > **Browse**, and open the `Content` folder.

You are in the right place when you see `Planet Crafter.exe`.

### Step 2: Install BepInEx

*Already have BepInEx for another mod? Go to step 3.*

1. Download **[BepInEx 6.0.0-be.793](https://builds.bepinex.dev/projects/bepinex_be/793/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793%2Bdbc82f0.zip)** (IL2CPP, Windows x64).
2. Unpack the zip **into the game folder**.
3. Start the game, wait for the main menu, then quit. This first start is slower than usual.

After unpacking, these sit beside the game's own files. They all belong to BepInEx; leave them where they are.

```
Content
├── BepInEx
├── dotnet
├── .doorstop_version
├── changelog.txt
├── doorstop_config.ini
├── winhttp.dll
└── Planet Crafter.exe      (the game)
```

This is the build the mod was tested with. Other builds are listed on the [BepInEx builds page](https://builds.bepinex.dev/projects/bepinex_be).

### Step 3: Change one BepInEx setting

> [!IMPORTANT]
> Do not skip this step. With the setting left on, the game crashed in testing (error `0x80131506`).

1. Open this file with Notepad:

   ```
   BepInEx\config\BepInEx.cfg
   ```

2. Under `[Logging]`, change `UnityLogListening` from `true` to `false`:

   ```ini
   [Logging]
   UnityLogListening = false
   ```

3. Save the file.

### Step 4: Add the mod

1. Download **`QuickStoreXbox-1.0.0.zip`** from the [latest release](https://github.com/drblink182/QuickStoreXbox/releases/latest) and unpack it.
2. Copy `QuickStoreXbox.dll` into this folder:

   ```
   BepInEx\plugins
   ```

### Step 5: Check that it works

Start the game and load a save. Stand near a locker that holds something you carry and press **K**. The item goes into the locker.

### If nothing happens

Open `BepInEx\LogOutput.log` in the game folder.

| What you find | What it means | What to do |
| --- | --- | --- |
| There is no such file | BepInEx is not in the game folder | Redo step 2 |
| The file does not mention `Quick Store Xbox` | The DLL is not in `BepInEx\plugins` | Redo step 4 |
| The file mentions `Quick Store Xbox` | The mod is loaded | See [If something stops working](#if-something-stops-working) |

### Update or remove

- **Update:** replace `QuickStoreXbox.dll` with the new one.
- **Remove:** delete `QuickStoreXbox.dll` from `BepInEx\plugins`. To leave nothing behind, also delete `QuickStoreXbox.cfg` and `QuickStoreXbox.remembered.txt` from `BepInEx\config`.

The mod keeps nothing in your save.

## Settings

`BepInEx\config\QuickStoreXbox.cfg` is created the first time the game starts with the mod. A change takes effect at the next start.

| Setting | Default | Effect |
| --- | --- | --- |
| Enabled | true | When false the mod does nothing and the game runs unmodified. |
| DepositKey | K | The keyboard key, by name: `K`, `G`, `F6`, `Digit1`, `Numpad0`, `Backquote` and so on. The game's default bindings do not use K. |
| DepositRadius | 100 | How far from you storage is searched when no storage is open, in meters. Write decimals with a point. |
| ShowNotifications | true | When false nothing is shown on screen; the log still says what happened. |
| IgnoreConsumables | true | Keep food, drink and oxygen in the backpack. |
| IgnoreList | (empty) | Items that always stay in the backpack: item IDs or the names shown in game, separated by commas. Example: `Iron, Super Alloy`. |
| ExtraStorageBuildings | (empty) | IDs of other buildings to count as storage, separated by commas. A building that destroys what is put into it, such as the trash can (`Trashcan1`), will destroy what is deposited there. |

The log line of every deposit names the items by ID, which is the easiest way to find an ID for the ignore list.

## Co-op

- **The host** deposits exactly as when playing alone.
- **A guest with a storage open** deposits into it whether or not the host has the mod.
- **A guest with nothing open** needs the mod on the host, in the same version: a guest's game cannot see what storage holds, so it asks the host, and the host stores the items. Without the mod on the host, or with another version of it there, the key does nothing then.
- **Lockers emptied by crafting** are remembered by the host. They receive deposits from every player; a guest who has such an empty locker open needs the mod on the host for that.
- **Whose settings.** The guest's own ignore list and consumables setting decide what leaves the guest's backpack. The host's `DepositRadius` and `ExtraStorageBuildings` decide where it can go.
- A player without the mod can join and plays the ordinary game.

Tested alone and in co-op with one guest, and together with Craft from Storage for Xbox GamePass for PC. Deposits into fridges and countertops follow the same rule as lockers but have not been tried in game.

## If something stops working

What the mod has to say is in `BepInEx\LogOutput.log`.

It is made of parts that fail separately: reading the key, depositing into nearby storage, depositing into an opened storage, the notices, a guest's deposits, the host's storing for guests, and remembering lockers that crafting emptied. A part that cannot work is switched off until the game is restarted and the other parts keep running. The log then has a line that begins with the part's name and says why.

- **After a game update.** The mod runs on any version of the game. At start-up it checks that the game still has everything it uses, and leaves out only the parts that need something that is gone.
- **While playing.** A part that fails three times within five minutes is switched off.
- **What it cannot notice.** A game update that changes how something behaves without changing its name. If deposits misbehave after an update, set `Enabled = false` until the mod is updated.

## Reporting a problem

Send `BepInEx\LogOutput.log` from the session in which it happened, and say what you pressed and what was open. In co-op, send the host's log too.

For a more detailed log, create a file named `QuickStoreXbox.dev.cfg` in `BepInEx\config` containing the two lines below, and start the game again.

```
[Development]
DebugLogging = true
```

## Licence

Copyright (C) 2026 DrBlink182.

This program is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version. It is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the file `LICENSE` for the full text.
