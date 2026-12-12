using Puck.Abstractions.Gpu;
using Puck.Hosting;
using Puck.Shaders;

namespace Puck.SdfVm;

/// <summary>The single environment producer for each residency. Its acquired images precede its sky projection and
/// screen reduction, and every lighting consumer reads the same exported dependencies.</summary>
/// <param name="views">The existing view factory that starts each shared residency once per frame.</param>
public sealed class SdfSkyEnvironmentPasses(SdfWorldPasses views) : IRenderGraphPackageFactory, IDisposable {
    private readonly Dictionary<string, Registration> m_instances = new(comparer: StringComparer.Ordinal);
    private readonly Dictionary<string, EnvironmentCounter> m_counters = new(comparer: StringComparer.Ordinal);
    private readonly Lock m_gate = new();

    /// <inheritdoc/>
    public bool OwnsBuffer(string? part) => true;

    /// <inheritdoc/>
    public bool SamplesReads => true;

    /// <summary>Names a residency's one producer while at least one of its views is demanded.</summary>
    /// <param name="name">The generated producer name.</param>
    /// <param name="residency">The existing residency whose environment it projects.</param>
    /// <param name="view">The canonical observed view whose existing screen-source reads it acquires.</param>
    public void Register(string name, SdfWorldResidency residency, int view) {
        ArgumentNullException.ThrowIfNull(residency);
        lock (m_gate) {
            if (m_instances.TryGetValue(key: name, value: out var previous)) {
                if (ReferenceEquals(objA: previous.Residency, objB: residency)) {
                    if (previous.View != view) { m_instances[name] = previous with { View = view }; }
                    views.RegisterEnvironment(name: name, residency: residency);
                    return;
                }
                views.UnregisterEnvironment(residency: previous.Residency);
                previous.Residency.Release();
            }
            residency.Retain();
            m_instances[name] = new Registration(Residency: residency, View: view);
            views.RegisterEnvironment(name: name, residency: residency);
        }
    }
    /// <summary>Releases a producer that no view reads.</summary>
    /// <param name="name">The registered producer name.</param>
    public void Unregister(string name) {
        lock (m_gate) {
            m_counters.Remove(key: name);
            if (m_instances.Remove(key: name, value: out var registration)) {
                views.UnregisterEnvironment(residency: registration.Residency);
                registration.Residency.Release();
            }
        }
    }
    /// <inheritdoc/>
    public void Dispose() {
        lock (m_gate) {
            foreach (var registration in m_instances.Values) { views.UnregisterEnvironment(residency: registration.Residency); registration.Residency.Release(); }
            m_instances.Clear();
            m_counters.Clear();
        }
    }
    /// <inheritdoc/>
    public string? RefusalOf(string instance) => Resolve(instance: instance)?.Residency.Refusal;
    /// <inheritdoc/>
    public RenderGraphPackageFragment? FragmentOf(string instance) => SdfSkyEnvironmentGraph.Fragment;
    /// <inheritdoc/>
    public IShaderPipelineStorageCounter? CounterOf(string instance) {
        lock (m_gate) {
            if (!m_instances.ContainsKey(key: instance)) { return null; }
            if (!m_counters.TryGetValue(key: instance, value: out var counter)) {
                counter = new EnvironmentCounter(instance: instance, owner: this);
                m_counters.Add(key: instance, value: counter);
            }
            return counter;
        }
    }
    /// <inheritdoc/>
    /// <remarks>Captures the frame of the producer's residency, which its view package shares and packs with the
    /// frame's other residencies (<see cref="SdfWorldPasses.ReadsPrepared"/>), once a frame whichever reader asks
    /// first.</remarks>
    public void PrepareRead(string instance, in FrameContext context) {
        if (BegunResidencyOf(instance: instance) is { StandsParked: false } residency) { views.CaptureForReader(residency: residency, context: in context); }
    }
    /// <inheritdoc/>
    /// <remarks>A parked residency's environment stands on what it last projected
    /// (<see cref="SdfWorldResidency.StandsParked"/>).</remarks>
    public bool IsUnchanged(string instance, long unreadFrames, in FrameContext context, in RenderGraphReadStands reads) {
        if (BegunResidencyOf(instance: instance) is { StandsParked: true }) { return true; }
        if ((BegunResidencyOf(instance: instance) is not { } residency) || !residency.Prepare(context: context) || (residency.Tables is not { } tables)) { return false; }

        // Image cadence is decided only after the runtime acquires the same reads that recording would sample.
        return (!tables.SkyEnvironmentHasImages && !tables.SkyEnvironmentOwes &&
            !tables.ScreenEmissionHasImages && !tables.ScreenEmissionOwes);
    }
    /// <inheritdoc/>
    /// <remarks>Stages the producer's residency (<see cref="SdfWorldResidency.Stage"/>), whose upload the projection and
    /// reduction read, before any pass records.</remarks>
    public void PrepareRender(string instance, in FrameContext context) => _ = BegunResidencyOf(instance: instance)?.Stage(context: in context);
    // The producer's residency, its frame started; null for an instance that names none, or a released one.
    private SdfWorldResidency? BegunResidencyOf(string instance) {
        if (Resolve(instance: instance)?.Residency is not { IsReleased: false } residency) { return null; }
        views.Begin(residency: residency);
        return residency;
    }
    /// <inheritdoc/>
    public async ValueTask<IDisposable?> BuildAsync(RenderGraphPackageRecorderContext context, CancellationToken cancellationToken) {
        var registration = (Resolve(instance: context.Instance) ?? throw new InvalidOperationException(message: $"Environment instance '{context.Instance}' names no residency."));
        var residency = registration.Residency;

        residency.Retain();
        try {
            var tables = await residency.WaitReadyTablesAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            return new Built(residency: residency, tables: tables, view: registration.View);
        } catch { residency.Release(); throw; }
    }
    /// <inheritdoc/>
    /// <remarks>Lends the tables the build was made for; a park or release of the residency disposes the tables' own
    /// claims alone, and the graph's loans keep each buffer live until its retirement returns them.</remarks>
    public RenderGraphBorrowedBuffer? BorrowedBuffer(RenderGraphPackageRecorderContext context, IDisposable? built, ShaderPipelineResource resource, IGpuBuffer? previous) =>
        new((previous as GpuLentBuffer) ?? ((Built)built!).Lent(part: context.Part, resource: resource));
    /// <inheritdoc/>
    public IRenderGraphPackageRecorder Create(RenderGraphPackageRecorderContext context, IDisposable? built, RenderGraphPackageGroups groups) {
        try { return new SdfSkyEnvironmentRecorder(built: ((Built)built!), context: context, groups: groups, views: views); } catch { built?.Dispose(); throw; }
    }

    private sealed record Registration(SdfWorldResidency Residency, int View);

    private Registration? Resolve(string instance) { lock (m_gate) { return m_instances.GetValueOrDefault(key: instance); } }

    private sealed class EnvironmentCounter(SdfSkyEnvironmentPasses owner, string instance) : IShaderPipelineStorageCounter {
        private readonly Lock m_gate = new();

        private SdfWorldTables? m_tables;

        private int m_view = -1;

        private long m_revision;

        public long Revision {
            get {
                var registration = owner.Resolve(instance: instance);
                var tables = registration?.Residency.Tables;
                var view = (registration?.View ?? -1);

                lock (m_gate) {
                    if (!ReferenceEquals(objA: tables, objB: m_tables) || (view != m_view)) { m_tables = tables; m_view = view; m_revision++; }
                    return m_revision;
                }
            }
        }

        public ShaderPipelineStorageCounts CountsAt(uint width, uint height) => new(Height: height, Width: width);
    }

    // A build holds a loan on each buffer its graph borrows from the tables it was made for, from the moment it is made, so
    // the graph's installation lends a live buffer even when the residency parked between the build and the install.
    internal sealed class Built : IDisposable {
        private readonly IDisposable[] m_loans;

        public Built(SdfWorldResidency residency, SdfWorldTables tables, int view) {
            Residency = residency;
            Tables = tables;
            View = view;
            GpuLentBuffer[] lent = [tables.SkyEnvironmentCandidate, tables.SkyEnvironmentCandidateCoefficients, tables.SkyEnvironmentMap,
                tables.SkyEnvironmentCoefficients, tables.ScreenEmission];
            var loans = new List<IDisposable>(capacity: lent.Length);

            try {
                foreach (var buffer in lent) { loans.Add(item: buffer.Lend()); }
            } catch {
                foreach (var loan in loans) { loan.Dispose(); }
                throw;
            }
            m_loans = [.. loans];
        }

        public SdfWorldResidency Residency { get; }
        public SdfWorldTables Tables { get; }
        public int View { get; }

        // The tables' buffer a fragment part writes. The publication writes two, told apart by their stride (a map texel's
        // two words, a coefficient's four floats), since an exported version's declaration is the graph's bound version's.
        public GpuLentBuffer Lent(string? part, ShaderPipelineResource resource) => part switch {
            SdfSkyEnvironmentGraph.Candidate => Tables.SkyEnvironmentCandidate,
            SdfSkyEnvironmentGraph.Reduce => Tables.SkyEnvironmentCandidateCoefficients,
            SdfSkyEnvironmentGraph.Publish => ((resource.StrideBytes == (sizeof(uint) * 2)) ? Tables.SkyEnvironmentMap : Tables.SkyEnvironmentCoefficients),
            SdfSkyEnvironmentGraph.Screens => Tables.ScreenEmission,
            _ => throw new InvalidOperationException(message: $"The environment fragment has no part '{part}'."),
        };

        public void Dispose() {
            foreach (var loan in m_loans) { loan.Dispose(); }
            Residency.Release();
        }
    }
}
