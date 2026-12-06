using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using SpaceCraft;
using Unity.Netcode;

namespace QuickStoreXbox;

// Remembers what a storage building held when crafting or building from storage took its last item.
//
// A deposit goes where the same kind of item already is, so a locker that crafting has just emptied
// would stop receiving what it was for. While such a locker stays empty it counts as still holding
// the kind of its last item. A locker a player emptied is not remembered.
//
// The crafting mod is a separate plugin. It is not asked anything: every removal from an inventory
// goes through the game's Inventory.RemoveItem, and when one leaves an inventory empty the call stack
// says whether that plugin made the call. Without that plugin installed nothing is hooked.
//
// The memory is the host's (the crafting mod takes items on the host for every player). It is kept
// per save in a small text file beside the settings, so it is still there after the game is restarted.
// The file can be older or newer than the save that is loaded, since the game is not saved at the
// moment a locker is emptied. That does no harm: an entry is only used while its storage is empty and
// still belongs to the same building, and it is dropped as soon as the storage is seen holding items
// or is emptied by anything else.
internal static class Remembered
{
    // The plugin whose removals count.
    internal const string CraftingMod = "CraftFromStorageXbox";
    private const string FileName = "QuickStoreXbox.remembered.txt";
    private const string Header = "# Quick Store Xbox. Storage that crafting from storage emptied, and the kind of item it still counts as holding. " +
        "Written by the mod: save, inventory, building, item. Deleting this file only makes the mod forget.";

    private sealed class Entry
    {
        // The item's ID, which is what the file holds, and its hash once it has been looked up.
        internal string KindId;
        internal int KindHash;
        internal bool Resolved;
        // The world object of the building. An inventory ID can be given to a new building after the
        // old one was taken down; the building's own ID cannot.
        internal int Building;
    }

    // Inventory ID of an emptied storage building -> what it is remembered for. The loaded save's only.
    private static readonly Dictionary<int, Entry> entries = new();
    private static ManualLogSource log;
    private static Assembly crafting;
    private static int emptiedNoted;
    private static bool loaded, changed, worldHooked, fileFailed;
    private static IntPtr loadedFor;
    private static string save;

    // False when the crafting mod is not installed, in which case nothing is hooked.
    internal static bool Install(Harmony harmony, ManualLogSource logger)
    {
        log = logger;
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.GetName().Name == CraftingMod)
                crafting = assembly;
        }
        if (crafting == null)
            return false;

        var remove = AccessTools.DeclaredMethod(typeof(Inventory), nameof(Inventory.RemoveItem), new[] { typeof(WorldObject) });
        if (remove?.ReturnType != typeof(bool))
            throw new MissingMethodException(nameof(Inventory), nameof(Inventory.RemoveItem));
        harmony.Patch(remove, postfix: Hook(nameof(Removed)));
        // Inventory IDs belong to one world.
        try
        {
            var spawned = AccessTools.DeclaredMethod(typeof(InventoriesHandler), nameof(InventoriesHandler.OnNetworkSpawn), Type.EmptyTypes)
                ?? throw new MissingMethodException(nameof(InventoriesHandler), nameof(InventoriesHandler.OnNetworkSpawn));
            harmony.Patch(spawned, postfix: Hook(nameof(WorldEntered)));
            worldHooked = true;
        }
        catch (Exception error) { logger.LogWarning($"Entering a world is not hooked; a new world is noticed by comparison only: {error.Message}"); }
        return true;
    }

    private static HarmonyMethod Hook(string name) => new(AccessTools.DeclaredMethod(typeof(Remembered), name));

    private static string FilePath => Path.Combine(BepInEx.Paths.ConfigPath, FileName);

    // What was noted in the world being left is written before it is forgotten.
    private static void WorldEntered()
    {
        try
        {
            Flush();
            entries.Clear();
            loaded = false;
            save = null;
        }
        catch (Exception) { }
    }

    // Reads the loaded save's entries, once per world, on the host.
    private static void EnsureLoaded()
    {
        if (loaded)
        {
            // Without the hook, a new world shows as a new inventory handler.
            if (worldHooked)
                return;
            var handler = InventoriesHandler.Instance;
            if (handler == null || handler.Pointer == loadedFor)
                return;
            Flush();
        }
        loaded = true;
        entries.Clear();
        save = null;
        var current = InventoriesHandler.Instance;
        loadedFor = current == null ? IntPtr.Zero : current.Pointer;
        var network = NetworkManager.Singleton;
        if (network == null || !network.IsServer)
            return;
        string name = SavedDataHandler.Instance?.GetCurrentSaveFileName();
        if (string.IsNullOrWhiteSpace(name))
        {
            Plugin.Detail("The loaded save has no name the mod can read: emptied storage is remembered until the world is left only.");
            return;
        }
        save = name.Replace('\t', ' ').Trim();
        try
        {
            string path = FilePath;
            if (File.Exists(path))
            {
                foreach (string line in File.ReadAllLines(path))
                {
                    var parts = line.Split('\t');
                    if (parts.Length != 4 || parts[0] != save || !int.TryParse(parts[1], out int inventory) ||
                        !int.TryParse(parts[2], out int building) || parts[3].Length == 0)
                        continue;
                    entries[inventory] = new Entry { KindId = parts[3], Building = building };
                }
            }
            Plugin.Detail($"Emptied storage remembered for the save \"{save}\": {entries.Count}.");
        }
        catch (Exception error) { log.LogWarning($"What was remembered about emptied storage could not be read ({error.Message}). The mod starts with nothing remembered."); }
    }

    // Called every frame: writes the file if something changed since it was last written.
    internal static void Flush()
    {
        if (!changed)
            return;
        changed = false;
        if (save == null)
            return;
        try
        {
            string path = FilePath;
            var lines = new List<string> { Header };
            if (File.Exists(path))
            {
                // The other saves' entries are kept as they are.
                foreach (string line in File.ReadAllLines(path))
                {
                    if (line.Length > 0 && !line.StartsWith("#", StringComparison.Ordinal) && !line.StartsWith(save + "\t", StringComparison.Ordinal))
                        lines.Add(line);
                }
            }
            foreach (var entry in entries)
                lines.Add($"{save}\t{entry.Key}\t{entry.Value.Building}\t{entry.Value.KindId}");
            string pending = path + ".new";
            File.WriteAllLines(pending, lines);
            File.Move(pending, path, true);
        }
        catch (Exception error)
        {
            if (!fileFailed)
                log.LogWarning($"What is remembered about emptied storage could not be written ({error.Message}). It is kept until the world is left.");
            fileFailed = true;
        }
    }

    // After every removal from any inventory. Only a removal that leaves the inventory empty matters:
    // made by the crafting mod it is remembered, made by anything else it ends what was remembered.
    private static void Removed(Inventory __instance, WorldObject __0, bool __result)
    {
        if (!__result || !Features.On(Feature.EmptiedStorage))
            return;
        try
        {
            if (__instance == null || !__instance.IsEmpty())
                return;
            int id = __instance.GetId();
            bool byCrafting = CalledByCraftingMod(out int frames);
            // The first few times, so that a log shows whether the call stack can be read at all.
            if (emptiedNoted < 5)
            {
                emptiedNoted++;
                Plugin.Detail($"Inventory {id} became empty: {frames} frame(s) on the call stack, the crafting mod among them={byCrafting}.");
            }
            EnsureLoaded();
            if (!byCrafting)
            {
                if (entries.Remove(id))
                {
                    changed = true;
                    Plugin.Detail($"Inventory {id} was emptied by something other than crafting: no longer remembered.");
                }
                return;
            }
            var network = NetworkManager.Singleton;
            var kind = __0?.GetGroup();
            string kindId = kind?.GetId();
            if (network == null || !network.IsServer || kindId == null)
                return;
            var building = Managers.GetManager<WorldObjectsHandler>()?.GetWorldObjectForInventory(__instance);
            var buildingKind = building?.GetGroup();
            if (!Rules.IsStorage(buildingKind))
                return;
            entries[id] = new Entry { KindId = kindId, KindHash = kind.stableHashCode, Resolved = true, Building = building.GetId() };
            changed = true;
            log.LogInfo($"Storage {id} ({buildingKind.GetId()}) was emptied by crafting or building from storage: while it stays empty it still counts as holding {kindId}.");
        }
        catch (Exception error) { Features.Failed(Feature.EmptiedStorage, "An emptied storage could not be noted", error); }
    }

    private static bool CalledByCraftingMod(out int frames)
    {
        var trace = new StackTrace(1, false);
        frames = trace.FrameCount;
        for (int index = 0; index < frames; index++)
        {
            var method = trace.GetFrame(index)?.GetMethod();
            if (method != null && method.Module.Assembly == crafting)
                return true;
        }
        return false;
    }

    // The kind an empty storage is remembered for, if it is still the same building's storage.
    internal static bool TryGet(Inventory storage, out int kindHash)
    {
        kindHash = 0;
        if (crafting == null)
            return false;
        EnsureLoaded();
        if (entries.Count == 0)
            return false;
        int id = storage.GetId();
        if (!entries.TryGetValue(id, out var entry))
            return false;
        var building = Managers.GetManager<WorldObjectsHandler>()?.GetWorldObjectForInventory(storage);
        if (building == null || building.GetId() != entry.Building)
        {
            entries.Remove(id);
            changed = true;
            Plugin.Detail($"Inventory {id} now belongs to another building: no longer remembered.");
            return false;
        }
        if (!entry.Resolved)
        {
            var kind = GroupsHandler.GetGroupViaId(entry.KindId);
            if (kind == null)
            {
                entries.Remove(id);
                changed = true;
                Plugin.Detail($"Inventory {id} was remembered for {entry.KindId}, which this game does not have: no longer remembered.");
                return false;
            }
            entry.KindHash = kind.stableHashCode;
            entry.Resolved = true;
        }
        kindHash = entry.KindHash;
        return true;
    }

    // A storage found holding items again has its own contents to go by.
    internal static void Drop(int inventoryId)
    {
        if (crafting == null)
            return;
        EnsureLoaded();
        if (entries.Count > 0 && entries.Remove(inventoryId))
        {
            changed = true;
            Plugin.Detail($"Inventory {inventoryId} holds items again: no longer remembered.");
        }
    }
}
