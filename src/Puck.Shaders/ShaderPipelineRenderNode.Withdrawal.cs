using Puck.Abstractions.Presentation;

namespace Puck.Shaders;

// The withdrawal reset: the one place a node's retained state ends because a viewer lost the right to see what it was
// made from.
//
// Invariant: nothing a node stored under a span that has since ended reaches a recording, a publication or a reader. The
// node keeps the union of every label its stored contents and publications were made under since its generation began
// (Retain: each committed frame's binding label, a pinned capture's source, a re-presented selection's binding). Before
// anything reads that state in a frame (RenderGraphRuntime's generation pass at the frame's latch, and Produce for a node
// no runtime drives), a retained label the latch refuses resets the node as one generation change: its publication goes,
// every stored content is uninitialized (history and retained intermediates included), every pass's cadence signature
// and input identities and every alias are cleared so no pass stands on a pre-cut recording, and a checkpoint taken
// before the reset restores none of what it cleared. The frame counter, the frame slots and the attachment indexing stay,
// so the history ring is indexed as before (unlike Reset, which zeroes the counter). The generation then advances
// (RenderGraphGeneration), which drops every late completion recorded before it (RenderGraphSlotResults) and refuses every
// package cell stamped with an earlier generation at its next use; the runtime also tells the packages to drop them
// (IRenderGraphPackageFactory.DropGeneration).
public sealed partial class ShaderPipelineRenderNode {
    private readonly DeliveryLabelUnion m_retainedUnion = new();
    // The union m_retainedUnion last built, or unclassified while nothing is retained.
    private DeliveryLabel m_retainedLabel;
    private bool m_retains;
    // The generation the latest recording checkpoint was taken under: a rollback of a checkpoint from an earlier one
    // restores the tracker and then resets again.
    private long m_checkpointGeneration;

    /// <summary>Gets the generation of the node's retained state, which its withdrawal reset advances and every package
    /// context it builds carries (<see cref="RenderGraphPackageRecorderContext.Generation"/>).</summary>
    public RenderGraphGeneration Generation { get; } = new();

    // Adds a label to what the node retains: content made under it is now stored or published.
    private void Retain(DeliveryLabel label) {
        m_retainedUnion.Add(label: in label);
        m_retainedLabel = m_retainedUnion.Build();
        m_retains = true;
    }
    /// <summary>Resets the node's retained state as one generation change when the latch refuses a label it retains:
    /// a span its stored contents or publications were made under has ended. Does nothing otherwise.</summary>
    /// <param name="latch">The frame's latch.</param>
    /// <returns><see langword="true"/> when the node reset and its <see cref="Generation"/> advanced.</returns>
    /// <exception cref="ObjectDisposedException">The node is disposed.</exception>
    internal bool WithdrawIfRetainedEnded(in DeliveryLatch latch) {
        ObjectDisposedException.ThrowIf(condition: m_disposed, instance: this);
        // An unclassified label is refused by every read, so a node that retained one resets: it fails closed.
        if (!m_retains || m_retainedLabel.Allows(latch: in latch)) {
            return false;
        }

        WithdrawalReset();

        return true;
    }
    private void WithdrawalReset() {
        Unpublish();
        m_publicationLost = true;
        UninitializeStoredContents();
        m_retainedUnion.Clear();
        m_retainedLabel = default;
        m_retains = false;
        Generation.Advance();
    }
    // Uninitializes every owned storage instance in the state the GPU last left it, so zero-initialized storage (history
    // among it) is cleared before it is read again, and clears every cadence identity and alias, so every writer records
    // again. The history cursors and the frame counter stay.
    private void UninitializeStoredContents() {
        foreach (var resource in m_resources) {
            if (resource.Spec.IsExternal) {
                continue;
            }
            resource.Alias = default;
            for (var instance = 0; (instance < resource.Count); instance++) {
                resource.SetOverride(
                    instance: instance,
                    state: ShaderPipelineAccessState.Host(layout: FrameEnd(resource, instance).Layout)
                );
                resource.Initialized[instance] = false;
            }
        }
        m_initializationPending = true;
        InvalidateCadence();
        foreach (var pass in m_passes) {
            if (pass.Cadence is { } cadence) {
                Array.Clear(array: cadence.InputGenerations);
            }
        }
        m_work.Invalidate();
    }
    // Records the generation a recording's checkpoint is taken under (BeginCadenceFrame).
    private void NoteCheckpointGeneration() => m_checkpointGeneration = Generation.Current;
    // After a checkpoint restores the tracker, resets what it restored again when the checkpoint is from before a
    // withdrawal: the states it put back are still the GPU's, its contents and identities are not the viewer's to keep.
    private void ResetIfCheckpointStale() {
        if (m_checkpointGeneration != Generation.Current) {
            UninitializeStoredContents();
        }
    }
}
