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
    // One program's specialization. A program compiles only the kernels its uses record it with (Need: the views kernel of
    // the residency's binning, and the glass kernel where glass runs it), since each kernel is a whole views or glass stage
    // for the compiler and the driver; a use that needs another kernel later builds the unit again with it (Request, the
    // build pending or last started), the kernels the published unit holds joining their pipelines in the cache, and the
    // published unit stands until the larger one replaces it. Readiness is per kernel (SdfShadeKernels.ReadyOf), so a
    // kernel the unit lacks interprets the program's pixels meanwhile.
    private sealed class ShadeBuild(SdfShadeKernels request) {
        internal SdfShadeKernels Request = request;
        internal readonly BackgroundBuild<SdfShadePipelines> Build = new();
        internal SdfShadePipelines? Ready;
        internal string? Error;
        internal bool Started;
        internal uint Need = request.Ready;

        // Whether the published unit holds every kernel the program's uses need.
        internal bool Whole => ((Ready is { } ready) && ((ready.Ready & Need) == Need));
    }

    // Retired specialized units kept warm across edits and reverts, keyed by SdfShadeKernels.Identity. Ownership is
    // strictly partitioned across m_shadeBuilds, m_shadeParked and m_shadeRetired: taking a parked unit back into
    // m_shadeBuilds skips eviction, evicting or clearing moves units into m_shadeRetired to wait for zero submission
    // pins, and ReleaseShadePipelines clears and disposes every set on device loss and teardown.
    private const int ParkedShadeCapacity = 32;

    private readonly Dictionary<string, ShadeBuild> m_shadeBuilds = new(StringComparer.Ordinal);
    private readonly ContentAddressedLruCache<string, SdfShadePipelines> m_shadeParked;
    private readonly List<SdfShadePipelines> m_shadeRetired = [];
    private string? m_shadeInterpreter;
    private (SdfProgram Scene, SdfShadeProgram? Default, bool Enabled, IReadOnlyList<SdfShadeProgram> Declared, SdfKernelSet Kernels, long HostGlass)? m_shadeKey;
    private SdfViewShade.Bindings?[] m_shadeViews = [];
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
            m_shadeSelection = levers.Interpret ? [] : [.. m_shadeBuilds.Values
                .Where(e => e.Ready is not null && m_shadeActiveIdentities.Contains(e.Request.Programs[0].Identity)).Select(e => e.Ready!)];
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
        if ((m_shadeKey != key) | !ShadeViewsStand(frame: frame)) {
            m_shadeKey = key;
            changed = true;
            m_shadeActive = frame.ShadePrograms ? SdfShadeHlsl.Canonical(frame.ShadingPrograms) : [];
            m_shadeActiveIdentities = m_shadeActive.Select(p => p.Identity).ToHashSet(StringComparer.Ordinal);
            var interpreter = SdfShadeKernels.InterpreterOf(m_kernels);
            if (!string.Equals(a: m_shadeInterpreter, b: interpreter, comparisonType: StringComparison.Ordinal)) {
                m_shadeParked.Clear();
                m_shadeInterpreter = interpreter;
            }
            var wanted = SdfShadeHlsl.Canonical(m_shadeActive.Concat(frame.ShadeDeclared));
            var identities = wanted.Select(p => p.Identity).ToHashSet(StringComparer.Ordinal);
            foreach (var (identity, entry) in m_shadeBuilds.ToArray()) {
                if (identities.Contains(identity) && entry.Request.Interpreter == interpreter) { continue; }
                RetireShadeBuild(entry, park: (entry.Request.Interpreter == interpreter));
                m_shadeBuilds.Remove(identity);
            }
            var needs = ShadeNeeds(frame: frame, bins: levers.Bins);
            foreach (var program in wanted) {
                if (m_shadeBuilds.ContainsKey(program.Identity)) { continue; }
                var need = needs(program.Identity);
                var request = new SdfShadeKernels([program], m_kernels, ready: need);

                if (m_shadeParked.TryPeek(hash: request.Identity, value: out var parked) && ((parked.Ready & need) == need)) {
                    _ = m_shadeParked.TryTake(hash: request.Identity, value: out parked);
                    m_shadeBuilds.Add(program.Identity, new ShadeBuild(parked.Request) { Ready = parked, Started = true, Need = need });
                    Console.Error.WriteLine($"[world.shaders: specialized program={program.Name} identity={program.Identity[..12]} kernels={KernelsOf(ready: parked.Ready)} parked=true]");
                } else {
                    m_shadeBuilds.Add(program.Identity, new ShadeBuild(request));
                }
            }
        }
        foreach (var entry in m_shadeBuilds.Values) {
            if (!entry.Build.TryTake(result: out var ready, error: out var error)) { continue; }
            changed = true;
            if (error is DeviceLostException) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error); }
            if (ready is null) {
                entry.Error = error?.Message ?? "The build produced no pipelines.";
                Console.Error.WriteLine($"[world.shaders: failed program={entry.Request.Programs[0].Name} error={entry.Error}]");
            } else {
                // A unit built again with more kernels replaces the one it grew from, which retires once no recording pins it.
                if (entry.Ready is { } grown) { m_shadeRetired.Add(grown); }
                entry.Ready = ready;
                Console.Error.WriteLine($"[world.shaders: specialized program={entry.Request.Programs[0].Name} identity={entry.Request.Programs[0].Identity[..12]} kernels={KernelsOf(ready: ready.Ready)}]");
            }
        }
        // What each program's uses need follows the binning and which programs glass runs; a unit that lacks a kernel its
        // uses need now is built again with it, the kernels it holds joining their pipelines in the cache.
        if (changed || (levers.Bins != m_shadeLevers.Bins)) {
            var needs = ShadeNeeds(frame: frame, bins: levers.Bins);
            foreach (var entry in m_shadeBuilds.Values) {
                var program = entry.Request.Programs[0];

                entry.Need = needs(program.Identity);
                if (!entry.Started) {
                    if (entry.Request.Ready != entry.Need) { entry.Request = new SdfShadeKernels([program], m_kernels, ready: entry.Need); }
                    continue;
                }
                if (entry.Build.IsPending || (entry.Error is not null) || ((entry.Request.Ready & entry.Need) == entry.Need)) { continue; }
                entry.Request = new SdfShadeKernels([program], m_kernels, ready: (entry.Request.Ready | entry.Need));
                StartShadeBuild(device, entry);
                changed = true;
            }
        }

        // Every active program starts at once, visible ones first: the compile turnstile (ShaderCompileTurns) already bounds
        // how many tools run together, so holding the rest back for the slowest compile of an earlier wave only leaves
        // cores idle while the interpreter shades. Unused declarations, which only warm the cache, start once no active
        // program's build is queued or pending; demand is reconsidered meanwhile, so a declaration the camera turns to
        // joins the active set.
        // The queueing's closures live in their own method: the compiler may allocate a method's closure environment at its
        // entry, which would charge every frame, changed or not.
        if (changed && m_shadeBuilds.Values.Any(e => !e.Started)) { StartQueuedShadeBuilds(device: device, frame: frame); }
        return changed;
    }
    private void StartQueuedShadeBuilds(IGpuDeviceContext device, SdfFrame frame) {
        var visible = m_tables!.VisibleShadePrograms(frame);
        int Priority(ShadeBuild entry) => visible.Contains(entry.Request.Programs[0].Identity) ? 0 : m_shadeActiveIdentities.Contains(entry.Request.Programs[0].Identity) ? 1 : 2;
        var queued = m_shadeBuilds.Values.Where(e => !e.Started).OrderBy(Priority).ToArray();
        var activeWaits = queued.Any(e => Priority(e) < 2) || m_shadeBuilds.Values.Any(e => e.Build.IsPending && Priority(e) < 2);
        foreach (var entry in queued.Where(e => (Priority(e) < 2) || !activeWaits)) {
            entry.Started = true;
            StartShadeBuild(device, entry);
        }
    }

    // The kernels each program's uses record it with, as readiness bits: the views kernel of the binning the residency
    // shades with, and the glass kernel for a program glass runs (palette glass materials and host glass draws' own).
    private Func<string, uint> ShadeNeeds(SdfFrame frame, bool bins) {
        var views = SdfShadeKernels.ReadyOf(kernel: (bins ? SdfKernel.ViewsShade : SdfKernel.Views));
        var glass = m_tables!.GlassShadeIdentities(frame: frame, views: frame.ShadeBindings());

        return identity => (glass.Contains(identity) ? (views | SdfShadeKernels.ReadyOf(kernel: SdfKernel.Glass)) : views);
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

    private void StartShadeBuild(IGpuDeviceContext device, ShadeBuild entry) {
        var catalog = m_pipelines.Catalog;
        var target = LoadedTarget();
        Console.Error.WriteLine($"[world.shaders: compiling program={entry.Request.Programs[0].Name} target={target} automatic-fallback=interpreted]");
        entry.Build.Start(token => SdfShadePipelines.BuildAsync(entry.Request, catalog.ShadeCompiler, target, catalog.Pipelines, device, token));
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
        Volatile.Write(ref m_shadeStatus, [.. m_shadeBuilds.Values.Select(e =>
            new SdfShadeStatus(e.Request.Programs[0].Identity, e.Request.Programs[0].Name,
                m_interpretShade ? "interpreted" : e.Build.IsPending ? "compiling" : e.Ready is not null ? "specialized" : e.Error is not null ? "failed" : "queued", e.Error,
                e.Ready?.Statistics() ?? []))]);

        var compiling = 0;
        var queued = 0;

        foreach (var entry in m_shadeBuilds.Values) {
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
        SdfKernel.Glass => SdfKernel.GlassPlain,
        SdfKernel.ViewsShade => SdfKernel.ViewsShadePlain,
        _ => throw new ArgumentOutOfRangeException(nameof(kernel), kernel, "Not a shading kernel."),
    };

    private void ReleaseShadePipelines() {
        foreach (var entry in m_shadeBuilds.Values) { RetireShadeBuild(entry, park: false); }
        m_shadeBuilds.Clear();
        m_shadeParked.Clear();
        foreach (var retired in m_shadeRetired) { retired.Dispose(); }
        m_shadeRetired.Clear();
        m_shadeKey = null;
        m_shadeInterpreter = null;
        m_shadeViews = [];
        m_shadeActive = [];
        m_shadeActiveIdentities.Clear();
        m_shadeComplete = default;
        Volatile.Write(ref m_shadePendingSummary, null);
        m_shadeSelection = [];
        m_shadeTier = SdfShadeTier.Neutral;
        m_shadesInBins = false;
    }
}
