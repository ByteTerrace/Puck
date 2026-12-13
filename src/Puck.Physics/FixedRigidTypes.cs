using Puck.Maths;

namespace Puck.Physics;

/// <summary>
/// Where each family of solver quantity sits in its 64-bit carrier. Mass and inertia span a wider window than any one
/// carrier holds once world scale and density are free, so the placement is a per-body-family parameter rather than a
/// library constant. Impulse spans the same window, since it is mass times velocity: a body a thousandth of a kilogram
/// carries a per-substep gravity impulse below one Q48.16 raw, so impulses have their own placement too. Length and
/// velocity stay at <see cref="FixedQ4816"/>'s own scale because that is what the vector and quaternion types carry.
/// </summary>
/// <param name="InverseMass">The fraction bit count inverse mass is placed at.</param>
/// <param name="InverseInertia">The fraction bit count the body-local inverse inertia tensor is placed at.</param>
/// <param name="EffectiveMass">The fraction bit count a constraint's effective mass is placed at.</param>
/// <param name="Impulse">The fraction bit count every accumulated and applied impulse raw (linear and angular) is placed
/// at.</param>
public readonly record struct FixedRigidScales(int InverseMass, int InverseInertia, int EffectiveMass, int Impulse) {
    /// <summary>A placement that suits a body from about a tenth of a gram to a hundred kilograms at metre scale: 32
    /// impulse fraction bits resolve a tenth of a gram's gravity impulse at a 480 Hz substep in thousands of raws and
    /// still carry two billion newton-seconds.</summary>
    public static FixedRigidScales RoomScale => new(
        EffectiveMass: 32,
        Impulse: 32,
        InverseInertia: 40,
        InverseMass: 40
    );
}
/// <summary>
/// What one island of a rigid step counted as it solved (<see cref="FixedRigidWorld.SolveIsland"/>): its constraint
/// slots, its manifolds the step left quiescent and its kernel refusals. Each is a sum over manifolds and kernel calls, so
/// the islands' tallies added in any order are the counts one <see cref="FixedRigidWorld.Step"/> over every island
/// makes.
/// </summary>
/// <param name="Constraints">The constraint slots the island solved.</param>
/// <param name="QuiescentManifolds">The island's manifolds whose largest applied-impulse change the step left at or
/// below <see cref="FixedRigidSolverOptions.ConvergenceToleranceRaw"/>.</param>
/// <param name="Refusals">The kernel refusals the island's solve counted.</param>
public readonly record struct FixedRigidStepTally(int Constraints, int QuiescentManifolds, int Refusals) {
    /// <summary>Returns this tally with another island's added.</summary>
    /// <param name="other">The other island's tally.</param>
    /// <returns>The sum of the two.</returns>
    public FixedRigidStepTally Add(FixedRigidStepTally other) => new(
        Constraints: (Constraints + other.Constraints),
        QuiescentManifolds: (QuiescentManifolds + other.QuiescentManifolds),
        Refusals: (Refusals + other.Refusals)
    );
}
/// <summary>
/// The rigid solver's controls: the step's rate and substep sequence, the contact softness and the carrier placement.
/// Friction and restitution are per contact pair (<see cref="FixedRigidManifold"/>), and a body's acceleration is its own
/// (<see cref="FixedRigidBody.Acceleration"/>), so neither is a world-wide option.
/// </summary>
public sealed class FixedRigidSolverOptions {
    /// <summary>The world's simulation rate in hertz.</summary>
    public int RateHz { get; init; } = 60;
    /// <summary>The number of temporal substeps per step.</summary>
    public int SubstepCount { get; init; } = 4;
    /// <summary>The number of biased solve iterations per substep.</summary>
    public int SolveIterations { get; init; } = 1;
    /// <summary>The number of unbiased relax iterations per substep.</summary>
    public int RelaxIterations { get; init; } = 1;
    /// <summary>The number of restitution iterations per step.</summary>
    public int RestitutionIterations { get; init; } = 1;

    /// <summary>The authored contact frequency, before the substep-derived clamp.</summary>
    public FixedQ4816 ContactHertz { get; init; }
    /// <summary>The authored contact damping ratio.</summary>
    public FixedQ4816 ContactDampingRatio { get; init; }
    /// <summary>The ceiling on the push-out speed a biased solve may request.</summary>
    public FixedQ4816 ContactSpeed { get; init; }

    /// <summary>The closing normal speed below which a contact restitutes at zero rather than its pair's coefficient.</summary>
    public FixedQ4816 RestitutionThreshold { get; init; } = FixedQ4816.FromInteger(value: 1L);
    /// <summary>The rest offset: the separation a contact settles at. A contact whose separation lies within twice this
    /// of zero is held as a plain non-penetration constraint, with no bias and no softness, so a body at rest neither
    /// sinks under its load nor jitters; a deeper contact's soft push and a speculative contact's approach both aim at
    /// this separation, so either ends inside that band. It must exceed the soft contact's own deflection under the
    /// loads the world rests (gravity over the contact frequency squared, per body of load) for a resting body to reach
    /// the band rather than settle at the soft spring's deflection below zero.</summary>
    public FixedQ4816 RestOffset { get; init; } = FixedQ4816.FromRawBits(value: 32L);
    /// <summary>Whether stored impulses are re-applied at the head of each substep.</summary>
    public bool WarmStart { get; init; } = true;
    /// <summary>The largest accumulated impulse change, in raw units at <see cref="FixedRigidScales.Impulse"/>, an
    /// iteration may leave and still be read as converged. It is a READING, never a control: the solve always runs its
    /// full iteration budget, so changing this cannot change a trajectory.</summary>
    public long ConvergenceToleranceRaw { get; init; } = (64L << 16);
    /// <summary>Where each family of solver quantity sits in its carrier.</summary>
    public FixedRigidScales Scales { get; init; } = FixedRigidScales.RoomScale;
}
/// <summary>
/// One rigid body as the solver sees it. There is no absolute position anywhere on this type: the solver reads the
/// per-step displacement it has itself accumulated and the contact anchors a candidate carried, and nothing else. The
/// owning fixture holds the absolute placement and applies the committed displacement at the end of a step. A body with
/// zero inverse mass is static: it never receives an impulse and never integrates, but its velocity still enters a
/// contact's relative velocity, so a kinematic body pushes without being pushed.
/// </summary>
public sealed class FixedRigidBody {
    /// <summary>The uniform acceleration (gravity and any applied field) the solver adds to a dynamic body's linear
    /// velocity each substep, in world axes.</summary>
    public FixedVector3 Acceleration { get; set; }
    /// <summary>The angular velocity in world axes.</summary>
    public FixedVector3 AngularVelocity { get; set; }
    /// <summary>Gets the rotation taking body axes to world axes as of the current substep.</summary>
    public FixedQuaternion CurrentOrientation => (DeltaRotation * Orientation);
    /// <summary>The displacement accumulated within the current step.</summary>
    public FixedVector3 DeltaPosition { get; set; }
    /// <summary>The body-local inverse inertia's <c>(0,0)</c> entry.</summary>
    public long InverseInertiaXX { get; set; }
    /// <summary>The body-local inverse inertia's <c>(0,1)</c> entry.</summary>
    public long InverseInertiaXY { get; set; }
    /// <summary>The body-local inverse inertia's <c>(0,2)</c> entry.</summary>
    public long InverseInertiaXZ { get; set; }
    /// <summary>The body-local inverse inertia's <c>(1,1)</c> entry.</summary>
    public long InverseInertiaYY { get; set; }
    /// <summary>The body-local inverse inertia's <c>(1,2)</c> entry.</summary>
    public long InverseInertiaYZ { get; set; }
    /// <summary>The body-local inverse inertia's <c>(2,2)</c> entry.</summary>
    public long InverseInertiaZZ { get; set; }
    /// <summary>The inverse mass raw, at <see cref="FixedRigidScales.InverseMass"/>; zero marks a static body.</summary>
    public long InverseMassRaw { get; set; }
    /// <summary>Gets whether the body responds to impulses.</summary>
    public bool IsDynamic => (InverseMassRaw > 0L);
    /// <summary>The linear velocity in world axes.</summary>
    public FixedVector3 LinearVelocity { get; set; }

    /// <summary>The rotation taking body axes to world axes at the head of the step.</summary>
    public FixedQuaternion Orientation { get; set; } = FixedQuaternion.Identity;
    /// <summary>The rotation accumulated within the current step.</summary>
    public FixedQuaternion DeltaRotation { get; set; } = FixedQuaternion.Identity;

    /// <summary>Folds the persistent simulation state into a running digest in a fixed order — linear velocity,
    /// angular velocity, then orientation — leaving the per-step accumulators outside the digest.</summary>
    /// <param name="digest">The running digest, advanced in place.</param>
    public void Fold(ref ProbeHash digest) {
        LinearVelocity.AppendHash(hash: ref digest);
        AngularVelocity.AppendHash(hash: ref digest);
        Orientation.AppendHash(hash: ref digest);
    }
    /// <summary>Clears the per-step displacement accumulators.</summary>
    public void ResetStepAccumulators() {
        DeltaPosition = FixedVector3.Zero;
        DeltaRotation = FixedQuaternion.Identity;
    }
}
