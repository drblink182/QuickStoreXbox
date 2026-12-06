using System;
using System.Collections.Generic;

namespace QuickStoreXbox;

// What the settings files asked for, as read once at start-up. Changing a setting needs a restart.
// No game type is used here.
internal static class Settings
{
    internal static float Radius = 100f;
    internal static string KeyName = "K";
    internal static bool ShowNotifications = true;
    internal static bool IgnoreConsumables = true;
    // Item IDs or displayed names that stay in the backpack.
    internal static HashSet<string> IgnoreList = new(StringComparer.OrdinalIgnoreCase);
    // Building IDs that count as storage besides the ones the mod knows.
    internal static HashSet<string> ExtraStorage = new(StringComparer.OrdinalIgnoreCase);
    internal static bool DebugLogging;

    // The game has no mark for "this building is storage", so storage is named by building ID, as
    // the game's own list of buildings gives them: Container1 (storage crate), Container2 and
    // Container3 (locker storage), Locker1 (locker), Fridge1 (fridge), Counter1 and Counter2
    // (countertops). A later tier with the next number is taken to be storage too. Machines that hold
    // items, such as a beehive, have other IDs and are never deposited into unless the player lists
    // them. The trash can (Trashcan1) is left out on purpose: it destroys what is put into it, like
    // the shredder machine (Destructor1).
    private static readonly string[] StorageNames = { "Container", "Locker", "Fridge", "Counter" };

    // True for the ID of a building that deposits may go into.
    internal static bool IsStorageId(string id)
    {
        if (string.IsNullOrEmpty(id))
            return false;
        foreach (string name in StorageNames)
        {
            if (Numbered(id, name))
                return true;
        }
        return ExtraStorage.Contains(id);
    }

    // The prefix followed by nothing but digits.
    private static bool Numbered(string id, string prefix)
    {
        if (id.Length <= prefix.Length || !id.StartsWith(prefix, StringComparison.Ordinal))
            return false;
        for (int index = prefix.Length; index < id.Length; index++)
        {
            if (id[index] < '0' || id[index] > '9')
                return false;
        }
        return true;
    }

    // A comma-separated list as a set that ignores case and surrounding spaces.
    internal static HashSet<string> Parse(string text)
    {
        var entries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string entry in (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            entries.Add(entry);
        return entries;
    }
}
