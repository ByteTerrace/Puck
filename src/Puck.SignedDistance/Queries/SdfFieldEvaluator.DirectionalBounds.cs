using System.Numerics;
using Puck.Maths;
using IntervalDual = Puck.Maths.FixedDual<Puck.Maths.FixedInterval>;

namespace Puck.SignedDistance.Queries;

public sealed partial class SdfFieldEvaluator {
    /// <summary>Bounds the analytic field's slope along a height chart over a world-space box. The planar chart points
    /// along +Y. The spherical chart points radially out from its centre. Piecewise smooth joins include the slopes
    /// on both sides of a seam.</summary>
    /// <param name="lower">The box's lower corner.</param>
    /// <param name="upper">The box's upper corner.</param>
    /// <param name="sphereCenter">The centre of the spherical chart, or <see langword="null"/> for the planar chart.</param>
    /// <param name="beforeClosingBox">Whether to read the analytic surface inside a source tile's closing box.</param>
    /// <returns>The slope enclosure, or <see cref="FixedInterval.Entire"/> when the walk cannot certify it.</returns>
    public FixedInterval ChartSlopeBounds(Vector3 lower, Vector3 upper, Vector3? sphereCenter, bool beforeClosingBox) {
        var walk = new ChartSlopeWalk(this, lower, upper, sphereCenter, beforeClosingBox);
        while (!walk.Advance(Puck.Abstractions.Jobs.WorkBudget.Unbounded)) { }
        return walk.Slope;
    }

    public sealed class ChartSlopeWalk : Puck.Abstractions.Jobs.IResumableWork {
        private readonly SdfFieldEvaluator m_field;
        private readonly WalkCheckpoint m_cursor = new();
        private readonly IntervalVector3 m_world;
        private readonly FixedInterval m_speed;
        private readonly int m_end;
        private DirectionalBounds? m_directional;
        public FixedInterval Slope { get; private set; } = FixedInterval.Entire;

        public ChartSlopeWalk(SdfFieldEvaluator field, Vector3 lower, Vector3 upper, Vector3? sphereCenter, bool beforeClosingBox) {
            m_field = field;
            var end = beforeClosingBox ? field.BeforeClosingBox() : field.m_instructions.Length;
            if (!field.m_hasShape || !end.HasValue || (lower.X > upper.X) || (lower.Y > upper.Y) || (lower.Z > upper.Z)) { return; }

            var world = new IntervalVector3(Axis(lower.X, upper.X), Axis(lower.Y, upper.Y), Axis(lower.Z, upper.Z));
            if (world.X.IsUnbounded || world.Y.IsUnbounded || world.Z.IsUnbounded ||
                !field.IsInFrame(new(world.X.Lower, world.Y.Lower, world.Z.Lower)) ||
                !field.IsInFrame(new(world.X.Upper, world.Y.Upper, world.Z.Upper))) { return; }

            var direction = new IntervalVector3(default, FixedInterval.MultiplicativeIdentity, default);
            var speed = FixedInterval.MultiplicativeIdentity;
            if (sphereCenter is { } center) {
                // Carry the radius vector through the walk, then divide by its length. Every column is a ray,
                // and the positive normalization cannot change the sign of its slope.
                direction = new(world.X - FixedInterval.Enclosing(center.X), world.Y - FixedInterval.Enclosing(center.Y), world.Z - FixedInterval.Enclosing(center.Z));
                speed = direction.Length;
                if (speed.Contains(FixedQ4816.Zero)) { return; }
            }

            m_directional = new DirectionalBounds(direction);
            m_world = world;
            m_end = end.Value;
            m_speed = speed;

            static FixedInterval Axis(float low, float high) => FixedInterval.Union(FixedInterval.Enclosing(low), FixedInterval.Enclosing(high));
        }

        public bool Advance(Puck.Abstractions.Jobs.WorkBudget budget) {
            if (m_directional is null) { return true; }
            m_cursor.Budget = budget;
            var primer = BoxPrimer.None;
            var walked = 0;
            var rotations = 0;
            var distance = m_field.WalkBounds(first: 0, end: m_end, world: m_world, query: new(box: m_world), reaches: [], primer: ref primer,
                cull: false, walked: ref walked, rotationsExpanded: ref rotations, directional: m_directional, cursor: m_cursor);
            if (m_cursor.Paused) { return false; }
            Slope = distance.IsUnbounded ? FixedInterval.Entire : m_directional.Slope / m_speed;
            m_directional = null;
            return true;
        }
    }

    private int? BeforeClosingBox() {
        if ((m_instructions.Length < 2) || (m_instructions[^1].Op != SdfOp.PopField)) { return null; }
        ref readonly var cap = ref m_instructions[^2];
        return ((cap.Op == SdfOp.ShapeBlend) && (cap.Shape == (uint)SdfShapeType.Box) && (cap.Blend == (uint)SdfBlendOp.Intersection))
            ? m_instructions.Length - 2
            : null;
    }

    // The bounds walk owns the tape, value enclosures and scope depth. Its optional derivative state only follows
    // the corresponding chain rules. A rule without a continuity and slope proof contributes an unbounded slope.
    // A hard join can drop that slope only when its value bounds exclude the branch over the whole box.
    private sealed class DirectionalBounds {
        private static readonly IntervalVector3 Unknown = new(FixedInterval.Entire, FixedInterval.Entire, FixedInterval.Entire);
        private readonly FixedInterval[] m_scopes = new FixedInterval[SdfProgramBuilder.MaxFieldScopeDepth];
        private readonly IntervalVector3 m_direction;
        private IntervalVector3 m_local;

        public DirectionalBounds(IntervalVector3 direction) => m_local = m_direction = direction;

        public FixedInterval Slope { get; private set; }
        public void Reset() => m_local = m_direction;
        public void UnknownPoint() => m_local = Unknown;
        public void UnknownField() => Slope = FixedInterval.Entire;

        public void Rotate(in RotationBounds rotation) => m_local = rotation.Map(m_local);

        public void Scale(IntervalVector3 scale) => m_local = new(m_local.X / scale.X, m_local.Y / scale.Y, m_local.Z / scale.Z);

        public void Edit(in CompiledInstruction instruction, FixedInterval current) {
            Slope = instruction.Op switch {
                SdfOp.Dilate => Slope,
                SdfOp.Onion => FixedDual.Abs(new IntervalDual(current, Slope)).Dual,
                _ => FixedInterval.Entire,
            };
        }

        public void Noise(in CompiledInstruction instruction, FixedInterval? weight) {
            var mask = weight ?? FixedInterval.MultiplicativeIdentity;
            if (mask == FixedInterval.AdditiveIdentity) { return; }
            if (mask.IsUnbounded || (mask.Lower != mask.Upper)) { UnknownField(); return; }

            var velocity = new IntervalVector3(m_local.X * instruction.Bounds0X, m_local.Y * instruction.Bounds1Y, m_local.Z * instruction.Bounds1Z);
            var gradient = Pcg3dLatticeNoise.Fbm3GradientBound(octaves: (int)instruction.Blend, gain: instruction.Bounds0Z, lacunarity: instruction.Bounds0W);
            var amplitude = FixedInterval.Abs(instruction.Bounds0Y * instruction.Bounds1X * mask);
            Slope += Spread(velocity.Length * gradient * amplitude);
        }

        public void Push(int depth) {
            m_scopes[depth] = Slope;
            Slope = default;
        }

        public void Pop(in CompiledInstruction instruction, int depth, FixedInterval saved, FixedInterval candidate) =>
            Slope = Blend(instruction.Blend, new(saved, m_scopes[depth]), new(candidate, ScaleSlope(Slope, in instruction)));

        public void Shape(in CompiledInstruction instruction, IntervalVector3 local, FixedInterval scale, FixedInterval current,
            FixedInterval candidate, FixedInterval erosion, bool maySkip) {
            var shape = (SdfShapeType)instruction.Shape;
            var dx = new IntervalDual(local.X, m_local.X);
            var dy = new IntervalDual(local.Y, m_local.Y);
            var dz = new IntervalDual(local.Z, m_local.Z);
            var slope = shape switch {
                SdfShapeType.Sphere => FixedDual.Magnitude(dx, dy, dz).Dual,
                SdfShapeType.Plane => IntervalVector3.Dot(left: m_local, right: instruction.BoundsVector),
                SdfShapeType.Box => Spread(m_local.Length),
                // The greater of the gauge and the box distance takes either one's slope.
                SdfShapeType.Superellipsoid when instruction.Bounds0W == Point(FixedQ4816.FromInteger(2)) =>
                    FixedInterval.Union(first: EllipsoidSlope(dx, dy, dz, instruction.BoundsVector, instruction.BoundsVector1), second: Spread(m_local.Length)),
                _ => FixedInterval.Entire,
            };

            if (maySkip || (erosion != FixedInterval.AdditiveIdentity)) { UnknownField(); return; }
            Slope = Blend(instruction.Blend, new(current, Slope), new(candidate, ScaleSlope(slope * scale, in instruction)));
        }

        // At exponent two, the shared superellipsoid formula takes the norm of the scaled coordinates.
        // The norm absorbs their absolute values. Enclose both the radius ratio and the packed render reciprocal.
        private static FixedInterval EllipsoidSlope(IntervalDual x, IntervalDual y, IntervalDual z, IntervalVector3 radii, IntervalVector3 inverse) {
            var min = FixedInterval.Min(radii.X, FixedInterval.Min(radii.Y, radii.Z));
            return FixedDual.Magnitude(x * FixedDual.Constant(Axis(radii.X, inverse.X)),
                y * FixedDual.Constant(Axis(radii.Y, inverse.Y)), z * FixedDual.Constant(Axis(radii.Z, inverse.Z))).Dual;

            FixedInterval Axis(FixedInterval radius, FixedInterval reciprocal) => FixedInterval.Union(min / radius, min * reciprocal);
        }

        private static FixedInterval ScaleSlope(FixedInterval slope, in CompiledInstruction instruction) =>
            (instruction.ScopeScale <= 0L) ? slope : slope * FixedInterval.Union(
                FixedInterval.Enclosing(instruction.ScopeScaleLow / ScopeScaleOne),
                FixedInterval.Enclosing(instruction.ScopeScaleHigh / ScopeScaleOne));

        private static FixedInterval Blend(uint operation, IntervalDual current, IntervalDual candidate) => (SdfBlendOp)operation switch {
            SdfBlendOp.Union => FixedDual.Min(current, candidate).Dual,
            SdfBlendOp.Intersection => FixedDual.Max(current, candidate).Dual,
            SdfBlendOp.Subtraction => FixedDual.Max(current, -candidate).Dual,
            _ => FixedInterval.Entire,
        };
    }
}
