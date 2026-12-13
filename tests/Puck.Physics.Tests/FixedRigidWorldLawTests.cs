using Puck.Maths;

namespace Puck.Physics.Tests;

/// <summary>Laws for <see cref="FixedRigidWorld"/> fed by <see cref="FixedRigidContacts"/>: a box resting flat holds four
/// manifold slots whose feature ids stay put from step to step, a stack stands, friction stops a slide, the solve is
/// independent of the order the candidates were generated in, and a step solved island by island
/// (<see cref="FixedRigidIslands"/>) is bit-identical to one sweep.</summary>
public sealed class FixedRigidWorldLawTests {
    private const int FloorId = -1;

    private static readonly FixedQ4816 Half = FixedQ4816.FromDouble(value: 0.1d);
    private static readonly FixedVector3 Up = FixedVector3.UnitY;
    private static readonly FixedVector3 Gravity = new(X: FixedQ4816.Zero, Y: FixedQ4816.FromDouble(value: -9.81d), Z: FixedQ4816.Zero);

    // A box world over a floor at y = 0: absolute poses here, solver views in the world, one contact query a pair a step.
    private sealed class BoxWorld(double halfX = 0.1d, double halfY = 0.1d, double halfZ = 0.1d, double mass = 1d, int rateHz = 60, int substeps = 4) {
        private readonly FixedRigidWorld m_world = new(options: new FixedRigidSolverOptions {
            ContactHertz = FixedQ4816.FromInteger(value: 30L),
            ContactDampingRatio = FixedQ4816.FromInteger(value: 10L),
            ContactSpeed = FixedQ4816.FromInteger(value: 3L),
            RateHz = rateHz,
            SubstepCount = substeps,
        });
        private readonly FixedRigidBody m_floor = new();
        private readonly FixedVector3 m_half = new(X: FixedQ4816.FromDouble(value: halfX), Y: FixedQ4816.FromDouble(value: halfY), Z: FixedQ4816.FromDouble(value: halfZ));

        internal readonly List<FixedVector3> Positions = [];
        internal readonly List<FixedQuaternion> Orientations = [];
        internal readonly List<FixedRigidBody> Bodies = [];
        internal readonly List<FixedRigidManifold> FloorManifolds = [];
        internal readonly Dictionary<(int, int), FixedRigidManifold> PairManifolds = [];
        internal readonly FixedRigidIslands Islands = new();
        internal FixedQ4816 Friction = FixedQ4816.FromDouble(value: 0.6d);
        internal FixedQ4816 Restitution = FixedQ4816.Zero;

        internal int RefusalCount => m_world.RefusalCount;
        internal FixedBodyColliderVolume Volume => new(
            Kind: FixedBodyColliderKind.Box,
            Center: FixedVector3.Zero,
            Endpoint: FixedVector3.Zero,
            HalfExtents: m_half,
            Rotation: FixedQuaternion.Identity,
            Radius: FixedQ4816.Zero
        );

        internal int Add(FixedVector3 position) {
            // A uniform box of half extents (x, y, z): I = m (b^2 + c^2) / 3 about each axis.
            static double Inertia(double mass, double b, double c) => ((mass * ((b * b) + (c * c))) / 3d);

            Positions.Add(item: position);
            Orientations.Add(item: FixedQuaternion.Identity);
            Bodies.Add(item: new FixedRigidBody {
                Acceleration = Gravity,
                InverseMassRaw = Raw(bits: 40, value: (1d / mass)),
                InverseInertiaXX = Raw(value: (1d / Inertia(b: halfY, c: halfZ, mass: mass)), bits: 40),
                InverseInertiaYY = Raw(value: (1d / Inertia(b: halfX, c: halfZ, mass: mass)), bits: 40),
                InverseInertiaZZ = Raw(value: (1d / Inertia(b: halfX, c: halfY, mass: mass)), bits: 40),
            });
            FloorManifolds.Add(item: new FixedRigidManifold());

            return (Bodies.Count - 1);
        }
        internal FixedRigidContactShape Shape(int id) => new(
            CenterOffset: FixedVector3.Zero,
            Id: id,
            Orientation: Orientations[id],
            Root: Positions[id],
            Volume: Volume
        );
        // One step: one floor query and one overlap query a pair, the candidates handed over in the order `order` names;
        // solved as one sweep, or island by island when `islands` is set.
        internal void Step(Func<List<FixedTwoBodyContact>, List<FixedTwoBodyContact>>? order = null, bool islands = false) {
            // The manifolds are values: the step solves copies in its own array and the solved ones are copied back.
            var active = new List<(int Floor, (int, int) Pair)>();
            var candidates = new List<FixedTwoBodyContact>();
            Span<FixedVector3> anchors = stackalloc FixedVector3[FixedRigidWitness.MaximumSupportPoints];
            Span<int> features = stackalloc int[FixedRigidWitness.MaximumSupportPoints];

            for (var id = 0; (id < Bodies.Count); id++) {
                Bodies[id].Orientation = Orientations[id];
                candidates.Clear();

                var count = FixedRigidWitness.SupportManifold(anchors: anchors, centerOffset: FixedVector3.Zero, features: features,
                    normal: Up, orientation: Orientations[id], volume: Volume);
                var lowest = FixedQ4816.MaxValue;

                for (var point = 0; (point < count); point++) {
                    lowest = FixedQ4816.Min(x: lowest, y: (Positions[id].Y + anchors[point].Y));
                }

                // A probe of the step's predicted fall: the floor is a candidate once the step could reach it.
                var reach = FixedQ4816.Max(x: FixedQ4816.FromDouble(value: 0.02d), y: ((-Bodies[id].LinearVelocity.Y / FixedQ4816.FromInteger(value: rateHz)) + FixedQ4816.FromDouble(value: 0.02d)));

                if (lowest <= reach) {
                    _ = FixedRigidContacts.AppendSurface(body: Shape(id: id), candidates: candidates, normal: Up, separation: lowest,
                        sourceId: 0, surfaceId: FloorId);
                }

                ref var manifold = ref System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: FloorManifolds)[id];

                manifold.BodyA = m_floor;
                manifold.BodyB = Bodies[id];
                manifold.Friction = Friction;
                manifold.Restitution = Restitution;
                manifold.Associate(candidates: (order?.Invoke(arg: candidates) ?? candidates));

                if (manifold.Slots.ActiveCount > 0) {
                    active.Add(item: (id, default));
                }
            }

            for (var lower = 0; (lower < Bodies.Count); lower++) {
                for (var upper = (lower + 1); (upper < Bodies.Count); upper++) {
                    if (!FixedDynamicBodyContacts.TryCorrection(leftPosition: Positions[upper], leftOrientation: Orientations[upper],
                        leftVolumes: [Volume], rightPosition: Positions[lower], rightOrientation: Orientations[lower],
                        rightVolumes: [Volume], tieBreaker: lower ^ upper, correction: out var correction)) {
                        continue;
                    }

                    candidates.Clear();
                    _ = FixedRigidContacts.AppendPair(a: Shape(id: lower), b: Shape(id: upper), candidates: candidates,
                        clipMargin: FixedQ4816.FromDouble(value: 0.005d), depth: correction.Length, normal: correction.Normalize(), sourceId: 0);

                    ref var manifold = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(dictionary: PairManifolds, exists: out _, key: (lower, upper));

                    manifold.BodyA = Bodies[lower];
                    manifold.BodyB = Bodies[upper];
                    manifold.Friction = Friction;
                    manifold.Associate(candidates: (order?.Invoke(arg: candidates) ?? candidates));
                    active.Add(item: (-1, (lower, upper)));
                }
            }

            var solved = new FixedRigidManifold[active.Count];

            for (var at = 0; (at < active.Count); at++) {
                solved[at] = ((active[at].Floor >= 0) ? FloorManifolds[active[at].Floor] : PairManifolds[active[at].Pair]);
            }
            if (islands) {
                SolveByIslands(active: active, solved: solved);
            } else {
                m_world.Step(bodies: Bodies.ToArray(), manifolds: solved);
            }
            for (var at = 0; (at < active.Count); at++) {
                if (active[at].Floor >= 0) { FloorManifolds[active[at].Floor] = solved[at]; } else { PairManifolds[active[at].Pair] = solved[at]; }
            }

            for (var id = 0; (id < Bodies.Count); id++) {
                Positions[id] += Bodies[id].DeltaPosition;
                Orientations[id] = (Bodies[id].DeltaRotation * Orientations[id]).Normalize();
            }
        }
        // The step's manifolds solved island by island, the last island first: no island reads what another writes, so
        // the order they run in is free. The solved manifolds go back to the step's order.
        private void SolveByIslands(List<(int Floor, (int, int) Pair)> active, FixedRigidManifold[] solved) {
            var sideA = new int[active.Count];
            var sideB = new int[active.Count];

            for (var at = 0; (at < active.Count); at++) {
                (sideA[at], sideB[at]) = ((active[at].Floor >= 0) ? (-1, active[at].Floor) : active[at].Pair);
            }
            Islands.Build(bodies: Bodies.Count, sideA: sideA, sideB: sideB);

            var bodies = new FixedRigidBody[Bodies.Count];
            var manifolds = new FixedRigidManifold[solved.Length];

            for (var position = 0; (position < bodies.Length); position++) { bodies[position] = Bodies[Islands.BodyOrder[position]]; }
            for (var position = 0; (position < manifolds.Length); position++) { manifolds[position] = solved[Islands.ManifoldOrder[position]]; }
            m_world.BeginStep(bodies: bodies, manifolds: manifolds);

            var tally = default(FixedRigidStepTally);

            for (var island = (Islands.Count - 1); (island >= 0); island--) {
                var bodyStart = Islands.BodyStart(island: island);
                var manifoldStart = Islands.ManifoldStart(island: island);

                tally = tally.Add(other: m_world.SolveIsland(
                    bodies: bodies.AsSpan(start: bodyStart, length: (Islands.BodyEnd(island: island) - bodyStart)),
                    manifolds: manifolds.AsSpan(start: manifoldStart, length: (Islands.ManifoldEnd(island: island) - manifoldStart))
                ));
            }
            m_world.EndStep(tally: tally);
            for (var position = 0; (position < manifolds.Length); position++) { solved[Islands.ManifoldOrder[position]] = manifolds[position]; }
        }
    }

    private static long Raw(double value, int bits) => ((long)Math.Round(a: (value * Math.Pow(x: 2d, y: bits))));
    private static FixedVector3 At(double x, double y, double z) => new(X: FixedQ4816.FromDouble(value: x), Y: FixedQ4816.FromDouble(value: y), Z: FixedQ4816.FromDouble(value: z));

    [Fact]
    public void ACurvedPointStopsSpinningOnlyWithALoadedContactPatch() {
        static FixedQ4816 Spin(double patch, bool loaded) {
            var body = new FixedRigidBody {
                Acceleration = (loaded ? Gravity : FixedVector3.Zero),
                AngularVelocity = At(x: 0d, y: 4d, z: 0d),
                InverseMassRaw = Raw(bits: 40, value: 1d),
                InverseInertiaXX = Raw(bits: 40, value: 250d),
                InverseInertiaYY = Raw(bits: 40, value: 250d),
                InverseInertiaZZ = Raw(bits: 40, value: 250d),
            };
            var floor = new FixedRigidBody();
            FixedRigidManifold[] manifolds = [new FixedRigidManifold { BodyA = floor, BodyB = body, RollingResistance = FixedQ4816.FromDouble(value: patch) }];
            ref var manifold = ref manifolds[0];
            var world = new FixedRigidWorld(options: new FixedRigidSolverOptions());
            var point = new FixedTwoBodyContact(AnchorA: FixedVector3.Zero, AnchorB: At(x: 0d, y: -0.1d, z: 0d),
                BodyIdA: FloorId, BodyIdB: 0, FeatureId: 0, Normal: Up, Separation: FixedQ4816.Zero, SourceId: 0,
                RadiusA: FixedQ4816.Zero, RadiusB: FixedQ4816.FromDouble(value: 0.1d));

            for (var step = 0; (step < 120); step++) {
                manifold.Associate(candidates: [point]);
                world.Step(bodies: [body], manifolds: manifolds);
                Assert.Equal(expected: 1, actual: manifold.Slots.ActiveCount);
                for (var slot = 0; (slot < FixedPairManifoldSlotTable.Capacity); slot++) {
                    if (!manifold.Slots[slot].Occupied) { continue; }
                    ref readonly var state = ref manifold.Slots[slot];
                    var limit = ((long)((((Int128)state.NormalImpulseRaw) * manifold.RollingResistance.Value) >> FixedQ4816.FractionBitCount));

                    Assert.True(condition: (Math.Abs(value: state.TorsionalImpulseRaw) <= limit));
                }
            }
            Assert.Equal(expected: 0, actual: world.RefusalCount);
            return body.AngularVelocity.Y;
        }

        Assert.True(condition: (FixedQ4816.Abs(value: Spin(loaded: true, patch: 0.001d)) <= FixedQ4816.Epsilon));
        Assert.Equal(expected: FixedQ4816.FromInteger(value: 4L), actual: Spin(loaded: true, patch: 0d));
        Assert.Equal(expected: FixedQ4816.FromInteger(value: 4L), actual: Spin(loaded: false, patch: 0.001d));
    }
    [Fact]
    public void ABoxRestingFlatHoldsFourSlotsWithStableFeatureIds() {
        var world = new BoxWorld();
        var box = world.Add(position: At(x: 0d, y: 0.1d, z: 0d));
        int[]? first = null;

        for (var step = 0; (step < 120); step++) {
            world.Step();

            var slots = world.FloorManifolds[box].Slots;
            var features = new int[FixedPairManifoldSlotTable.Capacity];

            for (var index = 0; (index < FixedPairManifoldSlotTable.Capacity); index++) {
                features[index] = (slots[index].Occupied ? slots[index].FeatureId : -1);
            }

            Assert.Equal(expected: 4, actual: slots.ActiveCount);
            first ??= features;
            Assert.Equal(actual: features, expected: first);
        }

        // The four bottom corners of a cube resting on its -Y face: the corner ids with the Y bit clear.
        Assert.Equal(expected: [0, 1, 4, 5], actual: first!.Where(predicate: static feature => (feature >= 0)).Order());
        Assert.Equal(expected: 0, actual: world.RefusalCount);
        Assert.True(condition: (FixedQ4816.Abs(value: (world.Positions[box].Y - Half)) < FixedQ4816.FromDouble(value: 0.005d)),
            userMessage: $"the box rests at y={((double)world.Positions[box].Y)}");
        Assert.True(condition: (world.Bodies[box].LinearVelocity.Length < FixedQ4816.FromDouble(value: 0.01d)));
    }
    [Fact]
    public void AStepSolvedIslandByIslandMatchesOneSweepBitForBit() {
        // Two stacks a metre apart, the second's top box dropped onto it: two piles on one floor, so two islands once
        // their pair contacts form, each solved alone, the last first.
        static BoxWorld Scene() {
            var world = new BoxWorld();

            for (var level = 0; (level < 3); level++) {
                _ = world.Add(position: At(x: (0.01d * level), y: (0.1d + (0.2d * level)), z: 0d));
            }
            _ = world.Add(position: At(x: 1d, y: 0.1d, z: 0d));
            _ = world.Add(position: At(x: 1.02d, y: 0.45d, z: 0d));
            return world;
        }

        var whole = Scene();
        var split = Scene();
        var fewest = int.MaxValue;

        for (var step = 0; (step < 240); step++) {
            whole.Step();
            split.Step(islands: true);
            fewest = Math.Min(val1: fewest, val2: split.Islands.Count);

            for (var id = 0; (id < whole.Bodies.Count); id++) {
                Assert.Equal(expected: whole.Positions[id], actual: split.Positions[id]);
                Assert.Equal(expected: whole.Orientations[id], actual: split.Orientations[id]);
                Assert.Equal(expected: whole.Bodies[id].LinearVelocity, actual: split.Bodies[id].LinearVelocity);
                Assert.Equal(expected: whole.Bodies[id].AngularVelocity, actual: split.Bodies[id].AngularVelocity);
            }
        }

        Assert.Equal(expected: whole.RefusalCount, actual: split.RefusalCount);
        Assert.True(condition: (fewest < whole.Bodies.Count), userMessage: "no island ever held more than one body");
    }
    [Fact]
    public void ATallPieceDroppedFlatLandsStanding() {
        // The debug world's chess piece: 0.09 by 0.24 by 0.09 m, 0.12 kg, at 30 Hz with eight substeps, dropped 0.44 m.
        var world = new BoxWorld(halfX: 0.045d, halfY: 0.12d, halfZ: 0.045d, mass: 0.12d, rateHz: 30, substeps: 8) {
            Friction = FixedQ4816.FromDouble(value: 0.5d),
            Restitution = FixedQ4816.FromDouble(value: 0.1d),
        };
        var piece = world.Add(position: At(x: 0d, y: 0.56d, z: 0d));

        for (var step = 0; (step < 90); step++) {
            world.Step();
        }

        Assert.Equal(expected: 0, actual: world.RefusalCount);
        Assert.True(condition: (world.Orientations[piece].W > FixedQ4816.FromDouble(value: 0.999d)),
            userMessage: $"the piece tipped to {world.Orientations[piece]}");
        Assert.True(condition: (FixedQ4816.Abs(value: (world.Positions[piece].Y - FixedQ4816.FromDouble(value: 0.12d))) < FixedQ4816.FromDouble(value: 0.01d)),
            userMessage: $"the piece stands at y={((double)world.Positions[piece].Y)}");
    }
    [Fact]
    public void AStackOfThreeBoxesStandsForSixHundredSteps() {
        var world = new BoxWorld();

        for (var level = 0; (level < 3); level++) {
            _ = world.Add(position: At(x: (0.01d * level), y: (0.1d + (0.2d * level)), z: 0d));
        }

        for (var step = 0; (step < 600); step++) {
            world.Step();
        }

        Assert.Equal(expected: 0, actual: world.RefusalCount);

        for (var level = 0; (level < 3); level++) {
            var position = world.Positions[level];

            Assert.True(condition: (FixedQ4816.Abs(value: (position.Y - FixedQ4816.FromDouble(value: (0.1d + (0.2d * level))))) < FixedQ4816.FromDouble(value: 0.01d)),
                userMessage: $"box {level} stands at y={((double)position.Y)}");
            Assert.True(condition: (FixedQ4816.Abs(value: (position.X - FixedQ4816.FromDouble(value: (0.01d * level)))) < FixedQ4816.FromDouble(value: 0.01d)),
                userMessage: $"box {level} drifted to x={((double)position.X)}");
            Assert.True(condition: (world.Orientations[level].W > FixedQ4816.FromDouble(value: 0.999d)), userMessage: $"box {level} tipped");
        }
    }
    [Fact]
    public void FrictionStopsASlideAndControlWithoutFrictionKeepsSliding() {
        static FixedQ4816 SlideFor(FixedQ4816 friction) {
            var world = new BoxWorld { Friction = friction };
            var box = world.Add(position: At(x: 0d, y: 0.1d, z: 0d));

            world.Bodies[box].LinearVelocity = At(x: 2d, y: 0d, z: 0d);

            for (var step = 0; (step < 120); step++) {
                world.Step();
            }

            return world.Bodies[box].LinearVelocity.X;
        }

        Assert.True(condition: (SlideFor(friction: FixedQ4816.FromDouble(value: 0.6d)) < FixedQ4816.FromDouble(value: 0.01d)));
        Assert.True(condition: (SlideFor(friction: FixedQ4816.Zero) > FixedQ4816.FromDouble(value: 1.9d)));
    }
    [Fact]
    public void TheSolveIsIndependentOfCandidateOrder() {
        static (FixedVector3[] Positions, FixedQuaternion[] Orientations) Run(bool reverse) {
            var world = new BoxWorld();

            _ = world.Add(position: At(x: 0d, y: 0.1d, z: 0d));
            _ = world.Add(position: At(x: 0.03d, y: 0.29d, z: -0.02d));
            world.Bodies[1].AngularVelocity = At(x: 0.5d, y: 0.2d, z: -0.4d);

            for (var step = 0; (step < 90); step++) {
                world.Step(order: (reverse ? (static candidates => { candidates.Reverse(); return candidates; }) : null));
            }

            return ([.. world.Positions], [.. world.Orientations]);
        }

        var forward = Run(reverse: false);
        var backward = Run(reverse: true);

        Assert.Equal(actual: backward.Positions, expected: forward.Positions);
        Assert.Equal(actual: backward.Orientations, expected: forward.Orientations);
    }
}
