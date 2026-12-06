using Puck.Abstractions.Counting;
using Puck.SdfVm;

namespace Puck.World;

/// <summary>What keeps the World from settled, by kind (<see cref="WorldMeasurementState.Reasons"/>). The first two are
/// the instrument's to wait out; the third is the device's own state, and the finding of any reading taken over it.</summary>
/// <param name="Settling">The World's own work still coming to rest, which a paused World finishes as well as a running
/// one: the engine starting, bakes and their landings, residency, shader specialization, lighting still settling; or
/// <see langword="null"/>.</param>
/// <param name="Clock">The GPU clock below speed, which an idle GPU lowers and only running frames bring back; or
/// <see langword="null"/>.</param>
/// <param name="Device">What the device keeps from rest however long it runs: owed work past its bound while something
/// moves (a relight behind its age bound, the geometry work a moved window owes older than that bound), which a player
/// sees as stale or missing light; or <see langword="null"/>. Owed work within its bound while something moves is the
/// steady state of a moving route and appears in no kind.</param>
public readonly record struct WorldMeasurementReasons(string? Settling, string? Clock, string? Device) {
    /// <summary>Gets what the instrument waits out before a measured window opens: <see cref="Settling"/> and
    /// <see cref="Clock"/>, separated by <c>; </c>, or <see langword="null"/> when neither stands.</summary>
    public string? Instrument => Join(first: Settling, second: Clock);
    /// <summary>Gets every reason, separated by <c>; </c>, or <see langword="null"/> when the World is settled.</summary>
    public string? Partial => Join(first: Instrument, second: Device);

    /// <summary>Gets the stamp these reasons give a reading, as <see cref="MeasurementState.Stamp"/> spells it:
    /// <c>settled</c> or <c>partial(&lt;every reason&gt;)</c>.</summary>
    public string Stamp => Spell(reasons: Partial);
    /// <summary>Gets the stamp of the World's own work alone (<see cref="Settling"/>), spelled as <see cref="Stamp"/>:
    /// what a paused World can settle before a measured run arms.</summary>
    public string WorkStamp => Spell(reasons: Settling);

    private static string Spell(string? reasons) => ((reasons is not null) ? $"partial({reasons})" : MeasurementState.Settled);

    private static string? Join(string? first, string? second) => ((first, second) switch {
        (null, _) => second,
        (_, null) => first,
        _ => $"{first}; {second}",
    });
}

/// <summary>
/// The World's one settled-state answer (<see cref="IMeasurementState"/>): computes whether the running World is at
/// rest for measurement from the five conditions every reading requires — bakes done, every residency landed, shade
/// programs specialized, lighting settled (<see cref="SdfMeshIrradiance.MeasurementPending()"/>: at rest with its
/// history filled while nothing moves, its owed work within its bound while the lighting or the views move), and the GPU clock at
/// speed — or names every condition that is still moving, by kind (<see cref="Reasons"/>). A headless host composes no
/// renderer and is always settled.
/// </summary>
/// <param name="binder">The presentation's screen binder, which owns bake and mesh-residency readiness across every
/// residency the presentation renders.</param>
/// <param name="gpuTiming">The presentation's GPU timing and adapter clock telemetry.</param>
/// <param name="renderProbe">The live render probe on a rendered host, or <see langword="null"/> headless.</param>
public sealed class WorldMeasurementState(WorldScreenBinder binder, WorldGpuTiming gpuTiming, WorldRenderProbe? renderProbe = null) : IMeasurementState {
    /// <inheritdoc/>
    public string? PartialReason() => Reasons().Partial;

    /// <summary>Names what keeps the World from settled, by kind: its own work still settling, the GPU clock below speed,
    /// and the device's own standing state. A measured window opens only when the instrument's reasons
    /// (<see cref="WorldMeasurementReasons.Instrument"/>) are clear; one opened over the device's own reasons is stamped
    /// partial with them and carries no verdict.</summary>
    /// <returns>The reasons; both <see langword="null"/> when the World is settled.</returns>
    public WorldMeasurementReasons Reasons() {
        if (renderProbe is null) {
            return default;
        }
        if ((renderProbe.Residency is not { } host) || (renderProbe.Root is null)) {
            return new WorldMeasurementReasons(Clock: null, Device: null, Settling: "renderer not ready");
        }

        var settling = new List<string>();
        var device = new List<string>();

        if (!renderProbe.IsReady) {
            settling.Add(item: $"engine: {renderProbe.NotReadyReason ?? "not ready"}");
        }
        if (binder.PendingBakeSummary() is { } bake) {
            settling.Add(item: $"bakes: {bake}");
        }
        if (binder.PendingMeshResidencyReason is { } residency) {
            settling.Add(item: $"residency: {residency}");
        }

        var seen = new HashSet<SdfWorldResidency>(comparer: ReferenceEqualityComparer.Instance);

        var readers = renderProbe is { Root.Runtime: { } runtime, Views: { } views } ? views.ReadResidencies(runtime) : [];
        foreach (var node in readers.Prepend(element: host)) {
            if (!seen.Add(item: node)) { continue; }
            var isHost = ReferenceEquals(objA: node, objB: host);
            // The world's own residency owes nothing while it stands aside (WorldScreenBinder.HostStandsAside): parked, with
            // no seat presented in it.
            if (isHost && binder.HostStandsAside) { continue; }

            var prefix = (isHost ? string.Empty : $"{node.Name} ");

            if (node.ShaderReloadStatus.State == "pending") {
                settling.Add(item: $"shaders: {prefix}reload pending");
            }
            if (node.ShadePendingSummary is { } shade) {
                settling.Add(item: $"shaders: {prefix}{shade}");
            }
            var lighting = node.Readiness.Lighting;
            if (!lighting.Settled) {
                (lighting.Behind ? device : settling).Add(item: $"lighting: {prefix}{lighting.Pending}");
            }
        }
        return new WorldMeasurementReasons(Clock: gpuTiming.LowClockReason(), Device: Joined(parts: device), Settling: Joined(parts: settling));

        static string? Joined(List<string> parts) => ((parts.Count > 0) ? string.Join(separator: "; ", values: parts) : null);
    }
}
