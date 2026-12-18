using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Assets;
using Puck.Hosting;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>The execution state of one admitted shading program on a residency.</summary>
/// <param name="Identity">The program identity.</param>
/// <param name="Name">The author name.</param>
/// <param name="State">Specialized; standing (shaded by a unit that serves the frame while the program's exact unit
/// builds behind it); compiling, queued, interpreted or failed. Pending programs keep their interpreter.</param>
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
    // first planned (SdfShadePipelines.BuildAsync), so a cold boot compiles and translates one kernel a specialized
    // kernel rather than one a program. A unit compiles only the kernels its programs' uses record them with (Need: the
    // views kernel of the residency's binning, the glass kernel where glass runs one, the particle kernel for an emitter's
    // program), since each kernel is a whole views or glass stage for the compiler and the driver. Readiness is per kernel
    // (SdfShadeKernels.ReadyOf), so a kernel the unit lacks interprets its programs' pixels meanwhile.
    //
    // A unit is built once. It stays in service for as long as it serves the frame (Keeps, the one door of that rule), and
    // stands in for its programs while it is not exactly the unit the frame asks for: a boot unit, whose arms share one
    // light walk, so the compiler keeps every arm's values live across it and it runs at a lower occupancy than any arm
    // alone; a unit that compiled fewer omissions than the frame proves now; or one that lacks a kernel its uses need now.
    // Each of a stand-in's programs builds its exact unit behind it (m_shadeSuccessors, PlanBehind), and once every one is
    // whole they replace it in one publication (ReplaceStandIns), so no program is ever shaded by two units and no pixel
    // interprets while a unit that serves it stands.
    private sealed class ShadeBuild(SdfShadeKernels request, bool boot = false) {
        internal SdfShadeKernels Request = request;
        // Never started until StartShadeBuild, the one door, gives it the build that runs on the composition's pool.
        internal BackgroundBuild<SdfShadePipelines> Build = new(jobs: null);

        internal SdfShadePipelines? Ready;
        internal string? Error;
        internal bool Started;

        internal bool Boot = boot;
        internal uint Need = request.Ready;

        // The last ShadeUnitsNow walk that listed the unit.
        internal long Walk;
        // Whether the build waits behind a unit in service (m_shadeSuccessors), so it starts after every other build.
        internal bool Behind;
        // Whether the build behind a unit is the unit's reserve, parked once built, rather than its successor.
        internal bool Reserves;

        // Whether the published unit holds every kernel the program's uses need.
        internal bool Whole => ((Ready is { } ready) && ((ready.Ready & Need) == Need));
    }

    // Retired specialized units kept warm across edits, reverts and changes of what a frame proves, keyed by
    // SdfShadeKernels.Identity. Ownership is strictly partitioned across m_shadeBuilds, m_shadeSuccessors, m_shadeParked
    // and m_shadeRetired: taking a parked unit back skips eviction, evicting or clearing moves units into m_shadeRetired to
    // wait for zero submission pins, and ReleaseShadePipelines clears and disposes every set on device loss and teardown.
    // The parked budget is this headroom plus two units a wanted identity (ParkShadeUnit): its reserve, and the unit a
    // change of proof set aside, so neither evicts the other's.
    private const int ParkedShadeCapacity = 32;

    // Each wanted program's unit in service, by program identity; the boot unit's programs share one entry.
    private readonly Dictionary<string, ShadeBuild> m_shadeBuilds = new(comparer: StringComparer.Ordinal);
    // The build behind each wanted program's unit in service, by program identity (PlanBehind): its successor, the exact
    // unit that replaces a stand-in once every program of the stand-in holds one that is whole (ReplaceStandIns), or its
    // reserve, which parks once built.
    private readonly Dictionary<string, ShadeBuild> m_shadeSuccessors = new(comparer: StringComparer.Ordinal);
    private readonly List<ShadeBuild> m_shadeUnitsNow = [];

    private long m_shadeUnitWalk;
    // Whether the residency planned its boot unit since its kernels last changed.
    private bool m_shadeBooted;
    private (long Released, int Room)? m_shadeWait;

    private readonly ContentAddressedLruCache<string, SdfShadePipelines> m_shadeParked;

    private readonly List<SdfShadePipelines> m_shadeRetired = [];

    private string? m_shadeInterpreter;
    // How many identities the residency wants units for, which sizes the parked budget.
    private int m_shadeWanted;
    private (SdfProgram Scene, bool Enabled, IReadOnlyList<SdfShadeProgram> Declared, SdfKernelSet Kernels,
        SdfWorldTables.ShadeBindings Bindings, SdfShadeVariant View, bool Bins)? m_shadeKey;

    // The particle programs the active set was last derived with (SdfFrame.ParticleProgramsStand).
    private SdfShadeProgram[] m_shadeParticles = [];
    private SdfShadeProgram[] m_shadeActive = [];
    private HashSet<string> m_shadeActiveIdentities = new(comparer: StringComparer.Ordinal);
    // The programs that had a published unit under the running kernels, which a frame that interprets them counts apart.
    private readonly HashSet<string> m_shadeHeld = new(comparer: StringComparer.Ordinal);

    // How many active programs' published units lack the unsplit views kernel and the binned one, and how many of each had a
    // published unit before (m_shadeHeld).
    private (int Views, int Binned, int ViewsHeld, int BinnedHeld) m_shadeLacking;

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
    // The pipeline set the binned views' kernels were last leased into while its frame waited (StartShadeWaiting).
    private SdfWorldPipelines? m_binnedViewsLeased;
    private SdfShadeTier m_shadeTier;

    /// <summary>Forces every program through the interpreter for comparison; builds continue.</summary>
    public bool InterpretShade { get => m_interpretShade; set => m_interpretShade = value; }
    /// <summary>Enables the views filter and tile bins.</summary>
    public bool BinShade { get => m_binShade; set => m_binShade = value; }
    /// <summary>Gets whether the views shade in bins now: <see cref="BinShade"/> is on and either a program or a
    /// coarse rate needs the bin lists.</summary>
    public bool ShadesInBins => m_shadesInBins;
    /// <summary>Gets a thread-safe snapshot of individual build states.</summary>
    public IReadOnlyList<SdfShadeStatus> ShadeStatus => Volatile.Read(location: ref m_shadeStatus);
    /// <summary>Names any shading-program specialization builds still compiling or queued, even while the interpreter
    /// lever is active, or <see langword="null"/> when none are. Safe to read from any thread.</summary>
    public string? ShadePendingSummary => Volatile.Read(location: ref m_shadePendingSummary);
    /// <summary>Gets whether every active program has its kernels, or the interpreter was explicitly selected.</summary>
    public bool ShadesWhole => m_shadesWhole;

    // The only publication door. All pipelines are built off-thread, and the immutable selection and material flags
    // are taken together at this boundary. A recording pins every selected unit before receiving a native handle.
    private void PrepareShade(SdfFrame frame, IGpuDeviceContext device) {
        var levers = (Interpret: m_interpretShade, Bins: m_binShade);
        var changed = StartShade(device: device, frame: frame, levers: levers) | m_shadeStartedWaiting;

        m_shadeStartedWaiting = false;
        if (changed || (levers != m_shadeLevers)) {
            PlainUnit = ((!levers.Interpret && m_shadeBuilds.TryGetValue(key: SdfWorldTables.ShadeBindings.Plain, value: out var plain)) ? plain.Ready : null);
            m_shadeSelection = (levers.Interpret ? [] : [.. ShadeUnits()
                .Where(predicate: e => ((e.Ready is { } ready) && ready.Request.Programs.Any(predicate: p => m_shadeActiveIdentities.Contains(item: p.Identity)))).Select(selector: e => e.Ready!)]);
            m_shadeLacking = Lacking();
            m_shadesWhole = ((m_shadeActive.Length == 0) || levers.Interpret || m_shadeActive.All(predicate: p => (m_shadeBuilds.TryGetValue(key: p.Identity, value: out var entry) && entry.Whole)));
            PublishShadeStatus();
            // Re-render shading once on publication. Histories and geometry remain in place; the tier diagnostic and
            // a standing pass both see the new kernels on the first produced frame after arrival.
            m_tables!.InvalidateShadeSelection();
        }
        m_shadeLevers = levers;
        m_shadesInBins = (levers.Bins && ((m_shadeActive.Length != 0) || (frame.Settings.ViewsRate is { Interval: > 1 })));
        m_shadeTier = ShadeTierOf(binned: m_shadesInBins);
        if ((m_shadeTier == SdfShadeTier.Interpreted) && !levers.Interpret) {
            var work = SdfResidencyWork.ProcessWork;

            work.Count(kind: SdfResidencyWork.ShadeInterpretedFrames);
            work.Add(amount: (m_shadesInBins ? m_shadeLacking.Binned : m_shadeLacking.Views), kind: SdfResidencyWork.ShadeInterpretedPrograms);
            work.Add(amount: (m_shadesInBins ? m_shadeLacking.BinnedHeld : m_shadeLacking.ViewsHeld), kind: SdfResidencyWork.ShadeInterpretedHeld);
        }
        m_tables!.PublishShadeSelection(frame: frame, selection: m_shadeSelection);
    }
    // Starts the shade builds of a frame that waits on a pipeline its views record with (PrepareTables), so the compiles,
    // which need no device pipeline, run beside the driver's translation rather than after it. Publishes nothing: the
    // next PrepareShade publishes what this started. A frame that will shade in bins (as PrepareShade decides
    // ShadesInBins) also leases the binned views' kernels into its set (SdfWorldPasses.BinnedViewsKernels): a view's
    // package build asks for them only once the residency is ready, after the whole up-front set, so a cold driver would
    // translate the largest of them (the interpreted binned shade) only then, and the first view would wait for both in
    // turn. Leased here, the package's build joins the entries already translating.
    private void StartShadeWaiting(SdfFrame frame, IGpuDeviceContext device) {
        m_shadeStartedWaiting |= StartShade(device: device, frame: frame, levers: (Interpret: m_interpretShade, Bins: m_binShade));

        if (m_binShade && ((m_shadeActive.Length != 0) || (frame.Settings.ViewsRate is { Interval: > 1 })) && (m_tables is { } tables) &&
            !ReferenceEquals(objA: m_binnedViewsLeased, objB: tables.Pipelines)) {
            tables.Pipelines.RequestOnDemand(cache: m_pipelines.Catalog.Pipelines, device: device, kernels: SdfWorldPasses.BinnedViewsKernels);
            m_binnedViewsLeased = tables.Pipelines;
        }
    }
    // Plans every wanted program's build, takes the builds that finished and starts those not yet started. Returns whether
    // the set of builds or a finished build changed what a publication would hold.
    private bool StartShade(SdfFrame frame, IGpuDeviceContext device, (bool Interpret, bool Bins) levers) {
        if (m_shadeKey is null) { m_pipelines.Catalog.ObserveShading(residency: this); }
        for (var i = (m_shadeRetired.Count - 1); (i >= 0); i--) {
            if (m_shadeRetired[i].Pins != 0) { continue; }
            m_shadeRetired[i].Dispose();
            m_shadeRetired.RemoveAt(index: i);
        }
        var changed = false;
        var bindings = m_tables!.BindingsOf(frame: frame);
        var view = ((m_tables.DebugMode == 0) ? SdfShadeVariant.Final : SdfShadeVariant.Full);
        // A pending frame can start compilation while the preceding frame still owns the tables.
        // Its authored lights give a lower bound. PrepareShade reconciles again after PackFaceLights.
        if ((frame.Lights.Count <= SdfViewLights.UntiledLights) && (m_tables.Lights.Count <= SdfViewLights.UntiledLights)) {
            view |= SdfShadeVariant.Untiled;
        }
        var key = (frame.Program, frame.ShadePrograms, frame.ShadeDeclared, m_kernels, bindings, view, levers.Bins);

        if ((m_shadeKey != key) || !frame.ParticleProgramsStand(held: m_shadeParticles)) {
            m_shadeParticles = [.. frame.ParticlePrograms];
            m_shadeKey = key;
            changed = true;
            m_shadeActive = (frame.ShadePrograms ? SdfShadeHlsl.Canonical(programs: frame.ShadingPrograms) : []);
            m_shadeActiveIdentities = m_shadeActive.Select(selector: p => p.Identity).ToHashSet(comparer: StringComparer.Ordinal);
            var interpreter = SdfShadeKernels.InterpreterOf(kernels: m_kernels);

            if (!string.Equals(a: m_shadeInterpreter, b: interpreter, comparisonType: StringComparison.Ordinal)) {
                m_shadeParked.Clear();
                m_shadeInterpreter = interpreter;
                m_shadeBooted = false;
                m_shadeHeld.Clear();
            }
            var wanted = SdfShadeHlsl.Canonical(programs: m_shadeActive.Concat(second: frame.ShadeDeclared));
            var identities = wanted.Select(selector: p => p.Identity).ToHashSet(comparer: StringComparer.Ordinal);

            if (levers.Bins && (m_shadeActive.Length != 0) && (VariantOf(programs: []) != SdfShadeVariant.Full)) { identities.Add(item: SdfWorldTables.ShadeBindings.Plain); }
            m_shadeWanted = identities.Count;

            // Reconcile before taking a single completion, so no publication holds a unit that does not serve this frame:
            // every unit passes the one door (Keeps), and a program no longer wanted leaves the unit that holds it.
            foreach (var entry in ShadeUnits().ToArray()) {
                var owned = OwnedBy(entry: entry);
                var keeps = Keeps(entry: entry);

                foreach (var identity in owned) {
                    if (!keeps || !identities.Contains(item: identity)) { m_shadeBuilds.Remove(key: identity); }
                }
                if (keeps && owned.Any(predicate: identities.Contains)) { continue; }
                var same = SameInterpreter(request: entry.Request);

                if (!keeps && same && (entry.Ready is not null)) {
                    SdfResidencyWork.ProcessWork.Count(kind: SdfResidencyWork.ShadeDropped);
                    SdfResidencyWork.CountShadeMoved(moved: entry.Request.Variant & ~VariantOf(programs: entry.Request.Programs));
                }
                RetireShadeBuild(entry, park: same);
            }
            if (identities.Contains(item: SdfWorldTables.ShadeBindings.Plain) && !m_shadeBuilds.ContainsKey(key: SdfWorldTables.ShadeBindings.Plain)) {
                var plain = RequestOf([], ready: SdfShadeHlsl.ReadyViewsBinned);

                m_shadeBuilds.Add(key: SdfWorldTables.ShadeBindings.Plain, value: (TakeHeld(identity: SdfWorldTables.ShadeBindings.Plain, request: plain) ?? new ShadeBuild(plain)));
            }
            var needs = ShadeNeeds(bins: levers.Bins);
            var fresh = new List<SdfShadeProgram>();

            foreach (var program in wanted) {
                if (m_shadeBuilds.ContainsKey(key: program.Identity)) { continue; }
                if (TakeHeld(identity: program.Identity, request: RequestOf([program], ready: needs(program.Identity))) is { } held) {
                    m_shadeBuilds.Add(key: program.Identity, value: held);
                } else {
                    fresh.Add(item: program);
                }
            }
            if (!m_shadeBooted && (fresh.Count > 1)) {
                var need = NeedOf(needs: needs, programs: fresh);
                var request = RequestOf(fresh, ready: need);
                var unit = (TakeParked(request: request) ?? new ShadeBuild(request, boot: true));

                foreach (var program in fresh) { m_shadeBuilds.Add(key: program.Identity, value: unit); }
            } else {
                foreach (var program in fresh) { m_shadeBuilds.Add(key: program.Identity, value: new ShadeBuild(RequestOf([program], ready: needs(program.Identity)))); }
            }
            m_shadeBooted |= (wanted.Length != 0);
        }
        foreach (var entry in ShadeUnitsNow()) {
            if (!entry.Build.TryTake(result: out var ready, error: out var error)) { continue; }
            changed = true;
            if (error is DeviceLostException) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(source: error); }
            if (ready is null) {
                entry.Error = (error?.Message ?? "The build produced no pipelines.");
                EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: $"[world.shaders: failed program={entry.Request.Name} error={entry.Error}]");
                continue;
            }
            entry.Ready = ready;
            entry.Boot = false;
            EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: $"[world.shaders: specialized program={ready.Request.Name} identity={ready.Request.Identity[..12]} kernels={KernelsOf(ready: ready.Ready)}]");
            // A boot unit reused from the cache's hint holds only the programs it shares with its request; each program it
            // lacks is built in a unit of its own.
            if (ready.Request.Programs.Count < entry.Request.Programs.Count) {
                var held = ready.Request.Programs.Select(selector: p => p.Identity).ToHashSet(comparer: StringComparer.Ordinal);
                var needs = ShadeNeeds(bins: levers.Bins);

                foreach (var program in entry.Request.Programs) {
                    if (held.Contains(item: program.Identity)) { continue; }
                    if (m_shadeBuilds.TryGetValue(key: program.Identity, value: out var owner) && ReferenceEquals(objA: owner, objB: entry)) {
                        m_shadeBuilds[program.Identity] = new ShadeBuild(RequestOf([program], ready: needs(program.Identity)));
                    }
                }
                entry.Request = ready.Request;
            }
        }
        // What each unit's programs' uses need follows the binning and which programs glass runs. A queued unit is asked for
        // what they need; a published unit that lacks a kernel stands in while a unit holding it builds behind it.
        var needsChanged = (changed || (levers.Bins != m_shadeLevers.Bins));

        if (needsChanged) {
            var needs = ShadeNeeds(bins: levers.Bins);

            foreach (var entry in ShadeUnits()) {
                entry.Need = NeedOf(programs: entry.Request.Programs, needs: needs);
                if (!entry.Started && (entry.Request.Ready != entry.Need)) { entry.Request = RequestOf(entry.Request.Programs, ready: entry.Need); }
            }
        }
        // A build that lands behind a unit can plan the next one (a replaced stand-in's reserve) on a frame whose needs did
        // not change, so what the follow changed starts builds too.
        var followed = FollowStandIns(bins: levers.Bins, reconcile: needsChanged);

        changed |= followed;
        // Only launches consume slots. A delayed program stays on the interpreter and can gain priority on a later frame.
        if (needsChanged || followed || ((m_shadeWait is { } before) && (before != m_pipelines.Catalog.SpecializationRoom))) {
            changed |= StartQueuedShadeBuilds(device: device, frame: frame);
        }
        return changed;
    }
    private bool StartQueuedShadeBuilds(IGpuDeviceContext device, SdfFrame frame) {
        var queued = ShadeUnits().Concat(second: m_shadeSuccessors.Values).Where(predicate: static e => !e.Started).ToArray();

        m_shadeWait = null;
        if (queued.Length == 0) { return false; }
        var before = m_pipelines.Catalog.SpecializationRoom;

        if (before.Room == 0) { m_shadeWait = before; return false; }

        var visible = m_tables!.VisibleShadePrograms(frame: frame);
        // A build behind a unit comes last, a reserve after a successor: its program is already shaded by the unit in service.
        int Priority(ShadeBuild entry) => (entry.Behind ? (entry.Reserves ? 4 : 3) : ((entry.Request.Programs.Count == 0) ? 1 : (entry.Request.Programs.Any(predicate: p => visible.Contains(item: p.Identity)) ? 0 : (entry.Request.Programs.Any(predicate: p => m_shadeActiveIdentities.Contains(item: p.Identity)) ? 1 : 2))));
        var activeWaits = (queued.Any(predicate: e => (Priority(entry: e) < 2)) || ShadeUnits().Any(predicate: e => (e.Build.IsPending && (Priority(entry: e) < 2))));
        var started = false;

        foreach (var entry in queued.OrderBy(keySelector: Priority)) {
            if (activeWaits && (Priority(entry: entry) >= 2)) { break; }
            // An equal request may be in flight in another residency. Other programs can use the free turns.
            if (!StartShadeBuild(device: device, entry: entry)) {
                m_shadeWait = before;
                if (m_pipelines.Catalog.SpecializationRoom.Room == 0) { break; }
                continue;
            }
            started = true;
        }
        return started;
    }
    // The validity rule's one door, which every unit in service passes whenever what the frame proves changes (StartShade):
    // a unit published or building stays while it serves the frame under the running kernels (SdfShadeKernels.Serves), and
    // one queued or failed only while it is exactly the request the frame makes, since replacing it loses nothing.
    private bool Keeps(ShadeBuild entry) {
        var request = entry.Request;

        if (!SameInterpreter(request: request)) { return false; }
        var proved = VariantOf(programs: request.Programs);

        return (((entry.Ready is not null) || entry.Build.IsPending)
            ? request.Serves(proved: proved)
            : (request.Variant == SdfShadeKernels.VariantOf(ready: request.Ready, proved: proved)));
    }
    private bool SameInterpreter(SdfShadeKernels request) => string.Equals(a: request.Interpreter, b: m_shadeInterpreter, comparisonType: StringComparison.Ordinal);
    // Follows the builds behind the units in service (m_shadeSuccessors): takes their finished builds, parking each reserve;
    // plans again, when what the frame asks for changed, the build each program wants behind its unit; and puts each
    // stand-in's successors in its place once all are whole. Returns whether the builds or the publication changed.
    private bool FollowStandIns(bool reconcile, bool bins) {
        var landed = false;
        List<string>? reserved = null;

        foreach (var (identity, behind) in m_shadeSuccessors) {
            if (!behind.Build.TryTake(result: out var ready, error: out var error)) { continue; }
            landed = true;
            if (error is DeviceLostException) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(source: error); }
            if (ready is null) {
                behind.Error = (error?.Message ?? "The build produced no pipelines.");
                EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: $"[world.shaders: failed program={behind.Request.Name} error={behind.Error}]");
                continue;
            }
            behind.Ready = ready;
            EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: $"[world.shaders: specialized program={ready.Request.Name} identity={ready.Request.Identity[..12]} kernels={KernelsOf(ready: ready.Ready)} {(behind.Reserves ? "reserve" : "successor")}=true]");
            if (behind.Reserves) { (reserved ??= []).Add(item: identity); }
        }
        if (reserved is not null) {
            foreach (var identity in reserved) {
                _ = m_shadeSuccessors.Remove(key: identity, value: out var reserve);
                ParkShadeUnit(unit: reserve!.Ready!);
            }
        }
        if (!reconcile && !landed) { return false; }
        var changed = landed;

        if (reconcile) { changed |= PlanBehind(bins: bins); }
        // A stand-in replaced leaves an exact unit in service, which may want a reserve.
        if (ReplaceStandIns()) {
            _ = PlanBehind(bins: bins);
            changed = true;
        }
        return changed;
    }
    // Plans the build each wanted program wants behind its unit (TargetBehind), keeping a build behind that covers it and
    // retiring one that does not, or whose program no unit holds any longer. Returns whether any build behind changed.
    private bool PlanBehind(bool bins) {
        var changed = false;
        var needs = ShadeNeeds(bins: bins);
        List<string>? orphaned = null;

        foreach (var identity in m_shadeSuccessors.Keys) {
            if (!m_shadeBuilds.ContainsKey(key: identity)) { (orphaned ??= []).Add(item: identity); }
        }
        if (orphaned is not null) {
            foreach (var identity in orphaned) { RetireBehind(identity: identity); }
            changed = true;
        }
        foreach (var unit in ShadeUnits().ToArray()) {
            foreach (var identity in OwnedBy(entry: unit)) {
                var target = TargetBehind(identity: identity, unit: unit, needs: needs, reserves: out var reserves);

                if (m_shadeSuccessors.TryGetValue(key: identity, value: out var behind)) {
                    if ((target is not null) && behind.Request.Covers(request: target)) {
                        behind.Reserves = reserves;
                        behind.Need = target.Ready;
                        continue;
                    }
                    RetireBehind(identity: identity);
                    changed = true;
                }
                if (target is null) { continue; }
                var planned = (TakeParked(request: target) ?? new ShadeBuild(target));

                planned.Behind = true;
                planned.Reserves = reserves;
                m_shadeSuccessors.Add(key: identity, value: planned);
                changed = true;
                if (reserves) {
                    SdfResidencyWork.ProcessWork.Count(kind: SdfResidencyWork.ShadeReserves);
                    continue;
                }
                SdfResidencyWork.ProcessWork.Count(kind: SdfResidencyWork.ShadeSuccessors);
                // Which proofs moved, for a unit of one program whose binned kernel compiled a variant.
                if ((unit.Request.Programs.Count <= 1) && ((unit.Request.Ready & target.Ready & SdfShadeHlsl.ReadyViewsBinned) != 0u)) {
                    SdfResidencyWork.CountShadeMoved(moved: unit.Request.Variant ^ target.Variant);
                }
            }
        }
        return changed;
    }
    // The build a wanted identity wants behind its unit in service: none until the unit is published; its exact unit
    // (ExactOf) while the unit stands in (it holds several programs, or its published unit does not cover the exact one,
    // by variant or by kernels); once it is exact, for an active program or plain pixels, its reserve where it omits a
    // proof play can lose (SdfShadeKernels.PlayProofs) and no parked unit holds that reserve; none otherwise.
    private SdfShadeKernels? TargetBehind(string identity, ShadeBuild unit, Func<string, uint> needs, out bool reserves) {
        reserves = false;
        if (unit.Ready is not { } ready) { return null; }
        var exact = ExactOf(identity: identity, held: unit.Request.Programs, needs: needs);

        if ((unit.Request.Programs.Count > 1) || !ready.Request.Covers(request: exact)) { return exact; }
        if (((exact.Variant & SdfShadeKernels.PlayProofs) == 0) ||
            !(string.Equals(a: identity, b: SdfWorldTables.ShadeBindings.Plain, comparisonType: StringComparison.Ordinal) || m_shadeActiveIdentities.Contains(item: identity))) {
            return null;
        }
        var reserve = exact.Without(omissions: SdfShadeKernels.PlayProofs);

        if (ParkedHolds(request: reserve)) { return null; }
        reserves = true;
        return reserve;
    }
    // The request the frame makes for one wanted identity of a unit: plain pixels' or one program's.
    private SdfShadeKernels ExactOf(string identity, IReadOnlyList<SdfShadeProgram> held, Func<string, uint> needs) {
        if (string.Equals(a: identity, b: SdfWorldTables.ShadeBindings.Plain, comparisonType: StringComparison.Ordinal)) {
            return RequestOf([], ready: SdfShadeHlsl.ReadyViewsBinned);
        }
        foreach (var program in held) {
            if (string.Equals(a: program.Identity, b: identity, comparisonType: StringComparison.Ordinal)) { return RequestOf([program], ready: needs(identity)); }
        }
        throw new InvalidOperationException(message: $"A shade unit owns program '{identity}' without holding it.");
    }
    // Puts each stand-in's successors in its place, together, once every program it holds has one that is whole, and parks
    // it. Returns whether any stand-in was replaced.
    private bool ReplaceStandIns() {
        var replaced = false;

        // The walk's list is a copy, so a replacement may change m_shadeBuilds under it.
        foreach (var unit in ShadeUnitsNow()) {
            var owned = OwnedBy(entry: unit);

            if ((owned.Length == 0) || !owned.All(predicate: identity => (m_shadeSuccessors.TryGetValue(key: identity, value: out var successor) && !successor.Reserves && successor.Whole))) { continue; }
            foreach (var identity in owned) {
                _ = m_shadeSuccessors.Remove(key: identity, value: out var successor);
                successor!.Behind = false;
                m_shadeBuilds[identity] = successor;
            }
            RetireShadeBuild(unit, park: true);
            EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: $"[world.shaders: replaced stand-in program={unit.Request.Name} programs={owned.Length}]");
            replaced = true;
        }
        return replaced;
    }
    private void RetireBehind(string identity) {
        if (!m_shadeSuccessors.Remove(key: identity, value: out var behind)) { return; }
        RetireShadeBuild(behind, park: SameInterpreter(request: behind.Request));
    }
    // A unit for a request an identity without a unit in service wants: the build behind its retired unit when that build
    // covers the request (a reserve or a successor, compiling or built, promoted to serve), or a parked unit that holds it.
    private ShadeBuild? TakeHeld(string identity, SdfShadeKernels request) {
        if (m_shadeSuccessors.Remove(key: identity, value: out var behind)) {
            if ((behind.Error is null) && behind.Request.Covers(request: request)) {
                behind.Behind = false;
                behind.Reserves = false;
                behind.Need = request.Ready;
                return behind;
            }
            RetireShadeBuild(behind, park: SameInterpreter(request: behind.Request));
        }
        return TakeParked(request: request);
    }
    // The kernels each program's uses record it with, as readiness bits: the views kernel of the binning the residency
    // shades with, the glass kernel for a program glass runs (palette glass materials and host glass draws' own), and the
    // particle kernel for a program an emitter's particles shade with.
    private Func<string, uint> ShadeNeeds(bool bins) {
        var views = SdfShadeKernels.ReadyOf(kernel: (bins ? SdfKernel.ViewsShade : SdfKernel.Views));
        var glass = m_shadeKey!.Value.Bindings.Glass;
        // The particle programs as StartShade last took them (m_shadeParticles), a handful at most.
        var particles = m_shadeParticles;

        return identity => {
            var need = (glass.Contains(item: identity) ? views | SdfShadeKernels.ReadyOf(kernel: SdfKernel.Glass) : views);

            for (var index = 0; (index < particles.Length); index++) {
                if (!string.Equals(a: particles[index].Identity, b: identity, comparisonType: StringComparison.Ordinal)) { continue; }
                // A program that shades no pixel (it authors a particle phase alone) needs no views or glass kernel.
                return (ShadesPixels(program: particles[index]) ? need : 0u) | SdfShadeKernels.ReadyOf(kernel: SdfKernel.Particles);
            }
            return need;
        };
    }
    // The stems of the kernels a set of readiness bits names, for a status line.
    private static string KernelsOf(uint ready) =>
        string.Join(separator: ',', values: SdfShadeKernels.Specialized.Where(predicate: kernel => ((SdfShadeKernels.ReadyOf(kernel: kernel) & ready) != 0u)).Select(selector: SdfKernelSet.StemOf));

    /// <summary>Returns the kernel tier a views recording prices its plan at: none for a frame with no authored program,
    /// straight-line when every active program's published unit holds the views kernel of the recording's binning, the
    /// interpreter otherwise (some pixels of a program whose unit lacks that kernel interpret).</summary>
    /// <param name="binned">Whether the recording shades in bins (the binned views kernel) or unsplit.</param>
    /// <returns>The tier.</returns>
    internal SdfShadeTier ShadeTierOf(bool binned) =>
        ((m_shadeActive.Length == 0) ? SdfShadeTier.Neutral
            : (((((binned ? m_shadeLacking.Binned : m_shadeLacking.Views) == 0)) && !m_shadeLevers.Interpret) ? SdfShadeTier.Straight : SdfShadeTier.Interpreted));

    // How many active programs' published units lack each views kernel, and how many of those had a published unit before
    // under the running kernels; records the programs that hold one now.
    private (int Views, int Binned, int ViewsHeld, int BinnedHeld) Lacking() {
        var lacking = (Views: 0, Binned: 0, ViewsHeld: 0, BinnedHeld: 0);

        foreach (var program in m_shadeActive) {
            var ready = (m_shadeBuilds.TryGetValue(key: program.Identity, value: out var entry) ? entry.Ready : null);
            var held = m_shadeHeld.Contains(item: program.Identity);

            if (!(ready?.Holds(kernel: SdfKernel.Views) ?? false)) {
                lacking.Views++;
                lacking.ViewsHeld += (held ? 1 : 0);
            }
            if (!(ready?.Holds(kernel: SdfKernel.ViewsShade) ?? false)) {
                lacking.Binned++;
                lacking.BinnedHeld += (held ? 1 : 0);
            }
            if (ready is not null) { _ = m_shadeHeld.Add(item: program.Identity); }
        }
        return lacking;
    }
    private SdfShadeVariant VariantOf(IReadOnlyList<SdfShadeProgram> programs) {
        var key = m_shadeKey!.Value;

        if (m_pipelines.Catalog.CanCompileShade) { return key.Bindings.VariantOf(programs: programs, view: key.View); }
        // Prepared boot sets accept all views. Individual units also ship with both final walks.
        return (((programs.Count <= 1) && SdfShadeKernels.PreparedViews.Contains(value: key.View)) ? key.View : SdfShadeVariant.Full);
    }
    private SdfShadeKernels RequestOf(IReadOnlyList<SdfShadeProgram> programs, uint ready) =>
        new(programs, m_kernels, ready: ready, variant: VariantOf(programs: programs));
    // Whether a program authors a phase a pixel runs (its surface, light, compose or ink), which only the views and glass
    // kernels execute.
    private static bool ShadesPixels(SdfShadeProgram program) =>
        (program.Authors(phase: SdfShadePhase.Surface) || program.Authors(phase: SdfShadePhase.Light) ||
        program.Authors(phase: SdfShadePhase.Compose) || program.Authors(phase: SdfShadePhase.Ink));
    // The readiness bits a unit's programs' uses need together.
    private static uint NeedOf(IReadOnlyList<SdfShadeProgram> programs, Func<string, uint> needs) {
        if (programs.Count == 0) { return SdfShadeHlsl.ReadyViewsBinned; }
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
    private string[] OwnedBy(ShadeBuild entry) => [.. m_shadeBuilds.Where(predicate: pair => ReferenceEquals(objA: pair.Value, objB: entry)).Select(selector: pair => pair.Key)];
    // Whether a parked unit holds every kernel a request specializes, under its identity.
    private bool ParkedHolds(SdfShadeKernels request) =>
        (m_shadeParked.TryPeek(hash: request.Identity, value: out var parked) && ((parked.Ready & request.Ready) == request.Ready));
    // A parked unit for a request, taken back when it holds every kernel the request specializes.
    private ShadeBuild? TakeParked(SdfShadeKernels request) {
        if (!ParkedHolds(request: request) || !m_shadeParked.TryTake(hash: request.Identity, value: out var parked)) { return null; }
        EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: $"[world.shaders: specialized program={request.Name} identity={request.Identity[..12]} kernels={KernelsOf(ready: parked.Ready)} parked=true]");
        return new ShadeBuild(parked.Request) { Need = request.Ready, Ready = parked, Started = true };
    }
    // Every build starts here, once: a unit is never built again, and a unit holding more or other kernels builds behind it.
    private bool StartShadeBuild(IGpuDeviceContext device, ShadeBuild entry) {
        var catalog = m_pipelines.Catalog;
        var target = LoadedTarget();
        var request = entry.Request;
        var boot = entry.Boot;
        var build = new BackgroundBuild<SdfShadePipelines>(jobs: catalog.Jobs);

        if (!catalog.TryStartSpecialization(request: request, build: build, start: (width, token) =>
            SdfShadePipelines.BuildAsync(request: request, compiler: catalog.ShadeCompiler, target: target, cache: catalog.Pipelines, device: device, boot: boot, width: width, cancellationToken: token))) { return false; }
        EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: $"[world.shaders: compiling program={request.Name} target={target} boot={boot} automatic-fallback=interpreted]");
        entry.Build = build;
        entry.Started = true;
        return true;
    }
    private void RetireShadeBuild(ShadeBuild entry, bool park) {
        m_pipelines.Catalog.RetiredBuilds.Retire(build: entry.Build.Detach(), discard: static result => result.Dispose());
        if (entry.Ready is not { } ready) { return; }
        if (park) { ParkShadeUnit(unit: ready); } else { m_shadeRetired.Add(item: ready); }
    }
    private void ParkShadeUnit(SdfShadePipelines unit) {
        if (m_shadeParked.TryPeek(hash: unit.Request.Identity, value: out var held) && ((held.Ready & unit.Ready) == unit.Ready)) {
            _ = m_shadeParked.TryGet(hash: unit.Request.Identity, value: out _);
            m_shadeRetired.Add(item: unit);
            return;
        }
        m_shadeParked.Set(hash: unit.Request.Identity, value: unit);
        m_shadeParked.TrimTo(weight: (ParkedShadeCapacity + (2L * m_shadeWanted)));
    }
    private void PublishShadeStatus() {
        Volatile.Write(location: ref m_shadeStatus, value: [.. m_shadeBuilds.Select(selector: pair => (Identity: pair.Key, Entry: pair.Value)).Select(selector: p =>
            new SdfShadeStatus(Identity: ((p.Identity == SdfWorldTables.ShadeBindings.Plain) ? p.Entry.Request.Identity : p.Identity), Name: (p.Entry.Request.Programs.FirstOrDefault(predicate: program => (program.Identity == p.Identity))?.Name ?? p.Entry.Request.Name),
                State: (m_interpretShade ? "interpreted" : (p.Entry.Build.IsPending ? "compiling"
                    : ((p.Entry.Ready is not null) ? ((m_shadeSuccessors.TryGetValue(key: p.Identity, value: out var behind) && !behind.Reserves) ? "standing" : "specialized")
                    : ((p.Entry.Error is not null) ? "failed" : "queued")))), Error: p.Entry.Error,
                Kernels: (p.Entry.Ready?.Statistics() ?? [])))]);

        var compiling = 0;
        var queued = 0;

        // A build behind a unit counts while it builds: a successor until it replaces its stand-in, since the frame is not
        // yet shaded by its exact kernels, and a reserve, which compiles beside the frame all the same.
        foreach (var entry in ShadeUnits().Concat(second: m_shadeSuccessors.Values)) {
            if (entry.Build.IsPending) { compiling++; } else if ((entry.Ready is null) && (entry.Error is null)) { queued++; }
        }

        var summary = (compiling, queued) switch {
            ( > 0, > 0) => string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{compiling} compiling, {queued} queued"),
            ( > 0, 0) => string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{compiling} compiling"),
            (0, > 0) => string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{queued} queued"),
            _ => ((string?)null),
        };

        Volatile.Write(location: ref m_shadePendingSummary, value: summary);
    }

    internal SdfShadePipelines[] ShadeSelection => m_shadeSelection;
    internal SdfShadePipelines? PlainUnit { get; private set; }
    internal SdfShadeTier ShadeTier => m_shadeTier;

    internal IGpuComputePipeline ShadeFallback(SdfKernel kernel) => m_tables!.Pipeline(kernel: ((m_shadeTier == SdfShadeTier.Neutral) ? PlainOf(kernel: kernel) : kernel));
    internal IGpuComputePipeline ShadePlain(SdfKernel kernel) => m_tables!.Pipeline(kernel: PlainOf(kernel: kernel));

    private static SdfKernel PlainOf(SdfKernel kernel) => kernel switch {
        SdfKernel.Views => SdfKernel.ViewsPlain,
        SdfKernel.Particles => SdfKernel.ParticlesPlain,
        SdfKernel.Glass => SdfKernel.GlassPlain,
        SdfKernel.ViewsShade => SdfKernel.ViewsShadePlain,
        _ => throw new ArgumentOutOfRangeException(paramName: nameof(kernel), actualValue: kernel, message: "Not a shading kernel."),
    };
    private void ReleaseShadePipelines() {
        m_pipelines.Catalog.ForgetShading(residency: this);
        m_shadeWait = null;
        foreach (var entry in ShadeUnits().Concat(second: m_shadeSuccessors.Values)) { RetireShadeBuild(entry, park: false); }
        m_shadeBuilds.Clear();
        m_shadeSuccessors.Clear();
        m_shadeBooted = false;
        m_shadeParked.Clear();
        foreach (var retired in m_shadeRetired) { retired.Dispose(); }
        m_shadeRetired.Clear();
        m_shadeKey = null;
        m_shadeInterpreter = null;
        m_shadeWanted = 0;
        PlainUnit = null;
        m_shadeParticles = [];
        m_shadeActive = [];
        m_shadeActiveIdentities.Clear();
        m_shadeHeld.Clear();
        m_shadeLacking = default;
        Volatile.Write(location: ref m_shadePendingSummary, value: null);
        m_shadeSelection = [];
        m_shadeTier = SdfShadeTier.Neutral;
        m_shadesInBins = false;
    }
}
