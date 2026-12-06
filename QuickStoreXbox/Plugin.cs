using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;

namespace QuickStoreXbox;

[BepInPlugin(PluginId, "Quick Store Xbox", "1.0.0")]
// Not needed. When it is installed it is loaded first, so that it is there to be recognised.
[BepInDependency("CraftFromStorageXbox", BepInDependency.DependencyFlags.SoftDependency)]
public sealed class Plugin : BasePlugin
{
    // BepInEx names the settings file after this: QuickStoreXbox.cfg.
    private const string PluginId = "QuickStoreXbox";
    private const string General = "General";
    // One Harmony instance per installed part, so a part that cannot be installed is removed on its own.
    private readonly List<Harmony> installed = new();
    private static ManualLogSource log;

    public override void Load()
    {
        log = Log;
        Features.Initialize(Log);
        // Which build wrote this log. The value is the SHA-256 of the installed DLL, the same figure the
        // deployment steps compare.
        try
        {
            string path = typeof(Plugin).Assembly.Location;
            using var sha = System.Security.Cryptography.SHA256.Create();
            string build = string.IsNullOrEmpty(path) ? "unknown (no file location)"
                : Convert.ToHexString(sha.ComputeHash(System.IO.File.ReadAllBytes(path)));
            Log.LogInfo($"Build SHA-256 {build}.");
        }
        catch (Exception error) { Log.LogInfo($"Build SHA-256 unavailable: {error.Message}"); }

        var enabled = Config.Bind(General, "Enabled", true,
            "Master switch. When false the mod installs nothing and the game runs unmodified. Restart after changing.");
        var key = Config.Bind(General, "DepositKey", "K",
            "The keyboard key that deposits. With nothing or the backpack open it deposits into storage within DepositRadius; " +
            "with a storage open it deposits into that storage only. Use the key's name, for example K, G, F6, Digit1, Numpad0, Backquote. " +
            "Restart after changing.");
        var radius = Config.Bind(General, "DepositRadius", 100f,
            new ConfigDescription("How far from the player storage is searched when no storage is open, in meters. Write decimals with a point. Restart after changing.",
                new AcceptableValueRange<float>(0f, float.MaxValue)));
        var notifications = Config.Bind(General, "ShowNotifications", true,
            "Show on screen what was stored, when matching storage is full, and when no storage nearby holds the same items. When false the BepInEx log still says it. Restart after changing.");
        var consumables = Config.Bind(General, "IgnoreConsumables", true,
            "Keep food, drink and oxygen in the backpack. Restart after changing.");
        var ignore = Config.Bind(General, "IgnoreList", "",
            "Items that always stay in the backpack: item IDs or the names shown in game, separated by commas. The log line of a deposit shows the IDs. Restart after changing.");
        var extraStorage = Config.Bind(General, "ExtraStorageBuildings", "",
            "IDs of other buildings to count as storage, separated by commas. Storage crates, lockers, fridges and countertops are always included; machines are not. " +
            "A building that destroys what is put into it, such as the trash can (Trashcan1), will destroy what is deposited there. Restart after changing.");
        if (!enabled.Value)
        {
            Log.LogInfo("Enabled = false: nothing is installed.");
            return;
        }
        Settings.KeyName = (key.Value ?? "").Trim();
        Settings.Radius = radius.Value;
        Settings.ShowNotifications = notifications.Value;
        Settings.IgnoreConsumables = consumables.Value;
        Settings.IgnoreList = Settings.Parse(ignore.Value);
        Settings.ExtraStorage = Settings.Parse(extraStorage.Value);

        if (!UpdateGuard.Check(typeof(Plugin).Assembly, Log))
            return;
        try { Start(); }
        catch (Exception error)
        {
            Log.LogError($"The mod could not start; the game runs unmodified: {error}");
            Unload();
        }
    }

    // Start itself names no game type, so that it can run, and leave out what cannot, when one is
    // missing. Each part is installed by a method of its own.
    private void Start()
    {
        // Everything but the settings above is kept out of the settings file players see. It is read
        // from a file of its own, and only when someone has put that file there: without it the
        // entries keep the defaults below and nothing is written.
        string devPath = System.IO.Path.Combine(Paths.ConfigPath, PluginId + ".dev.cfg");
        bool devFile = System.IO.File.Exists(devPath);
        var dev = new ConfigFile(devPath, false) { SaveOnConfigSet = devFile };
        var debugLogging = dev.Bind("Development", "DebugLogging", false,
            "Write a detailed line for every step of a deposit to the BepInEx log. Restart after changing.");
        var guestRequests = dev.Bind("Parts", "EnableGuestDeposits", true,
            "As a guest in a co-op game: let the key deposit. Restart after changing.");
        var emptied = dev.Bind("Parts", "EnableEmptiedStorageMemory", true,
            "Count a storage that crafting from storage emptied as still holding the kind of its last item, while it stays empty. Restart after changing.");
        var servingGuests = dev.Bind("Parts", "EnableServingGuests", true,
            "As the host of a co-op game: store items for guests that ask. When false this game answers guests as a host without the mod would. Restart after changing.");
        Settings.DebugLogging = debugLogging.Value;
        if (devFile)
            Log.LogInfo($"Developer settings read from {System.IO.Path.GetFileName(devPath)}.");

        Log.LogInfo($"Settings: key={(Settings.KeyName.Length == 0 ? "(empty)" : Settings.KeyName)}, " +
            $"radius={Settings.Radius} m, notifications={Settings.ShowNotifications}, ignore consumables={Settings.IgnoreConsumables}, " +
            $"ignore list={Settings.IgnoreList.Count} entr{(Settings.IgnoreList.Count == 1 ? "y" : "ies")}, " +
            $"extra storage buildings={Settings.ExtraStorage.Count}, detailed logging={Settings.DebugLogging}.");

        if (!guestRequests.Value)
            Features.SwitchOff(Feature.GuestRequests, "EnableGuestDeposits = false");
        serveGuests = servingGuests.Value;
        if (!serveGuests)
            Log.LogInfo("EnableServingGuests = false: guests are answered as by a host without the mod.");

        if (Features.On(Feature.KeyPress))
            InstallPart("Reading the deposit key", ".key", InstallKey, Feature.KeyPress);
        if (!Features.On(Feature.KeyPress))
        {
            Log.LogWarning("Without the deposit key nothing else of the mod can be reached; the game runs unmodified.");
            return;
        }
        // Only a guest needs this: the host looks the building up when the key is pressed.
        InstallPart("Noting which building an opened window belongs to", ".opened", InstallOpened);
        // One channel serves both ends: a guest's requests and the host's answers to them.
        if (Features.On(Feature.GuestRequests) || Features.On(Feature.ServingGuests))
            InstallPart("The channel between guests and the host", ".channel", InstallChannel, Feature.GuestRequests, Feature.ServingGuests);
        if (!emptied.Value)
            Features.SwitchOff(Feature.EmptiedStorage, "EnableEmptiedStorageMemory = false");
        // This part exists only beside the crafting mod. Whether that is loaded is looked up here, so
        // that without it the log does not report a part as installed that hooked nothing.
        if (Features.On(Feature.EmptiedStorage))
        {
            if (CraftingModLoaded())
                InstallPart("Remembering storage emptied by crafting from storage", ".emptied", InstallRemembered, Feature.EmptiedStorage);
            else
                Log.LogInfo("The crafting-from-storage mod is not installed, so there is no emptied storage to remember; nothing is hooked for it.");
        }
    }

    private static bool CraftingModLoaded()
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.GetName().Name == Remembered.CraftingMod)
                return true;
        }
        return false;
    }

    private static bool serveGuests = true;

    private void InstallOpened(Harmony part) => Opened.Install(part);

    private void InstallRemembered(Harmony part)
    {
        if (!Remembered.Install(part, Log))
            throw new InvalidOperationException("the crafting mod was not found when the part was installed");
    }

    private void InstallChannel(Harmony part)
    {
        GuestDeposit.Initialize(Log);
        Channel.Install(part, serveGuests, Log);
        Log.LogInfo($"Guest protocol {Channel.Version}.");
    }

    // Installs one part with a Harmony instance of its own. If any of its hooks cannot be found in this
    // version of the game, whatever it had hooked is removed again and the parts named are switched off.
    private void InstallPart(string what, string id, Action<Harmony> install, params Feature[] lost)
    {
        var part = new Harmony(PluginId + id);
        try
        {
            install(part);
            installed.Add(part);
            Log.LogInfo($"Installed: {what}.");
        }
        catch (Exception error)
        {
            try { part.UnpatchSelf(); }
            catch (Exception) { }
            string reason = $"it could not be hooked into this version of the game ({error.GetType().Name}: {error.Message})";
            if (lost.Length == 0)
                Log.LogWarning($"{what} is off: {reason}.");
            foreach (var feature in lost)
                Features.SwitchOff(feature, reason);
        }
    }

    private void InstallKey(Harmony part)
    {
        Deposit.Initialize(Log);
        Notices.Initialize(Log);
        DepositKey.Install(part, Log);
    }

    public override bool Unload()
    {
        bool removed = true;
        foreach (var part in installed)
        {
            try { part.UnpatchSelf(); }
            catch (Exception error)
            {
                removed = false;
                Log.LogWarning($"Could not remove a part of the mod: {error.Message}");
            }
        }
        installed.Clear();
        return removed;
    }

    // A line that is only written with detailed logging on.
    internal static void Detail(string text)
    {
        if (Settings.DebugLogging)
            log?.LogInfo(text);
    }
}
