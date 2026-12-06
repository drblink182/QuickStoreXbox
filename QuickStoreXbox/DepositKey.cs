using System;
using BepInEx.Logging;
using HarmonyLib;
using SpaceCraft;
using Unity.Netcode;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace QuickStoreXbox;

// Notices the deposit key and decides what it applies to: storage within the radius, the storage
// that is open, or nothing.
//
// The key is read once per frame from the keyboard's state, inside the game's own per-frame method
// of the player's input component. Nothing is registered with the input system, so there is no
// callback from the game into the mod.
internal static class DepositKey
{
    private const string DefaultKey = "K";
    private static ManualLogSource log;
    private static Key key = Key.None;
    private static ButtonControl keyControl;
    // -1: not looked up yet.
    private static long lookedUp = -1;
    private static int handledFrame = -1;
    private static bool started, guestNoted;

    internal static void Install(Harmony harmony, ManualLogSource logger)
    {
        log = logger;
        ReadName();
        var update = AccessTools.DeclaredMethod(typeof(PlayerInputDispatcher), nameof(PlayerInputDispatcher.Update), Type.EmptyTypes);
        if (update?.ReturnType != typeof(void))
            throw new MissingMethodException(nameof(PlayerInputDispatcher), nameof(PlayerInputDispatcher.Update));
        harmony.Patch(update, postfix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(DepositKey), nameof(Tick))));
    }

    // A name the input system does not know is a typing mistake in the settings, not a reason to
    // leave the mod out: the default key is used and the log says so.
    private static void ReadName()
    {
        string name = Settings.KeyName;
        // An empty name, and a bare number: that would be read as the number of a key, not as that
        // digit's key.
        if (name.Length == 0 || char.IsDigit(name[0]) || name[0] == '-' || name[0] == '+' ||
            !Enum.TryParse(name, true, out key) || key == Key.None || !Enum.IsDefined(typeof(Key), key))
        {
            log.LogWarning($"DepositKey = {(name.Length == 0 ? "(empty)" : name)} is not a key name. Using {DefaultKey}. Examples: K, G, F6, Digit1, Numpad0, Backquote.");
            key = Enum.Parse<Key>(DefaultKey);
        }
    }

    // Runs after the game's per-frame method of every player's input component.
    private static void Tick(PlayerInputDispatcher __instance)
    {
        if (!Features.On(Feature.KeyPress))
            return;
        try
        {
            if (!started)
            {
                started = true;
                FirstTick(__instance);
            }
            // The result of a deposit is read one frame after it was asked for.
            if (Deposit.HasPending)
                Deposit.Finish();
            Deposit.FlushServed();
            if (Features.On(Feature.EmptiedStorage))
                Remembered.Flush();
            if (GuestDeposit.Busy)
                GuestDeposit.Tick();
            if (!Pressed())
                return;
            int frame = UnityEngine.Time.frameCount;
            if (frame == handledFrame)
                return;
            // In a co-op game the other players' components may run this too: one press, one deposit.
            handledFrame = frame;
            var player = Managers.GetManager<PlayersManager>()?.GetActivePlayerController();
            if (player == null)
            {
                Plugin.Detail("Key seen, but the game has no local player yet.");
                return;
            }
            Handle(player.GetPlayerInputDispatcher() ?? __instance, player);
        }
        catch (Exception error) { Features.Failed(Feature.KeyPress, "The deposit key could not be handled", error); }
    }

    private static bool Pressed()
    {
        // The key is looked up again every two seconds, which also covers a keyboard that is plugged
        // in while the game runs.
        long now = Environment.TickCount64;
        if (lookedUp < 0 || now - lookedUp > 2000 || now < lookedUp)
        {
            lookedUp = now;
            keyControl = Keyboard.current?[key];
        }
        return keyControl != null && keyControl.wasPressedThisFrame;
    }

    private static void FirstTick(PlayerInputDispatcher dispatcher)
    {
        log.LogInfo($"The deposit key is being read (key {key}).");
        // Whether the game's own default bindings use the same key. Only a hint for the player.
        try
        {
            string control = Keyboard.current?[key]?.name;
            string bindings = dispatcher.inputMap?.ToJson();
            if (!string.IsNullOrEmpty(control) && !string.IsNullOrEmpty(bindings) &&
                bindings.IndexOf($"<Keyboard>/{control}\"", StringComparison.OrdinalIgnoreCase) >= 0)
                log.LogWarning($"The game's default key bindings also use {key}. Both will react to it; set another DepositKey to avoid that.");
            else
                Plugin.Detail($"Key check: control name={control ?? "none"}, game bindings read={!string.IsNullOrEmpty(bindings)}, no default binding uses it.");
        }
        catch (Exception error) { Plugin.Detail($"The game's key bindings could not be compared: {error.Message}"); }
    }

    private static void Handle(PlayerInputDispatcher dispatcher, PlayerMainController player)
    {
        if (dispatcher.IsTyping())
        {
            Plugin.Detail("Key ignored: text is being typed.");
            return;
        }
        var network = NetworkManager.Singleton;
        if (network == null || !network.IsListening || network.ShutdownInProgress)
        {
            Plugin.Detail("Key ignored: no game session is running.");
            return;
        }
        Rules.ListBuildingsOnce();
        bool guest = !network.IsServer;
        if (guest && !Features.On(Feature.GuestRequests))
        {
            if (!guestNoted)
                log.LogInfo("As a guest the key does nothing: that part of the mod is off.");
            guestNoted = true;
            return;
        }

        var windows = Managers.GetManager<WindowsHandler>();
        if (windows == null)
        {
            Plugin.Detail("Key ignored: the game's window manager is not there.");
            return;
        }
        var open = windows.GetOpenedUi();
        Plugin.Detail($"Key seen with {(open == DataConfig.UiType.Null ? "no" : $"the {open}")} window open{(guest ? ", as a guest" : "")}.");
        if (open == DataConfig.UiType.Null || open == DataConfig.UiType.Equipment)
        {
            if (!Features.On(Feature.NearbyStorage))
                return;
            if (guest)
                GuestDeposit.Nearby(player);
            else
                Deposit.Nearby(player);
        }
        else if (open == DataConfig.UiType.Container)
        {
            if (!Features.On(Feature.OpenStorage))
                return;
            if (guest)
                GuestDeposit.IntoOpen(player, windows);
            else
                Deposit.IntoOpen(player, windows);
        }
        else
            Plugin.Detail($"Key ignored: the {open} window is open.");
    }
}
