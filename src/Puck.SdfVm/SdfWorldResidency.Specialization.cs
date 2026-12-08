using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Assets;
using Puck.Hosting;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>The execution state of one admitted shading program on a residency.</summary>
/// <param name="Identity">The program identity.</param>
/// <param name="Name">The author name.</param>
/// <param name="State">Specialized, compiling, queued, interpreted or failed. Pending programs keep their interpreter.</param>
/// <param name="Error">The latest build failure, if any.</param>
/// <param name="Kernels">The specialized kernels the program's published unit holds, with the driver's statistics for
/// each; empty until a unit is published.</param>
public sealed record SdfShadeStatus(string Identity, string Name, string State, string? Error, IReadOnlyList<SdfShadeKernelStatistics> Kernels);

/// <summary>One specialized kernel of a program and what the driver reported about its compiled pipeline.</summary>
/// <param name="Kernel">The kernel's file stem (<c>sdf-world-views-shade</c>).</param>
/// <param name="Statistics">The driver's statistics, or <see langword="null"/> where the backend or driver reports none.</param>
public sealed record SdfShadeKernelStatistics(string Kernel, GpuPipelineStatistics? Statistics);

/// <summary>The kernels a frame's dispatch plan bounds, in increasing order of work.</summary>
public enum SdfShadeTier {
    /// <summary>No authored program.</summary>
    Neutral,
    /// <summary>Every active program has a published straight-line permutation.</summary>
    Straight,
    /// <summary>Some pixels may execute the interpreter.</summary>
    Interpreted,
}

public sealed partial class SdfWorldResidency {
    // One unit's specialization: a program's, or the boot unit's, which holds every program the residency wanted when it
    // first planned (SdfShadePipelines.BuildBootAsync), so a cold boot compiles and translates one kernel a specialized
    // kernel rather than one a program. The boot unit only stands in: a kernel holding every program as an arm keeps every
    // arm's values live across the one light walk they share, so it is allocated far more registers than any arm alone
    // and every pixel it shades runs at that occupancy. Once it is published, each of its programs builds a unit of its
    // own behind every other build (m_shadeSuccessors), and when all of them hold what their uses need they replace it in
    // one publication, so no program is ever shaded by two units. A program added or edited later gets a unit of its own
    // beside the boot unit, so an edit compiles that program alone. A unit compiles only the kernels its programs' uses record them with (Need: the
    // views kernel of the residency's binning, and the glass kernel where glass runs one), since each kernel is a whole
    // views or glass stage for the compiler and the driver; a use that needs another kernel later builds the unit again
    // with it (Request, the build pending or last started), the kernels the published unit holds joining their pipelines
    // in the cache, and the published unit stands until the larger one replaces it. Readiness is per kernel
    // (SdfShadeKernels.ReadyOf), so a kernel the unit lacks interprets its programs' pixels meanwhile.
    private sealed class ShadeBuild(SdfShadeKernels request, bool boot = false) {
        internal SdfShadeKernels Request = request;
        internal readonly BackgroundBuild<SdfShadePipelines> Build = new();
        internal SdfShadePipelines? Ready;
        internal string? Error;
        internal bool Started;
        internal bool Boot = boot;
        internal uint Need = request.Ready;
        // The last ShadeUnitsNow walk that listed the unit.
        internal long Walk;

        // Whether the published unit holds every kernel the program's uses need.
        internal bool Whole => ((Ready is { } ready) && ((ready.Ready & Need) == Need));
        // Whether the unit holds more than one program, which only a boot unit does: it stands in for its programs' own
        // units until they replace it.
        internal bool StandsIn => (Request.Programs.Count > 1);
        // Whether the unit is a stand-in's successor (m_shadeSuccessors), which builds behind every other unit.
        internal bool Succeeds;
    }

    // Retired specialized units kept warm across edits and reverts, keyed by SdfShadeKernels.Identity. Ownership is
    // strictly partitioned across m_shadeBuilds, m_shadeParked and m_shadeRetired: taking a parked unit back into
    // m_shadeBuilds skips eviction, evicting or clearing moves units into m_shadeRetired to wait for zero submission
    // pins, and ReleaseShadePipelines clears and disposes every set on device loss and teardown.
    private const int ParkedShadeCapacity = 32;

    // Each wanted program's unit, by program identity; the boot unit's programs share one entry.
    private readonly Dictionary<string, ShadeBuild> m_shadeBuilds = new(StringComparer.Ordinal);
    // The units of their own a boot unit's programs build once it is published, by program identity: none is published
    // until every program of the boot unit holds one that is whole, when they replace it together (ReplaceStandIns).
    private readonly Dictionary<string, ShadeBuild> m_shadeSuccessors = new(StringComparer.Ordinal);
    private readonly List<ShadeBuild> m_shadeUnitsNow = [];
    private long m_shadeUnitWalk;
    // Whether the residency planned its boot unit since its kernels last changed.
    private bool m_shadeBooted;
    private bool m_shadeQueuedWork;
    private readonly ContentAddressedLruCache<string, SdfShadePipelines> m_shadeParked;
    private readonly List<SdfShadePipelines> m_shadeRetired = [];
    private string? m_shadeInterpreter;
    private (SdfProgram Scene, SdfShadeProgram? Default, bool Enabled, IReadOnlyList<SdfShadeProgram> Declared, SdfKernelSet Kernels, long HostGlass)? m_shadeKey;
    private SdfViewShade.Bindings?[] m_shadeViews = [];
    // The particle programs the active set was last derived with (SdfFrame.ParticleProgramsStand).
    private SdfShadeProgram[] m_shadeParticles = [];
    private SdfShadeProgram[] m_shadeActive = [];
    private HashSet<string> m_shadeActiveIdentities = new(StringComparer.Ordinal);
    // Whether every active program's published unit holds the unsplit views kernel, and the binned one.
    private (bool Views, bool Binned) m_shadeComplete;
    private SdfShadeStatus[] m_shadeStatus = [];
    private string? m_shadePendingSummary;
    private SdfShadePipelines[] m_shadeSelection = [];
    private volatile bool m_interpretShade;
    private volatile bool m_binShade = true;
    private bool m_shadesInBins;
    private bool m_shadesWhole = true;
    private (bool Interpret, bool Bins) m_shadeLevers = (false, true);
    // Whether builds started or finished while the frame waited on a pipeline (StartShadeWaiting), which the next
    // publication takes.
    private bool m_shadeStartedWaiting;
    private SdfShadeTier m_shadeTier;

    /// <summary>Forces every program through the interpreter for comparison; builds continue.</summary>
    public bool InterpretShade { get => m_interpretShade; set => m_interpretShade = value; }
    /// <summary>Enables the views filter and tile bins.</summary>
    public bool BinShade { get => m_binShade; set => m_binShade = value; }
    /// <summary>Gets whether the views shade in bins now: <see cref="BinShade"/> is on and an authored program is
    /// active, so the views filter pass and its light pool run.</summary>
    public bool ShadesInBins => m_shadesInBins;
    /// <summary>Gets a thread-safe snapshot of individual build states.</summary>
    public IReadOnlyList<SdfShadeStatus> ShadeStatus => Volatile.Read(ref m_shadeStatus);
    /// <summary>Names any shading-program specialization builds still compiling or queued, even while the interpreter
    /// lever is active, or <see langword="null"/> when none are. Safe to read from any thread.</summary>
    public string? ShadePendingSummary => Volatile.Read(ref m_shadePendingSummary);
    /// <summary>Gets whether every active program has its kernels, or the interpreter was explicitly selected.</summary>
    public bool ShadesWhole => m_shadesWhole;

    // The only publication door. All pipelines are built off-thread, and the immutable selection and material flags
    // are taken together at this boundary. A recording pins every selected unit before receiving a native handle.
    private void PrepareShade(SdfFrame frame, IGpuDeviceContext device) {
        var levers = (Interpret: m_interpretShade, Bins: m_binShade);
        var changed = StartShade(device: device, frame: frame, levers: levers) | m_shadeStartedWaiting;

        m_shadeStartedWaiting = false;
        if (changed || levers != m_shadeLevers) {
            m_shadeSelection = levers.Interpret ? [] : [.. ShadeUnits()
                .Where(e => e.Ready is { } ready && ready.Request.Programs.Any(p => m_shadeActiveIdentities.Contains(p.Identity))).Select(e => e.Ready!)];
            bool Holds(SdfShadeProgram program, SdfKernel kernel) => m_shadeBuilds.TryGetValue(program.Identity, out var entry) && (entry.Ready?.Holds(kernel) ?? false);
            m_shadeComplete = (m_shadeActive.All(p => Holds(p, SdfKernel.Views)), m_shadeActive.All(p => Holds(p, SdfKernel.ViewsShade)));
            m_shadesWhole = m_shadeActive.Length == 0 || levers.Interpret || m_shadeActive.All(p => m_shadeBuilds.TryGetValue(p.Identity, out var entry) && entry.Whole);
            PublishShadeStatus();
            // Re-render shading once on publication. Histories and geometry remain in place; the tier diagnostic and
            // a standing pass both see the new kernels on the first produced frame after arrival.
            m_tables!.InvalidateShadeSelection();
        }
        m_shadeLevers = levers;
        m_shadesInBins = levers.Bins && m_shadeActive.Length != 0;
        m_shadeTier = ShadeTierOf(binned: m_shadesInBins);
        m_tables!.PublishShadeSelection(frame, m_shadeSelection);
    }
    // Starts the shade builds of a frame that waits on a pipeline its views record with (PrepareTables), so the compiles,
    // which need no device pipeline, run beside the driver's translation rather than after it. Publishes nothing: the
    // next PrepareShade publishes what this started.
    private void StartShadeWaiting(SdfFrame frame, IGpuDeviceContext device) =>
        m_shadeStartedWaiting |= StartShade(device: device, frame: frame, levers: (Interpret: m_interpretShade, Bins: m_binShade));
    // Plans every wanted program's build, takes the builds that finished and starts those not yet started. Returns whether
    // the set of builds or a finished build changed what a publication would hold.
    private bool StartShade(SdfFrame frame, IGpuDeviceContext device, (bool Interpret, bool Bins) levers) {
        for (var i = m_shadeRetired.Count - 1; i >= 0; i--) {
            if (m_shadeRetired[i].Pins != 0) { continue; }
            m_shadeRetired[i].Dispose();
            m_shadeRetired.RemoveAt(i);
        }
        var changed = false;
        var hostGlass = m_tables!.HostGlassRevision(frame: frame);
        var key = (frame.Program, frame.ShadeDefault, frame.ShadePrograms, frame.ShadeDeclared, m_kernels, hostGlass);
        if ((m_shadeKey != key) | !ShadeViewsStand(frame: frame) | !frame.ParticleProgramsStand(held: m_shadeParticles)) {
            m_shadeParticles = [.. frame.ParticlePrograms];
            m_shadeKey = key;
            changed = true;
            m_shadeActive = frame.ShadePrograms ? SdfShadeHlsl.Canonical(frame.ShadingPrograms) : [];
            m_shadeActiveIdentities = m_shadeActive.Select(p => p.Identity).ToHashSet(StringComparer.Ordinal);
            var interpreter = SdfShadeKernels.InterpreterOf(m_kernels);
            if (!string.Equals(a: m_shadeInterpreter, b: interpreter, comparisonType: StringComparison.Ordinal)) {
                m_shadeParked.Clear();
                m_shadeInterpreter = interpreter;
                m_shadeBooted = false;
            }
            var wanted = SdfShadeHlsl.Canonical(m_shadeActive.Concat(frame.ShadeDeclared));
            var identities = wanted.Select(p => p.Identity).ToHashSet(StringComparer.Ordinal);
            var painted = m_tables!.PaintedShadeIdentities(frame: frame);
            var layered = m_tables!.LayeredShadeIdentities(frame: frame);
            bool OmitPaintsFor(SdfShadeProgram p) => (!painted.Contains(p.Identity) && !p.Reads.HasFlag(flag: SdfShadeReads.PaintCoverage));
            bool OmitLayersFor(SdfShadeProgram p) => (!layered.Contains(p.Identity) && !p.Authors(SdfShadePhase.Surface));
            // A unit stands while any of its programs is wanted and still compatible with its paint/layer-omission variant:
            // a single-program unit compiled without paints or legacy layers is replaced if a live edit adds one.
            foreach (var entry in ShadeUnits().ToArray()) {
                var owned = OwnedBy(entry);
                var paintOk = (!entry.Request.OmitPaints || !entry.Request.Programs.Any(p => painted.Contains(p.Identity)));
                var layerOk = (!entry.Request.OmitLayers || !entry.Request.Programs.Any(p => layered.Contains(p.Identity)));

                if ((entry.Request.Interpreter == interpreter) && paintOk && layerOk && owned.Any(identities.Contains)) { continue; }
                RetireShadeBuild(entry, park: (entry.Request.Interpreter == interpreter));
                foreach (var identity in owned) { m_shadeBuilds.Remove(identity); }
            }
            var needs = ShadeNeeds(frame: frame, bins: levers.Bins);
            var fresh = new List<SdfShadeProgram>();
            foreach (var program in wanted) {
                if (m_shadeBuilds.ContainsKey(program.Identity)) { continue; }
                if (TakeParked(new SdfShadeKernels([program], m_kernels, ready: needs(program.Identity), omitPaints: OmitPaintsFor(program), omitLayers: OmitLayersFor(program))) is { } parked) {
                    m_shadeBuilds.Add(program.Identity, parked);
                } else {
                    fresh.Add(program);
                }
            }
            if (!m_shadeBooted && (fresh.Count > 1)) {
                var need = NeedOf(programs: fresh, needs: needs);
                var request = new SdfShadeKernels(fresh, m_kernels, ready: need);
                var unit = TakeParked(request) ?? new ShadeBuild(request, boot: true);

                foreach (var program in fresh) { m_shadeBuilds.Add(program.Identity, unit); }
            } else {
                foreach (var program in fresh) { m_shadeBuilds.Add(program.Identity, new ShadeBuild(new SdfShadeKernels([program], m_kernels, ready: needs(program.Identity), omitPaints: OmitPaintsFor(program), omitLayers: OmitLayersFor(program)))); }
            }
            m_shadeBooted |= (wanted.Length != 0);
        }
        foreach (var entry in ShadeUnitsNow()) {
            if (!entry.Build.TryTake(result: out var ready, error: out var error)) { continue; }
            changed = true;
            if (error is DeviceLostException) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error); }
            if (ready is null) {
                entry.Error = error?.Message ?? "The build produced no pipelines.";
                EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine($"[world.shaders: failed program={entry.Request.Name} error={entry.Error}]");
                continue;
            }
            // A unit built again with more kernels replaces the one it grew from, which retires once no recording pins it.
            if (entry.Ready is { } grown) { m_shadeRetired.Add(grown); }
            entry.Ready = ready;
            entry.Boot = false;
            EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine($"[world.shaders: specialized program={ready.Request.Name} identity={ready.Request.Identity[..12]} kernels={KernelsOf(ready: ready.Ready)}]");
            // A boot unit reused from the cache's hint holds only the programs it shares with its request; each program it
            // lacks is built in a unit of its own.
            if (ready.Request.Programs.Count < entry.Request.Programs.Count) {
                var held = ready.Request.Programs.Select(p => p.Identity).ToHashSet(StringComparer.Ordinal);
                var needs = ShadeNeeds(frame: frame, bins: levers.Bins);

                var painted = m_tables!.PaintedShadeIdentities(frame: frame);
                var layered = m_tables!.LayeredShadeIdentities(frame: frame);
                foreach (var program in entry.Request.Programs) {
                    if (held.Contains(program.Identity)) { continue; }
                    if (m_shadeBuilds.TryGetValue(program.Identity, out var owner) && ReferenceEquals(owner, entry)) {
                        var omit = (!painted.Contains(program.Identity) && !program.Reads.HasFlag(flag: SdfShadeReads.PaintCoverage));
                        var omitL = (!layered.Contains(program.Identity) && !program.Authors(SdfShadePhase.Surface));
                        m_shadeBuilds[program.Identity] = new ShadeBuild(new SdfShadeKernels([program], m_kernels, ready: needs(program.Identity), omitPaints: omit, omitLayers: omitL));
                    }
                }
                entry.Request = ready.Request;
            }
        }
        changed |= FollowStandIns(frame: frame, bins: levers.Bins);
        // What each unit's programs' uses need follows the binning and which programs glass runs; a unit that lacks a kernel
        // its uses need now is built again with it, the kernels it holds joining their pipelines in the cache.
        var needsChanged = changed || levers.Bins != m_shadeLevers.Bins;
        if (needsChanged) {
            var needs = ShadeNeeds(frame: frame, bins: levers.Bins);
            foreach (var entry in ShadeUnits().Concat(m_shadeSuccessors.Values)) {
                entry.Need = NeedOf(programs: entry.Request.Programs, needs: needs);
                if (!entry.Started) {
                    if (entry.Request.Ready != entry.Need) { entry.Request = new SdfShadeKernels(entry.Request.Programs, m_kernels, ready: entry.Need, omitPaints: entry.Request.OmitPaints, omitLayers: entry.Request.OmitLayers); }
                    continue;
                }
            }
        }

        // Only launches consume slots. A delayed program stays on the interpreter and can gain priority on a later frame.
        if (needsChanged || (m_shadeQueuedWork && m_pipelines.Catalog.HasSpecializationRoom)) {
            changed |= StartQueuedShadeBuilds(device: device, frame: frame);
        }
        return changed;
    }
    private bool StartQueuedShadeBuilds(IGpuDeviceContext device, SdfFrame frame) {
        var queued = ShadeUnits().Concat(m_shadeSuccessors.Values).Where(static e => !e.Started ||
            (!e.Build.IsPending && e.Error is null && (e.Request.Ready & e.Need) != e.Need)).ToArray();
        m_shadeQueuedWork = queued.Length != 0;
        if (!m_shadeQueuedWork || !m_pipelines.Catalog.HasSpecializationRoom) { return false; }

        var visible = m_tables!.VisibleShadePrograms(frame);
        // A successor comes last: its program is already shaded by the unit it replaces.
        int Priority(ShadeBuild entry) => entry.Succeeds ? 3 : entry.Request.Programs.Any(p => visible.Contains(p.Identity)) ? 0 : entry.Request.Programs.Any(p => m_shadeActiveIdentities.Contains(p.Identity)) ? 1 : 2;
        var activeWaits = queued.Any(e => Priority(e) < 2) || ShadeUnits().Any(e => e.Build.IsPending && Priority(e) < 2);
        var started = false;
        m_shadeQueuedWork = false;
        foreach (var entry in queued.OrderBy(Priority)) {
            if (activeWaits && Priority(entry) >= 2) { break; }
            if (!StartShadeBuild(device, entry)) { m_shadeQueuedWork = true; break; }
            started = true;
        }
        return started;
    }

    // Follows the boot unit's successors (m_shadeSuccessors): retires a successor whose program no stand-in holds any longer,
    // plans a unit of its own for each program of a published stand-in, takes the successors' finished builds, and once
    // every program a stand-in holds has a whole successor, puts them in its place together and parks it. Returns whether
    // the builds or the publication changed.
    private bool FollowStandIns(SdfFrame frame, bool bins) {
        var changed = false;
        List<string>? stale = null;

        foreach (var (identity, successor) in m_shadeSuccessors) {
            if (m_shadeBuilds.TryGetValue(identity, out var owner) && owner.StandsIn &&
                (!successor.Request.OmitPaints || !m_tables!.PaintedShadeIdentities(frame: frame).Contains(identity)) &&
                (!successor.Request.OmitLayers || !m_tables!.LayeredShadeIdentities(frame: frame).Contains(identity))) { continue; }
            RetireShadeBuild(successor, park: string.Equals(a: successor.Request.Interpreter, b: m_shadeInterpreter, comparisonType: StringComparison.Ordinal));
            (stale ??= []).Add(identity);
        }
        if (stale is not null) {
            foreach (var identity in stale) { m_shadeSuccessors.Remove(identity); }
            changed = true;
        }

        Func<string, uint>? needs = null;

        foreach (var unit in ShadeUnitsNow()) {
            if (!unit.StandsIn || (unit.Ready is null)) { continue; }
            foreach (var program in unit.Request.Programs) {
                if (!m_shadeBuilds.TryGetValue(program.Identity, out var owner) || !ReferenceEquals(owner, unit) || m_shadeSuccessors.ContainsKey(program.Identity)) { continue; }
                needs ??= ShadeNeeds(frame: frame, bins: bins);
                var painted = m_tables!.PaintedShadeIdentities(frame: frame);
                var layered = m_tables!.LayeredShadeIdentities(frame: frame);
                var omit = (!painted.Contains(program.Identity) && !program.Reads.HasFlag(flag: SdfShadeReads.PaintCoverage));
                var omitL = (!layered.Contains(program.Identity) && !program.Authors(SdfShadePhase.Surface));
                var request = new SdfShadeKernels([program], m_kernels, ready: needs(program.Identity), omitPaints: omit, omitLayers: omitL);
                var successor = TakeParked(request) ?? new ShadeBuild(request);

                successor.Succeeds = true;
                m_shadeSuccessors.Add(program.Identity, successor);
                changed = true;
            }
        }
        foreach (var successor in m_shadeSuccessors.Values) {
            if (!successor.Build.TryTake(result: out var ready, error: out var error)) { continue; }
            changed = true;
            if (error is DeviceLostException) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error); }
            if (ready is null) {
                successor.Error = error?.Message ?? "The build produced no pipelines.";
                EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine($"[world.shaders: failed program={successor.Request.Name} error={successor.Error}]");
                continue;
            }
            if (successor.Ready is { } grown) { m_shadeRetired.Add(grown); }
            successor.Ready = ready;
            EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine($"[world.shaders: specialized program={ready.Request.Name} identity={ready.Request.Identity[..12]} kernels={KernelsOf(ready: ready.Ready)} successor=true]");
        }
        foreach (var unit in ShadeUnitsNow()) {
            if (!unit.StandsIn) { continue; }
            var owned = OwnedBy(unit);

            if ((owned.Length == 0) || !owned.All(identity => m_shadeSuccessors.TryGetValue(identity, out var successor) && successor.Whole)) { continue; }
            foreach (var identity in owned) {
                m_shadeBuilds[identity] = m_shadeSuccessors[identity];
                m_shadeSuccessors.Remove(identity);
            }
            RetireShadeBuild(unit, park: true);
            EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine($"[world.shaders: replaced boot unit programs={owned.Length}]");
            changed = true;
        }
        return changed;
    }
    // The kernels each program's uses record it with, as readiness bits: the views kernel of the binning the residency
    // shades with, the glass kernel for a program glass runs (palette glass materials and host glass draws' own), and the
    // particle kernel for a program an emitter's particles shade with.
    private Func<string, uint> ShadeNeeds(SdfFrame frame, bool bins) {
        var views = SdfShadeKernels.ReadyOf(kernel: (bins ? SdfKernel.ViewsShade : SdfKernel.Views));
        var glass = m_tables!.GlassShadeIdentities(frame: frame, views: frame.ShadeBindings());
        // The particle programs as StartShade last took them (m_shadeParticles), a handful at most.
        var particles = m_shadeParticles;

        return identity => {
            var need = (glass.Contains(identity) ? (views | SdfShadeKernels.ReadyOf(kernel: SdfKernel.Glass)) : views);

            for (var index = 0; (index < particles.Length); index++) {
                if (!string.Equals(a: particles[index].Identity, b: identity, comparisonType: StringComparison.Ordinal)) { continue; }
                // A program that shades no pixel (it authors a particle phase alone) needs no views or glass kernel.
                return ((ShadesPixels(program: particles[index]) ? need : 0u) | SdfShadeKernels.ReadyOf(kernel: SdfKernel.Particles));
            }
            return need;
        };
    }
    // The stems of the kernels a set of readiness bits names, for a status line.
    private static string KernelsOf(uint ready) =>
        string.Join(separator: ',', values: SdfShadeKernels.Specialized.Where(kernel => ((SdfShadeKernels.ReadyOf(kernel: kernel) & ready) != 0u)).Select(SdfKernelSet.StemOf));
    /// <summary>Returns the kernel tier a views recording prices its plan at: none for a frame with no authored program,
    /// straight-line when every active program's published unit holds the views kernel of the recording's binning, the
    /// interpreter otherwise (some pixels of a program whose unit lacks that kernel interpret).</summary>
    /// <param name="binned">Whether the recording shades in bins (the binned views kernel) or unsplit.</param>
    /// <returns>The tier.</returns>
    internal SdfShadeTier ShadeTierOf(bool binned) =>
        (m_shadeActive.Length == 0) ? SdfShadeTier.Neutral
            : ((binned ? m_shadeComplete.Binned : m_shadeComplete.Views) && !m_shadeLevers.Interpret) ? SdfShadeTier.Straight : SdfShadeTier.Interpreted;
    // Whether every view binds what the active set was last derived with (SdfFrame.ShadeBindingsStand), recording what each
    // binds now when one does not: a view taking or dropping a program of its own changes the active programs.
    private bool ShadeViewsStand(SdfFrame frame) {
        if (frame.ShadeBindingsStand(held: m_shadeViews)) { return true; }
        m_shadeViews = frame.ShadeBindings();

        return false;
    }

    // Whether a program authors a phase a pixel runs (its surface, light, compose or ink), which only the views and glass
    // kernels execute.
    private static bool ShadesPixels(SdfShadeProgram program) =>
        program.Authors(phase: SdfShadePhase.Surface) || program.Authors(phase: SdfShadePhase.Light) ||
        program.Authors(phase: SdfShadePhase.Compose) || program.Authors(phase: SdfShadePhase.Ink);
    // The readiness bits a unit's programs' uses need together.
    private static uint NeedOf(IReadOnlyList<SdfShadeProgram> programs, Func<string, uint> needs) {
        var need = 0u;

        foreach (var program in programs) { need |= needs(program.Identity); }
        return need;
    }
    // The residency's distinct units: the boot unit once, however many programs it holds.
    private IEnumerable<ShadeBuild> ShadeUnits() => m_shadeBuilds.Values.Distinct();
    // The distinct units for the walk every frame makes, refilled in place so a steady frame allocates nothing; a unit
    // stamped with the walk's number is already listed. Not reentrant: the list is the walk's until the next call.
    private List<ShadeBuild> ShadeUnitsNow() {
        m_shadeUnitWalk++;
        m_shadeUnitsNow.Clear();
        foreach (var entry in m_shadeBuilds.Values) {
            if (entry.Walk == m_shadeUnitWalk) { continue; }
            entry.Walk = m_shadeUnitWalk;
            m_shadeUnitsNow.Add(item: entry);
        }
        return m_shadeUnitsNow;
    }
    // The identities of the wanted programs a unit holds.
    private string[] OwnedBy(ShadeBuild entry) => [.. m_shadeBuilds.Where(pair => ReferenceEquals(pair.Value, entry)).Select(pair => pair.Key)];
    // A parked unit for a request, taken back when it holds every kernel the request specializes.
    private ShadeBuild? TakeParked(SdfShadeKernels request) {
        if (!m_shadeParked.TryPeek(hash: request.Identity, value: out var parked) || ((parked.Ready & request.Ready) != request.Ready)) { return null; }
        _ = m_shadeParked.TryTake(hash: request.Identity, value: out parked);
        EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine($"[world.shaders: specialized program={request.Name} identity={request.Identity[..12]} kernels={KernelsOf(ready: parked.Ready)} parked=true]");
        return new ShadeBuild(parked.Request) { Ready = parked, Started = true, Need = request.Ready };
    }

    private bool StartShadeBuild(IGpuDeviceContext device, ShadeBuild entry) {
        var catalog = m_pipelines.Catalog;
        if (!catalog.TryReserveSpecialization()) { return false; }
        try {
            var target = LoadedTarget();
            var request = entry.Started ? new SdfShadeKernels(entry.Request.Programs, m_kernels, ready: entry.Request.Ready | entry.Need, omitPaints: entry.Request.OmitPaints, omitLayers: entry.Request.OmitLayers) : entry.Request;
            var boot = entry.Boot;
            EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine($"[world.shaders: compiling program={request.Name} target={target} boot={boot} automatic-fallback=interpreted]");
            entry.Build.Start(async token => {
                try {
                    return await (boot
                        ? SdfShadePipelines.BuildBootAsync(request, catalog.ShadeCompiler, target, catalog.Pipelines, device, token)
                        : SdfShadePipelines.BuildAsync(request, catalog.ShadeCompiler, target, catalog.Pipelines, device, token)).ConfigureAwait(false);
                } finally { catalog.ReleaseSpecialization(); }
            });
            entry.Request = request;
            entry.Started = true;
            return true;
        } catch {
            catalog.ReleaseSpecialization();
            throw;
        }
    }

    private void RetireShadeBuild(ShadeBuild entry, bool park) {
        m_pipelines.Catalog.RetiredBuilds.Retire(entry.Build.Detach(), static result => result.Dispose());
        if (entry.Ready is not { } ready) { return; }
        if (park) { ParkShadeUnit(ready); } else { m_shadeRetired.Add(ready); }
    }
    private void ParkShadeUnit(SdfShadePipelines unit) {
        if (m_shadeParked.TryPeek(hash: unit.Request.Identity, value: out var held) && ((held.Ready & unit.Ready) == unit.Ready)) {
            _ = m_shadeParked.TryGet(hash: unit.Request.Identity, value: out _);
            m_shadeRetired.Add(unit);
            return;
        }
        m_shadeParked.Set(hash: unit.Request.Identity, value: unit);
    }

    private void PublishShadeStatus() {
        Volatile.Write(ref m_shadeStatus, [.. m_shadeBuilds.Select(pair => (Identity: pair.Key, Entry: pair.Value)).Select(p =>
            new SdfShadeStatus(p.Identity, p.Entry.Request.Programs.FirstOrDefault(program => program.Identity == p.Identity)?.Name ?? p.Entry.Request.Name,
                m_interpretShade ? "interpreted" : p.Entry.Build.IsPending ? "compiling" : p.Entry.Ready is not null ? "specialized" : p.Entry.Error is not null ? "failed" : "queued", p.Entry.Error,
                p.Entry.Ready?.Statistics() ?? []))]);

        var compiling = 0;
        var queued = 0;

        // A successor counts while it builds: until it replaces its stand-in, the frame is not shaded by its final kernels.
        foreach (var entry in ShadeUnits().Concat(m_shadeSuccessors.Values)) {
            if (entry.Build.IsPending) { compiling++; } else if ((entry.Ready is null) && (entry.Error is null)) { queued++; }
        }

        var summary = (compiling, queued) switch {
            (> 0, > 0) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{compiling} compiling, {queued} queued"),
            (> 0, 0) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{compiling} compiling"),
            (0, > 0) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{queued} queued"),
            _ => (string?)null,
        };

        Volatile.Write(ref m_shadePendingSummary, summary);
    }

    internal SdfShadePipelines[] ShadeSelection => m_shadeSelection;
    internal SdfShadeTier ShadeTier => m_shadeTier;
    internal IGpuComputePipeline ShadeFallback(SdfKernel kernel) => m_tables!.Pipeline(m_shadeTier == SdfShadeTier.Neutral ? PlainOf(kernel) : kernel);
    internal IGpuComputePipeline ShadePlain(SdfKernel kernel) => m_tables!.Pipeline(PlainOf(kernel));
    private static SdfKernel PlainOf(SdfKernel kernel) => kernel switch {
        SdfKernel.Views => SdfKernel.ViewsPlain,
        SdfKernel.Particles => SdfKernel.ParticlesPlain,
        SdfKernel.Glass => SdfKernel.GlassPlain,
        SdfKernel.ViewsShade => SdfKernel.ViewsShadePlain,
        _ => throw new ArgumentOutOfRangeException(nameof(kernel), kernel, "Not a shading kernel."),
    };

    private void ReleaseShadePipelines() {
        foreach (var entry in ShadeUnits().Concat(m_shadeSuccessors.Values)) { RetireShadeBuild(entry, park: false); }
        m_shadeBuilds.Clear();
        m_shadeSuccessors.Clear();
        m_shadeBooted = false;
        m_shadeParked.Clear();
        foreach (var retired in m_shadeRetired) { retired.Dispose(); }
        m_shadeRetired.Clear();
        m_shadeKey = null;
        m_shadeInterpreter = null;
        m_shadeViews = [];
        m_shadeParticles = [];
        m_shadeActive = [];
        m_shadeActiveIdentities.Clear();
        m_shadeComplete = default;
        Volatile.Write(ref m_shadePendingSummary, null);
        m_shadeSelection = [];
        m_shadeTier = SdfShadeTier.Neutral;
        m_shadesInBins = false;
    }
}
