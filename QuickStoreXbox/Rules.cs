using System;
using System.Collections.Generic;
using SpaceCraft;

namespace QuickStoreXbox;

// Which buildings count as storage, and which items stay in the backpack.
internal static class Rules
{
    private static readonly Dictionary<int, bool> stays = new();

    // Which IDs those are is decided in Settings.IsStorageId, which names no game type and so can be
    // checked without the game.
    internal static bool IsStorage(Group building) => Settings.IsStorageId(building?.GetId());

    private static bool listed;

    // With detailed logging, once: every kind of building the game gives an inventory, by ID and by
    // the name shown in game, whether or not it is unlocked or built. This is where the ID for
    // ExtraStorageBuildings can be looked up. A star marks what already counts as storage.
    internal static void ListBuildingsOnce()
    {
        if (listed || !Settings.DebugLogging)
            return;
        listed = true;
        try
        {
            var buildings = GroupsHandler.GetGroupsConstructible();
            var entries = new List<string>();
            int count = buildings == null ? 0 : buildings.Count;
            for (int index = 0; index < count; index++)
            {
                var building = buildings[index];
                int slots = building == null ? 0 : building.GetInventorySize();
                if (slots <= 0)
                    continue;
                string name = null;
                try { name = Readable.GetGroupName(building); }
                catch (Exception) { }
                entries.Add($"{building.GetId()} = {(string.IsNullOrWhiteSpace(name) ? "?" : name.Trim())} ({slots}){(IsStorage(building) ? " *" : "")}");
            }
            entries.Sort(StringComparer.Ordinal);
            Plugin.Detail($"Buildings with an inventory: {entries.Count} of {count} kinds of building. ID = name (slots), * = counts as storage.");
            const int perLine = 8;
            for (int start = 0; start < entries.Count; start += perLine)
                Plugin.Detail("  " + string.Join("; ", entries.GetRange(start, Math.Min(perLine, entries.Count - start))));
        }
        catch (Exception error) { Plugin.Detail($"The buildings could not be listed: {error.Message}"); }
    }

    // True for a kind of item that is never deposited. Remembered per kind: neither the settings nor
    // the item's properties change while the game runs.
    internal static bool StaysInBackpack(Group kind)
    {
        int hash = kind.stableHashCode;
        if (stays.TryGetValue(hash, out bool known))
            return known;
        bool result = Listed(kind);
        if (!result && Settings.IgnoreConsumables)
        {
            var item = kind.TryCast<GroupItem>();
            if (item != null)
            {
                var use = item.GetUsableType();
                result = use == DataConfig.UsableType.Eatable || use == DataConfig.UsableType.Breathable ||
                    use == DataConfig.UsableType.Drinkable;
            }
        }
        stays[hash] = result;
        return result;
    }

    // The ignore list holds item IDs or the names the game shows.
    private static bool Listed(Group kind)
    {
        if (Settings.IgnoreList.Count == 0)
            return false;
        string id = kind.GetId();
        if (id != null && Settings.IgnoreList.Contains(id))
            return true;
        string name = null;
        try { name = Readable.GetGroupName(kind); }
        catch (Exception) { }
        return !string.IsNullOrWhiteSpace(name) && Settings.IgnoreList.Contains(name.Trim());
    }
}
