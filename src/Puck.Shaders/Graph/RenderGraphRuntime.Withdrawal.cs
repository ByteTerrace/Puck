using Puck.Abstractions.Presentation;

namespace Puck.Shaders;

// The withdrawal pass: at the frame's latch, before anything is scheduled, bound or read, every node whose retained state
// was made under a span that has since ended resets as one generation change, and nothing it kept reaches the frame.
//
// Invariant: nothing a node or package stored under a delivery span that has since ended reaches a recording, a
// publication or a reader. The one enforcement point is the node's withdrawal reset
// (ShaderPipelineRenderNode.WithdrawIfRetainedEnded), decided against the frame's DeliveryLatch, which is the only advance
// of the instance's RenderGraphGeneration. Here the runtime runs it for every node at the latch, then forgets the
// instance's recorded outputs and producer label and tells every package factory the generation ended
// (IRenderGraphPackageFactory.DropGeneration), so the instance renders again before anything shows it.
//
// No walk over read edges is needed: a reader's committed label already holds what it read. A node's frame label is its
// route, every external binding's label and its unbound reads' label (ShaderPipelineRenderNode.FrameBindingLabel), and
// every graph input is bound as an external image or buffer carrying its producer's output label
// (RenderGraphRuntime.Bind), so the span that ends a producer's retained label ends every reader's too, in the same pass.
// It stops where the label does: at an external producer, which keeps its own latest output and whose readers carry its
// label, and at an export already copied out of the runtime, which carries the label of its own slot.
//
// The display is the last reader the label does not reach: forgetting the root's output stops the runtime handing its
// image out again, but the swapchain keeps showing whatever was presented last, and a present can be skipped. So the
// runtime keeps the union of the labels of every root surface it handed its host since it last asked for a replacement
// (m_handed), and the first frame whose latch refuses that union hands its surface marked to replace what is shown
// (Surface.ReplacesShown), empty or not.
//
// Invariant: once a span ends, the display stops showing anything made under it at the first present after the latch
// that saw it end. Enforced by Handed, the one door every root surface leaves the runtime through, together with the
// host, which keeps the mark on every surface it hands its presenter until a present succeeds
// (WindowHostPresentation.m_replacementOwed), and the presenters, which present the surface or a cleared frame for a
// marked one, never skipping it for a pipeline still building (DirectXSurfaceCompositor.Blit, SurfaceCompositor.Blit).
public sealed partial class RenderGraphRuntime {
    // Instances whose retained state was reset and that have not rendered since: each renders again whenever it is shown.
    private readonly HashSet<string> m_withdrawing = new(comparer: StringComparer.Ordinal);
    // The labels of the root surfaces handed to the host since the last one marked to replace what the display shows: the
    // display shows one of them, or a frame it was told to replace.
    private readonly DeliveryLabelUnion m_handed = new();

    // Hands the frame's root surface to the host, marked to replace what the display shows when the latch refuses a
    // surface handed since the last mark; an empty surface so marked asks for a cleared frame.
    private Surface Handed(Surface image, in DeliveryLabel label) {
        var replaces = !m_handed.Build().Allows(latch: in m_latch);

        if (replaces) { m_handed.Clear(); }
        if (!image.IsEmpty) { m_handed.Add(label: in label); }

        return (replaces ? image.ReplacingShown() : image);
    }

    /// <inheritdoc/>
    /// <exception cref="ObjectDisposedException">The runtime is disposed.</exception>
    public void SetRoute(int instance, DeliveryLabel route) {
        ObjectDisposedException.ThrowIf(condition: m_disposed, instance: this);
        ArgumentOutOfRangeException.ThrowIfNegative(instance);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(instance, m_routes.Length);
        if (!route.IsClassified) {
            throw new ArgumentException(
                message: $"The route of instance '{m_set.Instances[instance].Name}' is unclassified.",
                paramName: nameof(route)
            );
        }

        m_routes[instance] = route;
    }

    // Resets, at the frame's latch, every node whose retained state the latch refuses, and forgets what the runtime and the
    // packages kept for each. Runs inside ProduceFrame, after the latch is set (m_frameLatched) and before any schedule.
    private void ApplyGenerations() {
        if (m_withdrawing.Count != 0) {
            _ = m_withdrawing.RemoveWhere(match: name => (m_set.IndexOf(name: name) < 0));
        }

        var factories = m_packages.Factories;

        for (var index = 0; (index < m_nodes.Length); index++) {
            if ((m_nodes[index] is not { } node) || !node.WithdrawIfRetainedEnded(latch: in m_latch)) {
                continue;
            }

            var name = m_set.Instances[index].Name;
            var ended = (node.Generation.Current - 1L);

            m_outputs.Forget(index: index);
            m_producerLabels[index] = default;
            for (var factory = 0; (factory < factories.Count); factory++) {
                factories[factory].DropGeneration(instance: name, generation: ended);
            }
            // A source converts at its own cadence and an external producer answers from its own latest output, so
            // neither is asked to render again; their readers bind what they produce next.
            if ((m_sources[index] is null) && (m_producers[index] is null)) {
                _ = m_withdrawing.Add(item: name);
            }
        }
    }
    // Whether an instance's retained state was reset and it has not rendered since.
    private bool IsWithdrawing(int index) => ((m_withdrawing.Count != 0) && m_withdrawing.Contains(item: m_set.Instances[index].Name));
    // An instance that rendered, or that stands paused presenting nothing, no longer owes a render for its withdrawal.
    private void SettleWithdrawal(int index) {
        if (m_withdrawing.Count != 0) {
            _ = m_withdrawing.Remove(item: m_set.Instances[index].Name);
        }
    }
}
