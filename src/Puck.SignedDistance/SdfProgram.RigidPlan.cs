using System.Numerics;

namespace Puck.SignedDistance;

// The rigid-leaf execution plan (see the packed layout in SdfProgram.cs): segments whose chains reduce to direct
// similarity poses, optionally around one fold run, compiled for mapCore's rigid walk.
public sealed partial class SdfProgram {
    // Lowers the overwhelmingly common authored shape of placed and animated geometry into a GPU execution plan without
    // changing the public ISA. A compiled segment may contain any number of Reset-delimited rigid leaves and any
    // primitive/blend/material combination. Static Translate/Rotate/Scale chains collapse into one local pose
    // (SdfChainPose), mirrors and stretches included so long as no rotation follows a stretch; an optional
    // TransformDynamic must precede that pose and be shared by the segment, which lets the shader load the animated bone
    // once. A chain may also carry one contiguous run of point folds (the ops SdfFieldOps marks Fold: symmetry planes,
    // repeats, wallpaper and polar folds, elongation), applied between a uniformly scaled pose before it and the pose
    // after it; a fold's recoloring stride reaches the leaves after it as the generic chain carries it. A run of PushFields leading the segment is its head, which
    // mapCore opens before the leaves through the generic push's own body, and a run of PushField/PopField after the
    // segment's last leaf is its tail, which mapCore runs through the generic loop after the leaves. A rotation after a
    // stretch, any other point op, a field edit, or a scope opened or closed between leaves stays on the general VM.
    //
    // The invariant: for every chain the plan admits, the leaf's answer is the generic walk's, composed into the running
    // field in the generic walk's order. The leaf's local point is (Rotation⁻¹·(p - Position)) / Scale per axis, the
    // composition of the chain's Translate, Rotate and Scale point maps (SdfChainPose), and its candidate is f(local)
    // times the product of the chain's Scale distance factors, taken in instruction order as the generic walk's
    // distanceScale takes them. A stretched leaf carries no sphere, for the reason AnalyzeSegment's Scale arm gives. Equality holds in exact arithmetic; in float the composed pose rounds differently from the step-by-step walk,
    // as the unscaled pose always has. A head is the generic push (SDF_FIELD_PUSH_SCOPE), which reads no chain state, run
    // before the leaves as the generic walk runs it; a tail is the generic code itself, reading the field the leaves left
    // and the chain's slot. One door enforces the admission: SdfFieldOps.RigidPlanOf names each op's action, and this walk
    // refuses every action it cannot compose.
    private RigidPlan CompileRigidPlan(List<BoundRecord> segments) {
        var segmentPlans = new RigidSegmentPlan[segments.Count];
        var leaves = new List<RigidLeafPlan>();

        for (var segmentIndex = 0; (segmentIndex < segments.Count); segmentIndex++) {
            var firstLeaf = leaves.Count;

            if (TryCompileRigidSegment(
                segment: segments[segmentIndex],
                leaves: leaves,
                dynamicSlot: out var dynamicSlot,
                headCount: out var headCount,
                tailCount: out var tailCount
            )) {
                segmentPlans[segmentIndex] = new RigidSegmentPlan(
                    Planned: true,
                    FirstLeaf: firstLeaf,
                    LeafCount: (leaves.Count - firstLeaf),
                    DynamicSlot: dynamicSlot,
                    HeadCount: headCount,
                    TailCount: tailCount
                );
            } else if (leaves.Count != firstLeaf) {
                leaves.RemoveRange(
                    index: firstLeaf,
                    count: (leaves.Count - firstLeaf)
                );
            }
        }

        return new RigidPlan(
            Leaves: leaves,
            Segments: segmentPlans
        );
    }
    // Packs one fixed directory entry per segment followed by three vectors per compiled leaf slot:
    //   dir       = (absolute first-leaf vector, slot count, packed dynamic slot [PackTransformSlot],
    //                tail count | head count << RigidPlanHeadShift)
    //   leaf      = (pose position.xyz, shapeInstruction | identityRotationBit | extendedBit), pose quaternion, tight sphere
    //   extension = (prefix position.xyz, first fold instruction | identityRotationBit), prefix quaternion,
    //               (fold count, prefix scale, pose scale, distance scale)
    // An extended leaf (one with a fold run or a non-unit scale) is followed by its extension slot. Original instruction
    // ranges remain available to both generic evaluators.
    private void PackRigidPlan(int rigidPlanOffsetVectors, in RigidPlan plan) {
        var leafTableOffsetVectors = (rigidPlanOffsetVectors + plan.Segments.Length);

        for (var segment = 0; (segment < plan.Segments.Length); segment++) {
            var segmentPlan = plan.Segments[segment];
            var entryBase = ((rigidPlanOffsetVectors + segment) * WordsPerVector);

            PackedWords[entryBase] = ((uint)(leafTableOffsetVectors + (3 * segmentPlan.FirstLeaf)));
            PackedWords[(entryBase + 1)] = ((uint)segmentPlan.LeafCount);
            PackedWords[(entryBase + 2)] = PackTransformSlot(slot: segmentPlan.DynamicSlot);
            PackedWords[(entryBase + 3)] = (((uint)segmentPlan.TailCount) | (((uint)segmentPlan.HeadCount) << RigidPlanHeadShift));
        }

        for (var index = 0; (index < plan.Leaves.Count); index++) {
            var leaf = plan.Leaves[index];
            var entryBase = ((leafTableOffsetVectors + (3 * index)) * WordsPerVector);

            if (leaf.Slot == RigidLeafSlot.AxisScale) {
                WriteVector4(
                    words: PackedWords,
                    baseIndex: entryBase,
                    x: leaf.Pose.Scale.X,
                    y: leaf.Pose.Scale.Y,
                    z: leaf.Pose.Scale.Z,
                    w: 0f
                );
                continue;
            }
            if (leaf.Slot == RigidLeafSlot.Extension) {
                WriteVector4(
                    words: PackedWords,
                    baseIndex: entryBase,
                    x: leaf.Prefix.Position.X,
                    y: leaf.Prefix.Position.Y,
                    z: leaf.Prefix.Position.Z,
                    w: 0f
                );
                PackedWords[(entryBase + 3)] = ((uint)Math.Max(val1: leaf.FoldFirst, val2: 0)) | (leaf.Prefix.Rotation.IsIdentity
                    ? RigidLeafIdentityRotationFlag
                    : 0u
                );
                WriteVector4(
                    words: PackedWords,
                    baseIndex: (entryBase + WordsPerVector),
                    x: leaf.Prefix.Rotation.X,
                    y: leaf.Prefix.Rotation.Y,
                    z: leaf.Prefix.Rotation.Z,
                    w: leaf.Prefix.Rotation.W
                );
                WriteVector4(
                    words: PackedWords,
                    baseIndex: (entryBase + (2 * WordsPerVector)),
                    x: 0f,
                    y: leaf.Prefix.Scale.X,
                    z: leaf.Pose.Scale.X,
                    w: leaf.DistanceScale
                );
                PackedWords[(entryBase + (2 * WordsPerVector))] = ((uint)leaf.FoldCount);
                continue;
            }

            WriteVector4(
                words: PackedWords,
                baseIndex: entryBase,
                x: leaf.Pose.Position.X,
                y: leaf.Pose.Position.Y,
                z: leaf.Pose.Position.Z,
                w: 0f
            );
            PackedWords[(entryBase + 3)] = ((uint)leaf.ShapeInstruction) | (leaf.Pose.Rotation.IsIdentity
                ? RigidLeafIdentityRotationFlag
                : 0u
            ) | (leaf.IsExtended
                ? RigidLeafExtendedFlag
                : 0u
            ) | (leaf.IsAxisScaled
                ? RigidLeafAxisScaledFlag
                : 0u
            );
            WriteVector4(
                words: PackedWords,
                baseIndex: (entryBase + WordsPerVector),
                x: leaf.Pose.Rotation.X,
                y: leaf.Pose.Rotation.Y,
                z: leaf.Pose.Rotation.Z,
                w: leaf.Pose.Rotation.W
            );
            WriteVector4(
                words: PackedWords,
                baseIndex: (entryBase + (2 * WordsPerVector)),
                x: leaf.BoundCenter.X,
                y: leaf.BoundCenter.Y,
                z: leaf.BoundCenter.Z,
                w: leaf.BoundRadius
            );
        }
    }
    // Whether [first, end) is a non-empty run of PushFields alone: the opens a rigid segment may lead with, which the walk
    // runs (SDF_FIELD_PUSH_SCOPE) before its leaves. A push reads none of the chain state (the point, the distance scale,
    // the slot); it saves and reseeds the field, so it composes ahead of the leaves exactly as the generic walk runs it.
    private bool IsRigidHead(int first, int end) {
        if (first >= end) { return false; }

        for (var index = first; (index < end); index++) {
            if (SdfFieldOps.RigidPlanOf(value: InstructionRows[index].Op) != SdfRigidPlanAction.PushField) { return false; }
        }

        return true;
    }
    private bool TryCompileRigidSegment(in BoundRecord segment, List<RigidLeafPlan> leaves, out int dynamicSlot, out int headCount, out int tailCount) {
        dynamicSlot = NoDynamicTransformSlot;
        headCount = 0;
        tailCount = 0;

        // The walk leaves the generic interpreter's chain state (the point, the distance scale, the slot) as the segment
        // found it. AnalyzeBounds splits at an instance boundary without a ResetPoint, which carries that state into the
        // next segment, so the plan admits a segment only when nothing reads it before the next ResetPoint or the program's
        // end. A PushField reads none of it: it saves and reseeds the field, never the point.
        var next = segment.End;

        while (
            (next < InstructionRows.Length) &&
            (SdfFieldOps.RigidPlanOf(value: InstructionRows[next].Op) == SdfRigidPlanAction.PushField)
        ) {
            next++;
        }

        if (
            (next < InstructionRows.Length) &&
            (SdfFieldOps.RigidPlanOf(value: InstructionRows[next].Op) != SdfRigidPlanAction.ResetPoint)
        ) {
            return false;
        }

        var firstLeaf = leaves.Count;
        var commonDynamicSlot = int.MinValue;
        var chainDynamicSlot = NoDynamicTransformSlot;
        // The first instruction of the scope run after the segment's last leaf, and the chain slot the generic loop reads
        // there; -1 while no scope op has been seen.
        var tailFirst = -1;
        var tailSlot = NoDynamicTransformSlot;
        // The pose since the chain's reset, or since its fold run's last fold. The run is the instructions from its first
        // fold through its last, which may interleave the Translate/Rotate/identity-Scale ops a domain emits around each
        // fold (the shader executes the run as written); the pose before it is the prefix.
        var pose = SdfChainPose.Identity;
        var prefix = SdfChainPose.Identity;
        // The product of the chain's Scale distance factors, in instruction order: the generic walk's distanceScale.
        var distanceScale = 1f;
        var foldFirst = -1;
        var foldCount = 0;
        var shapeSinceFold = false;
        var scaledSinceFold = false;

        for (var index = segment.Instruction; (index < segment.End); index++) {
            var instruction = InstructionRows[index];
            var action = SdfFieldOps.RigidPlanOf(value: instruction.Op);

            // Only scope ops follow the tail's first: the walk composes every leaf into the running field and cannot open
            // or close a scope between two of them.
            if ((tailFirst >= 0) && (action is not (SdfRigidPlanAction.PushField or SdfRigidPlanAction.PopField))) { return false; }

            switch (action) {
                case SdfRigidPlanAction.ResetPoint: {
                        chainDynamicSlot = NoDynamicTransformSlot;
                        pose = SdfChainPose.Identity;
                        prefix = SdfChainPose.Identity;
                        distanceScale = 1f;
                        foldFirst = -1;
                        foldCount = 0;
                        shapeSinceFold = false;
                        scaledSinceFold = false;
                        break;
                    }
                case SdfRigidPlanAction.Fold: {
                        // A fold moves only the point (and may set the chain's recoloring stride), with no distance
                        // factor: the plan applies the run between the two poses through the fold's own map. On a dynamic
                        // chain the run starts from the slot's point, which the walk reads where the generic walk's root
                        // TransformDynamic does (sdfWorldPointInSlot). One run per chain fits the extension slot; a shape
                        // inside it stays generic, and so does a non-unit scale inside it, which the run's rigid reader
                        // does not apply.
                        var runLength = ((foldFirst < 0)
                            ? 1
                            : ((index - foldFirst) + 1)
                        );

                        if (shapeSinceFold || scaledSinceFold || (runLength > RigidLeafMaxFoldRun)) { return false; }

                        if (foldFirst < 0) {
                            // The run reads the point the prefix leaves through one uniform scale lane.
                            if (!pose.IsUniform) { return false; }

                            prefix = pose;
                            foldFirst = index;
                        }

                        // Ops since the previous fold now execute inside the run, so the pose after it starts here.
                        pose = SdfChainPose.Identity;
                        foldCount = runLength;
                        break;
                    }
                case SdfRigidPlanAction.Translate: {
                        pose.Translate(data0: instruction.Data0);
                        break;
                    }
                case SdfRigidPlanAction.Rotate: {
                        if (!pose.TryRotate(data0: instruction.Data0)) { return false; }
                        break;
                    }
                case SdfRigidPlanAction.TransformDynamic: {
                        // The walk reads the slot once per segment, at the world point, as the generic walk's root
                        // TransformDynamic (the one right after the reset) does. A TransformDynamic after a pose or a fold
                        // moves an already-moved point (sdfPointInSlot), which no leaf slot carries.
                        if ((foldCount > 0) || (chainDynamicSlot != NoDynamicTransformSlot) || !pose.IsIdentity) { return false; }

                        chainDynamicSlot = ((int)instruction.Data0.X);
                        break;
                    }
                case SdfRigidPlanAction.Scale: {
                        // Placement emission can retain an identity scale between rigid poses. It changes neither the
                        // query point nor distance scale, so the plan ignores it, inside a fold run too.
                        if (instruction.Data0 == Vector4.One) { break; }

                        // Any scale composes per axis, a mirror and a stretch included: the leaf divides its point by
                        // the composed axes and multiplies its candidate by the instructions' distance factors, as the
                        // generic walk does one instruction at a time.
                        pose.Rescale(data0: instruction.Data0);
                        distanceScale *= instruction.Data0.W;
                        scaledSinceFold = (foldFirst >= 0);
                        break;
                    }
                case SdfRigidPlanAction.ShapeBlend: {
                        if (ShapeStepScaleAt(instructionIndex: index) != 1f) { return false; }
                        // Leaves retain their original shape header, as the generic walks read it.
                        if (int.MinValue == commonDynamicSlot) {
                            commonDynamicSlot = chainDynamicSlot;
                        } else if (commonDynamicSlot != chainDynamicSlot) {
                            return false;
                        }

                        var boundCenter = Vector3.Zero;
                        var boundRadius = -1f;

                        if ((uint)index > RigidLeafShapeMask) { return false; }

                        // A folded leaf's copies leave any single sphere, and a stretched leaf's candidate falls below
                        // every sphere's bound far along its long axis (AnalyzeSegment's Scale arm); either evaluates
                        // whenever its segment does.
                        if (
                            (foldCount == 0) &&
                            pose.IsSimilarity &&
                            (((uint)SdfBlendOp.Union) == instruction.Blend) &&
                            TryGetScaledLocalBound(
                            center: out var localBoundCenter,
                            instruction: instruction,
                            instructionIndex: index,
                            radius: out var localBoundRadius,
                            scale: pose.Magnitude
                        )
                        ) {
                            // Carry the primitive's local sphere into the chain frame. mapCore already has the query in
                            // that frame, so its tight test needs no forward dynamic quaternion.
                            boundCenter = pose.Apply(local: localBoundCenter);
                            boundRadius = (((localBoundRadius * pose.Magnitude) * BoundRadiusScale) + BoundRadiusPadding);
                        }

                        var leaf = new RigidLeafPlan(
                            BoundCenter: boundCenter,
                            BoundRadius: boundRadius,
                            DistanceScale: distanceScale,
                            FoldCount: foldCount,
                            FoldFirst: foldFirst,
                            Pose: pose,
                            Prefix: prefix,
                            ShapeInstruction: index
                        );

                        shapeSinceFold = (foldCount > 0);
                        leaves.Add(item: leaf);

                        if (leaf.IsExtended) {
                            leaves.Add(item: (leaf with { Slot = RigidLeafSlot.Extension }));
                        }
                        if (leaf.IsAxisScaled) {
                            leaves.Add(item: (leaf with { Slot = RigidLeafSlot.AxisScale }));
                        }

                        break;
                    }
                case SdfRigidPlanAction.PushField when ((leaves.Count == firstLeaf) && (tailFirst < 0)): {
                        // A push before the segment's first leaf joins its head, which mapCore opens before the leaves. A
                        // push carries no operand, reads no chain state and moves no point, and the point ops around it
                        // read and write no field, so it commutes with every op before the first leaf: opening it first
                        // leaves the field the generic walk leaves.
                        headCount++;
                        break;
                    }
                case SdfRigidPlanAction.PushField:
                case SdfRigidPlanAction.PopField: {
                        // A scope op after the segment's last leaf opens its tail, which mapCore runs through the generic
                        // loop once the leaves have composed into the running field as the generic walk composes them.
                        // The generic Push and Pop then read what they read in the generic walk: the field, the scope
                        // stack, and (a morph pop's lane) the chain's slot. A pop before a leaf stays generic.
                        if (tailFirst < 0) {
                            tailFirst = index;
                            tailSlot = chainDynamicSlot;
                        }

                        break;
                    }
                case SdfRigidPlanAction.Refuse:
                default: {
                        return false;
                    }
            }
        }

        tailCount = ((tailFirst < 0)
            ? 0
            : (segment.End - tailFirst)
        );

        if ((headCount > RigidPlanMaxHead) || (tailCount > RigidPlanTailMask)) { return false; }

        // A segment that composes no leaf (an instance's lone leading PushField before a bounded entry, or a reset whose
        // chain holds no shape) runs only its head: the chain state it would set is dead by the check above. It takes no
        // tail, since a tail runs with the leaves' slot as its chain slot and a leafless plan has none to hand it; any
        // other tail's chain must ride the leaves' slot.
        if (leaves.Count == firstLeaf) { return (tailFirst < 0); }
        if ((tailFirst >= 0) && (tailSlot != commonDynamicSlot)) { return false; }

        dynamicSlot = commonDynamicSlot;

        return true;
    }

    // A segment either maps to a rigid plan (Planned) or stays on the generic interpreter (the default). A plan opens its
    // HeadCount PushFields, then composes its contiguous leaf run, then runs its TailCount ending scope instructions
    // through the generic loop. DynamicSlot is shared by the run (NoDynamicTransformSlot when static); requiring one slot
    // lets mapCore hoist the per-frame bone transform once for every coalesced primitive in that segment.
    private readonly record struct RigidSegmentPlan(bool Planned, int FirstLeaf, int LeafCount, int DynamicSlot, int HeadCount, int TailCount);
    // A leaf slot: the pose after any fold run, the prefix before it, and the chain's distance factor. An extended leaf
    // is followed by an extension slot, and an axis-scaled one by an axis-scale slot after that: the same record with
    // Slot naming which of the three it packs.
    private readonly record struct RigidLeafPlan(int ShapeInstruction, SdfChainPose Pose, SdfChainPose Prefix, float DistanceScale, Vector3 BoundCenter,
        float BoundRadius, int FoldFirst, int FoldCount, RigidLeafSlot Slot = RigidLeafSlot.Leaf) {
        // A fold run, or a scale the leaf slot cannot carry, needs the extension slot.
        public bool IsExtended => ((FoldCount > 0) || (Pose.Scale != Vector3.One) || (DistanceScale != 1f));
        // A scale the extension's one lane cannot carry (a mirror or a stretch) needs the axis-scale slot.
        public bool IsAxisScaled => !Pose.IsUniform;
    }
    private enum RigidLeafSlot : byte { Leaf, Extension, AxisScale }
    private readonly record struct RigidPlan(RigidSegmentPlan[] Segments, List<RigidLeafPlan> Leaves);
}
