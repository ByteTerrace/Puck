using Puck.Abstractions.Counting;

namespace Puck.SdfVm;

/// <summary>
/// The glass pools' work, process-wide (<see cref="SdfGlassPool"/>): over the same renders, <c>bound</c> and
/// <c>capacity</c> against <c>decisions</c> are the mean tiles the views' glass could write in and the mean slots their
/// pools were fitted to; <c>grows</c> and <c>shrinks</c> count the pools' rebuilds, and <c>holds</c> the frames a view held
/// its last image because its installed pool could not hold the frame's glass. Counts of work, never compared with a wall
/// clock. The slots a frame claimed and the tiles it found none for are the glass tiles pass's detail rows
/// (<c>world.counters gpu pass sdf.world$glass-tiles</c>).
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
    /// <summary>Counts the decisions whose frame a view held because its installed pool could not hold the bound.</summary>
    public static readonly WorkKind Holds = new(name: "sdf.glass.holds", unit: "frames", workClass: WorkClass.Pacing);
    /// <summary>Gets the process's glass pool counts.</summary>
    public static WorkCounterSet ProcessWork { get; } = new(name: "sdf.glass", kinds: [Decisions, Bound, Capacity, Grows, Shrinks, Holds]);
}
