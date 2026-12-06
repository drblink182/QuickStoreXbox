using System;
using HarmonyLib;
using SpaceCraft;

namespace QuickStoreXbox;

// Remembers which kind of building the last opened container window belongs to.
//
// The host can look a building up from its inventory at any time. A guest cannot: it knows the
// building only while the game opens the window, so that moment is noted here.
internal static class Opened
{
    private static int inventoryId = -1;
    private static Group building;

    internal static void Install(Harmony harmony)
    {
        var open = AccessTools.DeclaredMethod(typeof(ActionOpenable), nameof(ActionOpenable.OpenInventories),
            new[] { typeof(Inventory), typeof(WorldObject) });
        if (open?.ReturnType != typeof(void))
            throw new MissingMethodException(nameof(ActionOpenable), nameof(ActionOpenable.OpenInventories));
        harmony.Patch(open, postfix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(Opened), nameof(Note))));
    }

    private static void Note(Inventory __0, WorldObject __1)
    {
        try
        {
            if (__0 == null)
                return;
            inventoryId = __0.GetId();
            building = __1?.GetGroup();
            Plugin.Detail($"Opened: inventory {inventoryId} of {building?.GetId() ?? "an unknown building"}.");
        }
        catch (Exception error)
        {
            inventoryId = -1;
            building = null;
            Plugin.Detail($"The opened building could not be noted: {error.Message}");
        }
    }

    internal static Group BuildingOf(Inventory storage) =>
        storage != null && storage.GetId() == inventoryId ? building : null;
}
