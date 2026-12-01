using Puck.Abstractions.Gpu;
using Puck.Hosting;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>The execution state of one admitted shading program on a residency.</summary>
/// <param name="Identity">The program identity.</param>
/// <param name="Name">The author name.</param>
/// <param name="State">Specialized, compiling, queued, interpreted or failed. Pending programs keep their interpreter.</param>
/// <param name="Error">The latest build failure, if any.</param>
public sealed record SdfShadeStatus(string Identity, string Name, string State, string? Error);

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
    private sealed class ShadeBuild(SdfShadeKernels request) {
        internal readonly SdfShadeKernels Request = request;
        internal readonly BackgroundBuild<SdfShadePipelines> Build = new();
        internal SdfShadePipelines? Ready;
        internal string? Error;
        internal bool Started;
    }

    private readonly Dictionary<string, ShadeBuild> m_shadeBuilds = new(StringComparer.Ordinal);
    private readonly List<SdfShadePipelines> m_shadeRetired = [];
    private (SdfProgram Scene, SdfShadeProgram? Default, bool Enabled, IReadOnlyList<SdfShadeProgram> Declared, SdfKernelSet Kernels)? m_shadeKey;
    private SdfViewShade.Bindings?[] m_shadeViews = [];
    private SdfShadeProgram[] m_shadeActive = [];
    private HashSet<string> m_shadeActiveIdentities = new(StringComparer.Ordinal);
    private bool m_shadeComplete;
    private SdfShadeStatus[] m_shadeStatus = [];
    private string? m_shadePendingSummary;
    private SdfShadePipelines[] m_shadeSelection = [];
    private volatile bool m_interpretShade;
    private volatile bool m_binShade = true;
    private bool m_shadesInBins;
    private bool m_shadesWhole = true;
    private (bool Interpret, bool Bins) m_shadeLevers = (false, true);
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
        for (var i = m_shadeRetired.Count - 1; i >= 0; i--) {
            if (m_shadeRetired[i].Pins != 0) { continue; }
            m_shadeRetired[i].Dispose();
            m_shadeRetired.RemoveAt(i);
        }
        var changed = false;
        var key = (frame.Program, frame.ShadeDefault, frame.ShadePrograms, frame.ShadeDeclared, m_kernels);
        if ((m_shadeKey != key) | !ShadeViewsStand(frame: frame)) {
            m_shadeKey = key;
            changed = true;
            m_shadeActive = frame.ShadePrograms ? SdfShadeHlsl.Canonical(frame.ShadingPrograms) : [];
            m_shadeActiveIdentities = m_shadeActive.Select(p => p.Identity).ToHashSet(StringComparer.Ordinal);
            var interpreter = SdfShadeKernels.InterpreterOf(m_kernels);
            var wanted = SdfShadeHlsl.Canonical(m_shadeActive.Concat(frame.ShadeDeclared));
            var identities = wanted.Select(p => p.Identity).ToHashSet(StringComparer.Ordinal);
            foreach (var (identity, entry) in m_shadeBuilds.ToArray()) {
                if (identities.Contains(identity) && entry.Request.Interpreter == interpreter) { continue; }
                RetireShadeBuild(entry);
                m_shadeBuilds.Remove(identity);
            }
            foreach (var program in wanted) {
                if (!m_shadeBuilds.ContainsKey(program.Identity)) {
                    m_shadeBuilds.Add(program.Identity, new ShadeBuild(new SdfShadeKernels([program], m_kernels)));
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
                entry.Ready = ready;
                Console.Error.WriteLine($"[world.shaders: specialized program={entry.Request.Programs[0].Name} identity={entry.Request.Programs[0].Identity[..12]}]");
            }
        }

        // Visible programs get the first wave; other active programs follow, then unused declarations. Demand is
        // reconsidered while a wave is pending so turning the camera changes the next wave's order.
        if (changed && m_shadeBuilds.Values.Any(e => !e.Started)) {
            var queued = m_shadeBuilds.Values.Where(e => !e.Started).ToArray();
            var visible = m_tables!.VisibleShadePrograms(frame);
            int Priority(ShadeBuild entry) => visible.Contains(entry.Request.Programs[0].Identity) ? 0 : m_shadeActiveIdentities.Contains(entry.Request.Programs[0].Identity) ? 1 : 2;
            var next = queued.Min(Priority);
            if (!m_shadeBuilds.Values.Any(e => e.Build.IsPending && Priority(e) < next)) {
                foreach (var entry in queued.Where(e => Priority(e) == next)) {
                    entry.Started = true;
                    StartShadeBuild(device, entry);
                    changed = true;
                }
            }
        }

        var levers = (Interpret: m_interpretShade, Bins: m_binShade);
        if (changed || levers != m_shadeLevers) {
            m_shadeSelection = levers.Interpret ? [] : [.. m_shadeBuilds.Values
                .Where(e => e.Ready is not null && m_shadeActiveIdentities.Contains(e.Request.Programs[0].Identity)).Select(e => e.Ready!)];
            m_shadeComplete = m_shadeActive.All(p => m_shadeBuilds.TryGetValue(p.Identity, out var entry) && entry.Ready is not null);
            PublishShadeStatus();
            // Re-render shading once on publication. Histories and geometry remain in place; the tier diagnostic and
            // a standing pass both see the new kernels on the first produced frame after arrival.
            m_tables!.InvalidateShadeSelection();
        }
        m_shadeLevers = levers;
        m_shadeTier = m_shadeActive.Length == 0 ? SdfShadeTier.Neutral
            : m_shadeComplete && !levers.Interpret ? SdfShadeTier.Straight : SdfShadeTier.Interpreted;
        m_shadesWhole = m_shadeActive.Length == 0 || levers.Interpret || m_shadeComplete;
        m_shadesInBins = levers.Bins && m_shadeActive.Length != 0;
        m_tables!.PublishShadeSelection(frame, m_shadeSelection);
    }

    // Whether every view binds what the active set was last derived with (SdfFrame.ShadeBindingsOf), recording what each
    // binds now when one does not: a view taking or dropping a program of its own changes the active programs.
    private bool ShadeViewsStand(SdfFrame frame) {
        var stands = (m_shadeViews.Length == frame.Views.Count);

        for (var view = 0; (stands && (view < frame.Views.Count)); view++) {
            stands = ReferenceEquals(objA: m_shadeViews[view], objB: frame.ShadeBindingsOf(view: view));
        }
        if (!stands) {
            m_shadeViews = new SdfViewShade.Bindings?[frame.Views.Count];
            for (var view = 0; (view < frame.Views.Count); view++) { m_shadeViews[view] = frame.ShadeBindingsOf(view: view); }
        }

        return stands;
    }

    private void StartShadeBuild(IGpuDeviceContext device, ShadeBuild entry) {
        var catalog = m_pipelines.Catalog;
        var target = LoadedTarget();
        Console.Error.WriteLine($"[world.shaders: compiling program={entry.Request.Programs[0].Name} target={target} automatic-fallback=interpreted]");
        entry.Build.Start(token => SdfShadePipelines.BuildAsync(entry.Request, catalog.ShadeCompiler, target, catalog.Pipelines, device, token));
    }

    private void RetireShadeBuild(ShadeBuild entry) {
        m_pipelines.Catalog.RetiredBuilds.Retire(entry.Build.Detach(), static result => result.Dispose());
        if (entry.Ready is { } ready) { m_shadeRetired.Add(ready); }
    }

    private void PublishShadeStatus() {
        Volatile.Write(ref m_shadeStatus, [.. m_shadeBuilds.Values.Select(e =>
            new SdfShadeStatus(e.Request.Programs[0].Identity, e.Request.Programs[0].Name,
                m_interpretShade ? "interpreted" : e.Ready is not null ? "specialized" : e.Build.IsPending ? "compiling" : e.Error is not null ? "failed" : "queued", e.Error))]);

        var compiling = 0;
        var queued = 0;

        foreach (var entry in m_shadeBuilds.Values) {
            if (entry.Ready is not null) { continue; }
            if (entry.Build.IsPending) { compiling++; } else if (entry.Error is null) { queued++; }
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
        foreach (var entry in m_shadeBuilds.Values) { RetireShadeBuild(entry); }
        m_shadeBuilds.Clear();
        foreach (var retired in m_shadeRetired) { retired.Dispose(); }
        m_shadeRetired.Clear();
        m_shadeKey = null;
        m_shadeViews = [];
        m_shadeActive = [];
        m_shadeActiveIdentities.Clear();
        m_shadeComplete = false;
        Volatile.Write(ref m_shadePendingSummary, null);
        m_shadeSelection = [];
        m_shadeTier = SdfShadeTier.Neutral;
        m_shadesInBins = false;
    }
}
