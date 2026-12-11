using Puck.Assets.Documents;
using Puck.Maths;

namespace Puck.World;

/// <summary>A kit's carry facet: the seam a body picks up and puts down another body through
/// (<c>body.carry</c>/<c>body.release</c>, a rule's <c>carryBody</c>/<c>releaseCarried</c>). Presence is the whole
/// switch: a body wearing this kit may hold at most one other body at a time, at <see cref="Offset"/> from its own root
/// and orientation. Absent, a kit's body always refuses <c>body.carry</c> by name — the same "presence is the switch"
/// convention <see cref="WorldRigid"/> carries for the rigid facet.</summary>
/// <param name="Offset">The full-scale carry point, in the carrier's own body-local axes: a carried body's world
/// pose tracks <c>root + orientation·(Offset × Scale)</c> every tick it stays attached.</param>
/// <param name="MaxCarryFraction">The fraction of the carrier's own mass (its kit's <see cref="WorldKit.OwnMass"/>,
/// scaled by its live <c>Scale</c> under the mass ∝ Scale³ law <see cref="WorldRigid"/> derives against) a body it
/// picks up may weigh at most: a rigid body its scaled <see cref="WorldRigid.Mass"/>, a walker its kit's scaled
/// inertial mass. Non-negative; 1 (the default) admits a body up to the carrier's own mass.</param>
/// <param name="MaxReach">The greatest distance, in world units, between the carrier's and the target's positions
/// <c>body.carry</c> admits. Must be strictly positive.</param>
public sealed record WorldCarry(DocumentVector3 Offset, float MaxCarryFraction = 1f, float MaxReach = 0f);
/// <summary>The one-time fixed-point compilation of a kit's <see cref="WorldCarry"/> facet.</summary>
/// <param name="Offset">The compiled full-scale carry point, in the carrier's own body-local axes.</param>
/// <param name="MaxCarryMass">The compiled ceiling the carrier's <see cref="WorldKit.OwnMass"/> ×
/// <see cref="WorldCarry.MaxCarryFraction"/> resolves to, at the carrier's Scale == 1 — <c>WorldBody.TryBeginCarry</c>
/// scales this by the carrier's own live Scale³ before comparing it to a candidate's scaled mass, the same law
/// <see cref="FixedWorldRigid"/> itself scales mass under.</param>
/// <param name="MaxReach">The compiled reach ceiling.</param>
public readonly record struct FixedWorldCarry(FixedVector3 Offset, FixedQ4816 MaxCarryMass, FixedQ4816 MaxReach) {
    /// <summary>Compiles an authored <see cref="WorldCarry"/> facet against its carrier's mass. Validation
    /// (<see cref="WorldDefinitionValidator"/>) has already proved that the offset, reach, and derived mass ceiling
    /// fit the fixed-point representation by the time this runs.</summary>
    /// <param name="carry">The authored carry facet.</param>
    /// <param name="ownMass">The carrier kit's own mass (<see cref="WorldKit.OwnMass"/>).</param>
    /// <returns>The compiled facet.</returns>
    /// <exception cref="InvalidOperationException">The caller bypassed document validation and the facet is not
    /// representable.</exception>
    public static FixedWorldCarry Compile(WorldCarry carry, float ownMass) {
        if (!TryCompile(
            carry: carry,
            compiled: out var compiled,
            ownMass: ownMass,
            reason: out var reason
        )) {
            throw new InvalidOperationException(message: reason);
        }

        return compiled;
    }
    /// <summary>Attempts the fixed-point derivation without throwing, for strict document-boundary validation.</summary>
    /// <param name="carry">The authored carry facet.</param>
    /// <param name="ownMass">The carrier kit's own mass (<see cref="WorldKit.OwnMass"/>).</param>
    /// <param name="compiled">The compiled facet on success; otherwise the default value.</param>
    /// <param name="reason">The named representation failure; empty on success.</param>
    /// <returns><see langword="true"/> exactly when every authored and derived value is representable.</returns>
    public static bool TryCompile(WorldCarry carry, float ownMass, out FixedWorldCarry compiled, out string reason) {
        compiled = default;
        var fixedMaximum = ((double)FixedQ4816.MaxValue);
        var offset = carry.Offset.Value;

        if (
            !VectorFunctions.IsFinite(vector: offset) ||
            (Math.Abs(value: offset.X) > fixedMaximum) ||
            (Math.Abs(value: offset.Y) > fixedMaximum) ||
            (Math.Abs(value: offset.Z) > fixedMaximum)
        ) {
            reason = "A carry offset leaves the engine's fixed-point representation.";
            return false;
        }

        if (
            !float.IsFinite(f: ownMass) ||
            !float.IsFinite(f: carry.MaxCarryFraction) ||
            !float.IsFinite(f: carry.MaxReach) ||
            (Math.Abs(value: ownMass) > fixedMaximum) ||
            (Math.Abs(value: carry.MaxCarryFraction) > fixedMaximum) ||
            (Math.Abs(value: carry.MaxReach) > fixedMaximum)
        ) {
            reason = "A carrier's mass, a carry fraction, or a reach leaves the engine's fixed-point representation.";
            return false;
        }

        var mass = FixedQ4816.FromDouble(value: ownMass);
        var fraction = FixedQ4816.FromDouble(value: carry.MaxCarryFraction);
        var reach = FixedQ4816.FromDouble(value: carry.MaxReach);

        if (
            (mass < FixedQ4816.Zero) ||
            (fraction < FixedQ4816.Zero) ||
            (reach <= FixedQ4816.Zero)
        ) {
            reason = "A carrier's mass or carry fraction is negative, or a reach is not positive, in the engine's fixed-point representation.";
            return false;
        }

        if (!FusedArithmetic.TryMixedScaleProduct(
            a: mass.Value,
            fractionBitsA: FixedQ4816.FractionBitCount,
            b: fraction.Value,
            fractionBitsB: FixedQ4816.FractionBitCount,
            fractionBitsOut: FixedQ4816.FractionBitCount,
            result: out var maxCarryMassRaw
        )) {
            reason = "A carrier's mass times its carry fraction leaves the engine's fixed-point representation.";
            return false;
        }

        compiled = new FixedWorldCarry(
            Offset: FixedVector3.FromVector3(value: offset),
            MaxCarryMass: FixedQ4816.FromRawBits(value: maxCarryMassRaw),
            MaxReach: reach
        );
        reason = "";
        return true;
    }
}
