using System.Numerics;
using Puck.Maths;

namespace Puck.SignedDistance;

public sealed partial class SdfProgram {
    // The instruction count from which AnalyzeBounds stops merging adjacent skippable segments: a program of at least
    // this many instructions keeps one segment-directory entry per segment range.
    private const int SegmentMergeInstructionLimit = 30;

    // HOST-BAKED bounding-sphere skip data (programs build once, shapes evaluate millions of times per frame): for
    // every plain-Union shape reachable through a RIGID transform chain, a conservative world-space bounding sphere
    // lets map() skip work outright when the sphere's lower-bound distance cannot beat the running union minimum —
    // mathematically EXACT for Union (the skipped candidate's true distance is >= the bound, so the min, the
    // material winner, and every pixel are unchanged; a skip decision may even DIFFER between backends without any
    // pixel differing, because either path produces the identical result). Non-Union blends, unbounded/approximate
    // shapes (plane, ellipsoid), and chains through a non-uniform Scale or a Repeat/symmetry/wallpaper/warp/elongate op
    // evaluate fully — no bound is always correct; a wrong bound is a rendering bug. A uniform Scale (the identity among
    // them) keeps the chain boundable; see the Scale arm of AnalyzeSegment for the argument.
    //
    // Two levels:
    // - The SEGMENT DIRECTORY partitions the stream at ResetPoints into chain segments, each with one combined
    //   sphere over all its shapes; map()'s OUTER loop tests it and skips the whole chain — transforms included,
    //   which is where the per-step dynamic quaternion rotate cost lives. A skipped segment's transform state is
    //   provably dead (every later segment begins with a ResetPoint, or reads no point:
    //   RequireSegmentsStartAtTheWorldPoint refuses a stream that may carry a moved point into one that does, which is also
    //   why AnalyzeSegment can start every segment from the identity). Directory iteration is
    //   also what keeps the skip fast: the outer loop's counter never depends on a loaded value, so the per-segment
    //   sphere loads pipeline instead of serializing. A segment with any op but a rigid move or uniform scale, a field op (Onion/Dilate — a
    //   skip must never jump one), non-Union shape, unbounded shape, or mixed static/dynamic spheres gets mode 0:
    //   always evaluated.
    // - The per-SHAPE table carries each qualifying shape's own (tighter) sphere, tested only inside an evaluated
    //   segment right before the shape evaluates — always sound, because shape ops never mutate chain state.
    //
    // A STATIC sphere's center is world-space. A DYNAMIC sphere (a single TransformDynamic in the chain, no rotation
    // before it) stores the chain's pre-dynamic translation as its center and the entity slot: the shader adds the
    // slot's per-frame position — center = offset + dynPos, NO quaternion rotate — with the post-dynamic local
    // geometry folded into the radius, which is the whole win for far-away moving entities.
    private (List<BoundRecord> ShapeBounds, List<BoundRecord> Segments) AnalyzeBounds(int[] instructionOwners, List<(int Start, int End)> ranges) {
        var segments = new List<BoundRecord>();
        var shapeBounds = new List<BoundRecord>();

        // O(instructions + instances) lookups replacing the per-instruction linear scans of m_instances the segment
        // walk below would otherwise do (a boundary test per instruction, an owner resolve per segment — together
        // O(instructions x instances)). The owner map arrives from ValidatePackedContract, which already built it for
        // the field-scope walk over the same stream.
        // Segments split BEFORE each ResetPoint AND at every instance boundary (m_instances' First/End): a segment
        // never straddles two instances (or an instance and the WORLD set), so the instance table below can express
        // "this instance owns segments [a, b)" as a plain contiguous directory range. The next segment's leading
        // ResetPoint rebuilds every piece of chain state a segment skip leaves stale.
        foreach (var (segmentStart, segmentEnd) in ranges) {
            segments.Add(item: AnalyzeSegment(
                segmentStart: segmentStart,
                segmentEnd: segmentEnd,
                instanceIndex: instructionOwners[segmentStart],
                shapeBounds: shapeBounds
            ));
        }

        // Merge consecutive skippable segments into fewer, wider directory entries — every map() call pays one test
        // per entry, so co-located chains (a stand's pedestal/screen/slot/housing, a shelf of brackets, a d-pad's two
        // crossed boxes) should cost ONE test when the whole cluster is far. Exactness is untouched (a merged sphere
        // still contains every member shape); the trade is only that a FAILED merged test evaluates every member
        // chain (their per-shape spheres still gate the shape evaluations). Two flavours:
        // - DYNAMIC + DYNAMIC on the SAME entity slot: always merged (they move together).
        // - STATIC + STATIC: merged when the enclosing sphere stays within the members' summed radii — co-located
        //   clusters merge, well-separated ones (e.g. two different stands) stay individual so a wide sphere never
        //   erases a productive skip.
        // NEVER merges across an instance boundary (InstanceIndex differs) — the instance table's segment range must
        // stay contiguous and exclusive to its owner.
        //
        // A right-to-left COMPACTION pass, not a right-to-left scan with an in-place RemoveAt per merge: the scan
        // order and every merge decision are unchanged (TryMergeAdjacentSegments below is the same test, same
        // branches, same float ops the inline version used), but the result is built by APPENDING finished entries to
        // a second list instead of shifting `segments`' own suffix down by one on every merge — O(segments) total
        // instead of O(segments x merges). `accumulator` plays the role the old loop's `next` played: the up-to-date
        // (possibly already-merged) entry immediately to the right of the index under test.
        // Only a program shorter than SegmentMergeInstructionLimit merges; a longer one keeps one directory entry per
        // segment range.
        if ((segments.Count > 1) && (InstructionRows.Length < SegmentMergeInstructionLimit)) {
            var compacted = new List<BoundRecord>(capacity: segments.Count);
            var accumulator = segments[^1];

            for (var index = (segments.Count - 2); (index >= 0); index--) {
                var candidate = segments[index];

                if (TryMergeAdjacentSegments(
                    current: in candidate,
                    merged: out var mergedRecord,
                    next: in accumulator
                )) {
                    accumulator = mergedRecord;
                } else {
                    compacted.Add(item: accumulator);
                    accumulator = candidate;
                }
            }

            compacted.Add(item: accumulator);
            compacted.Reverse();
            segments = compacted;
        }

        return (shapeBounds, segments);
    }
    // Walks one segment maintaining the FORWARD rigid transform (local shape space -> world) the chain's point ops
    // invert, appending per-shape records as it goes, and returns the segment's directory record (mode 0 when any
    // instruction disqualifies the whole-chain skip).
    private BoundRecord AnalyzeSegment(int segmentStart, int segmentEnd, int instanceIndex, List<BoundRecord> shapeBounds) {
        var chainBoundable = true;
        var dynamicOffset = Vector3.Zero;
        var dynamicSlot = NoDynamicTransformSlot;
        // Every candidate reaches the blend as pose.Scale·f(local) (mapCore's distanceScale).
        var pose = SdfChainPose.Identity;
        var segmentEligible = true;
        var firstShapeBound = shapeBounds.Count;

        for (var index = segmentStart; (index <= segmentEnd); index++) {
            var instruction = InstructionRows[index];

            switch (SdfFieldOps.SkipSphereOf(value: instruction.Op)) {
                case SdfSkipSphereAction.ResetPoint: {
                        // Only ever the segment's first instruction (segments split before each ResetPoint) — the walk's
                        // initial state IS the reset state.
                        break;
                    }
                case SdfSkipSphereAction.Translate: {
                        pose.Translate(data0: instruction.Data0);
                        break;
                    }
                case SdfSkipSphereAction.Rotate: {
                        pose.Rotate(data0: instruction.Data0);
                        break;
                    }
                case SdfSkipSphereAction.Scale: {
                        // A uniform scale s is the similarity q = s·q': a later shape's candidate is c(p) = k·s·f(q'), and
                        // for f >= |q' - c| - r (what TryGetLocalBound promises) c(p) >= |p - C| - k·s·r with C the
                        // forward image of c. So the sphere (C, k·s·r) bounds the candidate from below exactly as the
                        // unscaled sphere bounds f, and the skip stays exact: Union keeps its min and material winner.
                        //
                        // A NON-uniform scale keeps no sphere, by proof rather than caution: its candidate is
                        // min(s)·f(S⁻¹q), whose lower bound min(s)/max(s)·|q - Sc| - min(s)·r grows SLOWER than any sphere's
                        // |q - Sc| - R. Far along the long axis the candidate falls below every finite sphere's bound, so a
                        // skip there could drop the winning candidate and change the field, whatever R is. (The sphere of
                        // radius max(s)·r does contain the scaled shape, but containment is not what the skip needs.) The
                        // mirror (Data0.x = -1) is an isometry, but this walk keeps rotations as quaternions, which cannot
                        // carry a reflection, so it stops the chain too.
                        if (!pose.TryScale(data0: instruction.Data0)) {
                            chainBoundable = false;
                            segmentEligible = false;
                        }

                        break;
                    }
                case SdfSkipSphereAction.TransformDynamic: {
                        // One dynamic per chain, and NO rotation or scale before it — otherwise the shader-side center
                        // would need the very quaternion rotate the skip exists to avoid (or a scaled entity position);
                        // be conservative and evaluate fully.
                        if (
                            (dynamicSlot != NoDynamicTransformSlot) ||
                            !pose.Rotation.IsIdentity ||
                            (pose.Scale != 1f)
                        ) {
                            chainBoundable = false;
                            segmentEligible = false;
                        } else {
                            dynamicOffset = pose.Position;
                            dynamicSlot = ((int)instruction.Data0.X);
                            pose.Position = Vector3.Zero;
                        }

                        break;
                    }
                case SdfSkipSphereAction.ShapeBlend: {
                        if (
                            chainBoundable &&
                            (ShapeStepScaleAt(instructionIndex: index) == 1f) &&
                            (((uint)SdfBlendOp.Union) == instruction.Blend) &&
                            TryGetScaledLocalBound(
                            center: out var localCenter,
                            instruction: instruction,
                            instructionIndex: index,
                            radius: out var localRadius,
                            scale: pose.Scale
                        )
                        ) {
                            var chainCenter = pose.Apply(local: localCenter);
                            var chainRadius = (localRadius * pose.Scale);

                            // Dynamic: the post-dynamic local geometry folds into the radius, so the entity's orientation
                            // can never move the shape outside offset + dynPos ± radius — rotation-free in the shader.
                            shapeBounds.Add(item: ((dynamicSlot == NoDynamicTransformSlot)
                                ? new BoundRecord(
                                    Center: chainCenter,
                                    End: (index + 1),
                                    Instruction: index,
                                    Mode: BoundModeStatic,
                                    Radius: chainRadius,
                                    Slot: 0
                                )
                                : new BoundRecord(
                                    Center: dynamicOffset,
                                    End: (index + 1),
                                    Instruction: index,
                                    Mode: BoundModeDynamic,
                                    Radius: (chainCenter.Length() + chainRadius),
                                    Slot: dynamicSlot
                                )));
                        } else {
                            segmentEligible = false;
                        }

                        break;
                    }
                case SdfSkipSphereAction.ScopeBoundary: {
                        // A scope boundary op mutates the FIELD (the running accumulator), not the point/transform, so the
                        // chain's world-space sphere stays sound — chainBoundable is left TRUE, and any Union shape after the
                        // Push in this SAME chain still earns its per-shape cull bound (the accumulator-plan correction: the
                        // default arm's chainBoundable = false would suppress those bounds, a real cull regression). But a
                        // whole-segment skip must NEVER jump a Push (savedDistance would be unset) or a Pop (the parent
                        // compose would be lost), so the segment holding one is always evaluated.
                        segmentEligible = false;

                        break;
                    }
                case SdfSkipSphereAction.Ignore: {
                        // A relief's data row moves no point and writes no field; the relief after it ends the chain's
                        // sphere and the segment's skip.
                        break;
                    }
                case SdfSkipSphereAction.Disable: {
                        // Repeat/RepeatLimited/SymmetryPlane/WallpaperFold/CellJitter/RepeatPolar
                        // (space folding), Twist/Bend/Elongate/DomainWarp/AxialProfile/Shear/GaussianPush(Data) (non-isometries),
                        // Onion/Dilate/Displace/NoiseDisplace (field ops a skip must never jump over):
                        // no world-space sphere is sound past this point, and the segment cannot be skipped whole.
                        chainBoundable = false;
                        segmentEligible = false;

                        break;
                    }
                default:
                    throw new InvalidOperationException(message: "Invalid SkipSphere action.");
            }
        }

        var alwaysEvaluate = new BoundRecord(
            Center: Vector3.Zero,
            End: (segmentEnd + 1),
            InstanceIndex: instanceIndex,
            Instruction: segmentStart,
            Mode: BoundModeNone,
            Radius: 0f,
            Slot: 0
        );

        // The segment sphere: every instruction qualified AND the shape spheres are homogeneous (all static, or all
        // dynamic on the chain's one slot — a mixed segment would need two centers in one entry).
        if (
            !segmentEligible ||
            (shapeBounds.Count == firstShapeBound)
        ) {
            return alwaysEvaluate;
        }

        var segmentMode = shapeBounds[firstShapeBound].Mode;

        for (var index = (firstShapeBound + 1); (index < shapeBounds.Count); index++) {
            if (shapeBounds[index].Mode != segmentMode) {
                return alwaysEvaluate;
            }
        }

        // Combined sphere: anchored on the first shape's center (dynamic entries all share the pre-dynamic offset,
        // so the max simply widens the radius).
        var segmentCenter = shapeBounds[firstShapeBound].Center;
        var segmentRadius = shapeBounds[firstShapeBound].Radius;

        for (var index = (firstShapeBound + 1); (index < shapeBounds.Count); index++) {
            segmentRadius = MathF.Max(
                x: segmentRadius,
                y: (Vector3.Distance(
                    value1: shapeBounds[index].Center,
                    value2: segmentCenter
                ) + shapeBounds[index].Radius)
            );
        }

        return new BoundRecord(
            Center: segmentCenter,
            End: (segmentEnd + 1),
            InstanceIndex: instanceIndex,
            Instruction: segmentStart,
            Mode: segmentMode,
            Radius: segmentRadius,
            Slot: ((BoundModeDynamic == segmentMode)
            ? dynamicSlot
            : 0)
        );
    }
    // A shape's local bound as a chain scaled by `scale` may skip it by: the segment's and per-shape skip spheres and the
    // rigid plan's leaf spheres all ask here. Sweep and Path cap their local candidate at SDF_FAR_DISTANCE, and the
    // kernels' world-unit far guard (result.distance <= SDF_FAR_DISTANCE) protects that cap only when the scale does
    // not shrink it, so a shrunken one keeps no bound.
    private bool TryGetScaledLocalBound(SdfInstruction instruction, int instructionIndex, float scale, out Vector3 center, out float radius) {
        if ((scale < 1f) && ((instruction.Shape == ((uint)SdfShapeType.Sweep)) || (instruction.Shape == ((uint)SdfShapeType.Path)))) {
            center = Vector3.Zero;
            radius = 0f;

            return false;
        }

        return TryGetLocalBound(
            center: out center,
            convexPolygonProfiles: m_convexPolygonProfiles,
            instruction: instruction,
            instructionIndex: instructionIndex,
            radius: out radius,
            sweepCurves: m_sweepCurves
        );
    }
    // The ONE definition of a segment, read by the directory (AnalyzeBounds, so by both HLSL walks) and by
    // RequireSegmentsStartAtTheWorldPoint: the stream splits BEFORE each ResetPoint AND at every instance boundary
    // (BuildInstanceBoundaries: each instance's First and End, so an empty instance still splits where its two
    // neighbours meet), which keeps a segment from straddling two instances (or an instance and the WORLD set) and lets the
    // instance table say "this instance owns segments [a, b)" as a contiguous directory range. Each range is
    // [Start, End] inclusive.
    private List<(int Start, int End)> SegmentRanges() {
        var ranges = new List<(int Start, int End)>();
        var boundaries = BuildInstanceBoundaries();
        var start = 0;

        while (start < InstructionRows.Length) {
            var end = start;

            while (
                ((end + 1) < InstructionRows.Length) &&
                (InstructionRows[(end + 1)].Op != SdfOp.ResetPoint) &&
                !boundaries.Contains(item: (end + 1))
            ) {
                end++;
            }

            ranges.Add(item: (start, end));

            start = (end + 1);
        }

        return ranges;
    }
    // The set of instruction indices that force a segment split: the FIRST instruction of some instance's range, or the
    // first instruction AFTER some instance's range ends (the second because the ended instance's last segment must not
    // swallow the next, unowned/differently-owned instruction). Built once, O(instances); the segment walk tests
    // membership per instruction, so a per-test linear scan of m_instances was O(instructions x instances).
    private HashSet<int> BuildInstanceBoundaries() {
        var boundaries = new HashSet<int>(capacity: (m_instances.Length * 2));

        foreach (var range in m_instances) {
            boundaries.Add(item: range.First);
            boundaries.Add(item: range.End);
        }

        return boundaries;
    }
    // AnalyzeBounds' merge test/production, extracted so its compaction pass can call it without shifting a list on
    // every attempt. `current` is the earlier (lower-index) segment, `next` the one immediately after it — the same
    // roles the inline version tested, so the accepted pairs and the merged record's fields (which side's Center
    // survives, which side's End wins) are unchanged.
    private static bool TryMergeAdjacentSegments(in BoundRecord current, in BoundRecord next, out BoundRecord merged) {
        if (
            (current.Mode != next.Mode) ||
            (current.InstanceIndex != next.InstanceIndex)
        ) {
            merged = default;

            return false;
        }

        if (BoundModeDynamic == current.Mode) {
            if (current.Slot != next.Slot) {
                merged = default;

                return false;
            }

            // Anchored on the first segment's center (the shared pre-dynamic offset); the enclosing max keeps it
            // conservative even if the offsets differ.
            merged = current with {
                End = next.End,
                Radius = MathF.Max(
                    x: current.Radius,
                    y: (Vector3.Distance(
                        value1: next.Center,
                        value2: current.Center
                    ) + next.Radius)
                ),
            };

            return true;
        }

        if (BoundModeStatic == current.Mode) {
            var (mergedCenter, mergedRadius) = VectorFunctions.EncloseSpheres(
                centerA: current.Center,
                radiusA: current.Radius,
                centerB: next.Center,
                radiusB: next.Radius
            );

            if (mergedRadius > (current.Radius + next.Radius)) {
                merged = default;

                return false;
            }

            merged = current with {
                Center = mergedCenter,
                End = next.End,
                Radius = mergedRadius,
            };

            return true;
        }

        merged = default;

        return false;
    }
}
