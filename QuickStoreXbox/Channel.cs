using System;
using System.Collections.Generic;
using BepInEx.Logging;
using HarmonyLib;
using SpaceCraft;
using Unity.Netcode;

namespace QuickStoreXbox;

// How a guest asks the host for something, and how it learns that the host has answered.
//
// A guest cannot see storage it has not opened, so for a deposit into nearby storage the host has to
// search and move. The request rides on a message the game already has: TransferItemServerRpc, whose
// first number is an inventory ID. A negative number that carries this mod's marker, a version and
// an opcode is no inventory; the host's hook takes it, does the work and answers with the game's own
// one-bool reply. A host without the mod finds no such inventory and answers false by itself.
//
// Every reply takes one entry off the game's reply queue on the guest, in the order the requests were
// sent. So the guest adds one empty entry per request and counts replies to know which one is its own.
// The game's own transfers answer through the same queue and are counted the same way.
//
// Nothing is done inside the game's reply call: the answer is only noted, and GuestDeposit acts on it
// in the next frame.
internal static class Channel
{
    // Distinct from any inventory ID and from other users of the same message.
    private const int Marker = 0x51530000;
    private const int MarkerMask = 0x7FFF0000;
    // Raise whenever an opcode is added or changes meaning. Different versions refuse each other.
    internal const int Version = 3;

    // Not sent by this channel: one of the game's own transfers whose reply is waited for.
    internal const int GameTransfer = 0;
    // True when the host serves this version.
    internal const int Hello = 1;
    // a = the kind's hash, b = the hash of the planet the guest is on. The host stores every free item
    // of that kind from the guest's backpack. True when storage in range of the guest holds that kind.
    internal const int DepositKind = 2;
    // b = the hash of the planet the guest is on. True when any storage building is in range of the guest.
    internal const int AnyStorage = 3;
    // a = the kind's hash, b = the ID of the storage inventory the guest has open and sees as empty.
    // The host stores that kind there if the storage counts as holding it. True when it does.
    internal const int DepositInto = 4;

    internal sealed class Request
    {
        internal int Opcode;
        internal object Batch;
        internal Deposit.Kind Kind;
        // Replies still to come before this request's own.
        internal int Ahead;
        internal bool Result;
    }

    private static ManualLogSource log;
    private static readonly List<Request> pending = new();
    private static readonly List<Request> answered = new();
    private static readonly HashSet<(ulong, int)> otherVersions = new();
    private static IntPtr session, sessionHandler;
    private static ulong sessionClient;
    private static bool serveGuests = true;

    internal static void Install(Harmony harmony, bool serve, ManualLogSource logger)
    {
        log = logger;
        serveGuests = serve;
        var handler = typeof(InventoriesHandler);
        // A second way to notice a new session, besides the comparison in Ready.
        try { harmony.Patch(Target(handler, nameof(InventoriesHandler.OnNetworkSpawn)), postfix: Hook(nameof(SessionStarted))); }
        catch (Exception error) { logger.LogWarning($"Session start is not hooked; new sessions are noticed by comparison only: {error.Message}"); }
        harmony.Patch(Target(handler, nameof(InventoriesHandler.TransferItemServerRpc),
            typeof(int), typeof(int), typeof(int), typeof(RpcParams)), prefix: Hook(nameof(HostReceive)));
        harmony.Patch(Target(handler, nameof(InventoriesHandler.AddOrRemoveItemClientRpc), typeof(bool), typeof(ClientRpcParams)),
            prefix: Hook(nameof(ReplyBefore)));
    }

    private static System.Reflection.MethodInfo Target(Type type, string name, params Type[] parameters) =>
        AccessTools.DeclaredMethod(type, name, parameters) ?? throw new MissingMethodException(type.FullName, name);

    private static HarmonyMethod Hook(string name) => new(AccessTools.DeclaredMethod(typeof(Channel), name));

    private static int Encode(int opcode) => -(Marker | (Version << 8) | opcode);
    private static bool IsRequest(int from) => from < 0 && (-from & MarkerMask) == Marker;

    private static bool IsRemoteClient(NetworkManager network) =>
        network != null && network.IsListening && network.IsClient && !network.IsServer && !network.ShutdownInProgress;

    // ---------------------------------------------------------------- guest

    // True on a guest whose current session is known. A new session forgets everything from the last one.
    internal static bool Ready()
    {
        var network = NetworkManager.Singleton;
        if (!Features.On(Feature.GuestRequests) || !IsRemoteClient(network))
            return false;
        // A session is one inventory handler: the game makes a new one, with a new reply queue, each
        // time a world is joined.
        var handler = InventoriesHandler.Instance;
        var handlerPointer = handler == null ? IntPtr.Zero : handler.Pointer;
        if (network.Pointer != session || network.LocalClientId != sessionClient || handlerPointer != sessionHandler)
        {
            session = network.Pointer;
            sessionClient = network.LocalClientId;
            sessionHandler = handlerPointer;
            Forget();
        }
        return handler != null;
    }

    private static void Forget()
    {
        if (pending.Count > 0)
            log?.LogInfo($"Forgot {pending.Count} request(s) left over from an earlier session.");
        pending.Clear();
        answered.Clear();
        GuestDeposit.Reset();
    }

    // The game has made the inventory handler of a new session. Nothing sent before can be answered.
    private static void SessionStarted()
    {
        try
        {
            Forget();
            session = IntPtr.Zero;
            sessionHandler = IntPtr.Zero;
            otherVersions.Clear();
        }
        catch (Exception error) { log?.LogWarning($"Guest state could not be reset for a new session: {error.Message}"); }
    }

    // Sends one request of this mod to the host. False when it could not be sent.
    internal static bool Send(int opcode, int a, int b, object batch, Deposit.Kind kind)
    {
        var handler = InventoriesHandler.Instance;
        var queue = handler?._callbackAddOrRemoveQueue;
        if (queue == null)
            return false;
        int ahead = queue.Count;
        // While the handler is executing a received message its stage is Execute, and a message called
        // then runs its receiving body here instead of being sent.
        var stage = handler.__rpc_exec_stage;
        handler.__rpc_exec_stage = NetworkBehaviour.__RpcExecStage.Send;
        try
        {
            // The parameters object must be a real instance: the generated wrapper boxes it.
            handler.TransferItemServerRpc(Encode(opcode), a, b, new RpcParams());
        }
        finally { handler.__rpc_exec_stage = stage; }
        // Every reply takes one entry off this queue, so each request needs exactly one. It is added
        // only after the send returned; the reply cannot arrive before this method ends.
        queue.Enqueue(null);
        pending.Add(new Request { Opcode = opcode, Batch = batch, Kind = kind, Ahead = ahead });
        return true;
    }

    // Asks the game to move every item of one kind between two inventories this guest knows, and
    // waits for the reply like for a request of its own. The game adds the queue entry itself.
    internal static bool GameTransferAll(Inventory from, Inventory to, object batch, Deposit.Kind kind)
    {
        var handler = InventoriesHandler.Instance;
        var queue = handler?._callbackAddOrRemoveQueue;
        if (queue == null)
            return false;
        int ahead = queue.Count;
        handler.TransferAllSameGroup(from, to, kind.Group);
        if (queue.Count != ahead + 1)
        {
            // The game did not send it (it sends nothing when it finds something missing).
            Plugin.Detail($"The game did not send the transfer of {kind.Id} (reply queue {ahead} -> {queue.Count}).");
            return false;
        }
        pending.Add(new Request { Opcode = GameTransfer, Batch = batch, Kind = kind, Ahead = ahead });
        return true;
    }

    internal static bool HasAnswers => answered.Count > 0;

    internal static List<Request> TakeAnswers()
    {
        var taken = new List<Request>(answered);
        answered.Clear();
        return taken;
    }

    // Replies arrive in request order. Each executed reply removes the front entry of the game's queue,
    // so the request with nothing ahead of it is the one being answered.
    private static void ReplyBefore(InventoriesHandler __instance, bool __0)
    {
        try
        {
            if (pending.Count == 0 || __instance.__rpc_exec_stage != NetworkBehaviour.__RpcExecStage.Execute ||
                !IsRemoteClient(NetworkManager.Singleton))
                return;
            // Requests remembered for another session's handler can never be answered through this one.
            if (__instance.Pointer != sessionHandler)
            {
                Forget();
                return;
            }
            Request mine = null;
            foreach (var request in pending)
            {
                if (request.Ahead > 0)
                    request.Ahead--;
                else if (mine == null)
                    mine = request;
            }
            if (mine == null)
                return;
            // The entry the game is about to take must be the empty one that belongs to this request.
            // Anything else means the queue and the requests remembered here have come apart, and every
            // later answer would be read as the answer to something else.
            var queue = __instance._callbackAddOrRemoveQueue;
            if (queue == null || queue.Count == 0 || queue.Peek() != null)
            {
                pending.Clear();
                answered.Clear();
                GuestDeposit.Reset();
                Features.SwitchOff(Feature.GuestRequests, "the host's replies no longer line up with the requests sent");
                return;
            }
            pending.Remove(mine);
            mine.Result = __0;
            answered.Add(mine);
        }
        catch (Exception error) { Features.Failed(Feature.GuestRequests, "A reply from the host could not be read", error); }
    }

    // ----------------------------------------------------------------- host

    // Answers a marked request and keeps it away from the game's own transfer handler.
    private static bool HostReceive(InventoriesHandler __instance, int __0, int __1, int __2, RpcParams __3)
    {
        if (!IsRequest(__0))
            return true;
        int version, opcode;
        ulong sender;
        try
        {
            var network = NetworkManager.Singleton;
            // With the host's part off, the game's own handler answers false, as a host without the mod would.
            if (!serveGuests || !Features.On(Feature.ServingGuests) || network == null || !network.IsServer ||
                __instance.__rpc_exec_stage != NetworkBehaviour.__RpcExecStage.Execute)
                return true;
            int code = -__0;
            version = (code >> 8) & 0xFF;
            opcode = code & 0xFF;
            sender = __3.Receive.SenderClientId;
        }
        catch (Exception error)
        {
            // Nothing was sent and the stage is untouched. The game finds no inventory for the marker
            // and replies false once.
            log.LogWarning($"A guest's request could not be read: {error.Message}");
            return true;
        }

        // The game clears the execute stage before it does its work. Without this, every message sent
        // while serving the request (the moves, the reply) would run its receiving body on the host
        // instead of being sent. From here the request counts as answered: falling back to the game's
        // handler could reply twice.
        __instance.__rpc_exec_stage = NetworkBehaviour.__RpcExecStage.Send;
        bool result = false;
        try { result = Serve(version, opcode, sender, __1, __2); }
        catch (Exception error) { Features.Failed(Feature.ServingGuests, "A guest's request could not be served", error); }
        try
        {
            __instance.__rpc_exec_stage = NetworkBehaviour.__RpcExecStage.Send;
            __instance.AddOrRemoveItemClientRpc(result, NetworkUtils.GetSenderClientParams(__3));
        }
        catch (Exception error)
        {
            // The guest keeps waiting for this reply and its later answers would be misread.
            Features.SwitchOff(Feature.ServingGuests, $"a reply to a guest could not be sent ({error.GetType().Name}: {error.Message})");
        }
        return false;
    }

    private static bool Serve(int version, int opcode, ulong sender, int a, int b)
    {
        if (version != Version)
        {
            if (otherVersions.Add((sender, version)))
                log.LogWarning($"Player {sender} runs another version of this mod (its requests are version {version}, this game answers version {Version}). " +
                    "Its requests are refused; an opened storage still works for it.");
            return false;
        }
        switch (opcode)
        {
            case Hello:
                Plugin.Detail($"Player {sender} asked whether this host serves deposits: yes.");
                return true;
            case DepositInto:
                return Features.On(Feature.OpenStorage) && Deposit.ServeKindInto(sender, a, b);
            case AnyStorage:
                return Features.On(Feature.NearbyStorage) && Deposit.ServeAnyStorage(sender, b);
            case DepositKind:
                return Features.On(Feature.NearbyStorage) && Deposit.ServeKind(sender, a, b);
            default:
                return false;
        }
    }
}
