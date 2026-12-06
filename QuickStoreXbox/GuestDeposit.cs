using System;
using System.Collections.Generic;
using BepInEx.Logging;
using SpaceCraft;

namespace QuickStoreXbox;

// What the deposit key does for a guest in a co-op game.
//
// With a storage open, the guest holds both inventories and asks the game itself to move each kind;
// that works whether or not the host has the mod. With nothing open, the guest cannot see storage, so
// it asks the host (see Channel) to store one kind after another, having decided here which kinds may
// leave the backpack. Either way the guest waits for the host's answers, then counts its backpack.
internal static class GuestDeposit
{
    private enum Host { Unknown, Asked, Serves, No }

    private sealed class Batch
    {
        internal Inventory Backpack;
        internal List<Deposit.Kind> Kinds;
        internal bool Open;
        internal int Planet;
        // The host found storage in range, whatever it holds.
        internal bool AnyStorage;
        // The requests have gone out; Waiting of them are unanswered.
        internal bool Sent;
        internal int Waiting;
        internal long Started;
        // When to count the backpack, once every answer is in. -1: not set.
        internal long Due = -1;
    }

    // The host's inventory updates travel beside its answers. This much time is left for them.
    private const long SettleMilliseconds = 200;
    private const long GiveUpMilliseconds = 10000;
    private static ManualLogSource log;
    private static Host host;
    private static Batch batch;

    internal static void Initialize(ManualLogSource logger) => log = logger;

    internal static bool Busy => batch != null || Channel.HasAnswers;

    // A new session: nothing asked before can be answered, and the host may be another one.
    internal static void Reset()
    {
        host = Host.Unknown;
        batch = null;
    }

    // The key with no window, or the backpack, open.
    internal static void Nearby(PlayerMainController player)
    {
        try
        {
            if (!Channel.Ready())
                return;
            if (batch != null)
            {
                Plugin.Detail("Key ignored: the last deposit is still waiting for the host.");
                return;
            }
            if (host == Host.No)
            {
                Plugin.Detail("Key ignored: the host does not serve deposits into nearby storage.");
                return;
            }
            var backpack = player.GetPlayerBackpack()?.GetInventory();
            var planet = Managers.GetManager<PlanetLoader>()?.GetCurrentPlanetData();
            if (backpack == null || planet == null)
            {
                Plugin.Detail($"Nearby deposit unavailable (backpack={backpack != null}, planet={planet != null}).");
                return;
            }
            var kinds = Deposit.Collect(backpack);
            if (kinds.Count == 0)
            {
                log.LogInfo("Nothing stored: the backpack holds nothing to deposit.");
                return;
            }
            var next = new Batch { Backpack = backpack, Kinds = kinds, Planet = planet.GetPlanetHash(), Started = Environment.TickCount64 };
            if (host == Host.Unknown)
            {
                if (!Channel.Send(Channel.Hello, 0, 0, null, null))
                    return;
                host = Host.Asked;
                Plugin.Detail("Asked the host whether it serves deposits into nearby storage.");
            }
            batch = next;
            if (host == Host.Serves)
                SendKinds(batch);
        }
        catch (Exception error) { Features.Failed(Feature.GuestRequests, "A guest's deposit into nearby storage failed", error); }
    }

    private static void SendKinds(Batch to)
    {
        to.Sent = true;
        // Asked first: the host searches for storage once and uses the result for the kinds that follow.
        if (Channel.Send(Channel.AnyStorage, 0, to.Planet, to, null))
            to.Waiting++;
        int kinds = 0;
        foreach (var kind in to.Kinds)
        {
            if (Channel.Send(Channel.DepositKind, kind.Hash, to.Planet, to, kind))
            {
                to.Waiting++;
                kinds++;
            }
        }
        Plugin.Detail($"Asked the host to store {kinds} kind(s) of item.");
    }

    // The key with a container window open: only that storage, and only if it is a storage building.
    internal static void IntoOpen(PlayerMainController player, WindowsHandler windows)
    {
        try
        {
            if (!Channel.Ready())
                return;
            if (batch != null)
            {
                Plugin.Detail("Key ignored: the last deposit is still waiting for the host.");
                return;
            }
            var backpack = player.GetPlayerBackpack()?.GetInventory();
            var storage = Deposit.OpenInventory(windows);
            if (backpack == null || storage == null || storage.GetId() == backpack.GetId())
            {
                Plugin.Detail($"Deposit into the open window unavailable (backpack={backpack != null}, its inventory={storage != null}).");
                return;
            }
            var building = Deposit.BuildingOf(storage);
            if (!Rules.IsStorage(building))
            {
                log.LogInfo($"Nothing stored: the open window belongs to {building?.GetId() ?? "something that is not a known building"}, " +
                    "which is not a storage building.");
                return;
            }
            var kinds = Deposit.Collect(backpack);
            if (kinds.Count == 0)
            {
                log.LogInfo("Nothing stored: the backpack holds nothing to deposit.");
                return;
            }
            var target = Deposit.Describe(storage, 0f);
            var next = new Batch { Backpack = backpack, Kinds = kinds, Open = true, Sent = true, Started = Environment.TickCount64 };
            // What this guest sees of the storage is as old as the host's last update, so whether an
            // item fits is left to the host: everything that matches is asked for unless the storage
            // was already full.
            bool full = storage.IsFull();
            // An empty storage may be one the host still remembers a kind for, which only the host
            // knows. So for an empty one the host is asked about each kind, unless it is known not
            // to answer. A host without the mod answers no to each.
            bool askHost = target.Before == 0 && host != Host.No;
            foreach (var kind in kinds)
            {
                if (askHost)
                {
                    if (Channel.Send(Channel.DepositInto, kind.Hash, storage.GetId(), next, kind))
                        next.Waiting++;
                    continue;
                }
                if (!target.Kinds.Contains(kind.Hash))
                    continue;
                kind.HadTarget = true;
                if (!full && Channel.GameTransferAll(backpack, storage, next, kind))
                    next.Waiting++;
            }
            Plugin.Detail($"Open storage: {building.GetId()} inventory {storage.GetId()}, {target.Before}/{storage.GetSize()} slots used; " +
                (askHost ? $"empty, so asked the host about {next.Waiting} kind(s)." : $"asked the game to move {next.Waiting} kind(s)."));
            batch = next;
        }
        catch (Exception error) { Features.Failed(Feature.GuestRequests, "A guest's deposit into the opened storage failed", error); }
    }

    // Every frame while something is outstanding.
    internal static void Tick()
    {
        try
        {
            if (Channel.HasAnswers)
            {
                foreach (var answer in Channel.TakeAnswers())
                    Answered(answer);
            }
            var current = batch;
            if (current == null)
                return;
            long now = Environment.TickCount64;
            if (!current.Sent)
            {
                if (host == Host.Serves)
                    SendKinds(current);
                else if (host == Host.No)
                    batch = null;
                else if (now - current.Started > GiveUpMilliseconds)
                    GiveUp(current);
            }
            else if (current.Waiting > 0)
            {
                if (now - current.Started > GiveUpMilliseconds)
                    GiveUp(current);
            }
            else if (current.Due < 0)
                current.Due = now + SettleMilliseconds;
            else if (now >= current.Due)
            {
                batch = null;
                string theKinds = $"of the {current.Kinds.Count} kind(s) of item in the backpack";
                Deposit.Report(current.Backpack, current.Kinds, current.Open || current.AnyStorage,
                    current.Open ? "the open storage" : "storage near you, through the host",
                    current.Open ? $"the open storage holds none {theKinds}"
                        : current.AnyStorage ? $"no storage in the host's range of you holds any {theKinds}"
                        : "there is no storage in the host's range of you");
            }
        }
        catch (Exception error)
        {
            batch = null;
            Features.Failed(Feature.GuestRequests, "A guest's deposit could not be finished", error);
        }
    }

    private static void GiveUp(Batch stale)
    {
        batch = null;
        log.LogWarning($"The host has not answered a deposit for {GiveUpMilliseconds / 1000} seconds ({stale.Waiting} answer(s) missing). " +
            "Nothing is shown for it; the backpack shows what was stored.");
    }

    private static void Answered(Channel.Request answer)
    {
        if (answer.Opcode == Channel.Hello)
        {
            host = answer.Result ? Host.Serves : Host.No;
            if (answer.Result)
                Plugin.Detail("The host serves deposits into nearby storage.");
            else
                log.LogInfo("The host does not have this mod, or has another version of it: as a guest the key only deposits into a storage you have opened.");
            return;
        }
        // An answer to a deposit that was given up on, or to one of an earlier session.
        if (batch == null || !ReferenceEquals(answer.Batch, batch))
            return;
        if ((answer.Opcode == Channel.DepositKind || answer.Opcode == Channel.DepositInto) && answer.Kind != null)
            answer.Kind.HadTarget = answer.Result;
        else if (answer.Opcode == Channel.AnyStorage)
            batch.AnyStorage = answer.Result;
        Plugin.Detail($"Answer for {answer.Kind?.Id ?? (answer.Opcode == Channel.AnyStorage ? "storage in range" : "a request")}: {answer.Result}.");
        batch.Waiting--;
    }
}
