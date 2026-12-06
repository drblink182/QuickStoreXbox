using System;
using BepInEx.Logging;

namespace QuickStoreXbox;

// Counts failures that changed nothing, such as a check or a display that threw.
//
// Failures within the same second count once. A count that has not reached the limit is forgotten
// after five minutes, so rare unrelated errors in a long session do not add up to a switch-off.
internal sealed class StrikeCount
{
    internal const int Limit = 3;
    private const long SpacingMilliseconds = 1000;
    private const long WindowMilliseconds = 5 * 60 * 1000;
    private int count;
    private long first, last;

    internal int Count => count;

    // Records a failure at the given time. Counted is false when it fell in the same second as the last
    // one. True is returned when the limit is reached.
    internal bool Add(long now, out bool counted)
    {
        counted = false;
        if (count > 0 && now - last < SpacingMilliseconds)
            return false;
        if (count > 0 && now - first > WindowMilliseconds)
            count = 0;
        if (count == 0)
            first = now;
        last = now;
        count++;
        counted = true;
        return count >= Limit;
    }

    internal bool Add(out bool counted) => Add(Environment.TickCount64, out counted);
}

// Whether each part of the mod (see Feature in PartMap.cs) is still running. A part that fails is
// switched off until the game is restarted and the ordinary game takes over there; the other parts
// keep running.
// No game type is used here.
internal static class Features
{
    private static readonly int count = Enum.GetValues(typeof(Feature)).Length;
    private static readonly bool[] off = new bool[count];
    private static readonly StrikeCount[] failures = NewCounts();
    private static ManualLogSource log;

    private static StrikeCount[] NewCounts()
    {
        var counts = new StrikeCount[count];
        for (int index = 0; index < count; index++)
            counts[index] = new StrikeCount();
        return counts;
    }

    internal static void Initialize(ManualLogSource logger) => log = logger;

    internal static bool On(Feature feature) => !off[(int)feature];

    internal static string Name(Feature feature) => feature switch
    {
        Feature.KeyPress => "Reading the deposit key",
        Feature.OpenStorage => "Depositing into the opened storage",
        Feature.NearbyStorage => "Depositing into nearby storage",
        Feature.Notices => "On-screen notices",
        Feature.GuestRequests => "A guest's deposits",
        Feature.ServingGuests => "The host's storing for guests",
        Feature.EmptiedStorage => "Remembering storage emptied by crafting",
        _ => feature.ToString(),
    };

    // For anything that must not be tried again.
    internal static void SwitchOff(Feature feature, string reason)
    {
        if (off[(int)feature])
            return;
        off[(int)feature] = true;
        log?.LogWarning($"{Name(feature)} is off until the game is restarted; the ordinary game applies there. " +
            $"The rest of the mod keeps running. Reason: {reason}");
    }

    // For a failure that changed nothing. The part is switched off at the third one that counts.
    internal static void Failed(Feature feature, string what, Exception error)
    {
        if (off[(int)feature])
            return;
        var strikes = failures[(int)feature];
        bool limit = strikes.Add(out bool counted);
        if (!counted)
            return;
        log?.LogWarning($"{what}: {error.GetType().Name}: {error.Message} (failure {strikes.Count} of {StrikeCount.Limit} for this part)");
        if (limit)
            SwitchOff(feature, $"{what.ToLowerInvariant()}, {StrikeCount.Limit} times within five minutes");
    }
}
