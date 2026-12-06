using System;
using System.Collections.Generic;
using System.Reflection;

namespace QuickStoreXbox;

// The parts of the mod that can stop working on their own. A part that fails is switched off until the
// game is restarted and the ordinary game takes over there; the other parts keep running.
internal enum Feature
{
    // Noticing the deposit key and deciding what it applies to. Without it nothing else is reached.
    KeyPress,
    // The key with a storage window open: deposit into that storage only.
    OpenStorage,
    // The key with no window, or the backpack, open: deposit into storage within the radius.
    NearbyStorage,
    // What is put on screen afterwards. With this off the deposit still happens and the log still says so.
    Notices,
    // Everything the key does for a guest in a co-op game, and reading the host's answers.
    GuestRequests,
    // The host storing items for a guest that asked.
    ServingGuests,
    // Remembering what a storage held when crafting from storage took its last item.
    EmptiedStorage,
}

// Which methods each part of the mod consists of, for deciding at start-up which parts can run.
//
// A part has methods of its own, which must themselves compile, and methods it starts from, from which
// every call within the mod is followed (Compatibility.FirstBrokenReachable).
//
// Types and methods are named by text, and no game type is used, so that this can be run against the
// built mod and a changed set of game assemblies.
internal static class PartMap
{
    private const string Space = "QuickStoreXbox.";

    // Calls switchOff for every part that cannot run. Returns false when the start-up code itself
    // cannot run, in which case nothing can be installed. problem receives a name this table uses
    // that the mod no longer has, which is a mistake in the table.
    internal static bool Evaluate(Compatibility.Report report, Assembly mod, Action<string> problem,
        Action<Feature, string> switchOff)
    {
        List<MethodBase> Named(string type, params string[] names)
        {
            var found = Compatibility.MethodsOf(Find(mod, type), names);
            foreach (string name in names)
            {
                if (!found.Exists(method => method.Name == name))
                    problem($"{type}.{name}");
            }
            return found;
        }
        List<MethodBase> AllExcept(string type, params string[] names)
        {
            var found = Compatibility.MethodsOf(Find(mod, type));
            foreach (string name in names)
            {
                if (found.RemoveAll(method => method.Name == name) == 0)
                    problem($"{type}.{name}");
            }
            return found;
        }

        // Looked up whether or not anything is broken, so that a renamed method is noticed in testing.
        var frame = Named("Plugin", "Load", "Start", "Unload", "InstallPart");
        var none = new List<MethodBase>();
        // The deposits ask whether the notices are still running before they show one.
        var notices = new[] { "Notices" };
        var parts = new (Feature Part, List<MethodBase> Own, List<MethodBase> From, string[] StopAt)[]
        {
            // The key asks whether a deposit part is still running before it calls into it.
            (Feature.KeyPress, AllExcept("DepositKey", "Install"), none, Array.Empty<string>()),
            (Feature.OpenStorage, none, Named("Deposit", "IntoOpen", "Finish"), notices),
            (Feature.NearbyStorage, none, Named("Deposit", "Nearby", "Finish"), notices),
            (Feature.Notices, AllExcept("Notices"), none, Array.Empty<string>()),
            // The guest's side of the channel and everything the key does for a guest.
            (Feature.GuestRequests, AllExcept("Channel", "Install", "HostReceive", "Serve"),
                AllExcept("GuestDeposit"), notices),
            (Feature.ServingGuests, Named("Channel", "HostReceive", "Serve"),
                Named("Deposit", "ServeKind", "ServeAnyStorage", "ServeKindInto", "FlushServed"), Array.Empty<string>()),
            // Its own code only: the deposits ask whether it is still running before they use it.
            (Feature.EmptiedStorage, AllExcept("Remembered", "Install"), none, Array.Empty<string>()),
        };

        foreach (var method in frame)
        {
            if (report.Broken.Contains(method))
                return false;
        }
        foreach (var (part, own, from, stopAt) in parts)
        {
            string broken = null;
            foreach (var method in own)
            {
                if (report.Broken.Contains(method))
                    broken ??= $"{method.DeclaringType?.Name}.{method.Name}";
            }
            broken ??= Compatibility.FirstBrokenReachable(report, from,
                stopAt.Length == 0 ? null : method => Array.IndexOf(stopAt, Outermost(method)) >= 0);
            if (broken != null)
                switchOff(part, broken);
        }
        return true;
    }

    // The name of the top-level type a method belongs to, through any nested and compiler-made types.
    private static string Outermost(MethodBase method)
    {
        var type = method.DeclaringType;
        while (type?.DeclaringType != null)
            type = type.DeclaringType;
        return type?.Name;
    }

    private static Type Find(Assembly mod, string type) =>
        mod.GetType(Space + type, false) ?? throw new TypeLoadException($"The mod has no type {type}.");
}
