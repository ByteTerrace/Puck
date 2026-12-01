using Puck.World.Protocol;

namespace Puck.World.Client;

/// <summary>A sink that counts what its reader's own audit found of the projection it was delivered: after the reader
/// applies a sealed delivery it compares what it holds with the digest the authority sealed the delivery with
/// (<see cref="WorldProjectionHold.Audit"/>), and tells the sink the verdict out of band, so the count is a fact about
/// the transport and the merge and no delivery's content.</summary>
public interface IWorldAuditSink {
    /// <summary>Takes one audit's verdict.</summary>
    /// <param name="compared">What the audit compared: <see cref="WorldProjectionParts.Snapshot"/> for a tick image, and
    /// the parts of a projection otherwise.</param>
    /// <param name="diverged">The compared parts that differ from what the authority sealed;
    /// <see cref="WorldProjectionParts.None"/> when the reader holds what the authority composed.</param>
    /// <param name="stream">The stamp of the delivery that was audited.</param>
    /// <param name="tick">The authoritative tick the delivery stands at, or zero for a delivery that names none (a whole
    /// projection).</param>
    void Audited(WorldProjectionParts compared, WorldProjectionParts diverged, in WorldStreamStamp stream, ulong tick);
}
