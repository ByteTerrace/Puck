using Puck.Abstractions.Counting;
using Puck.SdfVm;

namespace Puck.World;

/// <summary>
/// The World's one settled-state answer (<see cref="IMeasurementState"/>): computes whether the running World is at
/// rest for measurement from the five conditions every reading requires — bakes done, every residency landed, shade
/// programs specialized, lighting settled (<see cref="SdfMeshIrradiance.MeasurementPending"/>: at rest with its history
/// filled under a still lighting, its relight within its age bound under a moving one), and the GPU clock at speed — or
/// names every condition that is still moving. A headless host composes no renderer and is always settled.
/// </summary>
/// <param name="binder">The presentation's screen binder, which owns bake and mesh-residency readiness across every
/// residency the presentation renders.</param>
/// <param name="gpuTiming">The presentation's GPU timing and adapter clock telemetry.</param>
/// <param name="renderProbe">The live render probe on a rendered host, or <see langword="null"/> headless.</param>
public sealed class WorldMeasurementState(WorldScreenBinder binder, WorldGpuTiming gpuTiming, WorldRenderProbe? renderProbe = null) : IMeasurementState {
    /// <inheritdoc/>
    public string? PartialReason() {
        if (renderProbe is null) {
            return null;
        }
        if ((renderProbe.Residency is not { } host) || (renderProbe.Root is null)) {
            return "renderer not ready";
        }

        var parts = new List<string>();

        if (!renderProbe.IsReady) {
            parts.Add(item: $"engine: {renderProbe.NotReadyReason ?? "not ready"}");
        }
        if (binder.PendingBakeSummary() is { } bake) {
            parts.Add(item: $"bakes: {bake}");
        }
        if (binder.PendingMeshResidencyReason is { } residency) {
            parts.Add(item: $"residency: {residency}");
        }

        var seen = new HashSet<SdfWorldResidency>(comparer: ReferenceEqualityComparer.Instance);

        foreach (var node in binder.AllResidencies().Prepend(element: host)) {
            if (!seen.Add(item: node)) { continue; }
            var isHost = ReferenceEquals(objA: node, objB: host);
            // The world's own residency owes nothing while it stands aside (WorldScreenBinder.HostStandsAside): parked, with
            // no seat presented in it.
            if (isHost ? binder.HostStandsAside : !node.MeshPathBake.Driven) { continue; }

            var prefix = (isHost ? string.Empty : $"{node.Name} ");

            if (node.ShaderReloadStatus.State == "pending") {
                parts.Add(item: $"shaders: {prefix}reload pending");
            }
            if (node.ShadePendingSummary is { } shade) {
                parts.Add(item: $"shaders: {prefix}{shade}");
            }
            if (node.MeshIrradiance.MeasurementPending() is { } lighting) {
                parts.Add(item: $"lighting: {prefix}{lighting}");
            }
        }
        if (gpuTiming.LowClockReason() is { } clock) {
            parts.Add(item: clock);
        }

        return ((parts.Count > 0) ? string.Join(separator: "; ", values: parts) : null);
    }
}
