using System.Globalization;
using System.Text.Json.Nodes;

namespace Puck.Hosting;

/// <summary>
/// The CPU the rest of the machine used while a reading was taken: the machine's busy time over the window less the
/// reading's own processes' time, as CPU seconds, as a share of the machine's capacity and as cores kept busy. The one
/// judgement of whether that competition disturbs a reading (<see cref="Disturbed"/>), shared by the CLI's competition
/// recorder, which walks every process to name who competed, and the in-process readings a World stamps from
/// <see cref="ReadingHistory"/>.
/// </summary>
/// <param name="WallSeconds">The window's length, in seconds; zero for an unknown load.</param>
/// <param name="Processors">The machine's logical processors.</param>
/// <param name="OthersCpuSeconds">The CPU seconds spent outside the reading's own processes, kernel and interrupt time its
/// work causes included; NaN when unknown.</param>
/// <param name="OthersShare">That time as a share of the machine's capacity over the window, 0 to 1; NaN when unknown.</param>
/// <param name="OthersCores">That time as logical processors kept busy over the window; NaN when unknown.</param>
public readonly record struct ForeignLoad(double WallSeconds, int Processors, double OthersCpuSeconds, double OthersShare, double OthersCores) {
    /// <summary>The share of the machine's CPU capacity other processes may use before a reading is disturbed: a build or a
    /// second World keeps one or more cores busy for most of a run, which is a share of this size on an eight-thread
    /// machine, while a quiet desktop's background (the system, the compositor, a driver, a scanner) stays well under one
    /// core.</summary>
    public const double DisturbedShare = 0.08;
    /// <summary>The cores other processes may keep busy before a reading is disturbed whatever the machine's size: on a
    /// machine with many threads a build is a small share of the whole and still takes cores from the reading's workers.</summary>
    public const double DisturbedCores = 1.0;

    /// <summary>Gets a load nothing measured.</summary>
    public static ForeignLoad Unknown => new(WallSeconds: 0, Processors: Environment.ProcessorCount, OthersCpuSeconds: double.NaN, OthersShare: double.NaN, OthersCores: double.NaN);

    /// <summary>Gets whether the load was measured.</summary>
    public bool Known => double.IsFinite(d: OthersCores);
    /// <summary>Gets whether the competition makes the reading untrustworthy: more than <see cref="DisturbedShare"/> of
    /// the machine or <see cref="DisturbedCores"/> cores.</summary>
    public bool Disturbed => (Known && ((OthersShare > DisturbedShare) || (OthersCores > DisturbedCores)));

    /// <summary>Computes the load from two readings of the machine's CPU counters and the reading's own CPU time over the
    /// same window.</summary>
    /// <param name="before">The machine's idle and total ticks at the window's opening (<see cref="HostProcessorTime.CpuTimes"/>).</param>
    /// <param name="after">The machine's idle and total ticks at its close.</param>
    /// <param name="ownCpuSeconds">The CPU seconds the reading's own processes used over the window.</param>
    /// <param name="wallSeconds">The window's length, in seconds.</param>
    /// <returns>The load, or <see cref="Unknown"/> when the counters are missing or did not advance.</returns>
    public static ForeignLoad Between((ulong Idle, ulong Total)? before, (ulong Idle, ulong Total)? after, double ownCpuSeconds, double wallSeconds) {
        if ((before is not { } first) || (after is not { } last) || (last.Total <= first.Total) || (last.Idle < first.Idle) || !(wallSeconds > 0) || !double.IsFinite(d: ownCpuSeconds)) {
            return Unknown;
        }

        var capacity = ((last.Total - first.Total) / HostProcessorTime.TicksPerSecond);
        var busy = (((last.Total - first.Total) - Math.Min(val1: (last.Idle - first.Idle), val2: (last.Total - first.Total))) / HostProcessorTime.TicksPerSecond);
        var others = Math.Max(val1: 0.0, val2: (busy - ownCpuSeconds));

        return new ForeignLoad(WallSeconds: wallSeconds, Processors: Environment.ProcessorCount, OthersCpuSeconds: others, OthersShare: (others / capacity), OthersCores: (others / wallSeconds));
    }

    /// <summary>Returns the load's spelling: <c>0.4 cores (1% of 32) over 12.0 s</c>, or <c>unknown</c>.</summary>
    /// <returns>The spelling.</returns>
    public override string ToString() => (Known
        ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"{OthersCores:0.00} cores ({OthersShare:P1} of {Processors}) over {WallSeconds:0.0} s")
        : "unknown");
    /// <summary>Returns why the load disturbs a reading, or <see langword="null"/> when it does not.</summary>
    /// <returns>The reason, naming the load and the limit it passed.</returns>
    public string? DisturbedReason() => (Disturbed
        ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"foreign load {this} passed the limit ({DisturbedShare:P0} of the machine or {DisturbedCores:0} core)")
        : null);
    /// <summary>Writes the load as JSON.</summary>
    /// <returns>The object: <c>known</c>, and when known the window, processors, CPU seconds, share, cores and verdict.</returns>
    public JsonObject ToJson() => (Known
        ? new JsonObject {
            ["known"] = true,
            ["wallSeconds"] = WallSeconds,
            ["processors"] = Processors,
            ["othersCpuSeconds"] = OthersCpuSeconds,
            ["othersShare"] = OthersShare,
            ["othersCores"] = OthersCores,
            ["disturbed"] = Disturbed,
        }
        : new JsonObject { ["known"] = false });
}
