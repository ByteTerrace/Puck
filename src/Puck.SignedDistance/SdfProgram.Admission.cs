using System.Numerics;
using Puck.Maths;

namespace Puck.SignedDistance;

public sealed partial class SdfProgram {
    // Per instruction, the Lipschitz factor of the candidate a shape composes with, as AnalyzeLipschitz composes it: its
    // chain's factor, or one where the shape is clamped before a hard composition; zero for every other instruction.
    private readonly float[] m_candidateFactors;
    // Per instruction, what each relief charged its accumulator (AnalyzeLipschitz); null for a program with no relief.
    private readonly float[]? m_reliefCharges;

    /// <summary>Returns what a static instance's field lets a mesh bake read about a lattice cell
    /// (<see cref="SdfAdmissionProfile"/>): its composition, from the same factors the Lipschitz pass bound it by, and the
    /// ball outside which each of its reliefs' masks hold it at zero.</summary>
    /// <param name="instance">The instance's ordinal.</param>
    /// <returns>The profile; <see langword="null"/> for a dynamic or parked instance, and for one whose field does not join
    /// the program's by hard union alone (a shape or a scope at its root composed by another blend, or a relief or a field
    /// edit at its root, either of which reads the fields of the instances before it), whose cells only the whole
    /// program's bound describes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="instance"/> names no instance.</exception>
    public SdfAdmissionProfile? AdmissionOf(int instance) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: instance);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: instance, other: m_instances.Length);

        var range = m_instances[instance];

        if (range.IsDynamic || !range.Active) { return null; }

        var instructions = InstructionRows;
        var steps = new List<SdfAdmissionStep>(capacity: (range.End - range.First));
        var reliefs = new List<SdfAdmissionRelief>();
        // The box a boxed instance closes its outer scope with (SdfProgramBuilder.EndBoxedInstance): its last shape, a box
        // intersected just before the outer scope's pop.
        var closing = ((range.HasClosingBox && range.Box.HasValue && ((range.End - range.First) >= 2) &&
            (instructions[(range.End - 1)].Op == SdfOp.PopField) && (instructions[(range.End - 2)].Op == SdfOp.ShapeBlend) &&
            (instructions[(range.End - 2)].Shape == ((uint)SdfShapeType.Box)) && (instructions[(range.End - 2)].Blend == ((uint)SdfBlendOp.Intersection)))
            ? (range.End - 2)
            : -1);
        var depth = 0;
        // The chain's map from its local frame to world axes while it is a similarity (AnalyzeSegment's pose); a chain
        // that moves its point any other way holds its reliefs' masks nowhere in particular.
        var pose = SdfChainPose.Identity;
        var posed = true;

        for (var index = range.First; (index < range.End); index++) {
            var instruction = instructions[index];

            switch (SdfFieldOps.CompositionLipschitzOf(value: instruction.Op)) {
                case SdfCompositionLipschitzAction.ShapeBlend: {
                        if ((depth == 0) && (instruction.Blend != ((uint)SdfBlendOp.Union))) { return null; }
                        steps.Add(item: new SdfAdmissionStep(
                            Blend: instruction.Blend,
                            Kind: ((index == closing) ? SdfAdmissionStepKind.ClosingBox : SdfAdmissionStepKind.Shape),
                            Value: m_candidateFactors[index]
                        ));
                        break;
                    }
                case SdfCompositionLipschitzAction.PushField: {
                        depth++;
                        steps.Add(item: new SdfAdmissionStep(Blend: 0u, Kind: SdfAdmissionStepKind.Push, Value: 0f));
                        break;
                    }
                case SdfCompositionLipschitzAction.PopField: {
                        if ((--depth == 0) && (instruction.Blend != ((uint)SdfBlendOp.Union))) { return null; }
                        // The scope's baked scale (AnalyzeLipschitz): 1/L_scope, or zero for a factor-one scope.
                        steps.Add(item: new SdfAdmissionStep(Blend: instruction.Blend, Kind: SdfAdmissionStepKind.Pop, Value: ((instruction.Data1.Y > 0f) ? instruction.Data1.Y : 1f)));
                        break;
                    }
                case SdfCompositionLipschitzAction.Displace:
                case SdfCompositionLipschitzAction.NoiseDisplace:
                case SdfCompositionLipschitzAction.CellDisplace: {
                        if (depth == 0) { return null; }
                        var (center, radius) = (posed ? ReliefSupport(index: index, pose: pose) : (Vector3.Zero, float.PositiveInfinity));

                        reliefs.Add(item: new SdfAdmissionRelief(Center: center, Radius: radius, Slope: (m_reliefCharges?[index] ?? 0f), Swing: ReliefSwing(instruction: instruction)));
                        steps.Add(item: new SdfAdmissionStep(Blend: 0u, Kind: SdfAdmissionStepKind.Relief, Value: (reliefs.Count - 1)));
                        break;
                    }
                case SdfCompositionLipschitzAction.Ignore: {
                        // A field edit at the root (an Onion or a Dilate) edits the fields of the instances before it.
                        if ((depth == 0) && (SdfOpRoles.Of(op: instruction.Op) == SdfOpRole.Field) && (SdfFieldOps.StreamOf(value: instruction.Op) != SdfReliefStreamRole.ReliefRow)) { return null; }
                        break;
                    }
                default:
                    throw new InvalidOperationException(message: "Invalid CompositionLipschitz action.");
            }
            switch (SdfFieldOps.SkipSphereOf(value: instruction.Op)) {
                case SdfSkipSphereAction.ResetPoint: {
                        pose = SdfChainPose.Identity;
                        posed = true;
                        break;
                    }
                case SdfSkipSphereAction.Translate: {
                        pose.Translate(data0: instruction.Data0);
                        break;
                    }
                case SdfSkipSphereAction.Rotate: {
                        posed &= pose.TryRotate(data0: instruction.Data0);
                        break;
                    }
                case SdfSkipSphereAction.Scale: {
                        pose.Rescale(data0: instruction.Data0);
                        posed &= pose.IsSimilarity;
                        break;
                    }
                case SdfSkipSphereAction.TransformDynamic: {
                        posed = false;
                        break;
                    }
                case SdfSkipSphereAction.ShapeBlend:
                case SdfSkipSphereAction.ScopeBoundary:
                case SdfSkipSphereAction.Ignore: {
                        break;
                    }
                case SdfSkipSphereAction.Disable: {
                        // A relief edits the field and leaves the point where it stands; every other op the skip spheres
                        // stop at (a fold, a warp, a field edit) is read as moving it.
                        posed &= (SdfOpRoles.Of(op: instruction.Op) == SdfOpRole.Field) && (SdfFieldOps.CompositionLipschitzOf(value: instruction.Op) != SdfCompositionLipschitzAction.Ignore);
                        break;
                    }
                default:
                    throw new InvalidOperationException(message: "Invalid SkipSphere action.");
            }
        }

        var bound = (Low: (range.Center - new Vector3(value: range.Radius)), High: (range.Center + new Vector3(value: range.Radius)));
        (Vector3 Low, Vector3 High)? box = null;

        if (range.HasClosingBox && (range.Box is { } held)) {
            bound = (Vector3.Min(value1: bound.High, value2: Vector3.Max(value1: bound.Low, value2: held.Low)), Vector3.Max(value1: bound.Low, value2: Vector3.Min(value1: bound.High, value2: held.High)));
            box = ((closing >= 0) ? held : null);
        }

        return new SdfAdmissionProfile(bound: bound, closingBox: box, reliefs: [.. reliefs], steps: [.. steps]);
    }

    // The most a relief's value changes anywhere, twice its amplitude ceiling: a sine relief's value is its amplitude
    // times three sines; a noise relief's its amplitude times its normalized octave sum (Data1.x, whose octave weights sum
    // to one over gain) and its masks' weight in [0, 1]; a cell relief's its amplitude times a feature distance less one
    // half, the distance in [0, 1.5) for every admitted randomness (SdfCellDisplacement's ceilings), so in [−a/2, a).
    private static float ReliefSwing(SdfInstruction instruction) => (SdfFieldOps.CompositionLipschitzOf(value: instruction.Op) switch {
        SdfCompositionLipschitzAction.Displace => (2f * MathF.Abs(x: instruction.Data0.W)),
        SdfCompositionLipschitzAction.NoiseDisplace => (2f * NoiseCeiling(relief: SdfNoiseDisplacement.Of(instruction: instruction))),
        SdfCompositionLipschitzAction.CellDisplace => (2f * MathF.Abs(x: instruction.Data0.Y)),
        _ => float.PositiveInfinity,
    });
    // A noise relief's amplitude ceiling: its amplitude times the octaves' summed magnitudes over their normalized sum.
    private static float NoiseCeiling(SdfNoiseDisplacement relief) {
        var ceiling = ((MathF.Abs(x: relief.Amplitude) * Pcg3dLatticeNoise.OctaveWeightSum(gain: MathF.Abs(x: relief.Gain), octaves: relief.Octaves)) * MathF.Abs(x: relief.Normalization));

        return (float.IsFinite(f: ceiling) ? ceiling : float.PositiveInfinity);
    }

    // The ball, in world axes, outside which a relief's masks hold it at zero, the relief's point mapped to world axes by
    // a chain that is a similarity. A mask whose weight past its band's end is zero is zero wherever every region reads at
    // least that end; each region is a listed primitive at a rigid pose whose distance is at least |q − C| − r about its
    // local bound (TryGetLocalBound), so the mask is zero outside the balls of radius r + end about its regions' centres,
    // widened by the stretch a region's pose may carry (SdfReliefRegion.MaxStretch). The relief is a product of its masks,
    // so it is zero outside the least such ball. An unmasked relief, or one no mask bounds, may be nonzero anywhere.
    private (Vector3 Center, float Radius) ReliefSupport(int index, SdfChainPose pose) {
        var (center, radius) = (Vector3.Zero, float.PositiveInfinity);

        foreach (var mask in ReliefMasksAt(instructionIndex: index)) {
            if ((mask.Band.OutsideSteps != 0) || (mask.Regions.Count == 0)) { continue; }

            var (maskCenter, maskRadius) = (Vector3.Zero, -1f);

            foreach (var region in mask.Regions) {
                var primitive = new SdfInstruction(Blend: ((uint)SdfBlendOp.Union), Data0: region.Data0, Data1: region.Data1, Material: 0u, Op: SdfOp.ShapeBlend, Shape: ((uint)region.Shape));

                if (!TryGetLocalBound(center: out var local, convexPolygonProfiles: m_convexPolygonProfiles, instruction: primitive, instructionIndex: -1, radius: out var reach, sweepCurves: m_sweepCurves) ||
                    !float.IsFinite(f: reach)) {
                    maskRadius = float.PositiveInfinity;
                    break;
                }

                var placed = (region.Origin + Vector3.Transform(rotation: region.Rotation, value: local));

                if (maskRadius < 0f) {
                    (maskCenter, maskRadius) = (placed, reach);
                } else {
                    maskRadius = MathF.Max(x: maskRadius, y: (Vector3.Distance(value1: placed, value2: maskCenter) + reach));
                }
            }
            if (!float.IsFinite(f: maskRadius)) { continue; }

            // In the relief's frame, padded past the pose's stretch and the float rounding of the centre's placement.
            var frameRadius = (((maskRadius + MathF.Max(x: mask.Band.End, y: 0f)) * (SdfReliefRegion.MaxStretch * SdfReliefRegion.MaxStretch)) + (1.0e-4f * (1f + maskCenter.Length())));
            var worldRadius = ((frameRadius * pose.Magnitude) * (1f + 1.0e-4f));

            if (float.IsFinite(f: worldRadius) && (worldRadius < radius)) {
                (center, radius) = (pose.Apply(local: maskCenter), worldRadius);
            }
        }

        return (center, radius);
    }

    // The admission walk (SdfAdmissionProfile.Reach): AnalyzeLipschitz's composition over moduli at one radius, each
    // shape's candidate changing by its factor times the radius, each active relief adding its change, each pop scaling
    // its scope by its baked factor, every blend composing by its Lipschitz rule (ComposeLipschitz).
    internal static float AdmissionReach(ReadOnlySpan<SdfAdmissionStep> steps, ReadOnlySpan<SdfAdmissionRelief> reliefs, float radius, ulong active, bool closingBoundary) {
        Span<float> saved = stackalloc float[(SdfProgramBuilder.MaxFieldScopeDepth + 1)];
        var depth = 0;
        var reach = 0f;

        foreach (var step in steps) {
            switch (step.Kind) {
                case SdfAdmissionStepKind.ClosingBox when !closingBoundary:
                    break;
                case SdfAdmissionStepKind.Shape:
                case SdfAdmissionStepKind.ClosingBox:
                    reach = ComposeLipschitz(blend: step.Blend, candidate: (step.Value * radius), current: reach);
                    break;
                case SdfAdmissionStepKind.Push:
                    saved[depth++] = reach;
                    reach = 0f;
                    break;
                case SdfAdmissionStepKind.Pop:
                    reach = ComposeLipschitz(blend: step.Blend, candidate: (reach * step.Value), current: saved[--depth]);
                    break;
                case SdfAdmissionStepKind.Relief: {
                        var relief = ((int)step.Value);

                        if ((relief >= SdfAdmissionProfile.MaskedReliefs) || ((active & (1UL << relief)) != 0UL)) {
                            reach += MathF.Min(x: (reliefs[relief].Slope * radius), y: reliefs[relief].Swing);
                        }
                        break;
                    }
                default:
                    throw new InvalidOperationException(message: "Invalid admission step.");
            }
        }

        return reach;
    }
}
