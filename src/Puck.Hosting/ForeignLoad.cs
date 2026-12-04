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
/// <param name="BaselineCores">The cores the machine's background kept busy while the quiet reservation the reading ran
/// under settled (<see cref="QuietReservation.Baseline"/>): the desktop, the shell, a game client, the agent session, which
/// no lease drains. Zero when no baseline was recorded.</param>
public readonly record struct ForeignLoad(double WallSeconds, int Processors, double OthersCpuSeconds, double OthersShare, double OthersCores, double BaselineCores = 0) {
    /// <summary>The share of the machine's logical processors that load above the baseline may keep busy before a reading is
    /// disturbed. A build or a second World keeps one or more whole cores busy for most of a run, which passes this on any
    /// machine Puck targets, so the limit scales with the machine instead of standing at a fixed core count that a large
    /// machine's background alone can pass.</summary>
    public const double DisturbedShare = 0.05;
    /// <summary>The cores load above the baseline may always keep busy, however small the machine: the floor that keeps a
    /// four-core handheld from refusing a reading for its desktop's idle draw when no baseline was recorded.</summary>
    public const double DisturbedFloorCores = 0.5;

    /// <summary>Gets a load nothing measured.</summary>
    public static ForeignLoad Unknown => new(WallSeconds: 0, Processors: Environment.ProcessorCount, OthersCpuSeconds: double.NaN, OthersShare: double.NaN, OthersCores: double.NaN);

    /// <summary>Gets whether the load was measured.</summary>
    public bool Known => double.IsFinite(d: OthersCores);
    /// <summary>Gets the cores other processes kept busy above the recorded baseline; NaN when the load is unknown.</summary>
    public double ExcessCores => (Known ? Math.Max(val1: 0.0, val2: (OthersCores - (double.IsFinite(d: BaselineCores) ? BaselineCores : 0.0))) : double.NaN);
    /// <summary>Gets the most cores above the baseline other processes may keep busy before the reading is disturbed:
    /// <see cref="DisturbedShare"/> of the machine's logical processors, and never less than
    /// <see cref="DisturbedFloorCores"/>.</summary>
    public double LimitCores => Math.Max(val1: DisturbedFloorCores, val2: (DisturbedShare * Math.Max(val1: 1, val2: Processors)));
    /// <summary>Gets whether the competition makes the reading untrustworthy: load above the baseline past
    /// <see cref="LimitCores"/>.</summary>
    public bool Disturbed => (Known && (ExcessCores > LimitCores));

    /// <summary>Returns this load judged against a background baseline.</summary>
    /// <param name="baseline">The baseline load measured while the machine settled, or <see langword="null"/> for none.</param>
    /// <returns>The load with <see cref="BaselineCores"/> set from the baseline, or unchanged when the baseline is unknown.</returns>
    public ForeignLoad Above(ForeignLoad? baseline) => (((baseline is { Known: true } settled)) ? (this with { BaselineCores = settled.OthersCores }) : this);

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

    /// <summary>Returns the load's spelling: <c>0.4 cores (1% of 32) over 12.0 s</c>, with <c>, 0.1 above a 0.3-core
    /// baseline</c> when a baseline was recorded, or <c>unknown</c>.</summary>
    /// <returns>The spelling.</returns>
    public override string ToString() => (Known
        ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"{OthersCores:0.00} cores ({OthersShare:P1} of {Processors}) over {WallSeconds:0.0} s{((BaselineCores > 0) ? string.Create(provider: CultureInfo.InvariantCulture, handler: $", {ExcessCores:0.00} above a {BaselineCores:0.00}-core baseline") : string.Empty)}")
        : "unknown");
    /// <summary>Returns why the load disturbs a reading, or <see langword="null"/> when it does not.</summary>
    /// <returns>The reason, naming the load and the limit it passed.</returns>
    public string? DisturbedReason() => (Disturbed
        ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"foreign load {this} passed the limit of {LimitCores:0.00} cores above the baseline ({DisturbedShare:P0} of {Processors} cores, at least {DisturbedFloorCores:0.0})")
        : null);
    /// <summary>Writes the load as JSON.</summary>
    /// <returns>The object: <c>known</c>, and when known the window, processors, CPU seconds, share, cores, baseline, excess,
    /// limit and verdict.</returns>
    public JsonObject ToJson() => (Known
        ? new JsonObject {
            ["known"] = true,
            ["wallSeconds"] = WallSeconds,
            ["processors"] = Processors,
            ["othersCpuSeconds"] = OthersCpuSeconds,
            ["othersShare"] = OthersShare,
            ["othersCores"] = OthersCores,
            ["baselineCores"] = BaselineCores,
            ["excessCores"] = ExcessCores,
            ["limitCores"] = LimitCores,
            ["disturbed"] = Disturbed,
        }
        : new JsonObject { ["known"] = false });
    /// <summary>Reads a load <see cref="ToJson"/> wrote.</summary>
    /// <param name="json">The object, or <see langword="null"/>.</param>
    /// <returns>The load, or <see cref="Unknown"/> when the object is missing or records an unknown load.</returns>
    public static ForeignLoad FromJson(JsonNode? json) => (((json is JsonObject foreign) && (foreign["known"]?.GetValue<bool>() == true))
        ? new ForeignLoad(
            BaselineCores: (foreign["baselineCores"]?.GetValue<double>() ?? 0),
            OthersCores: (foreign["othersCores"]?.GetValue<double>() ?? double.NaN),
            OthersCpuSeconds: (foreign["othersCpuSeconds"]?.GetValue<double>() ?? double.NaN),
            OthersShare: (foreign["othersShare"]?.GetValue<double>() ?? double.NaN),
            Processors: (foreign["processors"]?.GetValue<int>() ?? 0),
            WallSeconds: (foreign["wallSeconds"]?.GetValue<double>() ?? 0)
        )
        : Unknown);
}
