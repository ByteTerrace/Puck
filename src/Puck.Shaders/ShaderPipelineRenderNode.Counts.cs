using Puck.Abstractions.Gpu;
using Puck.Hosting;

namespace Puck.Shaders;

/// <summary>What a node resolves its counted buffers against (<see cref="ShaderPipelineResource.Count"/>): the counts of
/// every basis at a frame extent, and a revision that moves whenever a count that is not the extent's own changes, such
/// as a program growing its instances, or retained package storage must be replaced even at the same size.
/// A package states it for the instances running it
/// (<see cref="IRenderGraphPackageFactory.CounterOf"/>).</summary>
public interface IShaderPipelineStorageCounter {
    /// <summary>Gets the storage revision, which moves whenever <see cref="CountsAt"/> would return another value
    /// at an unchanged extent that the installed graph cannot render with, or the installed recorders must bind
    /// replacement package storage.</summary>
    long Revision { get; }
    /// <summary>Gets the revision of counts the installed graph still renders with: it moves when <see cref="CountsAt"/>
    /// would return another value at an unchanged extent that a graph allocated at the earlier counts renders correctly
    /// under (a pool sized ahead of what its frames fill, grown before they reach it or shrunk after they leave it), so
    /// the node builds the new graph beside the installed one and keeps rendering the installed one until it lands. Zero,
    /// the default, for a counter whose counts never move that way.</summary>
    long PreferredRevision => 0L;

    /// <summary>Returns the counts at a frame extent.</summary>
    /// <param name="width">The frame width, in pixels.</param>
    /// <param name="height">The frame height, in pixels.</param>
    /// <returns>The counts, whose <see cref="ShaderPipelineStorageCounts.Width"/> and
    /// <see cref="ShaderPipelineStorageCounts.Height"/> are the extent.</returns>
    ShaderPipelineStorageCounts CountsAt(uint width, uint height);
    /// <summary>Returns whether a graph allocated at <paramref name="installed"/> renders the frame about to record at
    /// the grid it records at: false while the frame needs more of a counted storage than the graph holds (a pool smaller
    /// than what the frame's draws can fill), when the node holds its last image until a graph allocated at the
    /// counter's counts installs rather than render the frame with storage it overflows. True, the default, for a
    /// counter whose counts cover every frame.</summary>
    /// <param name="installed">The counts the installed graph was allocated by.</param>
    /// <param name="width">The pixels across the grid the frame records at.</param>
    /// <param name="height">The pixels down the grid the frame records at.</param>
    /// <returns>Whether the installed graph renders the frame.</returns>
    bool Renders(in ShaderPipelineStorageCounts installed, uint width, uint height) => true;
}
// The counts a graph's counted buffers are allocated by. A graph is built with the counts the counter its package passes'
// factories state for this instance resolves at the extent it is built for, and a counter whose revision moves rebuilds
// the installed graph beside it, as a resize does, so a counted buffer is never resized in place. A graph whose packages
// state no counter resolves the extent alone, and a counted buffer scaling with any other basis is refused by name when
// it is built.
//
// Invariant: no frame records with a graph whose counts the counter says cannot render it. Enforced at one door,
// CountsChanged: it holds while the storage revision moved or the counter refuses the installed counts at the grid the
// frame records at (IShaderPipelineStorageCounter.Renders), and Produce returns the last image while it holds. A moved
// preferred revision rebuilds without holding: the installed graph renders until the new one installs.
public sealed partial class ShaderPipelineRenderNode {
    // The counter the installed graph was allocated by, the counts it resolved and their revisions, and whether the graph
    // must be rebuilt because the counter moved since.
    private IShaderPipelineStorageCounter? m_installedCounter;
    private ShaderPipelineStorageCounts m_installedCounts;
    private long m_installedCountRevision;
    private long m_installedPreferredRevision;
    // The last revisions queued, so a refused recount is retried by the refusal policy, not every frame.
    private long m_requestedCountRevision;
    private long m_requestedPreferredRevision;
    private bool m_recountPending;

    // The counter a plan's package passes' factories state for this instance, or null when none does.
    private IShaderPipelineStorageCounter? CounterOf(ShaderPipelinePlan plan) {
        foreach (var planned in plan.Passes) {
            if (
                (planned.Package is { } step) &&
                m_packages.TryGetFactory(
                    factory: out var factory,
                    package: step.Package
                ) &&
                (factory.CounterOf(instance: m_name) is { } counter)
            ) {
                return counter;
            }
        }

        return null;
    }
    // The counts a plan built now at an extent is allocated by.
    private ShaderPipelineStorageCounts CountsAt(ShaderPipelinePlan plan, (uint Width, uint Height) extent) {
        var render = (RenderExtentOf(plan: plan)?.CeilingAt(height: extent.Height, width: extent.Width) ?? extent);

        // Buffer exports have no output pixel grid: their requested extent is only a scheduler placeholder.
        // Any exported image retains the output bound; an all-buffer package owns its positive allocation ceiling.
        var imageOutput = false;

        foreach (var output in plan.Outputs) {
            if (plan.FindResource(name: output)!.Declaration.Kind != ShaderPipelineResourceKind.Buffer) {
                imageOutput = true;
                break;
            }
        }
        ValidateRenderExtent(ceiling: (imageOutput ? extent : render), render: render);
        var counts = (CounterOf(plan: plan)?.CountsAt(height: render.Height, width: render.Width) ?? new ShaderPipelineStorageCounts(Height: extent.Height, Width: extent.Width));

        return counts with {
            Width = extent.Width,
            Height = extent.Height,
            RenderWidth = ((render.Width == extent.Width) ? 0u : render.Width),
            RenderHeight = ((render.Height == extent.Height) ? 0u : render.Height),
        };
    }

    // A changed counter can mean larger scratch or a replaced residency, and a counter can refuse the installed counts for
    // the frame about to record at the grid it records at. Either way the old recorders cannot render current data.
    internal bool CountsChanged => (
        ((m_installedCounter is { } counter) && ((counter.Revision != m_installedCountRevision) || !RendersInstalled(counter: counter))) ||
        ((m_installedRenderExtent is { } extent) && (extent.Revision != m_installedRenderRevision))
    );
    // Whether the counter takes the installed counts for the frame at the grid it records at (UpdateRenderExtents).
    private bool RendersInstalled(IShaderPipelineStorageCounter counter) {
        var (width, height) = (m_installedRenderExtent?.FrameAt(height: m_height, width: m_width) ?? (m_width, m_height));

        return counter.Renders(height: height, installed: in m_installedCounts, width: width);
    }

    // Marks the installed graph for a rebuild when its counter has moved since it was allocated: its storage revision
    // (which also holds the last image, CountsChanged) or only its preferred one (which keeps the installed graph
    // rendering until the rebuild lands).
    private void CheckCounts() {
        if (!m_ready || (m_pipeline is null)) {
            return;
        }

        var countRevision = (m_installedCounter?.Revision ?? 0L);
        var preferredRevision = (m_installedCounter?.PreferredRevision ?? 0L);
        var renderRevision = (m_installedRenderExtent?.Revision ?? 0L);

        if (
            (CountsChanged || (preferredRevision != m_installedPreferredRevision)) &&
            ((countRevision != m_requestedCountRevision) || (preferredRevision != m_requestedPreferredRevision) || (renderRevision != m_requestedRenderRevision))
        ) {
            m_requestedCountRevision = countRevision;
            m_requestedPreferredRevision = preferredRevision;
            m_requestedRenderRevision = renderRevision;
            // A new request replaces the refused candidate and its refusal, as a swap does.
            ForgetRefusal();
            m_lastSwapError = null;
            m_recountPending = true;
        }
    }
    // A transient or retained intermediate has one queue-ordered allocation shared by every frame slot. History that only
    // compute and package dispatches touch, and that nothing outside the graph reads, has two: the one this frame reads
    // and the one it writes. Its ring follows its successful writer (HistoryIndex), never the submission slot, and every
    // frame's submissions run in order on the one queue, so the write that reuses an instance is ordered behind the read
    // of it a frame earlier by the barrier its planned access records. History a render pass draws keeps one instance a
    // frame slot, because its framebuffers are built per slot over a fixed instance; a published one keeps one too,
    // because a consumer reads a publication up to a frame late. Other owned storages have one allocation per frame slot.
    private static int InstancesOf(ShaderPipelinePlan plan, ShaderPipelinePlannedStorage storage, uint inFlight) {
        if (storage.Declaration.Transient || storage.Declaration.Retained) { return 1; }

        return ((storage.History && (inFlight > 2) && !DrawnOrPublished(plan: plan, storage: storage)) ? 2 : ((int)inFlight));
    }
    // Whether a render pass draws a storage as an attachment (a document graphics pass, or a package pass's attachment
    // port) or the graph publishes one of its versions.
    private static bool DrawnOrPublished(ShaderPipelinePlan plan, ShaderPipelinePlannedStorage storage) =>
        Publishes(plan: plan, storage: storage) ||
        plan.Passes.Any(predicate: pass => pass.Attachments.Any(predicate: attachment => (attachment.Storage == storage.Index))) ||
        Accessed(layout: GpuImageLayout.RenderTarget, plan: plan, storage: storage) ||
        Accessed(layout: GpuImageLayout.DepthAttachment, plan: plan, storage: storage);
    // Whether the graph publishes one of a storage's versions as a public output.
    private static bool Publishes(ShaderPipelinePlan plan, ShaderPipelinePlannedStorage storage) =>
        plan.Resources.Any(predicate: resource => (resource.Public && (resource.Storage == storage.Index)));
    // The instance a slot's index reaches in a storage: its own, or the one instance of a storage that has one.
    private static int InstanceAt(RuntimeResource resource, int index) => ((resource.Count == 1)
        ? 0
        : index);
}
