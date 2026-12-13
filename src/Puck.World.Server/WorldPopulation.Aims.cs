using Puck.Maths;

namespace Puck.World.Server;

public sealed partial class WorldPopulation {
    private PopulationAimField? m_aimField;

    /// <summary>Gets the solids a body's aim casts against: every solid the world's contact holds, as it stands now
    /// (<see cref="WorldAimEvaluation"/>). A surface of an analytic static solid names its placement.</summary>
    public IWorldAimField AimField => (m_aimField ??= new PopulationAimField(population: this));

    // The aim field over whichever contact field the population holds when a cast asks. Rule evaluation casts it, on the
    // serial path, so a cast borrows from the population's serial scratch.
    private sealed class PopulationAimField(WorldPopulation population) : IWorldAimField {
        public bool TryCast(in FixedVector3 origin, in FixedVector3 direction, FixedQ4816 reach, out WorldAimHit hit) {
            switch (population.m_baseContactField) {
                case WorldColliderSet colliders when colliders.TrySurfaceAlong(candidate: out var candidate, direction: in direction, maxDistance: reach, origin: in origin, placement: out var placement,
                    scratch: population.SerialScratch):
                    hit = new WorldAimHit(Normal: candidate.Normal, Placement: placement, Point: candidate.Point);
                    return true;
                case WorldSolidField solids when solids.Query.Raycast(dir: direction, hit: out var ray, maxDist: reach, origin: FixedPosition.FromLocal(local: origin)):
                    var normal = (((solids.Query is IFieldEvaluator evaluator) && evaluator.TryFieldGradient(gradient: out var gradient, position: ray.Point) && (gradient.LengthSquared > FixedQ4816.Zero))
                        ? gradient.Normalize()
                        : FixedVector3.Zero);

                    hit = new WorldAimHit(Normal: normal, Placement: null, Point: ray.Point.Delta(origin: FixedPosition.Zero));
                    return true;
                default:
                    hit = default;
                    return false;
            }
        }
    }
}
