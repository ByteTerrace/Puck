using Puck.Abstractions;
using Puck.Hosting;
using Puck.Shaders;
using Puck.SignedDistance;

namespace Puck.SdfVm;

public sealed partial class SdfWorldPasses {
    // Each fragment with the glass passes added (SdfWorldPackage.WithGlass), made once, so a view's fragment keeps its
    // identity from frame to frame.
    private static readonly Puck.Abstractions.CodeDerivedTable<RenderGraphPackageFragment, RenderGraphPackageFragment> GlassFragments = new();
    // Each fragment with its views pass shading in bins (SdfWorldPackage.WithBins), made once for the same reason.
    private static readonly Puck.Abstractions.CodeDerivedTable<RenderGraphPackageFragment, RenderGraphPackageFragment> BinnedFragments = new();
    // Each binned temporal fragment whose surface pass surveys its tiles (SdfWorldPackage.WithRate), made once for
    // the same reason.
    private static readonly Puck.Abstractions.CodeDerivedTable<RenderGraphPackageFragment, RenderGraphPackageFragment> RatedFragments = new();
    // Each fragment with the field pass (SdfWorldPackage.WithField), made once for the same reason.
    private static readonly Puck.Abstractions.CodeDerivedTable<RenderGraphPackageFragment, RenderGraphPackageFragment> FieldFragments = new();
    private static readonly Puck.Abstractions.CodeDerivedTable<RenderGraphPackageFragment, RenderGraphPackageFragment> CompositeFragments = new();
    // Each temporal fragment with the reflection pass (SdfWorldPackage.WithReflections), one per cell edge in
    // SdfWorldPackage.ReflectionCells' order, made once for the same reason.
    private static readonly Puck.Abstractions.CodeDerivedTable<RenderGraphPackageFragment, RenderGraphPackageFragment[]> ReflectedFragments = new();

    // Each fragment with its display stage (SdfWorldPackage.WithDisplay), one per bloom quality in BloomQuality's order,
    // made once for the same reason.
    private static readonly Puck.Abstractions.CodeDerivedTable<RenderGraphPackageFragment, RenderGraphPackageFragment[]> DisplayFragments = new();

    /// <inheritdoc/>
    public IShaderPipelineRenderExtent? RenderExtentOf(string instance) => Refresh(instance: instance);
    /// <inheritdoc/>
    /// <remarks>A view that asks for temporal reconstruction runs <see cref="SdfWorldPackage.TemporalFragment"/> at
    /// any render scale; otherwise a reduced view runs <see cref="SdfWorldPackage.Fragment"/> and a native one
    /// <see cref="SdfWorldPackage.NativeFragment"/>. No fragment draws shadows: every view reads its world's shared layers
    /// (<see cref="SdfWorldShadows"/>), which the residency's upload draws.</remarks>
    public RenderGraphPackageFragment? FragmentOf(string instance) {
        var entry = Refresh(instance: instance);
        var fragment = WithEnvironment(fragment: entry.Fragment, residency: entry.View?.Residency);

        return (entry.Converts ? DisplayFragments.GetValue(fragment, static source => [
            SdfWorldPackage.WithDisplay(fragment: source, quality: BloomQuality.Off),
            SdfWorldPackage.WithDisplay(fragment: source, quality: BloomQuality.Low),
            SdfWorldPackage.WithDisplay(fragment: source, quality: BloomQuality.High),
        ])[(int)entry.OpticalBloom] : fragment);
    }

    private sealed partial class Entry {
        private ref readonly SdfViewSnapshot Snapshot => ref SnapshotOf(out _);
        private ref readonly SdfViewSnapshot SnapshotOf(out bool unresolved) {
            if (View is { } view && view.Residency.Frame is { Views.Count: > 0 } frame) {
                unresolved = false;
                return ref view.SnapshotIn(frame: frame);
            }
            unresolved = true;
            return ref SdfViewSnapshot.None;
        }
        // The ceiling the graph's storage is allocated at, which the revision covers with the fragment's choice; the grid
        // moves inside it (CurrentScale). It follows the ceiling the view asks for (SdfViewSnapshot.RenderCeiling) up at
        // once, and down on compact devices or while the device's pool stands past its limit. Otherwise a ceiling
        // below what the graph holds moves the grid and rebuilds nothing, as the dynamic
        // resolution's grid does, and a rebuild, which allocates every storage again and restarts the view's history,
        // is paid only when the device needs the bytes it gives back. A view whose fragment changes with the ceiling (one
        // that does not reconstruct over time leaves its native fragment for the reconstructing one,
        // SdfWorldPackage.Fragment) takes the asked ceiling at once, since it rebuilds anyway.
        private double Ceiling {
            get {
                ref readonly var snapshot = ref SnapshotOf(unresolved: out var unresolved);
                var asked = snapshot.RenderCeiling;
                var temporal = snapshot.Quality.Temporal;
                var reconstructs = snapshot.Reconstructs;
                var shrunk = 0d;
                var excess = 0L;
                double allocated;

                lock (m_allocationGate) {
                    // An instance that resolves no view keeps what it allocated (Revision keeps its counts the same way),
                    // and one not resolved yet allocates nothing it would hold past its first resolution.
                    if (unresolved) { return ((m_allocated > 0d) ? m_allocated : asked); }
                    if ((m_allocated <= 0d) || (temporal != m_allocatedTemporal) || (!temporal && (reconstructs != m_allocatedReconstructs)) || (asked > m_allocated)) {
                        (m_allocated, m_allocatedTemporal, m_allocatedReconstructs) = (asked, temporal, reconstructs);
                    } else if ((asked < m_allocated) && ((excess = DeviceExcess()) > 0L || CompactTargets)) {
                        shrunk = m_allocated;
                        (m_allocated, m_allocatedReconstructs) = (asked, reconstructs);
                    }
                    allocated = m_allocated;
                }
                // The shrink rebuilds the view's graph at the lower ceiling: every storage it allocates anew, its history
                // restarted. Named on stderr, outside the gate, so a frame that pays for it can be read against it.
                if (shrunk > 0d) {
                    EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
                        handler: $"[world.render] allocation-shrink residency={(View?.Residency.Name ?? "none")} ceiling={shrunk:0.###}->{allocated:0.###} compact={CompactTargets} excess={excess}B"));
                }
                return allocated;
            }
        }
        // The allocation's state (Ceiling): its ceiling (zero before the first) and the fragment choice it was made for.
        private readonly Lock m_allocationGate = new();
        private double m_allocated;
        private bool m_allocatedTemporal;
        private bool m_allocatedReconstructs;
        // The device pool's excess over its limit, read once a frame (the ceiling is asked several times a frame, and
        // the account sums its pools under its own lock), with the frame it was read in; zero for a view whose residency
        // holds no tables. Under m_allocationGate.
        private long m_excess;
        private long m_excessFrame = -1;
        private long DeviceExcess() {
            if (m_excessFrame != Frame) {
                m_excessFrame = Frame;
                m_excess = (View?.Residency.Tables?.Grant.Selector.Excess ?? 0L);
            }
            return m_excess;
        }
        // The allocation ceiling, as the temporal epoch reads it: history restarts only when the graph's storage does.
        public double AllocatedCeiling => Ceiling;

        // Whether the view's graph converts its scene light for the display (SdfWorldPackage.WithDisplay): every view but
        // one published as light for a window (Unexposed) or for a sky layer (GeometryOnly), whose consumer exposes it.
        // The screen shading reads the same split by the screen's face: an opening shows a window's light, a display a
        // working image (SdfScreenFace).
        public bool Converts {
            get {
                ref readonly var snapshot = ref Snapshot;

                return !(snapshot.Unexposed || snapshot.Quality.GeometryOnly);
            }
        }
        public BloomQuality OpticalBloom {
            get {
                ref readonly var snapshot = ref Snapshot;
                var mode = (View?.Residency.Tables?.PassValues.DebugMode ?? 0);

                return ((!Converts || (snapshot.ScreenFidelity >= 1f) ||
                    (snapshot.Bloom is not { Scatter: > 0f, Radius: > 0f }) || ((mode != 0) && (mode != DebugViewModes.Bloom)))
                    ? BloomQuality.Off : snapshot.BloomQuality);
            }
        }
        // The grid inside the allocation: the view's own, which its ceiling bounds, and the allocation bounds too while an
        // instance that resolves no view keeps the allocation it had.
        public double CurrentScale => Math.Min(val1: Snapshot.RenderGrid, val2: Ceiling);
        public double RenderedScale { get; set; }
        // Whether the resolved view asks for temporal reconstruction, which chooses its fragment as the ceiling does.
        public bool RequestsTemporal => Snapshot.Quality.Temporal;
        private bool CompactTargets => View?.Residency.Tables?.Grant.Selector.CompactDeviceTargets == true;
        private bool CompactHistory => RequestsTemporal && CompactTargets;
        // Whether the view's program holds a glass shape, so the view runs the glass passes and allocates their
        // storages (SdfWorldPackage.WithGlass); a view of any other program pays nothing for them.
        private bool RequestsGlass => Snapshot.FarOverlay is null && (View?.Residency.Frame?.Program.HasGlass ?? false);
        // A temporal view needs the same bins for a plain tile as for a programmed one.
        private bool RequestsBins => View?.Residency is { ShadesInBins: true } residency &&
            (RequestsTemporal || residency.ShadeTier != SdfShadeTier.Neutral);
        // Whether the view shows a field view (the proximity debug view or a slicing plane), so it runs the field pass and
        // allocates its colours (SdfWorldPackage.WithField); a view showing neither pays nothing for them.
        private bool RequestsField => Snapshot.FarOverlay is null && (View?.Residency.ShowsField ?? false);

        // Whether the view's surface pass surveys its tiles (SdfWorldPackage.WithRate): a temporal view that shades in
        // bins. Whether a tile may hold is the quality's interval, which the pass block carries (SdfViewsRate.Interval);
        // at 1 the survey reads no history and writes only each tile's materials and motion, which spare the bins pass
        // and the resolve their own reads of them. A view that shades unbinned shades every pixel.
        private bool RequestsViewsRate => RequestsTemporal && RequestsBins;
        // The cell edge the view traces its reflections at, or zero for none: only a temporal view keeps the preceding
        // frame's picture the reflection pass reads.
        private uint ReflectionCell => ((RequestsTemporal && (View?.Residency.Frame?.Settings is { Reflections: true } settings))
            ? (uint)SdfScreenReflections.CellOf(tolerance: settings.Tolerance)
            : 0u);

        // The view's base fragment with each stage it requests added in order: the bins, the rate the bins decide,
        // the glass after both, and the field last.
        public RenderGraphPackageFragment Fragment {
            get {
                var fragment = (RequestsTemporal
                    ? Reflected(fragment: CompactHistory ? SdfWorldPackage.CompactTemporalFragment : SdfWorldPackage.TemporalFragment)
                    : (Snapshot.Reconstructs ? SdfWorldPackage.Fragment : SdfWorldPackage.NativeFragment));

                fragment = Derived(derive: SdfWorldPackage.WithBins, fragment: fragment, requested: RequestsBins, table: BinnedFragments);
                fragment = Derived(derive: SdfWorldPackage.WithRate, fragment: fragment, requested: RequestsViewsRate, table: RatedFragments);
                fragment = Derived(derive: SdfWorldPackage.WithGlass, fragment: fragment, requested: RequestsGlass, table: GlassFragments);
                fragment = Derived(derive: SdfWorldPackage.WithField, fragment: fragment, requested: RequestsField, table: FieldFragments);
                return CompositeFragments.GetValue(key: fragment, derive: SdfWorldPackage.WithCompositeTiles);
            }
        }

        // The low bits distinguish temporal reconstruction, the glass passes, the binned views passes, the views rate, the
        // reflection cell and the field pass. Render ceilings are quantized fractions from zero through one (RenderGraphExtent.Quantize):
        // their binary exponents share the two high bits shifted out here, and their mantissas' low bits, which these bits
        // land in, are zero.
        long IShaderPipelineRenderExtent.Revision => (BitConverter.DoubleToInt64Bits(value: Ceiling) << 2) | (CompactHistory ? 128L : 0L) | (RequestsField ? 64L : 0L) | ((long)ReflectionCell << 4) | (RequestsViewsRate ? 8L : 0L) | (RequestsBins ? 4L : 0L) |
            (RequestsGlass ? 2L : 0L) | (RequestsTemporal ? 1L : 0L);

        private RenderGraphPackageFragment Reflected(RenderGraphPackageFragment fragment) {
            var cell = ReflectionCell;

            if (cell == 0u) {
                return fragment;
            }

            var cells = SdfWorldPackage.ReflectionCells;
            var variants = ReflectedFragments.GetValue(key: fragment, derive: static source => [.. SdfWorldPackage.ReflectionCells.Select(selector: edge => SdfWorldPackage.WithReflections(fragment: source, cell: edge))]);

            for (var index = 0; (index < cells.Count); index++) {
                if (cells[index] == cell) {
                    return variants[index];
                }
            }
            return fragment;
        }
        // The fragment with one stage added, made once per fragment in the stage's table, or the fragment itself where the
        // view does not request the stage.
        private static RenderGraphPackageFragment Derived(bool requested, Puck.Abstractions.CodeDerivedTable<RenderGraphPackageFragment, RenderGraphPackageFragment> table,
            Func<RenderGraphPackageFragment, RenderGraphPackageFragment> derive, RenderGraphPackageFragment fragment) =>
            (requested ? table.GetValue(derive: derive, key: fragment) : fragment);

        double IShaderPipelineRenderExtent.Grid => CurrentScale;

        public (uint Width, uint Height) CeilingAt(uint width, uint height) => Pixels(width: width, height: height, scale: Ceiling);
        public (uint Width, uint Height) FrameAt(uint width, uint height) => Pixels(width: width, height: height, scale: CurrentScale);

        private static (uint Width, uint Height) Pixels(uint width, uint height, double scale) => (
            ((uint)RenderGraphExtent.Pixels(display: checked((int)width), fraction: scale)),
            ((uint)RenderGraphExtent.Pixels(display: checked((int)height), fraction: scale))
        );
    }
}
