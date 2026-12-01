using System.Numerics;
using Puck.Physics.Motion;

namespace Puck.World.Client;

/// <summary>One body as an authority's latest complete delivery left it: what a client knows of a body it does not
/// simulate. Every member is one delivery's, so the two positions are one step apart.</summary>
/// <param name="Active">Whether the delivery holds the body.</param>
/// <param name="Tick">The authority tick the delivery reports.</param>
/// <param name="StepSeconds">The length, in seconds, of the step the delivery reports.</param>
/// <param name="Generation">The slot's activation generation.</param>
/// <param name="PoseEpoch">The counter that moves when the body is activated, teleported or snapped.</param>
/// <param name="Kit">The body's kit row in the delivered definition.</param>
/// <param name="PreviousPosition">The position the body held one step earlier, or <paramref name="Position"/> when the
/// delivery snapped it.</param>
/// <param name="Position">The body's position.</param>
/// <param name="Orientation">The body's attitude.</param>
/// <param name="Heading">The body's heading, in radians about world up.</param>
/// <param name="Facts">The body's fact mask.</param>
public readonly record struct WorldDeliveredBody(bool Active, ulong Tick, float StepSeconds, int Generation, int PoseEpoch, byte Kit, Vector3 PreviousPosition, Vector3 Position, Quaternion Orientation, float Heading, BodyFacts Facts) {
    /// <summary>Gets the body's velocity over the delivered step, in metres per second: its displacement between the
    /// two delivered positions, zero when the step has no length or the delivery snapped the body.</summary>
    public Vector3 Velocity => ((StepSeconds > 0f) ? ((Position - PreviousPosition) / StepSeconds) : Vector3.Zero);
}
/// <summary>The deliveries a session mirror has applied, each kind's count.</summary>
/// <param name="Snapshots">The tick images applied.</param>
/// <param name="Definitions">The whole definitions and presentation rows applied.</param>
/// <param name="States">The value-only definition deliveries applied.</param>
/// <param name="Audits">The sealed projection deliveries whose held projection the reader compared with the digest the
/// authority sealed them with (<see cref="IWorldAuditSink"/>).</param>
/// <param name="ImageAudits">The sealed tick images the reader rebuilt from changes and compared the same way.</param>
/// <param name="Diverged">The audits in which at least one part differed.</param>
/// <param name="Document">The audits in which the presented document differed.</param>
/// <param name="Observations">The audits in which the observed state rows and cells differed.</param>
/// <param name="Spaces">The audits in which the vector spaces differed.</param>
/// <param name="Timeline">The audits in which the clocks differed.</param>
/// <param name="Images">The audits in which the tick image rebuilt from changes differed from the authority's.</param>
public readonly record struct WorldDeliveryWork(long Snapshots, long Definitions, long States, long Audits = 0L, long Diverged = 0L, long Document = 0L, long Observations = 0L, long Spaces = 0L, long Timeline = 0L, long Images = 0L, long ImageAudits = 0L) {
    /// <summary>Returns the deliveries applied between an earlier reading and a later one.</summary>
    /// <param name="later">The later reading.</param>
    /// <param name="earlier">The earlier reading.</param>
    /// <returns>The difference, member by member.</returns>
    public static WorldDeliveryWork operator -(WorldDeliveryWork later, WorldDeliveryWork earlier) => new(
        Audits: (later.Audits - earlier.Audits),
        Definitions: (later.Definitions - earlier.Definitions),
        Diverged: (later.Diverged - earlier.Diverged),
        Document: (later.Document - earlier.Document),
        ImageAudits: (later.ImageAudits - earlier.ImageAudits),
        Images: (later.Images - earlier.Images),
        Observations: (later.Observations - earlier.Observations),
        Snapshots: (later.Snapshots - earlier.Snapshots),
        Spaces: (later.Spaces - earlier.Spaces),
        States: (later.States - earlier.States),
        Timeline: (later.Timeline - earlier.Timeline)
    );
}
