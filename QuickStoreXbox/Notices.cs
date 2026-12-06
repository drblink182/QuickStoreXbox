using System;
using BepInEx.Logging;
using SpaceCraft;

namespace QuickStoreXbox;

// What the player sees after a deposit. Everything goes through the game's own displays: the text
// beside the crosshair and the pop-up list the game uses when items leave the backpack.
internal static class Notices
{
    private const float Seconds = 2.5f;
    private static ManualLogSource log;

    internal static void Initialize(ManualLogSource logger) => log = logger;

    private static bool Shown => Settings.ShowNotifications && Features.On(Feature.Notices);

    // One pop-up per kind of item stored, with the item's icon.
    internal static void Stored(Group kind, int count)
    {
        if (!Shown)
            return;
        try
        {
            var popups = Managers.GetManager<DisplayersHandler>()?.GetInformationsDisplayer();
            if (popups == null)
                return;
            string name = Readable.GetGroupName(kind);
            popups.AddInformation(Seconds, count > 1 ? $"{name} x{count}" : name,
                DataConfig.UiInformationsType.OutInventory, kind.GetImage());
        }
        catch (Exception error) { Features.Failed(Feature.Notices, "A stored item could not be shown", error); }
    }

    // The game's own "inventory full" text.
    internal static void Full() => CursorText("UI_InventoryFull");

    // The game shows a text it has no translation for as it is, which is how this one gets on screen.
    internal static void NoStorage() => CursorText("No storage nearby");

    // Storage was there, but none of it holds a kind of item the backpack has.
    internal static void NoMatch() => CursorText("No matching storage");

    private static void CursorText(string text)
    {
        if (!Shown)
            return;
        try { Managers.GetManager<BaseHudHandler>()?.DisplayCursorText(text, Seconds, "", "", true); }
        catch (Exception error) { Features.Failed(Feature.Notices, "A message could not be shown", error); }
    }
}
