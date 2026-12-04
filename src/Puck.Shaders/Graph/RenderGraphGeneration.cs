namespace Puck.Shaders;

/// <summary>The generation of one graph instance's retained state: what its node stored (history, retained intermediates,
/// cadence) and what its packages keep for it from one recording to the next. The instance's node advances it, and only
/// it, in its withdrawal reset: when a span in the label of anything the instance retained has ended
/// (<see cref="ShaderPipelineRenderNode"/>, <see cref="Puck.Abstractions.Presentation.DeliveryLabel"/>). A result that
/// completes after the frame that recorded it carries the generation it was recorded under, and is dropped when the
/// generation moved since (<see cref="RenderGraphSlotResults{T}"/>), so nothing recorded before a withdrawal publishes
/// into what replaced it.</summary>
public sealed class RenderGraphGeneration {
    private long m_current;

    /// <summary>Gets the current generation: zero when the instance's node is created, one more at each withdrawal
    /// reset.</summary>
    public long Current => Volatile.Read(location: ref m_current);

    // Advances the generation; called only by the node's withdrawal reset, on the frame thread.
    internal void Advance() => _ = Interlocked.Increment(location: ref m_current);
}
