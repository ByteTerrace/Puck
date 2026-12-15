using Puck.Abstractions.Collections;
using Puck.Abstractions.Presentation;
using Puck.Hosting;

namespace Puck.Shaders;

// Package instances. An external instance whose package neither an external producer nor an upload serves, but a
// recorder serves and runs as a fragment (RenderGraphPackageFragment), renders through a node like a
// graph instance, running a graph the runtime makes: one pass running the package, named by its id, exporting the
// fragment's outputs with the first as its default. So an SDF view (sdf.world) is a graph instance
// of its package's passes, planned, allocated and barriered by the one planner, with no graph document of its own.
//
// Before each frame is scheduled the runtime asks the package of every instance whose inputs stand unchanged and runs only
// package passes whether anything the instance renders from has changed since its latest render
// (IRenderGraphPackageFactory.IsUnchanged), and declares the instances none of whose packages saw a change unchanged
// (RenderGraphFrame.Unchanged), so their latest output stands for the frame. An instance a pending capture reads is never
// declared unchanged, since only a render serves it.
public sealed partial class RenderGraphRuntime {

    // The ordinals of instances the runtime declares unchanged this frame, reused frame to frame.
    private readonly MarkedIndexSet m_unchangedIndices = new();
    // The scheduled instances of one factory, rebuilt for each factory a frame (PackagesPrepareRenders).
    private readonly List<string> m_scheduledOf = [];
    // Whether an instance renders its package's graph on a node: an external instance whose package no producer or upload
    // serves and a recorder does.
    private static bool RunsPackage(RenderGraphInstance instance, RenderGraphPackageRecorders packages) => (
        (instance.Kind == RenderGraphInstanceKind.External) &&
        !packages.ServesProducer(package: instance.ExternalPackage!) &&
        !packages.ServesSource(package: instance.ExternalPackage!) &&
        packages.Serves(package: instance.ExternalPackage!)
    );
    // Makes the one-pass graph a package instance renders, or returns why the package does not run as an instance: it
    // is no selected or catalog fragment with an exported output.
    private static RenderGraphRuntimeGraph? PackageGraphOf(string package, out string? fault, RenderGraphPackageFragment? selected = null) {
        if (
            !RenderGraphPackageCatalog.Engine.TryGet(
                id: package,
                package: out var declared
            ) ||
            ((selected ?? declared.Fragment) is not { } fragment) ||
            (fragment.OutputVersions.Count == 0)
        ) {
            fault = "is served by a recorder, but runs as no fragment with an exported output";

            return null;
        }

        var outputs = new ShaderPipelineResource[fragment.OutputVersions.Count];

        for (var index = 0; (index < outputs.Length); index++) {
            var version = fragment.OutputVersions[index];
            var output = fragment.Resources.FirstOrDefault(predicate: resource => string.Equals(
                a: resource.Name, b: version, comparisonType: StringComparison.Ordinal));

            if (output is null) {
                fault = $"selected a fragment whose output '{version}' has no resource declaration";
                return null;
            }
            outputs[index] = output with { From = null, Transient = false };
        }
        var inputResources = fragment.InputVersions.Select(selector: name => fragment.Resources.Single(predicate: resource => (resource.Name == name))).ToArray();

        var definition = new RenderGraphDefinition(
            Name: package,
            Outputs: fragment.OutputVersions,
            Packages: [
                new RenderGraphPackagePass(
                    Name: package,
                    Inputs: [.. fragment.InputVersions.Select(selector: name => new ResourceReference(Name: name))],
                    Outputs: [.. fragment.OutputVersions.Select(selector: static name => new ResourceReference(Name: name))],
                    Package: package
                ),
            ],
            Resources: [.. inputResources, .. outputs],
            Schema: RenderGraphSchemas.Graph
        );

        if (!new RenderGraphCompiler(packages: new RenderGraphPackageCatalog(packages: [declared with {
            // The instance graph owns its external input declarations. Expansion contributes private and output
            // versions only; its input-port names refer to the declarations already in the graph.
            Fragment = ((inputResources.Length == 0) ? fragment : fragment with {
                Resources = [.. fragment.Resources.Where(predicate: resource => !fragment.InputVersions.Contains(value: resource.Name))],
            }),
            Inputs = [.. inputResources.Select(selector: resource => new RenderGraphPackagePort(Kind: resource.Kind,
                Access: FragmentAccess(fragment: fragment, name: resource.Name, input: true),
                StrideBytes: resource.StrideBytes, Count: resource.Count))],
            Outputs = [.. outputs.Select(selector: resource => new RenderGraphPackagePort(Kind: resource.Kind,
                Access: FragmentAccess(fragment: fragment, name: resource.Name, input: false),
                StrideBytes: resource.StrideBytes, Count: resource.Count))],
        }])).TryCompile(
            definition: definition,
            diagnostics: out var diagnostics,
            plan: out var plan
        )) {
            fault = $"is served by a recorder, but its graph was refused: {string.Join(separator: "; ", values: diagnostics.Select(selector: static diagnostic => $"{diagnostic.Code}: {diagnostic.Message}"))}";

            return null;
        }

        fault = null;

        return new RenderGraphRuntimeGraph(
            Inputs: [],
            Pipeline: new CompiledShaderPipeline(
                plan: plan.Pipeline,
                shaders: new Dictionary<string, CompiledShader>(comparer: StringComparer.Ordinal)
            )
        );
    }
    private static RenderGraphPortAccess FragmentAccess(RenderGraphPackageFragment fragment, string name, bool input) {
        var selected = (input ? RenderGraphPortAccess.ComputeRead : RenderGraphPortAccess.ComputeWrite);

        foreach (var pass in fragment.Passes) {
            var versions = (input ? pass.Inputs : pass.Outputs);
            var accesses = (input ? pass.InputAccesses : pass.OutputAccesses);

            for (var index = 0; (index < versions.Count); index++) {
                if (versions[index].Name != name) { continue; }
                if (accesses[index] == RenderGraphPortAccess.ComputeReadWrite) { return accesses[index]; }
                selected = accesses[index];
            }
        }
        return selected;
    }
    // Collects the ordinals of read instances whose packages saw nothing change since their latest completed render.
    // Iterates only m_readOrder (already sorted in render order by PrepareReaders) so unread instances cost nothing,
    // checks inputs in O(1) by ordinal, and asks each distinct package factory once per instance instead of per pass. A
    // factory's answer may capture and prepare what the instance reads, which counts as the freshness check's
    // (HostPrepareCause.Freshness).
    private ReadOnlySpan<int> CollectUnchanged(in RenderGraphFrame frame, in FrameContext context, int captured) {
        using var cause = HostFrameWork.Attribute(cause: HostPrepareCause.Freshness);

        m_unchangedIndices.Clear();

        for (var position = 0; (position < m_readOrder.Count); position++) {
            var index = m_readOrder[position];

            if (
                (index != captured) &&
                m_allPassesArePackages[index] &&
                !IsConverging(index: index) &&
                !m_outputs.HasEnded(index: index, latch: in m_latch) &&
                (m_stale[index] is null) &&
                (m_sources[index] is null) &&
                InputsUnchanged(index: index) &&
                PackagesUnchanged(
                    context: in context,
                    index: index,
                    instance: m_set.Instances[index].Name,
                    unreadFrames: m_unreadFrames[index]
                ) &&
                MatchesAllocatedExtent(frame: in frame, index: index)
            ) {
                _ = m_unchangedIndices.Add(index: index);
            }
        }

        return m_unchangedIndices.Members;
    }
    private bool InputsUnchanged(int index) {
        var inputs = m_inputs[index];

        for (var position = 0; (position < inputs.Length); position++) {
            var input = inputs[position];

            if (input.PreviousFrame || !m_unchangedIndices.Contains(index: input.Producer)) { return false; }
        }
        return true;
    }
    // Cadence may stand only after the current allocation revisions and scheduled pixel extent have installed.
    // A counter change must reach ProduceFrame's rebuild check even when the package's content is unchanged;
    // the node keeps being polled until the matching build installs, including buffer graphs with no pixel footprint.
    private bool MatchesAllocatedExtent(int index, in RenderGraphFrame frame) {
        if ((m_nodes[index] is not { IsReady: true } node) || node.CountsChanged) {
            return false;
        }
        if (m_set.Instances[index].Output == ShaderPipelineResourceKind.Buffer) {
            return !node.HasPendingCandidate;
        }
        if (node.Export is { } export) {
            return (node.Extent == (export.Width, export.Height));
        }

        if (m_set.Instances[index].OutputExtent is { } exact) {
            return (node.Extent == (((uint)exact.Width), ((uint)exact.Height)));
        }
        var (width, height) = m_history.Allocated(index: index);

        return (
            (width > 0.0) &&
            (height > 0.0) &&
            (node.Extent == (
                ((uint)RenderGraphExtent.Pixels(display: frame.DisplayWidth, fraction: width)),
                ((uint)RenderGraphExtent.Pixels(display: frame.DisplayHeight, fraction: height))
            ))
        );
    }
    // Whether every distinct package factory of a package-only graph says nothing the instance renders from changed.
    private bool PackagesUnchanged(int index, string instance, long unreadFrames, in FrameContext context) {
        var factories = m_instanceFactories[index];
        var reads = new RenderGraphReadStands(consumer: index, runtime: this);

        for (var position = 0; (position < factories.Length); position++) {
            if (!factories[position].IsUnchanged(
                context: in context,
                instance: instance,
                reads: in reads,
                unreadFrames: unreadFrames
            )) {
                return false;
            }
        }

        return true;
    }
    // Whether a consumer's read of a producer binds, this frame, the image the producer published before
    // (RenderGraphReadStands): the producer is a graph instance CollectUnchanged has already declared unchanged, which it
    // does in render order, so a producer the consumer reads is decided before it, and the consumer reads its current
    // frame. Anything else (an external producer, one that renders this frame, a previous-frame read) is an image that
    // may move.
    internal bool TryStandingRead(int consumer, string producer, out ReferenceRevision publication) {
        publication = default;

        var index = m_set.IndexOf(name: producer);

        if (index < 0 || m_producers[index] is not null ||
            (!m_unchangedIndices.Contains(index) && m_sources[index] is not { Stands: true })) { return false; }

        var read = false;

        foreach (var edge in m_set.Reads[consumer]) {
            if (edge.Producer != index) { continue; }
            if (edge.PreviousFrame) { return false; }
            read = true;
        }
        if (!read) { return false; }

        var latest = LatestOf(index: index, latch: in m_latch);

        if ((latest.Frame < 0) || !latest.Image.IsSameDeviceImage || !latest.Publication.IsPublished()) { return false; }
        publication = latest.Publication;
        return true;
    }
    // Counts the frames an instance stays unread: nothing the display shows reaches it, though something still names it.
    // Iterates only schedule.Unread populated during scheduling, never all instances.
    private void CountUnread(RenderGraphSchedule schedule) {
        var unread = schedule.Unread;

        for (var position = 0; (position < unread.Count); position++) {
            m_unreadFrames[unread[position]]++;
        }
    }
    // Tells every package's factory the device was lost.
    private void PackagesLostDevice() {
        var factories = m_packages.Factories;

        for (var index = 0; (index < factories.Count); index++) {
            factories[index].OnDeviceLost();
        }
    }

    /// <summary>Returns a graph instance's latest completed image, the one its consumers bind, for a host that samples it
    /// the way a consumer does: in a submission of the frame it reads it in, with no lease, since the instance's node
    /// holds an image it published until two of its own submissions after a newer one.</summary>
    /// <param name="instance">The instance's name.</param>
    /// <param name="image">The image, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the instance renders a graph and has completed an image: its own, or another
    /// instance's it stands for that its owner still keeps.</returns>
    /// <exception cref="ObjectDisposedException">The runtime is disposed.</exception>
    public bool TryLatestImage(string instance, out Surface image) {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );

        var index = m_set.IndexOf(name: instance);

        image = default;

        if (
            (index < 0) ||
            (m_nodes[index] is null)
        ) {
            return false;
        }

        var latch = ActiveLatch();
        var latest = LatestOf(index: index, latch: in latch);

        if (
            (latest.Frame < 0) ||
            !latest.Image.IsSameDeviceImage
        ) {
            return false;
        }

        image = latest.Image;

        return true;
    }

    // Asks the factory of every package pass of every scheduled render to prepare it (IRenderGraphPackageFactory.PrepareRender),
    // once per factory and render, before any render records. An external producer's or an uploaded source's render runs
    // no package pass, and a render a held capture withholds this frame (holdingConvergence) records nothing.
    private void PackagesPrepareRenders(IReadOnlyList<int> renders, bool holdingConvergence, in FrameContext context) {
        var began = System.Diagnostics.Stopwatch.GetTimestamp();
        var packages = m_packages.Factories;
        // What a factory captures and prepares here is a scheduled render's (HostPrepareCause.Scheduled).
        using var cause = HostFrameWork.Attribute(cause: HostPrepareCause.Scheduled);

        // Each factory hears of all its scheduled instances first (IRenderGraphPackageFactory.RendersScheduled), so it
        // can do their shared work side by side; the per-render preparation below then finds that work done.
        for (var factoryIndex = 0; (factoryIndex < packages.Count); factoryIndex++) {
            var factory = packages[factoryIndex];

            m_scheduledOf.Clear();
            for (var position = 0; (position < renders.Count); position++) {
                var index = renders[position];

                if (
                    (m_producers[index] is null) && (m_sources[index] is null) &&
                    !(holdingConvergence && m_convergenceInstances.Contains(item: index)) &&
                    (Array.IndexOf(array: m_instanceFactories[index], value: factory) >= 0)
                ) {
                    m_scheduledOf.Add(item: m_set.Instances[index].Name);
                }
            }
            if (m_scheduledOf.Count > 0) {
                factory.RendersScheduled(context: in context, instances: m_scheduledOf, jobs: m_jobs);
            }
        }
        m_scheduledOf.Clear();

        for (var position = 0; (position < renders.Count); position++) {
            var index = renders[position];

            if (
                (m_producers[index] is not null) || (m_sources[index] is not null) ||
                (holdingConvergence && m_convergenceInstances.Contains(item: index))
            ) {
                continue;
            }

            var factories = m_instanceFactories[index];

            if (factories.Length == 0) {
                continue;
            }

            var instance = m_set.Instances[index].Name;

            for (var factoryIndex = 0; (factoryIndex < factories.Length); factoryIndex++) {
                factories[factoryIndex].PrepareRender(context: in context, instance: instance);
            }
        }
        RenderRecordWork.Process.PreparedPackages(ticks: (System.Diagnostics.Stopwatch.GetTimestamp() - began));
    }
    // Tells every package's factory the frame's readers are all prepared (IRenderGraphPackageFactory.ReadsPrepared).
    private void PackagesReadsPrepared(in FrameContext context) {
        var factories = m_packages.Factories;

        for (var index = 0; (index < factories.Count); index++) {
            factories[index].ReadsPrepared(context: in context, jobs: m_jobs);
        }
    }
    // Starts the frame for every package's factory.
    private void PackagesBeginFrame(in FrameContext context) {
        var factories = m_packages.Factories;

        for (var index = 0; (index < factories.Count); index++) {
            factories[index].BeginFrame(context: in context, jobs: m_jobs);
        }
        RefreshPackageFragments();
    }
}
