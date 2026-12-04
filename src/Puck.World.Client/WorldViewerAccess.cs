using Puck.Abstractions.Presentation;

namespace Puck.World.Client;

/// <summary>How much of its destination a viewer's session may see right now, from least to most.</summary>
public enum WorldSessionAccess : byte {
    /// <summary>Nothing: the session has no observation, its observation ended, or its world withholds observation.</summary>
    None = 0,
    /// <summary>What its own admission discloses, rendered from its own disclosed session.</summary>
    Disclosed = 1,
    /// <summary>Everything its destination holds, so it may be rendered from that world's whole replica.</summary>
    Everything = 2,
}
/// <summary>
/// One viewer's access to its destination, settled once a frame on the frame thread before any view of it is bound. Its
/// <see cref="Span"/> names the pictures the viewer may still be shown: it ends whenever the access narrows (to less than
/// before) or the session behind it is replaced, and never otherwise.
/// <para>Invariant: a picture made under one span is never shown once that span has ended. Every picture carries the span
/// it was made under in its label (<see cref="Puck.Shaders.IRenderGraphInstances.SetRoute"/>), which no reader is given
/// once the span has ended, and the node that made it, with every node that read it, resets what it retained at the next
/// frame's latch (<see cref="Puck.Shaders.ShaderPipelineRenderNode.Generation"/>). The screen binder releases the private
/// residency and frame source made under the old span, so no job either submitted can install into what the viewer now
/// reads.</para>
/// <para>Every tracker has spans of its own, so a view whose tracker is replaced (a session closed and opened again under
/// the same name) reads a different span too. A view seen through a chain of trackers is available only while every one
/// is, under a route of every one's span, so any narrowing anywhere in the chain ends its route.</para>
/// </summary>
public sealed class WorldViewerAccess {
    private readonly DeliverySpanSource m_spans = new();
    private object? m_admission;

    /// <summary>Gets the access the latest settle found.</summary>
    public WorldSessionAccess Level { get; private set; }
    /// <summary>Gets the viewer's current delivery span, ended whenever the access narrows, its session is replaced or
    /// <see cref="Close"/> releases the viewer.</summary>
    public DeliverySpan Span => m_spans.Span;

    /// <summary>Settles the access for the frame being prepared.</summary>
    /// <param name="level">The access the viewer's session has now.</param>
    /// <param name="admission">The session object that access was admitted through (its observation), compared by
    /// reference: another one is another session, even at the same level.</param>
    /// <returns><see langword="true"/> when the access narrowed, which ended <see cref="Span"/> and opened its
    /// replacement.</returns>
    public bool Settle(WorldSessionAccess level, object? admission) {
        var narrowed = (
            (level < Level) ||
            ((m_admission is not null) && !ReferenceEquals(objA: m_admission, objB: admission))
        );

        Level = level;
        m_admission = admission;
        if (narrowed) {
            _ = m_spans.Advance();
        }

        return narrowed;
    }
    /// <summary>Ends the current delivery span once the viewer's session or layer is released.</summary>
    public void Close() => m_spans.Close();
}
/// <summary>Whether a view's content may be rendered now, and the <see cref="DeliveryLabel"/> route its instance renders
/// under: when a span on the route ends, every picture made under it is refused and the instance resets what it
/// retained (<see cref="Puck.Shaders.IRenderGraphInstances.SetRoute"/>).</summary>
/// <param name="Available">Whether the view may render current content.</param>
/// <param name="Route">The provenance label of every picture the view produces.</param>
public readonly record struct WorldViewAccess(bool Available, DeliveryLabel Route) {
    /// <summary>A view no session gates: always available, under the host's public route.</summary>
    public static WorldViewAccess Open => new(
        Available: true,
        Route: DeliveryLabel.ForSource(source: DeliveryPublicSource.Host)
    );
    /// <summary>A view nothing may show: unavailable, under a route of an ended span, which no reader accepts.</summary>
    public static WorldViewAccess Withheld => new(
        Available: false,
        Route: DeliveryLabel.Of(span: DeliverySpan.Ended)
    );
}
