using Puck.Maths;
using Puck.Physics.Motion;

namespace Puck.World.Server;

/// <summary>The facts a body's motion section alone decides: a static function of the section and whether the body is
/// rigid (which velocity rises or falls), so the same section always answers the same facts. The facts that read the
/// kit's hold rows or the solved gravity (<see cref="ActionFact.HoldingUnwalkable"/>,
/// <see cref="ActionFact.Unsupported"/>, <see cref="ActionFact.Weightless"/>) are the body's to answer.</summary>
/// <param name="Locomotion">The mask of a locomotion body with the section.</param>
/// <param name="Rigid">The mask of a rigid body with the section.</param>
internal readonly record struct BodyMotionFacts(BodyFacts Locomotion, BodyFacts Rigid) : IDerivation<BodyMotionSection, BodyMotionFacts> {
    /// <summary>Returns whether a fact the motion section decides holds.</summary>
    /// <param name="fact">The fact.</param>
    /// <param name="motion">The section.</param>
    /// <param name="rigid">Whether the body is rigid.</param>
    /// <returns><see langword="true"/> when it holds; <see langword="false"/> for a fact the section does not decide.</returns>
    public static bool Holds(ActionFact fact, in BodyMotionSection motion, bool rigid) => fact switch {
        ActionFact.Grounded => motion.Grounded,
        ActionFact.Airborne => !motion.Grounded,
        ActionFact.Rising => ((rigid ? motion.RigidVelocity.Y : motion.VerticalVelocity) > FixedQ4816.Zero),
        ActionFact.Falling => ((rigid ? motion.RigidVelocity.Y : motion.VerticalVelocity) < FixedQ4816.Zero),
        ActionFact.InMedium => motion.InMedium,
        ActionFact.AtMediumBand => motion.AtMediumBand,
        ActionFact.Resting => motion.RigidResting,
        ActionFact.Carrying => (motion.Carrying >= 0),
        ActionFact.Carried => (motion.CarriedBy >= 0),
        ActionFact.AffectedBy => (motion.AffectingSubject >= 0),
        _ => false,
    };
    /// <summary>Returns whether the motion section decides a fact.</summary>
    /// <param name="fact">The fact.</param>
    /// <returns><see langword="false"/> for a fact that reads the hold rows or the solved gravity.</returns>
    public static bool Decides(ActionFact fact) => (fact is not (ActionFact.HoldingUnwalkable or ActionFact.Unsupported or ActionFact.Weightless));

    /// <inheritdoc/>
    public static BodyMotionFacts Derive(in BodyMotionSection section) {
        var (locomotion, rigid) = (BodyFacts.None, BodyFacts.None);

        foreach (var fact in BodyFactVocabulary.Publishable) {
            if (!Decides(fact: fact)) { continue; }
            if (Holds(fact: fact, motion: in section, rigid: false)) { locomotion |= BodyFactVocabulary.Bit(fact: fact); }
            if (Holds(fact: fact, motion: in section, rigid: true)) { rigid |= BodyFactVocabulary.Bit(fact: fact); }
        }
        return new(Locomotion: locomotion, Rigid: rigid);
    }
}
