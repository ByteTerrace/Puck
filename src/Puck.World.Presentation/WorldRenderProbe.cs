using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.SdfVm;
using Puck.Shaders;

namespace Puck.World;

/// <summary>
/// A mutable singleton holder for the live render objects, so console verbs can read them without depending on the
/// render composition. The render root's factory stores the world's SDF residency and the render graph's root here; each
/// is <see langword="null"/> until the renderer is built on the first frame. It is also the
/// <see cref="IGpuWorkRegistry"/> whose nodes the <c>gpu</c> section of <c>world.counters</c> reports: each graph
/// instance the render graph renders by its instance name, the world's residency's uploads as <c>sdf:world</c>, and
/// each camera and session view's as <c>sdf:&lt;name&gt;</c>, which <c>WorldScreenBinder</c> registers. It is the
/// host's <see cref="IWorldEngineReadiness"/> too: ready once the world's residency has built its tables, the graph's
/// root has a completed output rendered over it, and every instance that has rendered has a frame completed on the GPU
/// (<see cref="RenderGraphRuntime.FirstFramesCompleted"/>), so a GPU readback asked for after readiness waits on no
/// cold device's first frames, not before the render factory has composed either.
/// </summary>
public sealed partial class WorldRenderProbe : IGpuWorkRegistry, IWorldEngineReadiness {
    /// <summary>Gets or sets the live composition's program-build counter.</summary>
    public Func<long>? ProgramBuildsSource { get; set; }
    /// <summary>Gets or sets the frame presenter's composed frame source, whose latest program emission and build
    /// <c>world.residency</c> times, or <see langword="null"/> before the presenter is built.</summary>
    public SdfCompositionFrameSource? Composition { get; set; }
    /// <summary>Gets or sets what describes the boot world's math texts as the latest frame laid them out (each slot's
    /// formulas, highlighted term, values and scroll), or <see langword="null"/> before the presenter is built.</summary>
    public Func<IReadOnlyList<string>>? MathTexts { get; set; }

    private readonly Lock m_gate = new();
    private readonly List<WorkEntry> m_views = [];
    private readonly Dictionary<string, string> m_residencyNames = new(comparer: StringComparer.Ordinal);

    /// <summary>The <c>sdf.transforms</c> counters as <c>world.counters</c> reads them: registered with the probe before
    /// the frame presenter exists, and pointed at the presenter's moved set when the presenter is built, so reading the
    /// counters never builds the presenter early. Each session view composes a frame source of its own, whose moved set
    /// is attached while the view is registered and carried forward when it is released, so the counters are the sum
    /// of every frame source the host packs.</summary>
    public ForwardingWorkCounterSource Transforms { get; } = new(
        kinds: SdfMovedTransforms.Kinds,
        name: SdfMovedTransforms.SourceName
    );
    /// <summary>The <c>sdf.mesh-inputs</c> counters as <c>world.counters</c> reads them (<see cref="SdfMeshInputs"/>): the
    /// groups planned again as a sampled field or an operand moved, registered with the probe before the screen binder
    /// exists, and pointed at its mesh library's counts when the binder is built, so they read every residency sharing
    /// that library.</summary>
    public ForwardingWorkCounterSource MeshInputs { get; } = new(
        kinds: SdfMeshInputs.Kinds,
        name: SdfMeshInputs.SourceName
    );
    /// <summary>The <c>sdf.mesh-skin</c> counters as <c>world.counters</c> reads them (<see cref="SdfMeshSkin"/>),
    /// pointed at the screen binder's mesh library's counts as <see cref="MeshInputs"/> is.</summary>
    public ForwardingWorkCounterSource MeshSkin { get; } = new(
        kinds: SdfMeshSkin.Kinds,
        name: SdfMeshSkin.SourceName
    );
    /// <summary>The <c>sdf.mesh-shares</c> counters as <c>world.counters</c> reads them: the groups that waited on a
    /// bake of their geometry another residency's group already ran, rather than bake it again, and the samples that
    /// saved; pointed at the screen binder's mesh library's counts as <see cref="MeshInputs"/> is.</summary>
    public ForwardingWorkCounterSource MeshShares { get; } = new(
        kinds: SdfMeshBakeShare.Kinds,
        name: SdfMeshBakeShare.SourceName
    );
    /// <summary>The <c>sdf.mesh-cache</c> counters as <c>world.counters</c> reads them (<see cref="SdfMeshCache"/>): the
    /// lattices the bakes dispatched and the groups they baked, live geometry counted apart, the tiers a stored-only
    /// boot missed, the stored entries it had no room to read, and the tiers a ladder boot filled; pointed at the screen
    /// binder's mesh library's counts as <see cref="MeshInputs"/> is.</summary>
    public ForwardingWorkCounterSource MeshCache { get; } = new(
        kinds: SdfMeshCache.Kinds,
        name: SdfMeshCache.SourceName
    );
    /// <summary>The <c>sdf.mesh-gi</c> counters as <c>world.counters</c> reads them (<see cref="SdfMeshIrradiance"/>):
    /// registered with the probe before the renderer exists, and pointed at the world residency's irradiance volume when
    /// the render factory stores the residency.</summary>
    public ForwardingWorkCounterSource MeshIrradiance { get; } = new(
        kinds: SdfMeshIrradiance.Kinds,
        name: SdfMeshIrradiance.SourceName
    );

    /// <summary>The device the render nodes run on, or <see langword="null"/> until the render factory has run.</summary>
    public IGpuDeviceContext? Device { get; set; }
    /// <inheritdoc/>
    public GpuDeviceIdentity? DeviceIdentity =>
        Device?.Identity;
    /// <inheritdoc/>
    public GpuDeviceCapabilities? DeviceCapabilities =>
        Device?.Capabilities;
    /// <summary>The world's SDF residency, or <see langword="null"/> until the render factory has run.</summary>
    public SdfWorldResidency? Residency { get; set; }
    /// <summary>The live instance-to-optical-view mapping used by render diagnostics.</summary>
    public SdfWorldPasses? Views { get; set; }
    /// <summary>Capture waiting for a seat to change authority before the render graph can serve it.</summary>
    public WorldCrossingCapture? CrossingCapture { get; set; }
    /// <inheritdoc/>
    public bool CapturesSettled => CrossingCapture?.PendingPath is null && Root?.PendingCapturePath is null;
    /// <inheritdoc/>
    /// <remarks>Ready once every condition holds and the root has produced a frame since a read first found them held
    /// (<see cref="WorldReadinessLatch"/>).</remarks>
    public bool IsReady => m_readiness.Observe(
        conditionsHold: ConditionsHold,
        framesProduced: (Root?.FramesProduced ?? 0L)
    );
    /// <inheritdoc/>
    /// <remarks>The world's residency's reason while it builds, then the render graph's while its root has not rendered
    /// over a completed world output or a rendered instance's first frame is still in flight on the GPU, then the frame
    /// readiness owes once they all hold. A residency standing parked owes no reason of its own.</remarks>
    public string? NotReadyReason => (((Residency is { } residency) && (Root is { } root))
        ? ((residency.StandsParked ? null : residency.NotReadyReason) ?? (root.Runtime.Render.Reason ?? (root.Runtime.UnservedCaptureReason ?? (root.Runtime.InFlightReason ?? (IsReady
            ? null
            : "the root has produced no frame since every readiness condition held")))))
        : "the renderer has not been composed: no frame has been produced"
    );

    private readonly WorldReadinessLatch m_readiness = new();

    // A world's residency standing parked (SdfWorldResidency.StandsParked) is one no render or sight has wanted since it
    // gave its tables back: a frame that displays it or nears a window onto it wants it (WorldViewGraphHost.WantSightedWorlds)
    // before the pump reads this, so the engine owes nothing for it.
    private bool ConditionsHold => (
        (Residency is { IsReady: true } or { StandsParked: true }) &&
        (Root?.Runtime is { Render.IsRendered: true, UnservedCaptureReason: null, FirstFramesCompleted: true })
    );

    /// <summary>The presentation's render settings, or <see langword="null"/> until the render factory has run.</summary>
    public WorldRenderSettings? Settings { get; set; }
    /// <summary>The render graph's root, the render host every captured and presented frame comes from, or
    /// <see langword="null"/> until the render factory has run. <c>world.screenshot</c> arms captures on it, so the
    /// readback is the frame the display shows.</summary>
    public RenderGraphRuntimeNode? Root { get; set; }

    /// <summary>Returns the capture target of a render-graph instance: the root for <see langword="null"/>, else the
    /// instance the name names.</summary>
    /// <param name="instance">The instance a capture reads, or <see langword="null"/> for the root.</param>
    /// <returns>The target, or <see langword="null"/> until the render factory has run.</returns>
    /// <exception cref="ArgumentException">The render graph has no instance of that name.</exception>
    public ICaptureRequestTarget? CaptureTarget(string? instance) => ((Root is not { } root)
        ? null
        : ((instance is null)
            ? root
            : root.Runtime.CaptureTarget(instance: instance)));
    /// <inheritdoc/>
    /// <remarks>The world's residency's uploads read as <c>sdf:world</c>, each render-graph instance that renders a graph
    /// by its instance name (an SDF view's passes, <c>sdf.world$sky</c> through <c>sdf.world$views</c>; the root's, its
    /// place and post passes and the overlay), and each registered view's residency as <c>sdf:&lt;name&gt;</c>. A render-graph
    /// instance's node also reports the bytes it owns (<see cref="ShaderPipelineRenderNode.OwnedBytes"/>).</remarks>
    public void CopyNodes(List<GpuWorkNode> nodes) {
        ArgumentNullException.ThrowIfNull(nodes);

        if (Residency is { } residency) {
            nodes.Add(item: new GpuWorkNode(
                Lifetime: residency.WorkLifetime,
                Name: ResidencyNode(name: residency.Name),
                Work: residency.Work
            ));
        }

        if (Root?.Runtime is { } runtime) {
            for (var index = 0; (index < runtime.Instances.Instances.Count); index++) {
                if (runtime.Producer(instance: index) is not null) {
                    continue;
                }

                var instance = runtime.Node(instance: index);

                nodes.Add(item: new GpuWorkNode(
                    Lifetime: instance,
                    Name: runtime.Instances.Instances[index].Name,
                    OwnedBytes: instance.OwnedBytes,
                    Work: instance
                ));
            }
        }

        lock (m_gate) {
            foreach (var view in m_views) {
                nodes.Add(item: new GpuWorkNode(
                    Lifetime: view.Lifetime,
                    Name: ResidencyNode(name: view.Name),
                    Work: view.Work
                ));
            }
        }
    }
    /// <summary>Registers, or replaces under the same name, an offscreen view's GPU work.</summary>
    /// <param name="name">The view's registered name.</param>
    /// <param name="work">The view's completed-work source.</param>
    /// <param name="lifetime">The view's object-lifetime counters.</param>
    public void RegisterView(string name, IGpuWorkSource work, IWorkCounterSource lifetime) {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(lifetime);

        lock (m_gate) {
            RemoveView(name: name);
            m_views.Add(item: new WorkEntry(
                Lifetime: lifetime,
                Name: name,
                Work: work
            ));
        }
    }
    /// <summary>Removes a view's GPU work; a name never registered is ignored.</summary>
    /// <param name="name">The view's registered name.</param>
    public void UnregisterView(string name) {
        lock (m_gate) {
            RemoveView(name: name);
        }
    }

    // The work node a residency's uploads read as.
    private string ResidencyNode(string name) {
        if (!m_residencyNames.TryGetValue(key: name, value: out var node)) {
            node = $"sdf:{name}";
            m_residencyNames.Add(key: name, value: node);
        }
        return node;
    }
    private void RemoveView(string name) =>
        _ = m_views.RemoveAll(match: entry => string.Equals(
            a: entry.Name,
            b: name,
            comparisonType: StringComparison.Ordinal
        ));

    private readonly record struct WorkEntry(string Name, IGpuWorkSource Work, IWorkCounterSource Lifetime);
}
