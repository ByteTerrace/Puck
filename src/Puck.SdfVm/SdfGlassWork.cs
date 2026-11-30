using Puck.Abstractions.Counting;

namespace Puck.SdfVm;

/// <summary>
/// The glass pools' work, process-wide (<see cref="SdfGlassPool"/>): over the same renders, <c>bound</c> and
/// <c>capacity</c> against <c>decisions</c> are the mean tiles the views' glass could write in and the mean slots their
/// pools were fitted to, and <c>grows</c> and <c>shrinks</c> count the pools' rebuilds. Counts of work, never compared with
/// a wall clock. The slots a frame's pool holds, those it claimed and the tiles it found none for (which show no glass that
/// frame) are the glass tiles pass's detail rows (<c>world.counters gpu pass sdf.world$glass-tiles</c>).
/// </summary>
public static class SdfGlassWork {
    /// <summary>Counts the prepared renders whose glass bound was decided.</summary>
    public static readonly WorkKind Decisions = new(name: "sdf.glass.decisions", unit: "renders", workClass: WorkClass.Pacing);
    /// <summary>Counts the tiles each decided render's glass could write in, summed.</summary>
    public static readonly WorkKind Bound = new(name: "sdf.glass.bound", unit: "tiles", workClass: WorkClass.Pacing);
    /// <summary>Counts the slots each decided render's pool was fitted to, summed.</summary>
    public static readonly WorkKind Capacity = new(name: "sdf.glass.capacity", unit: "slots", workClass: WorkClass.Pacing);
    /// <summary>Counts the pools grown to hold a rising bound.</summary>
    public static readonly WorkKind Grows = new(name: "sdf.glass.grows", unit: "pools", workClass: WorkClass.Pacing);
    /// <summary>Counts the pools shrunk to a bound that stood low.</summary>
    public static readonly WorkKind Shrinks = new(name: "sdf.glass.shrinks", unit: "pools", workClass: WorkClass.Pacing);
    /// <summary>Gets the process's glass pool counts.</summary>
    public static WorkCounterSet ProcessWork { get; } = new(name: "sdf.glass", kinds: [Decisions, Bound, Capacity, Grows, Shrinks]);
}
