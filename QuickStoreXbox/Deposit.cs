using System;
using System.Collections.Generic;
using System.Text;
using BepInEx.Logging;
using SpaceCraft;

namespace QuickStoreXbox;

// Moves items from the backpack into storage that already holds the same kind of item.
//
// The moving itself is the game's own: InventoriesHandler.TransferAllSameGroup, which is what a
// Ctrl+click on an item runs. It moves every item of one kind that fits, leaves locked items and
// items the storage does not accept, and tells every player. The mod only decides which kinds go to
// which storage, and counts the backpack before and after to know what happened.
//
// This file is the host's side, which is also all of it when playing alone: the host can see every
// storage building. What a guest does instead is in GuestDeposit.
internal static class Deposit
{
    internal sealed class Kind
    {
        internal Group Group;
        internal int Hash;
        internal string Id;
        // Items of this kind in the backpack that are free to move, before the deposit.
        internal int Before;
        // Some storage that was looked at holds this kind.
        internal bool HadTarget;
    }

    internal sealed class Target
    {
        internal Inventory Inventory;
        internal float DistanceSquared;
        internal int Before;
        internal readonly HashSet<int> Kinds = new();
    }

    private sealed class Run
    {
        internal Inventory Backpack;
        internal List<Kind> Kinds;
        internal List<Target> Targets;
        internal bool Open;
        internal int Frame;
        internal int MovedAtOnce;
    }

    private static ManualLogSource log;
    private static Run pending;
    private static bool timingNoted;

    internal static void Initialize(ManualLogSource logger) => log = logger;

    internal static bool HasPending => pending != null;

    // The key with no window, or the backpack, open.
    internal static void Nearby(PlayerMainController player)
    {
        try
        {
            var backpack = player.GetPlayerBackpack()?.GetInventory();
            var handler = InventoriesHandler.Instance;
            var planet = Managers.GetManager<PlanetLoader>()?.GetCurrentPlanetData();
            if (backpack == null || handler == null || planet == null)
            {
                Plugin.Detail($"Nearby deposit unavailable (backpack={backpack != null}, inventory manager={handler != null}, planet={planet != null}).");
                return;
            }
            var kinds = Collect(backpack);
            if (kinds.Count == 0)
            {
                log.LogInfo("Nothing stored: the backpack holds nothing to deposit.");
                return;
            }
            var targets = FindTargets(player.transform.position, planet.GetPlanetHash(), backpack.GetId(), handler, out string problem);
            if (targets == null)
            {
                log.LogWarning($"Nothing stored: nearby storage could not be searched ({problem}).");
                return;
            }
            Begin(handler, backpack, kinds, targets, false);
        }
        catch (Exception error) { Features.Failed(Feature.NearbyStorage, "A deposit into nearby storage failed", error); }
    }

    // The key with a container window open: only that storage, and only if it is a storage building.
    internal static void IntoOpen(PlayerMainController player, WindowsHandler windows)
    {
        try
        {
            var backpack = player.GetPlayerBackpack()?.GetInventory();
            var handler = InventoriesHandler.Instance;
            var storage = OpenInventory(windows);
            if (backpack == null || handler == null || storage == null || storage.GetId() == backpack.GetId())
            {
                Plugin.Detail($"Deposit into the open window unavailable (backpack={backpack != null}, inventory manager={handler != null}, " +
                    $"its inventory={storage != null}).");
                return;
            }
            var building = BuildingOf(storage);
            if (!Rules.IsStorage(building))
            {
                log.LogInfo($"Nothing stored: the open window belongs to {building?.GetId() ?? "something that is not a known building"}, " +
                    "which is not a storage building.");
                return;
            }
            var kinds = Collect(backpack);
            if (kinds.Count == 0)
            {
                log.LogInfo("Nothing stored: the backpack holds nothing to deposit.");
                return;
            }
            var targets = new List<Target> { Describe(storage, 0f) };
            Plugin.Detail($"Open storage: {building.GetId()} inventory {storage.GetId()}, {targets[0].Before}/{storage.GetSize()} slots used.");
            Begin(handler, backpack, kinds, targets, true);
        }
        catch (Exception error) { Features.Failed(Feature.OpenStorage, "A deposit into the opened storage failed", error); }
    }

    // The inventory on the right of the open container window.
    internal static Inventory OpenInventory(WindowsHandler windows) =>
        windows.GetWindowViaUiId(DataConfig.UiType.Container)?.TryCast<UiWindowContainer>()?._inventoryRight;

    // Which kind of building an opened inventory belongs to. The host can look it up; a guest knows it
    // only from the moment the window was opened.
    internal static Group BuildingOf(Inventory storage) =>
        Managers.GetManager<WorldObjectsHandler>()?.GetWorldObjectForInventory(storage)?.GetGroup() ?? Opened.BuildingOf(storage);

    // The kinds of item in the backpack that may be deposited, in backpack order, with how many of each.
    internal static List<Kind> Collect(Inventory backpack)
    {
        var kinds = new List<Kind>();
        var byHash = new Dictionary<int, Kind>();
        var staying = Settings.DebugLogging ? new SortedSet<string>(StringComparer.Ordinal) : null;
        var items = backpack.GetInsideWorldObjects();
        int count = items.Count;
        for (int index = 0; index < count; index++)
        {
            var item = items[index];
            var group = item?.GetGroup();
            if (group == null || item.GetIsLockedInInventory())
                continue;
            int hash = group.stableHashCode;
            if (!byHash.TryGetValue(hash, out var kind))
            {
                if (Rules.StaysInBackpack(group))
                {
                    staying?.Add(group.GetId() ?? hash.ToString());
                    continue;
                }
                kind = new Kind { Group = group, Hash = hash, Id = group.GetId() ?? hash.ToString() };
                byHash[hash] = kind;
                kinds.Add(kind);
            }
            kind.Before++;
        }
        if (staying != null && staying.Count > 0)
            Plugin.Detail($"Staying in the backpack by the settings: {string.Join(", ", staying)}.");
        return kinds;
    }

    // How many items of each kind in an inventory are free to move.
    internal static Dictionary<int, int> Count(Inventory inventory)
    {
        var counts = new Dictionary<int, int>();
        var items = inventory.GetInsideWorldObjects();
        int count = items.Count;
        for (int index = 0; index < count; index++)
        {
            var item = items[index];
            var group = item?.GetGroup();
            if (group == null || item.GetIsLockedInInventory())
                continue;
            int hash = group.stableHashCode;
            counts.TryGetValue(hash, out int have);
            counts[hash] = have + 1;
        }
        return counts;
    }

    private static int CountOf(Inventory inventory, int hash)
    {
        Count(inventory).TryGetValue(hash, out int have);
        return have;
    }

    internal static Target Describe(Inventory storage, float distanceSquared)
    {
        var target = new Target { Inventory = storage, DistanceSquared = distanceSquared };
        var items = storage.GetInsideWorldObjects();
        target.Before = items.Count;
        for (int index = 0; index < target.Before; index++)
        {
            var group = items[index]?.GetGroup();
            if (group != null)
                target.Kinds.Add(group.stableHashCode);
        }
        // A storage that crafting from storage emptied still counts as holding the kind of its last item.
        int id = storage.GetId();
        if (target.Before > 0)
        {
            if (Features.On(Feature.EmptiedStorage))
                Remembered.Drop(id);
        }
        else if (Features.On(Feature.EmptiedStorage) && Remembered.TryGet(storage, out int remembered))
        {
            target.Kinds.Add(remembered);
            Plugin.Detail($"Empty storage {id} is remembered for {GroupsHandler.GetGroupFromHash(remembered)?.GetId() ?? remembered.ToString()}.");
        }
        return target;
    }

    // Storage buildings within the radius of a position on one planet, nearest first. Null when the
    // game cannot be asked.
    private static List<Target> FindTargets(UnityEngine.Vector3 position, int planetHash, int backpackId,
        InventoriesHandler handler, out string problem)
    {
        problem = null;
        var objects = Managers.GetManager<WorldObjectsHandler>()?.GetConstructedWorldObjects();
        float radius = Settings.Radius;
        if (objects == null || !float.IsFinite(radius))
        {
            problem = $"placed buildings={objects != null}, radius={radius}";
            return null;
        }

        double radiusSquared = (double)radius * radius;
        var targets = new List<Target>();
        var others = Settings.DebugLogging ? new SortedSet<string>(StringComparer.Ordinal) : null;
        foreach (var building in objects)
        {
            if (building == null)
                continue;
            // Cheapest tests first: most buildings have no inventory, and most storage is out of range.
            int id = building.GetLinkedInventoryId();
            if (id <= 0 || id == backpackId)
                continue;
            float distanceSquared = (building.GetPosition() - position).sqrMagnitude;
            if (!float.IsFinite(distanceSquared) || distanceSquared > radiusSquared || !building.GetIsPlaced() ||
                building.GetPlanetHash() != planetHash)
                continue;
            var group = building.GetGroup();
            if (!Rules.IsStorage(group))
            {
                others?.Add(group?.GetId() ?? "unknown");
                continue;
            }
            var inventory = handler.GetInventoryById(id);
            if (inventory != null && inventory.GetId() == id)
                targets.Add(Describe(inventory, distanceSquared));
        }
        targets.Sort((left, right) =>
        {
            int distance = left.DistanceSquared.CompareTo(right.DistanceSquared);
            return distance != 0 ? distance : left.Inventory.GetId().CompareTo(right.Inventory.GetId());
        });
        if (others != null)
            Plugin.Detail($"Within {radius} m: {targets.Count} storage building(s). Other buildings with an inventory, not used: " +
                $"{(others.Count == 0 ? "none" : string.Join(", ", others))}.");
        return targets;
    }

    // Asks the game for the moves and leaves the counting to Finish.
    private static void Begin(InventoriesHandler handler, Inventory backpack, List<Kind> kinds, List<Target> targets, bool open)
    {
        int calls = 0, movedAtOnce = 0;
        foreach (var kind in kinds)
        {
            int left = kind.Before;
            foreach (var target in targets)
            {
                if (!target.Kinds.Contains(kind.Hash))
                    continue;
                kind.HadTarget = true;
                if (left <= 0)
                    break;
                if (target.Inventory.IsFull())
                    continue;
                handler.TransferAllSameGroup(backpack, target.Inventory, kind.Group);
                calls++;
                int now = CountOf(backpack, kind.Hash);
                Plugin.Detail($"Asked: {kind.Id} x{left} into inventory {target.Inventory.GetId()} " +
                    $"({Math.Sqrt(target.DistanceSquared):F1} m); {now} left in the backpack straight afterwards.");
                movedAtOnce += left - now;
                left = now;
            }
        }
        pending = new Run
        {
            Backpack = backpack, Kinds = kinds, Targets = targets, Open = open,
            Frame = UnityEngine.Time.frameCount, MovedAtOnce = calls == 0 ? -1 : movedAtOnce,
        };
    }

    // One frame after Begin: counts what moved, writes the log line and shows the notices.
    internal static void Finish()
    {
        var run = pending;
        if (run == null || UnityEngine.Time.frameCount <= run.Frame)
            return;
        pending = null;
        try
        {
            int receivers = 0;
            foreach (var target in run.Targets)
            {
                if (target.Inventory.GetInsideWorldObjects().Count > target.Before)
                    receivers++;
            }
            string place = run.Open ? "the open storage"
                : $"{receivers} of {run.Targets.Count} storage building(s) within {Settings.Radius} m";
            string theKinds = $"of the {run.Kinds.Count} kind(s) of item in the backpack";
            string none = run.Open ? $"the open storage holds none {theKinds}"
                : run.Targets.Count == 0 ? $"there is no storage within {Settings.Radius} m"
                : $"none of the {run.Targets.Count} storage building(s) within {Settings.Radius} m holds any {theKinds}";
            int total = Report(run.Backpack, run.Kinds, run.Open || run.Targets.Count > 0, place, none);

            // Recorded once, because the mod was written without knowing it: whether the game carries
            // a move out before the call returns.
            if (!timingNoted && run.MovedAtOnce >= 0 && total > 0)
            {
                timingNoted = true;
                Plugin.Detail($"Timing of the game's move: {run.MovedAtOnce} of {total} item(s) had left the backpack when the call returned.");
            }
        }
        catch (Exception error)
        {
            Features.Failed(run.Open ? Feature.OpenStorage : Feature.NearbyStorage, "The result of a deposit could not be read", error);
        }
    }

    // Counts the backpack against what it held before, writes the one log line of a deposit and shows
    // the notices. storageFound: there was storage to look at, whatever it holds. place: where the items
    // went, for the line. none: the whole reason when nothing matched.
    // Returns how many items were stored.
    internal static int Report(Inventory backpack, List<Kind> kinds, bool storageFound, string place, string none)
    {
        var now = Count(backpack);
        var stored = new StringBuilder();
        var full = new StringBuilder();
        int total = 0, unmatched = 0;
        foreach (var kind in kinds)
        {
            now.TryGetValue(kind.Hash, out int left);
            int moved = Math.Max(0, kind.Before - left);
            if (moved > 0)
            {
                total += moved;
                stored.Append(stored.Length == 0 ? "" : ", ").Append(kind.Id).Append(" x").Append(moved);
                Notices.Stored(kind.Group, moved);
            }
            if (!kind.HadTarget)
                unmatched++;
            else if (left > 0)
                full.Append(full.Length == 0 ? "" : ", ").Append(kind.Id).Append(" x").Append(left);
        }

        if (total > 0)
            log.LogInfo($"Stored {total} item(s) in {place}: {stored}." +
                (full.Length > 0 ? $" Left in the backpack because matching storage is full: {full}." : ""));
        else if (full.Length > 0)
            log.LogInfo($"Nothing stored: matching storage is full ({full} left in the backpack).");
        else
            log.LogInfo($"Nothing stored: {none}.");
        if (unmatched > 0 && (total > 0 || full.Length > 0))
            Plugin.Detail($"{unmatched} kind(s) in the backpack matched no storage and stayed.");

        if (full.Length > 0)
            Notices.Full();
        else if (total == 0 && storageFound)
            Notices.NoMatch();
        else if (total == 0)
            Notices.NoStorage();
        return total;
    }

    // ------------------------------------------------------------ for guests

    // A guest asks for one kind of item at a time, having decided itself which kinds it wants stored.
    // The search for storage is kept for the rest of that guest's requests in the same frame.
    private static List<Target> servedTargets;
    private static ulong servedSender;
    private static int servedFrame = -1, servedPlanet, servedTotal;
    private static readonly StringBuilder servedText = new();

    // The storage near a guest, searched once for all of that guest's requests in one frame. Null
    // when the game cannot be asked.
    private static List<Target> TargetsFor(ulong sender, int planetHash, PlayerMainController player, Inventory backpack,
        InventoriesHandler handler)
    {
        int frame = UnityEngine.Time.frameCount;
        if (servedTargets == null || servedFrame != frame || servedSender != sender || servedPlanet != planetHash)
        {
            WriteServed();
            servedFrame = frame;
            servedSender = sender;
            servedPlanet = planetHash;
            servedTargets = FindTargets(player.transform.position, planetHash, backpack.GetId(), handler, out string problem);
            if (servedTargets == null)
                log.LogWarning($"Nothing stored for player {sender}: nearby storage could not be searched ({problem}).");
        }
        return servedTargets;
    }

    // True when any storage building is in range of the sending guest, whatever it holds. A guest
    // asks this to tell "no storage nearby" from "storage, but none that holds these items".
    internal static bool ServeAnyStorage(ulong sender, int planetHash)
    {
        var handler = InventoriesHandler.Instance;
        var player = Managers.GetManager<PlayersManager>()?.GetOwnedPlayerController(sender);
        var backpack = player?.GetPlayerBackpack()?.GetInventory();
        if (handler == null || backpack == null)
            return false;
        var targets = TargetsFor(sender, planetHash, player, backpack, handler);
        return targets != null && targets.Count > 0;
    }

    // Stores every free item of one kind from the sending guest's backpack in storage near that guest.
    // True when some storage in range holds that kind, whether or not there was room.
    internal static bool ServeKind(ulong sender, int kindHash, int planetHash)
    {
        var handler = InventoriesHandler.Instance;
        var player = Managers.GetManager<PlayersManager>()?.GetOwnedPlayerController(sender);
        var backpack = player?.GetPlayerBackpack()?.GetInventory();
        var kind = GroupsHandler.GetGroupFromHash(kindHash);
        if (handler == null || backpack == null || kind == null)
        {
            Plugin.Detail($"Request from player {sender} not served (inventory manager={handler != null}, its backpack={backpack != null}, kind known={kind != null}).");
            return false;
        }
        var targets = TargetsFor(sender, planetHash, player, backpack, handler);
        if (targets == null)
            return false;

        bool hadTarget = false;
        int before = CountOf(backpack, kindHash), left = before;
        foreach (var target in targets)
        {
            if (!target.Kinds.Contains(kindHash))
                continue;
            hadTarget = true;
            if (left <= 0)
                break;
            if (target.Inventory.IsFull())
                continue;
            handler.TransferAllSameGroup(backpack, target.Inventory, kind);
            left = CountOf(backpack, kindHash);
        }
        string id = kind.GetId() ?? kindHash.ToString();
        Plugin.Detail($"For player {sender}: {id} x{before}, storage in range holds it={hadTarget}, {left} left in its backpack.");
        if (before > left)
        {
            servedTotal += before - left;
            servedText.Append(servedText.Length == 0 ? "" : ", ").Append(id).Append(" x").Append(before - left);
        }
        return hadTarget;
    }

    // Stores every free item of one kind from the sending guest's backpack in one storage, which the
    // guest has open and sees as empty: it may be one this host remembers a kind for. True when the
    // storage counts as holding that kind here.
    internal static bool ServeKindInto(ulong sender, int kindHash, int inventoryId)
    {
        var handler = InventoriesHandler.Instance;
        var player = Managers.GetManager<PlayersManager>()?.GetOwnedPlayerController(sender);
        var backpack = player?.GetPlayerBackpack()?.GetInventory();
        var kind = GroupsHandler.GetGroupFromHash(kindHash);
        var storage = inventoryId > 0 ? handler?.GetInventoryById(inventoryId) : null;
        if (backpack == null || kind == null || storage == null || storage.GetId() != inventoryId || inventoryId == backpack.GetId() ||
            !Rules.IsStorage(BuildingOf(storage)))
        {
            Plugin.Detail($"Request from player {sender} for inventory {inventoryId} not served (its backpack={backpack != null}, kind known={kind != null}, a storage building={storage != null}).");
            return false;
        }
        if (!Describe(storage, 0f).Kinds.Contains(kindHash))
            return false;
        int before = CountOf(backpack, kindHash), left = before;
        if (before > 0 && !storage.IsFull())
        {
            handler.TransferAllSameGroup(backpack, storage, kind);
            left = CountOf(backpack, kindHash);
        }
        string id = kind.GetId() ?? kindHash.ToString();
        Plugin.Detail($"For player {sender}: {id} x{before} into the storage it has open ({inventoryId}), {left} left in its backpack.");
        if (before > left)
        {
            int frame = UnityEngine.Time.frameCount;
            if (servedFrame != frame || servedSender != sender)
                WriteServed();
            servedFrame = frame;
            servedSender = sender;
            servedTotal += before - left;
            servedText.Append(servedText.Length == 0 ? "" : ", ").Append(id).Append(" x").Append(before - left);
        }
        return true;
    }

    // Called every frame: once the frame in which a guest was served is over, its log line is written.
    internal static void FlushServed()
    {
        if ((servedTargets == null && servedTotal == 0) || servedFrame == UnityEngine.Time.frameCount)
            return;
        WriteServed();
    }

    // The one log line for everything stored for a guest in one frame.
    private static void WriteServed()
    {
        if (servedTotal > 0)
            log.LogInfo($"Stored {servedTotal} item(s) for player {servedSender}: {servedText}.");
        servedTargets = null;
        servedTotal = 0;
        servedText.Clear();
    }
}
