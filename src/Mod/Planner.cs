using System.Reflection;
using KSA;

namespace KSAMultiplayer;

// ##################################################################################################
// ##                                                                                              ##
// ##   TEMPORARY: A WORKAROUND FOR A BUG IN KSA ITSELF. DELETE THIS FILE WHEN KSA FIXES IT.        ##
// ##                                                                                              ##
// ##   Reported to RocketWerkz on 2026-11-28 against KSA 2026.11.25.5949, where unmodded KSA       ##
// ##   crashes every time on these steps from a fresh default game:                               ##
// ##                                                                                              ##
// ##       terminal (\):  duplicate Rocket Copy                                                   ##
// ##                      control Copy                                                            ##
// ##       F4             (Transfer Planner open, SOURCE = Copy)                                  ##
// ##       terminal (\):  destroy Rocket                                                          ##
// ##                                                                                              ##
// ##   -> ArgumentOutOfRangeException in CelestialSystem.GetIndex from                            ##
// ##      TransferPlanner.DrawPlanWindow.                                                         ##
// ##                                                                                              ##
// ##   On every KSA upgrade, run those steps in an UNMODDED game. If it no longer crashes, and     ##
// ##   TransferObject holds the body rather than LookupIndex, and the porkchop workers no longer   ##
// ##   walk a body's live Children list, remove ALL of:                                           ##
// ##                                                                                              ##
// ##     - this file (src/Mod/Planner.cs)                                                         ##
// ##     - Hooks.cs: the CelestialSystem.Deregister / Rename / DestroyAllVehicles patches, and    ##
// ##       the "TEMPORARY: KSA transfer planner workaround" section (BeforeDeregister,            ##
// ##       BeforeRename, BeforeDestroyAll, AfterLookupChanged) and their PinTheSignatures lines   ##
// ##     - World.cs: the Planner.StopCalculating call in Build, and the Planner.BeforeMoving      ##
// ##       calls before every Teleport, TeleportToLocation and SetFlightPlan                      ##
// ##     - docs/DESIGN.md: "The transfer planner, kept on its craft"                              ##
// ##                                                                                              ##
// ##   grep -rn "TEMPORARY: KSA transfer planner" finds every one of them.                        ##
// ##                                                                                              ##
// ##################################################################################################

/// <summary>
/// Keeps KSA's transfer planner pointing at the craft it was pointed at while craft come and go.
///
/// <para>The planner holds its source and destination as <see cref="TransferObject"/>s, which are a
/// slot in the system's lookup and not the craft. KSA takes a craft out of that lookup by moving the
/// last one into its slot, so every craft taken away leaves a planner holding the last slot looking
/// past the end (an <see cref="ArgumentOutOfRangeException"/> on the next frame), and one holding the
/// slot of the craft taken away looking at whichever craft moved in, or at a body where it needs a
/// craft (a <see cref="NullReferenceException"/>). Both throw out of the UI draw and end the game. A
/// game alone rarely takes craft away with the planner open; in a server every sweep, every craft
/// another player removes and every craft their game says is gone does.</para>
///
/// <para>Its porkchop is worked out on the thread pool, and walks the children of every body the
/// trajectory passes. A craft added to or taken from those lists meanwhile is a "collection was
/// modified" on a pool thread, which ends the process. So a calculation under way is stopped, and
/// waited for, before this game changes them.</para>
/// </summary>
internal static class Planner
{
    private const BindingFlags Static = BindingFlags.NonPublic | BindingFlags.Static;

    private static readonly FieldInfo? SourceField = typeof(TransferPlanner).GetField("_sourceBody", Static);
    private static readonly FieldInfo? DestinationField = typeof(TransferPlanner).GetField("_destinationBody", Static);
    private static readonly FieldInfo? CalculatingField = typeof(TransferPlanner).GetField("_transferBeingCalculated", Static);
    private static readonly FieldInfo? CancelField = typeof(TransferPlanner).GetField("cts", Static);
    private static readonly FieldInfo? WorkerField = typeof(TransferPlanner).GetField("_transferWorker", Static);

    // Long enough for a worker to reach its next check of the token, which it makes every cell;
    // short enough that a worker stuck in one is a hitch and not a hang.
    private static readonly TimeSpan WorkersStop = TimeSpan.FromMilliseconds(500);

    private static bool _missing;

    public static bool Present
    {
        get
        {
            if (SourceField is not null && DestinationField is not null && CalculatingField is not null
                && CancelField is not null && WorkerField is not null) return true;
            if (!_missing) Log.Warn("KSA's transfer planner no longer keeps its craft where this mod looks: a craft taken away with the planner open can still end the game");
            _missing = true;
            return false;
        }
    }

    /// <summary>Whether a porkchop is being worked out.</summary>
    public static bool Calculating => Present && CalculatingField!.GetValue(null) is true;

    /// <summary>What the planner is pointed at, as the objects themselves, before the lookup changes.</summary>
    public static (Astronomical? Source, Astronomical? Destination) Held()
    {
        if (!Present) return (null, null);
        return (Body(SourceField!), Body(DestinationField!));
    }

    /// <summary>
    /// After the lookup changed: the planner pointed again at what it held, at its new slot, and what
    /// was taken away let go, so the planner picks again as it does when opened.
    /// </summary>
    public static void Repoint((Astronomical? Source, Astronomical? Destination) held, Astronomical? gone)
    {
        if (!Present) return;
        bool lost = Repoint(SourceField!, held.Source, gone) | Repoint(DestinationField!, held.Destination, gone);
        if (lost) TransferPlanner.ForgetSystem();
    }

    /// <summary>Every craft is about to go: nothing the planner holds will be left to point at.</summary>
    public static void LetGo(string why)
    {
        if (!Present) return;
        StopCalculating(why);
        TransferPlanner.ForgetSystem();
    }

    /// <summary>
    /// Stops a porkchop under way before this game moves a craft round another body: KSA's own
    /// <c>SetFlightPlan</c>, and so <c>Teleport</c>, take it out of one body's children and put it
    /// in the other's there and then. Main thread.
    /// </summary>
    public static void BeforeMoving(Vehicle v, IParentBody to)
    {
        if (!ReferenceEquals(v.Parent, to)) StopCalculating($"{v.Id} is going round {(to as Astronomical)?.Id ?? "another body"} now");
    }

    /// <summary>Stops a porkchop under way, before a body's list of children changes beneath it. Main thread.</summary>
    public static void StopCalculating(string why)
    {
        if (!Present || CalculatingField!.GetValue(null) is not true) return;
        if (CancelField!.GetValue(null) is not CancellationTokenSource cts || cts.IsCancellationRequested) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { return; }
        if (WorkerField!.GetValue(null) is TransferTask task)
        {
            // One at a time: WaitAll refuses more than one handle on an STA thread, and more than 64 anywhere.
            DateTime until = DateTime.UtcNow + WorkersStop;
            bool stopped = true;
            foreach (WaitHandle? done in task.DoneEvents)
            {
                if (done is null) continue;
                TimeSpan left = until - DateTime.UtcNow;
                if (left < TimeSpan.Zero || !done.WaitOne(left)) { stopped = false; break; }
            }
            if (!stopped) Log.Warn($"the transfer planner's workers did not stop in {WorkersStop.TotalMilliseconds} ms for {why}");
        }
        Sync.Noted($"stopped the transfer planner's calculation: {why}, which it cannot be worked out through; calculate it again");
    }

    private static Astronomical? Body(FieldInfo field)
    {
        try { return field.GetValue(null) is TransferObject o ? o.Body : null; }
        // Already looking past the end: nothing to hold, and the planner is let go below.
        catch (ArgumentOutOfRangeException) { return null; }
    }

    // Whether the field had to be let go: it held what was taken away, or it already pointed nowhere it can be put back to.
    private static bool Repoint(FieldInfo field, Astronomical? held, Astronomical? gone)
    {
        if (held is null)
        {
            if (field.GetValue(null) is not TransferObject o || StillGood(o)) return false;
            field.SetValue(null, new TransferObject(-1));
            return true;
        }
        if (ReferenceEquals(held, gone) || KSA.Universe.CurrentSystem is not { } system || !ReferenceEquals(system.All.Get(held.Id), held))
        {
            field.SetValue(null, new TransferObject(-1));
            return true;
        }
        field.SetValue(null, new TransferObject(held));
        return false;
    }

    private static bool StillGood(TransferObject o)
    {
        try
        {
            _ = o.Body;
            return true;
        }
        catch (ArgumentOutOfRangeException) { return false; }
    }
}
