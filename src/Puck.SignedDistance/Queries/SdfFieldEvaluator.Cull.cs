using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.SignedDistance.Queries;

// THE CULL TABLES both walkers read, built from the reach certificates (SdfFieldEvaluator.Certificates.cs). A walk skips
// a slice of the stream only when it can prove the skip leaves its running answer exactly as walking the slice would:
//
// - An instance (m_cullBounds) joins the answer by hard union: its shapes compose by union outside a scope, and each
//   scope is one level deep and pops by union. A point walk skips it when every candidate it can offer is at least the
//   threshold. Inside a scope each blend bounds its result below as its seam profile declares (SdfFieldBlends.LoweringOf):
//   a join is at least the lesser operand less its depth (a smooth join's k/4, k/6 or k(1 − √½)), and at least
//   min(x, c − run) for its run, so a run of them is never more than its widest run below its least operand; a role whose
//   form never reads above its subject (a hard, smooth, chamfered or round subtraction or intersection) is at least the
//   accumulated operand to the raw. Each lowering blend is charged its rounding allowance (SdfFieldBlends.AllowanceRaws),
//   so the lowering members' certificates, less the scope's slack and scaled by its pop, bound the instance. A box walk
//   skips it when the lower end of every interval it can join is at least the running upper end, which leaves the running
//   interval bitwise; a scope's certificate carries what its own blends can lose (ScopeBoxReach). The run: by induction,
//   with each join at least min(x, c − R) for accumulator x and candidate c, a run of joins is never below the least
//   operand it joined less its widest R, beside the depth each blend's own bound gives.
//   The finite FarDistance seed is also a lowering candidate: SeedFloor bounds it through the same slack and pop scale.
//   Both instance-skip doors test that floor, including when the geometric members alone clear the answer.
// - A chain of shapes (m_segmentBounds) is skipped from its ResetPoint to its end when its certificate clears the
//   running answer (inside a scope, the scope's) by the chain's guard, the threshold at which every shape in it leaves
//   the answer, its derivatives and its material bitwise: each blend's profile reach (SdfFieldBlends.GuardOf), a margin
//   past the answer for a join, past the answer's negation for a carve, and a floor. A union at or above the answer is
//   not taken; a smooth join's gap-form weight is exactly zero once its candidate stands its radius past; a
//   subtraction's negated candidate at or below the answer is not taken.
// - Consecutive chains outside every cullable instance are grouped (m_segmentGroups, BuildSegmentGroups) so a point
//   walk skips a whole run of them with one test of the certificate around them all.
// - A relief inside a scope (NoiseDisplace) is charged to the scope's slack at its certified reach (ReliefLoweringRaws),
//   so a relieved instance is cullable by the point walk; it carries no box certificate.
// - When every compose outside a scope is a hard union (m_primeable), the answer is the least of the instances' own
//   answers. A walk then evaluates its nearest cullable instance first, and skips every instance whose candidates
//   exceed that instance's answer (a point walk) or reach its upper end (a box walk), wherever it falls in the stream.
//
// Among equal candidates the earlier keeps its material, which the point walk's strict test against the nearest
// instance preserves. Every skip leaves the distance, material, gradient and interval each walk would have answered.
public sealed partial class SdfFieldEvaluator {
    // The radius a blend's form reads at its widest: the upper end of its enclosure (the carrier's greatest for an
    // unbounded one), floored as its radius reader floors it. Every reach, depth and allowance grows with the radius, so
    // each bounds the blend at every radius it can read.
    private static FixedQ4816 BlendRadiusReach(in CompiledInstruction instruction) =>
        SdfFieldBlends.ReadRadius(value: ((SdfBlendOp)instruction.Blend), radius: instruction.Bounds1X.Upper);
    // Every cullable instance, in First order, with its certificate over the candidates it can join the answer with and
    // its lowering members' certificates (m_members). Both certificates of an instance share one centre, the mean of its
    // shapes'.
    private (OwnedBuffer<CullBound> Bounds, OwnedBuffer<Reach> Members) BuildCullBounds(NativeStorage scratch, ISdfFieldSource source, ReadOnlySpan<CompiledInstruction> compiled, OwnedBuffer<Certificate> reaches) {
        var bounds = m_storage.Buffer<CullBound>(0, source.Instances.Count);
        var members = m_storage.Buffer<Reach>(0);
        var lowering = scratch.Buffer<ShapeReach>(0);
        var steps = scratch.Buffer<ScopeStep>(0);

        foreach (var instance in source.Instances) {
            if (instance.IsDynamic || !TryCertifyInstance(boxed: out var boxed, compiled: compiled, instance: instance, lowering: lowering, reaches: reaches, scoped: out var scoped, seedFloor: out var seedFloor, steps: steps)) {
                continue;
            }

            var centre = MeanCentre(steps: steps);
            var point = Enclose(centre: centre, members: lowering);
            var boxSeedFloor = long.MaxValue;
            var box = ((boxed && scoped) ? ScopeBoxReach(centre: centre, seedFloor: out boxSeedFloor, steps: steps) : point);

            if (!Reach.TryOf(reach: out var reach, shape: (point with { BoxCentred = box.BoxCentred, BoxGain = box.BoxGain, BoxRadius = box.BoxRadius, BoxSpread = box.BoxSpread, Boxed = (boxed && (box.BoxGain > 0.0)) }))) {
                continue;
            }

            var memberFirst = members.Length;

            foreach (var member in lowering) {
                if (Reach.TryOf(reach: out var memberReach, shape: member)) {
                    members.Add(item: memberReach);
                } else {
                    members.Resize(memberFirst);

                    break;
                }
            }

            bounds.Add(item: new CullBound(
                End: instance.End,
                First: instance.First,
                MemberCount: (members.Length - memberFirst),
                MemberFirst: memberFirst,
                Reach: reach,
                Scoped: scoped,
                SeedFloor: Math.Min(val1: seedFloor, val2: boxSeedFloor)
            ));
        }


        CountTable(rows: bounds, work: PointWork, arrays: CullArraysCreated, bytes: CullPayloadCreated);

        CountTable(rows: members, work: PointWork, arrays: CullArraysCreated, bytes: CullPayloadCreated);
        return (bounds, members);
    }
    // Whether an instance joins the answer by hard union, every shape certified: outside a scope only point transforms
    // and union shapes; each scope one level deep, popping by union, holding union, smooth union, subtraction or
    // intersection shapes. Fills the lowering members' certificates in the answer's terms (a scope's slack subtracted
    // and its pop's scale applied), the instance's scope edges and shapes in stream order, and whether every shape has a
    // box certificate. SdfProgram guarantees independent point state at segment boundaries; finite scope seeds are
    // bounded separately from the geometric lowering members.
    private static bool TryCertifyInstance(ReadOnlySpan<CompiledInstruction> compiled, SdfInstanceRange instance, OwnedBuffer<Certificate> reaches, OwnedBuffer<ShapeReach> lowering, OwnedBuffer<ScopeStep> steps, out bool scoped, out bool boxed, out long seedFloor) {
        var depth = 0;
        var scopeStart = 0;
        // A scope's slack: its lowering blends' depths summed, or their widest run when every one has a run and that is
        // less (see the type remarks), plus every lowering blend's rounding allowance.
        var depthRaws = Int128.Zero;
        var runRaws = Int128.Zero;
        var runs = true;
        var roundingRaws = Int128.Zero;

        lowering.Clear();
        steps.Clear();
        scoped = false;
        boxed = true;
        seedFloor = long.MaxValue;

        for (var index = instance.First; (index < instance.End); index++) {
            ref readonly var instruction = ref compiled[index];

            switch (SdfFieldOps.CullChainOf(value: instruction.Op)) {
                case SdfCullChainAction.Allowed: {
                        // A relief's data row composes nothing and moves no point; the weight it gives its relief only
                        // lowers the relief the scope's slack is charged at its whole reach.
                        continue;
                    }
                case SdfCullChainAction.PushField: {
                        if (depth != 0) {
                            return false;
                        }

                        depth = 1;
                        scoped = true;
                        scopeStart = lowering.Length;
                        (depthRaws, runRaws, runs, roundingRaws) = (0L, 0L, true, 0L);
                        steps.Add(item: new ScopeStep(Blend: SdfBlendOp.Union, Structure: SdfFieldStructureAction.PushField, ScaleLow: 0.0, ScaleHigh: 0.0, Shape: default, Radius: FixedQ4816.Zero));
                        continue;
                    }
                case SdfCullChainAction.PopField: {
                        if ((depth != 1) || (instruction.Blend != ((uint)SdfBlendOp.Union))) {
                            return false;
                        }

                        // The candidate scale's enclosure (ScopeScaleLow, ScopeScaleHigh): a gain is charged its least
                        // scale and a radius its greatest. One that reaches zero or leaves the grid certifies nothing.
                        var (scaleLow, scaleHigh) = ((instruction.ScopeScale > 0L) ? ((instruction.ScopeScaleLow / ScopeScaleOne), (instruction.ScopeScaleHigh / ScopeScaleOne)) : (0.0, 0.0));

                        if ((instruction.ScopeScale > 0L) && ((scaleLow <= 0.0) || (scaleLow > scaleHigh))) {
                            return false;
                        }

                        // A stream has at most Int32.MaxValue instructions, each adding at most Int64.MaxValue raws:
                        // the certificate sum fits Int128 even when no useful bound fits the point carrier.
                        var slack = (((double)((runs ? Int128.Min(x: depthRaws, y: runRaws) : depthRaws) + roundingRaws)) * RawUnit);

                        seedFloor = Math.Min(val1: seedFloor, val2: ScopeSeedFloor(scale: scaleLow, slack: slack));

                        for (var member = scopeStart; (member < lowering.Length); member++) {
                            lowering[member] = lowering[member].Scaled(high: scaleHigh, low: scaleLow, slack: slack);
                        }

                        depth = 0;
                        steps.Add(item: new ScopeStep(Blend: SdfBlendOp.Union, Structure: SdfFieldStructureAction.PopField, ScaleLow: scaleLow, ScaleHigh: scaleHigh, Shape: default, Radius: FixedQ4816.Zero));
                        continue;
                    }
                case SdfCullChainAction.ShapeBlend: {
                        if (instruction.Detail) {
                            continue;
                        }

                        if (reaches[index].Shape is not { } shape) {
                            return false;
                        }

                        var lowers = true;

                        var blend = ((SdfBlendOp)instruction.Blend);
                        var radius = BlendRadiusReach(instruction: in instruction);

                        if (depth == 0) {
                            if (blend != SdfBlendOp.Union) {
                                return false;
                            }
                        } else {
                            var bound = SdfFieldBlends.LoweringOf(value: blend);

                            switch (bound.Kind) {
                                case SdfBlendLoweringKind.Operands: {
                                        depthRaws += SdfFieldBlends.RadiiRaws(radii: bound.Depth, radius: radius);
                                        if (bound.Run is { } run) {
                                            runRaws = Int128.Max(x: runRaws, y: SdfFieldBlends.RadiiRaws(radii: run, radius: radius));
                                        } else {
                                            runs = false;
                                        }
                                        roundingRaws += SdfFieldBlends.AllowanceRaws(value: blend, radius: radius);
                                        break;
                                    }
                                case SdfBlendLoweringKind.Subject: {
                                        lowers = false;
                                        break;
                                    }
                                default: {
                                        return false;
                                    }
                            }
                        }

                        if (lowers) {
                            lowering.Add(item: shape);
                        }

                        boxed &= shape.Boxed;
                        steps.Add(item: new ScopeStep(Blend: blend, Structure: SdfFieldStructureAction.ShapeBlend, ScaleLow: 0.0, ScaleHigh: 0.0, Shape: shape, Radius: radius));
                        continue;
                    }
                case SdfCullChainAction.Relief: {
                        // A relief inside the scope lowers the scope's field by at most its certified reach, wherever it
                        // stands among the scope's shapes, so it joins the slack every lowering member is charged at the
                        // pop. Its box reach is not carried, so the box walk never skips the instance.
                        if ((depth != 1) || (ReliefLoweringRaws(instruction: in instruction) is not { } reliefRaws)) {
                            return false;
                        }

                        roundingRaws += reliefRaws;
                        boxed = false;
                        continue;
                    }
                case SdfCullChainAction.Disable:
                default: {
                        return false;
                    }
            }
        }

        return ((depth == 0) && (lowering.Length > 0));
    }
    // The most a relief (EditField's NoiseDisplace) can lower the field it edits, in raws: its scale, rounded as the point
    // rule rounds it, times the octave sum enclosed over every lattice point (Pcg3dLatticeNoise.Fbm3Bounds over an
    // unbounded box), in outward-rounded interval arithmetic; the point rule's addition is exact. None when the
    // enclosure leaves the carrier.
    private static long? ReliefLoweringRaws(in CompiledInstruction instruction) {
        var relief = NoiseDisplaceBounds(instruction: in instruction, result: Point(value: FixedQ4816.Zero),
            local: new IntervalVector3(X: FixedInterval.Entire, Y: FixedInterval.Entire, Z: FixedInterval.Entire));

        return ((relief.IsUnbounded || (relief.Lower.Value == long.MinValue)) ? null : Math.Max(val1: 0L, val2: -relief.Lower.Value));
    }
    // A scope starts with a finite candidate, not +infinity. Its seed can beat every shape after relief or a pop's
    // scale. Bound that candidate as well as the geometric members; pad double conversion and the pop's rounding down.
    private static long ScopeSeedFloor(double slack, double scale) {
        var value = ((((double)FarDistance) - slack) * ((scale > 0.0) ? scale : 1.0));

        var padding = ((((((double)FarDistance) + slack) * ((scale > 0.0) ? scale : 1.0)) * DoublePadding) + (2.0 * RawUnit));

        return (FixedDirectedRounding.TryFloorFromDouble(result: out var floor, value: (value - padding))
            ? floor.Value : long.MinValue);
    }
    // The mean of an instance's shapes' centres.
    private static (double X, double Y, double Z) MeanCentre(OwnedBuffer<ScopeStep> steps) {
        var (x, y, z, count) = (0.0, 0.0, 0.0, 0);

        foreach (var step in steps) {
            if (step.Structure == SdfFieldStructureAction.ShapeBlend) {
                (x, y, z, count) = ((x + step.Shape.CenterX), (y + step.Shape.CenterY), (z + step.Shape.CenterZ), (count + 1));
            }
        }

        return ((x / count), (y / count), (z / count));
    }
    // A scoped instance's box certificate: every interval it joins the answer with has its lower end at least the
    // certificate's bound. Each shape's interval has its lower end at least L, the bound around all of them. Through a
    // scope the box walk keeps a lower bound L − Δ. A blend's interval (BlendBounds) is its formula's operation-for-
    // operation enclosure, intersected for a monotone profile with its point answers at two corners widened by twice its
    // rounding allowance A; a corner answer lies within A of the exact blend, so a lowering blend's lower end is at least
    // the exact blend of the operands' lower ends less 3A, which a run (see the type remarks) bounds by the lesser of its
    // depths summed and its widest run. A role that never reads below its subject keeps its subject's lower end in the
    // operation-for-operation enclosure, which a radius enclosure a raw wide can lower by a raw, and its corner answers
    // to the raw, so it adds 2A. A pop by union scales the scope's lower end by its candidate scale and rounds it down by
    // a raw.
    private static ShapeReach ScopeBoxReach((double X, double Y, double Z) centre, OwnedBuffer<ScopeStep> steps, out long seedFloor) {
        using var shapes = new OwnedBuffer<ShapeReach>(null);

        foreach (var step in steps) {
            if (step.Structure == SdfFieldStructureAction.ShapeBlend) {
                shapes.Add(item: step.Shape);
            }
        }

        var all = Enclose(centre: centre, members: shapes);

        var (gain, radius, spread) = (all.BoxGain, all.BoxRadius, all.BoxSpread);
        var (depths, widest, runs, roundings) = (Int128.Zero, Int128.Zero, true, Int128.Zero);
        seedFloor = long.MaxValue;

        foreach (var step in steps) {
            switch (step.Structure) {
                case SdfFieldStructureAction.PushField: {
                        (depths, widest, runs, roundings) = (0L, 0L, true, 0L);
                        break;
                    }
                case SdfFieldStructureAction.PopField: {
                        var scaled = (step.ScaleHigh > 0.0);
                        var (low, high) = (scaled ? (step.ScaleLow, step.ScaleHigh) : (1.0, 1.0));
                        var rounding = (scaled ? RawUnit : 0.0);
                        // A raw past the double's own rounding of the exact sum.
                        var drop = (((double)(((runs ? Int128.Min(x: depths, y: widest) : depths) + roundings) + 1L)) * RawUnit);

                        seedFloor = Math.Min(val1: seedFloor, val2: ScopeSeedFloor(slack: drop, scale: step.ScaleLow));

                        gain = Math.Min(val1: gain, val2: (all.BoxGain * low));
                        radius = Math.Max(val1: radius, val2: (((all.BoxRadius + drop) * high) + rounding));
                        spread = Math.Max(val1: spread, val2: (all.BoxSpread * high));
                        break;
                    }
                case SdfFieldStructureAction.ShapeBlend: {
                        var bound = SdfFieldBlends.LoweringOf(value: step.Blend);
                        var allowance = SdfFieldBlends.AllowanceRaws(value: step.Blend, radius: step.Radius);

                        if (bound.Kind == SdfBlendLoweringKind.Operands) {
                            depths += SdfFieldBlends.RadiiRaws(radii: bound.Depth, radius: step.Radius);
                            if (bound.Run is { } run) {
                                widest = Int128.Max(x: widest, y: SdfFieldBlends.RadiiRaws(radii: run, radius: step.Radius));
                            } else {
                                runs = false;
                            }
                            roundings += (3L * allowance);
                        } else {
                            roundings += (2L * allowance);
                        }

                        break;
                    }
            }
        }

        return all with { BoxGain = gain, BoxRadius = radius, BoxSpread = spread };
    }
    // One way a walk asks a certificate whether every candidate it bounds clears a threshold: at the walk's point, over
    // its box by the box certificate, or at every point of its box by the point certificate. The skips are written once
    // over it, and each walk's test is a struct, so each is compiled for its own question.
    private interface IReachTest {
        bool Clears(in Reach reach, Int128 threshold);
    }
    private readonly struct PointReachTest(FixedVector3 point) : IReachTest {
        public bool Clears(in Reach reach, Int128 threshold) => reach.PointClears(point: point, threshold: threshold);
    }
    // A box walk's question: the box certificate's, which the caller asks only of a boxed certificate, or, for a
    // regional walk, the point certificate's at every point of the box.
    private readonly struct BoxReachTest(BoxQuery query, bool regional) : IReachTest {
        private readonly BoxQuery m_query = query;

        public bool Clears(in Reach reach, Int128 threshold) =>
            (regional ? reach.RegionClears(query: in m_query, threshold: threshold) : reach.BoxClears(query: in m_query, threshold: threshold));
    }

    // Whether every lowering member's certificate clears the threshold, which proves the least of them does.
    private bool MembersClear<TTest>(in CullBound bound, in TTest test, Int128 threshold) where TTest : struct, IReachTest {
        foreach (ref readonly var member in m_members.AsSpan(start: bound.MemberFirst, length: bound.MemberCount)) {
            if (!test.Clears(reach: in member, threshold: threshold)) {
                return false;
            }
        }

        return true;
    }
    // Whether an instance's candidates clear the threshold at a point, or at every point of a regional walk's box: its
    // certificate at the largest axis distance first, then at the exact distance, then each lowering member's.
    private bool InstanceClears<TTest>(in CullBound bound, FixedQ4816 cheapReach, FixedQ4816 threshold, in TTest test) where TTest : struct, IReachTest =>
        ((threshold.Value <= bound.SeedFloor) && ((cheapReach >= threshold) ||
            test.Clears(reach: in bound.Reach, threshold: threshold.Value) ||
            ((bound.MemberCount > 1) && MembersClear(bound: in bound, test: in test, threshold: threshold.Value))));
    // The end of the chains a walk skips from the ResetPoint opening the chain in this slot: the largest node of the
    // segment hierarchy starting there whose certificate clears the running answer, else the chain alone; minus one when
    // neither clears. A point walk's answer is one value; a regional walk's is the interval that encloses every point's,
    // its upper end the answer to clear and its lower end the one a carve must pass.
    private int SkippedChainsEnd<TTest>(int segment, in TTest test, FixedQ4816 above, FixedQ4816 below) where TTest : struct, IReachTest {
        for (var group = m_segmentGroupHeads[segment]; (group >= 0); group = m_segmentGroupNext[group]) {
            ref readonly var node = ref m_segmentGroups[group];

            if (test.Clears(reach: in node.Reach, threshold: SegmentThreshold(above: above, below: below, bound: in node))) {
                return node.End;
            }
        }

        ref readonly var chain = ref m_segmentBounds[segment];

        return (test.Clears(reach: in chain.Reach, threshold: SegmentThreshold(above: above, below: below, bound: in chain)) ? chain.End : -1);
    }
    // The segment table: for each ResetPoint opening a chain a walk may skip whole, the chain's end and the certificate
    // around its shapes'. A chain qualifies when it runs from its ResetPoint to the next ResetPoint, instance boundary,
    // scope edge or the stream's end through point transforms and shapes alone, with no point read past a scope edge
    // before the next segment (ClosesAtScopeEdge), every shape certified and joining the answer by a blend with a reach
    // (SdfFieldBlends.GuardOf). Its guard is the most every shape in it needs: a margin past the answer, a margin past the
    // answer's negation and a floor, each its shapes' greatest, absent where none imposes it. A chain never crosses an
    // instance boundary, so a walk still meets every instance it tests in First order.
    private (OwnedBuffer<int> Slots, OwnedBuffer<SegmentBound> Bounds, OwnedBuffer<ShapeReach> Enclosures) BuildSegments(NativeStorage scratch, ISdfFieldSource source, ReadOnlySpan<CompiledInstruction> compiled, OwnedBuffer<Certificate> reaches) {
        var count = compiled.Length;
        var slots = m_storage.Buffer<int>(count);

        CountTable(rows: slots, work: PointWork, arrays: CullArraysCreated, bytes: CullPayloadCreated);
        var bounds = m_storage.Buffer<SegmentBound>(0);
        var enclosures = scratch.Buffer<ShapeReach>(0);
        var boundary = scratch.Buffer<bool>((count + 1));
        var shapes = scratch.Buffer<ShapeReach>(0);

        foreach (var instance in source.Instances) {
            boundary[instance.First] = true;
            boundary[instance.End] = true;
        }

        slots.GetSpan().Fill(-1);

        for (var start = 0; (start < count); start++) {
            if (compiled[start].Op != SdfOp.ResetPoint) {
                continue;
            }

            var end = (start + 1);
            var qualifies = true;
            var guard = SegmentGuard.None;

            shapes.Clear();

            while ((end < count) && !boundary[end] && (compiled[end].Op != SdfOp.ResetPoint)) {
                ref readonly var instruction = ref compiled[end];

                if (SdfFieldOps.CertificateChainOf(value: instruction.Op) is SdfCertificateChainAction.Translate or SdfCertificateChainAction.Rotate or SdfCertificateChainAction.Scale) {
                    end++;
                    continue;
                }

                // Scope edges end the chain, but must not expose its moved point before the next segment.
                if (SdfFieldOps.FieldStructureOf(value: instruction.Op) is SdfFieldStructureAction.PushField or SdfFieldStructureAction.PopField) {
                    qualifies = ClosesAtScopeEdge(boundary: boundary, compiled: compiled, edge: end);
                    break;
                }

                if (instruction.Op != SdfOp.ShapeBlend) {
                    qualifies = false;
                    break;
                }

                if (!instruction.Detail) {
                    if (reaches[end].Shape is not { } shape) {
                        qualifies = false;
                        break;
                    }

                    // A blend without a reach, or one whose margin leaves the carrier at its radius, has no representable
                    // guard; never wrap a margin into a smaller threshold.
                    if (
                        (SdfFieldBlends.GuardOf(value: (SdfBlendOp)instruction.Blend) is not { } blendGuard) ||
                        !guard.TryWiden(guard: blendGuard, radius: BlendRadiusReach(instruction: in instruction), widened: out guard)
                    ) {
                        qualifies = false;
                        break;
                    }

                    shapes.Add(item: shape);
                }

                end++;
            }

            if (!qualifies || (shapes.Length == 0)) {
                continue;
            }

            var enclosure = Enclose(members: shapes);

            if (!Reach.TryOf(reach: out var reach, shape: enclosure)) {
                continue;
            }

            slots[start] = bounds.Length;
            bounds.Add(item: new SegmentBound(End: end, Guard: guard, Reach: reach));
            enclosures.Add(item: enclosure);
        }


        CountTable(rows: bounds, work: PointWork, arrays: CullArraysCreated, bytes: CullPayloadCreated);
        PointWork.Count(kind: CullTableBuilds);
        return (slots, bounds, enclosures);
    }
    // The segment hierarchy over every run of chains that follow one another with nothing between (each chain's end the
    // next one's ResetPoint) outside every cullable instance: nodes of up to SegmentGroupFanout consecutive chains, then
    // of nodes, each with the certificate around its members' (Enclose's triangle inequality holds for certificates as
    // for shapes) and the widest of each of their guards' terms. A node clearing the running answer by that guard proves
    // every chain under it clears by its own: the node's bound is at most each member's, its threshold at least each
    // member's, and a skipped chain leaves the answer bitwise, so each later member meets the same threshold. A walk at a
    // chain's ResetPoint tests the largest node starting there first (Heads), then the next smaller (Next), then the chain.
    // No node spans a cullable instance or a scope edge, so a skip passes no cull bound's First and no point read.
    private (OwnedBuffer<int> Heads, OwnedBuffer<SegmentBound> Groups, OwnedBuffer<int> Next) BuildSegmentGroups(NativeStorage scratch, ReadOnlySpan<CompiledInstruction> compiled, ReadOnlySpan<int> slots, ReadOnlySpan<SegmentBound> bounds, ReadOnlySpan<ShapeReach> enclosures, ReadOnlySpan<CullBound> cullBounds) {
        var heads = m_storage.Buffer<int>(bounds.Length);

        CountTable(rows: heads, work: PointWork, arrays: CullArraysCreated, bytes: CullPayloadCreated);
        var groups = m_storage.Buffer<SegmentBound>(0);
        var next = m_storage.Buffer<int>(0);
        var culled = scratch.Buffer<bool>(compiled.Length);
        var starts = scratch.Buffer<int>(bounds.Length);

        heads.GetSpan().Fill(-1);
        foreach (var bound in cullBounds) {
            culled.AsSpan(bound.First, bound.End - bound.First).Fill(true);
        }
        for (var index = 0; (index < slots.Length); index++) {
            if (slots[index] >= 0) { starts[slots[index]] = index; }
        }

        var level = scratch.Buffer<(int Slot, SegmentBound Bound, ShapeReach Enclosure)>(0);
        var above = scratch.Buffer<(int Slot, SegmentBound Bound, ShapeReach Enclosure)>(0);
        var members = scratch.Buffer<ShapeReach>(0);
        var slot = 0;

        while (slot < bounds.Length) {
            level.Clear();
            while ((slot < bounds.Length) && !culled[starts[slot]] && ((level.Length == 0) || (level[^1].Bound.End == starts[slot]))) {
                level.Add(item: (slot, bounds[slot], enclosures[slot]));
                slot++;
            }
            if (level.Length == 0) {
                slot++;
                continue;
            }
            while (level.Length > 1) {
                above.Clear();
                for (var first = 0; (first < level.Length); first += SegmentGroupFanout) {
                    var last = Math.Min(val1: level.Length, val2: (first + SegmentGroupFanout));

                    if ((last - first) < 2) {
                        above.Add(item: level[first]);
                        continue;
                    }

                    members.Clear();
                    var guard = SegmentGuard.None;

                    for (var member = first; (member < last); member++) {
                        members.Add(item: level[member].Enclosure);
                        guard = guard.Widen(other: level[member].Bound.Guard);
                    }

                    var enclosure = Enclose(members: members);
                    var certified = Reach.TryOf(reach: out var reach, shape: enclosure);
                    var group = new SegmentBound(End: level[(last - 1)].Bound.End, Guard: guard, Reach: reach);

                    if (certified) {
                        next.Add(item: heads[level[first].Slot]);
                        heads[level[first].Slot] = groups.Length;
                        groups.Add(item: group);
                    }
                    above.Add(item: (level[first].Slot, group, enclosure));
                }
                (level, above) = (above, level);
            }
        }


        CountTable(rows: groups, work: PointWork, arrays: CullArraysCreated, bytes: CullPayloadCreated);
        CountTable(rows: next, work: PointWork, arrays: CullArraysCreated, bytes: CullPayloadCreated);
        return (heads, groups, next);
    }

    // How many consecutive chains, or nodes, one node of the segment hierarchy holds.
    private const int SegmentGroupFanout = 8;

    // Only scope edges may follow before the next segment. SdfProgram.RequireSegmentsStartAtTheWorldPoint separately
    // guarantees that no segment inherits a moved point, including across instance boundaries.
    private static bool ClosesAtScopeEdge(ReadOnlySpan<CompiledInstruction> compiled, ReadOnlySpan<bool> boundary, int edge) {
        for (var index = edge; ((index < compiled.Length) && !boundary[index] && (compiled[index].Op != SdfOp.ResetPoint)); index++) {
            if (SdfFieldOps.FieldStructureOf(value: compiled[index].Op) is not (SdfFieldStructureAction.PushField or SdfFieldStructureAction.PopField)) {
                return false;
            }
        }

        return true;
    }
    // The reach a chain's candidates must clear to leave an answer bitwise (SegmentGuard.Threshold).
    private static Int128 SegmentThreshold(in SegmentBound bound, FixedQ4816 above, FixedQ4816 below) => bound.Guard.Threshold(above: above, below: below);

    // One cullable instance: its stream range, the certificate over every candidate it can join the answer with, whether
    // it holds a scope, and its run of lowering members in m_members. The certificate is a field, so a walk reads it in
    // place rather than through a copying property.
    private readonly record struct CullBound(int First, int End, Reach Reach, bool Scoped, int MemberFirst, int MemberCount, long SeedFloor) {
        public readonly Reach Reach = Reach;
    }
    // One step of a cullable instance in stream order: a scope's push, a shape with its blend, smooth radius in units and
    // certificate, or a pop with its candidate scale (zero for none).
    private readonly record struct ScopeStep(SdfFieldStructureAction Structure, SdfBlendOp Blend, FixedQ4816 Radius, double ScaleLow, double ScaleHigh, ShapeReach Shape);
    // One skippable chain: the instruction after its last, its certificate, and the guard its candidates must clear to
    // leave the running answer bitwise.
    private readonly record struct SegmentBound(int End, Reach Reach, SegmentGuard Guard) {
        public readonly Reach Reach = Reach;
    }
    // A chain's guard, in raws, from its blends' reaches (SdfFieldBlends.GuardOf) at their radii: the margin its
    // candidates must stand past the answer (Join), past the answer's negation (Carve), and the floor they must reach,
    // each the greatest any of its shapes needs and NoTerm where none imposes it.
    private readonly record struct SegmentGuard(long Join, long Carve, long Floor) {
        private const long NoTerm = long.MinValue;

        public static SegmentGuard None => new(Join: NoTerm, Carve: NoTerm, Floor: NoTerm);

        // This guard and one more shape's, or false where a term of it leaves the carrier.
        public bool TryWiden(SdfBlendGuard guard, FixedQ4816 radius, out SegmentGuard widened) {
            widened = this;

            if (!TryTerm(radii: guard.Join, radius: radius, term: out var join) || !TryTerm(radii: guard.Carve, radius: radius, term: out var carve) || !TryTerm(radii: guard.Floor, radius: radius, term: out var floor)) {
                return false;
            }

            widened = Widen(other: new SegmentGuard(Join: join, Carve: carve, Floor: floor));
            return true;
        }
        public SegmentGuard Widen(SegmentGuard other) => new(
            Join: Math.Max(val1: Join, val2: other.Join),
            Carve: Math.Max(val1: Carve, val2: other.Carve),
            Floor: Math.Max(val1: Floor, val2: other.Floor)
        );
        // The least candidate that leaves every answer between below and above bitwise, taken in Int128 so no term wraps.
        // A chain's guard always holds a join or a carve term (every reach has one), so absent terms never decide it.
        public Int128 Threshold(FixedQ4816 above, FixedQ4816 below) {
            var threshold = ((Int128)Floor);

            if (Join != NoTerm) {
                threshold = Int128.Max(x: threshold, y: (((Int128)above.Value) + Join));
            }
            if (Carve != NoTerm) {
                threshold = Int128.Max(x: threshold, y: (((Int128)Carve) - below.Value));
            }

            return threshold;
        }

        private static bool TryTerm(double? radii, FixedQ4816 radius, out long term) {
            term = NoTerm;

            if (radii is not { } multiple) {
                return true;
            }

            var raws = SdfFieldBlends.RadiiRaws(radii: multiple, radius: radius);

            if (raws > long.MaxValue) {
                return false;
            }

            term = ((long)raws);
            return true;
        }
    }
}
