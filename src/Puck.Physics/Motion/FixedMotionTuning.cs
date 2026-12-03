using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;
using Puck.Maths;

namespace Puck.Physics.Motion;

/// <summary>Which frame a grounded body's <c>MoveAdvance</c>/<c>MoveStrafe</c> channels resolve in — a per-kit choice,
/// never a global switch.</summary>
[JsonConverter(typeof(StrictEnumConverter<MotionMoveFrame>))]
public enum MotionMoveFrame : byte {
    /// <summary>Body-relative: the commanded planar target rotates by the body's own integrated heading (tank
    /// controls).</summary>
    Heading,

    /// <summary>World-relative: the two channels are read as already-resolved world axes. The seat composes its
    /// camera yaw into the submitted intent client-side, before submission — the sim itself never sees a camera pose,
    /// preserving determinism.</summary>
    World,

    /// <summary>The camera's whole view direction: <see cref="World"/>, and while the body holds itself up with no
    /// surface (a free hold, the published <c>Unsupported</c> fact) the seat also composes its camera's pitch, so
    /// forward travels along the view ray. The part of the aimed direction along the body's up rides the
    /// <c>MoveUp</c> role (the free hold's thrust); the rest rides the planar pair. On a surface it is
    /// <see cref="World"/>. The sim reads it exactly as <see cref="World"/>: the pitch is composed client-side
    /// into the submitted intent and never reaches the simulation.</summary>
    Aim,
}
/// <summary>The one reading of a <see cref="MotionMoveFrame"/> the simulation makes.</summary>
public static class MotionMoveFrames {
    /// <summary>Whether a kit under <paramref name="frame"/> submits its move channels already resolved into world
    /// axes by the seat — every frame but <see cref="MotionMoveFrame.Heading"/>. The sim asks only this, so a frame
    /// the seat composes differently (<see cref="MotionMoveFrame.Aim"/>) is <see cref="MotionMoveFrame.World"/>
    /// to it.</summary>
    /// <param name="frame">The kit's move frame.</param>
    /// <returns><see langword="true"/> unless <paramref name="frame"/> is <see cref="MotionMoveFrame.Heading"/>.</returns>
    public static bool SubmitsWorldAxes(this MotionMoveFrame frame) => (frame != MotionMoveFrame.Heading);
}
/// <summary>The one-time fixed-point compilation of a world's motion defaults. Runtime simulation reads only this
/// form.</summary>
public readonly record struct FixedMotionDefaults(FixedQ4816 MoveSpeed, FixedQ4816 TurnSpeed, FixedQ4816 MaxSmoothError);
/// <summary>The one-time fixed-point compilation of a kit's up-axis steering rates — see the authoring-side
/// <c>WorldUpTurnRates</c>. Both are the HALF angle the steering rotor is built from, matching what
/// <c>WorldBody.Step</c>'s <c>SteerUp</c> accumulates directly.</summary>
/// <param name="Field">The ceiling on how fast a solved gravity field may turn the up axis.</param>
/// <param name="Contact">The ceiling on how fast a measured ground-contact normal may turn the up axis.</param>
/// <param name="MinField">The weakest solved field magnitude, in metres per second squared, that orients the body;
/// zero lets every non-zero field orient it.</param>
public readonly record struct FixedUpTurnRates(FixedQ4816 Field, FixedQ4816 Contact, FixedQ4816 MinField) {
    /// <summary>Returns whether a solved field of this magnitude gives the body an up: non-zero and at least
    /// <see cref="MinField"/>. A field that does not is too faint to name a direction, and the body reads it as
    /// weightless.</summary>
    /// <param name="magnitude">The non-negative field magnitude, in metres per second squared.</param>
    /// <returns><see langword="true"/> when the field orients the body.</returns>
    public bool Orients(FixedQ4816 magnitude) => ((magnitude > FixedQ4816.Zero) && (magnitude >= MinField));
}
/// <summary>The one-time fixed-point compilation of a kit's obstruction-witness latch — see the authoring-side
/// <c>WorldObstructionLatch</c>.</summary>
/// <param name="DisplacementSquared">The squared world-unit distance a body must move from where the witness last
/// latched before it counts as having genuinely moved on.</param>
/// <param name="IdleThreshold">The raw role-channel magnitude below which the body counts as not actively
/// driving.</param>
/// <param name="GraceTicks">How many engine ticks an un-refreshed latch survives a solver pass reporting no push at
/// all.</param>
public readonly record struct FixedObstructionLatch(FixedQ4816 DisplacementSquared, FixedQ4816 IdleThreshold, ulong GraceTicks);
/// <summary>The one-time fixed-point compilation of a shaping row's <c>dynamics</c> facet — the second-order
/// follower alternative to a row's own <c>Along</c> facet, bound to the world's own simulation step width.
/// <see cref="Planar"/> steps the planar/drive lanes <c>ShapeVelocity</c> reads and, for a kit authoring a medium
/// hold whose governing row also names this facet, the same compiled step also drives the one-dimensional vertical
/// lane that hold's law reads (one authored row, one compiled propagator, two lane counts) — never a second
/// compile.</summary>
/// <param name="Planar">The compiled follower at the world step duration.</param>
/// <param name="Source">The dynamics used to bind an exact step at a different local duration.</param>
public readonly record struct FixedMotionDynamics(SecondOrderStep Planar, SecondOrderDynamics Source);
/// <summary>The compiled fixed-point form of an authored motion scalar envelope — the reusable seat-time clamp bound
/// every overridable motion-arm scalar shares. Authoring validation has already refused <see cref="Max"/> &lt;
/// <see cref="Min"/> by the time this compiles, so <see cref="Clamp"/> never faults.</summary>
public readonly record struct FixedMotionScalarEnvelope(FixedQ4816 Min, FixedQ4816 Max) {
    /// <summary>Restricts <paramref name="value"/> to this envelope's inclusive bound.</summary>
    public FixedQ4816 Clamp(FixedQ4816 value) => FixedQ4816.Clamp(
        value: value,
        minimum: Min,
        maximum: Max
    );
}
/// <summary>Identifies the along-axis rates whose absent authored value compiles to exact convergence.</summary>
[Flags]
public enum ShapingInstant : byte {
    /// <summary>Every rate is finite.</summary>
    None = 0,

    /// <summary>The engage lane converges immediately.</summary>
    Engage = (1 << 0),

    /// <summary>The reversal lane converges immediately.</summary>
    Reversal = (1 << 1),

    /// <summary>The release lane converges immediately.</summary>
    Release = (1 << 2),
}
/// <summary>The compiled form of a <c>shaping</c> row's <c>along</c> facet: the whole-vector response law's
/// engage/release rates (read when the row carries no <see cref="FixedShapingAcross"/>), and the drive
/// decomposition's longitudinal engage/reversal/release rates and backward target speed (read when it
/// does).</summary>
/// <param name="Engage">The whole-vector engage rate (u/s²), or the drive's longitudinal forward-accelerate
/// rate.</param>
/// <param name="ReversalRate">Unread without a paired <see cref="FixedShapingAcross"/>: the drive's sign-reversal
/// rate (u/s²) while back-throttle opposes forward travel.</param>
/// <param name="Release">The whole-vector release rate (u/s²), or the drive's coast-down rate.</param>
/// <param name="BackwardSpeed">Unread without a paired <see cref="FixedShapingAcross"/>: the backward target speed
/// (u/s) full back-throttle converges on from rest.</param>
/// <param name="Instant">The explicit absence-derived immediate-convergence lanes. Rate fields are zero where
/// their corresponding flag is set and are never interpreted without that flag.</param>
public readonly record struct FixedShapingAlong(FixedQ4816 Engage, FixedQ4816 ReversalRate, FixedQ4816 Release, FixedQ4816 BackwardSpeed, ShapingInstant Instant);
/// <summary>The compiled form of a <c>shaping</c> row's <c>across</c> facet — present only on a row that runs the
/// drive decomposition.</summary>
/// <param name="Lateral">The lateral convergence rate (u/s²) toward zero slip while this row governs.</param>
/// <param name="Instant">Whether lateral and residual slip are removed immediately.</param>
public readonly record struct FixedShapingAcross(FixedQ4816 Lateral, bool Instant);
/// <summary>The one-time fixed-point compilation of a kit's <c>turn</c> row — the steering rate every yaw-writing
/// motion operation reads, and the speed-scaled authority curve <see cref="BodyMotionOp.ResolveDriveFrame"/>,
/// <see cref="BodyMotionOp.ResolveYawAttitudeAndPlanarFrame"/>, and <see cref="BodyMotionOp.IntegrateLocalAttitude"/>
/// each apply identically.</summary>
/// <param name="Rate">The turn rate (rad/s) at full authority.</param>
/// <param name="ReferenceSpeed">The longitudinal/local speed (u/s) at which authority peaks, or zero — the
/// compiled sentinel for "not authored" — for full authority at every speed.</param>
/// <param name="Falloff">The fraction of full authority remaining at the kit's resolved move speed, in
/// <c>[0, 1]</c>; unread while <see cref="ReferenceSpeed"/> is zero.</param>
/// <param name="PitchRate">The pitch rate (rad/s) the Pitch channel commands under a pitched frame; zero locks it
/// planar.</param>
/// <param name="MaxPitch">The drive pitch clamp (radians) the integrator holds a pitched frame's facing inside;
/// unread while <paramref name="PitchRate"/> is zero.</param>
public readonly record struct FixedTurn(FixedQ4816 Rate, FixedQ4816 ReferenceSpeed, FixedQ4816 Falloff, FixedQ4816 PitchRate, FixedQ4816 MaxPitch);
/// <summary>The one-time fixed-point compilation of a kit's <c>speed</c> row — the movement rate every planar
/// motion operation reads.</summary>
/// <param name="Value">The profileless fallback speed (u/s); a seated profile's own claim overrides it before
/// <see cref="Envelope"/> clamps the resolved value.</param>
/// <param name="Envelope">The seat-time clamp bound, or <see langword="null"/> for none.</param>
/// <param name="HeldOrdinal">The resolved held-multiplier channel ordinal, or <c>-1</c> for a kit with no held
/// speed multiplier.</param>
/// <param name="HeldMultiplier">The multiplier applied to the resolved speed while the channel at
/// <see cref="HeldOrdinal"/> reads held; meaningless when <see cref="HeldOrdinal"/> is negative.</param>
public readonly record struct FixedSpeed(FixedQ4816 Value, FixedMotionScalarEnvelope? Envelope, int HeldOrdinal, FixedQ4816 HeldMultiplier);
