using Puck.Maths;
using System.Numerics;

namespace Puck.SignedDistance;

/// <summary>One live instance's packed ownership and the exact culling facts derived when its program was built.</summary>
/// <param name="OwnedWords">Words exclusively owned by this instance: instruction headers/data/bounds, instance and
/// segment rows, rigid leaves, shape side tables and per-instance part bindings. Shared palettes and part assets are
/// excluded and remain in the program's shared remainder.</param>
/// <param name="Shapes">ShapeBlend instructions in the instance.</param>
/// <param name="ScopeClamps">Non-unit field-scope clamps in the instance.</param>
/// <param name="BoundRadius">The packed culling radius, including padding or a parked/unmaskable sentinel.</param>
/// <param name="Halo">Soft-blend and scoped-field outward reach before float-safety padding, including the clearance a
/// smooth union's sag needs at the instance's <see cref="SdfProgram.InstanceDistanceGain"/>.</param>
/// <param name="Unmaskable">Whether no finite bound can mask this instance.</param>
/// <param name="FieldRescale">The largest product of factors <c>L</c> along a nested scope path dividing its field before
/// it joins the parent (<see cref="SdfFieldScopeClamp.StepScale"/> is <c>1/L</c>), or 1 when no scope does. The packed bound
/// contains geometry and blend influence; <see cref="SdfProgram.InstanceDistanceGain"/>, at most the inverse of this
/// factor, is what the field certifies against distance to that bound.</param>
public readonly record struct SdfInstanceCost(int OwnedWords, int Shapes, int ScopeClamps, float BoundRadius, float Halo, bool Unmaskable, float FieldRescale);
/// <summary>One packed skip sphere, as the kernels read it: <c>mapCore</c> skips the shape or segment it bounds when the
/// sample's distance to the sphere cannot beat the running minimum.</summary>
/// <param name="Mode">The bound mode: <see cref="SdfProgram.BoundModeNone"/> (always evaluated),
/// <see cref="SdfProgram.BoundModeStatic"/>, or <see cref="SdfProgram.BoundModeDynamic"/>.</param>
/// <param name="Slot">The dynamic transform slot whose position the center rides, for a dynamic sphere.</param>
/// <param name="Center">The world-space center, or the pre-dynamic offset of a dynamic sphere.</param>
/// <param name="Radius">The packed radius, float-safety padding included.</param>
public readonly record struct SdfSkipSphere(uint Mode, int Slot, Vector3 Center, float Radius);
public sealed partial class SdfProgram {
    /// <summary>Gets the number of entries in the packed segment directory, after adjacent skippable segments merged.</summary>
    public int SkipSegmentCount {
        get {
            var words = PackedWords;

            return ((int)words[(SegmentDirectoryWord(words: words) + SegmentCountLane)]);
        }
    }
    /// <summary>Gets the number of directory segments that carry a rigid-leaf plan (<see cref="SegmentRigidPlanFlag"/>).</summary>
    public int RigidSegmentCount {
        get {
            var words = PackedWords;
            var segments = SegmentDirectoryWord(words: words);
            var segmentCount = ((int)words[(segments + SegmentCountLane)]);
            var count = 0;

            for (var segment = 0; (segment < segmentCount); segment++) {
                var word = ((segments + ((DirectoryHeaderVectors + (BoundRecordVectors * segment)) * WordsPerVector)) + WordsPerVector);

                if ((words[word] & SegmentRigidPlanFlag) != 0u) {
                    count++;
                }
            }

            return count;
        }
    }

    /// <summary>Reads whether one segment-directory entry carries a rigid-leaf plan (<see cref="SegmentRigidPlanFlag"/>),
    /// which <c>mapCore</c> runs in place of its generic interpreter.</summary>
    /// <param name="segment">The zero-based directory entry, below <see cref="SkipSegmentCount"/>.</param>
    /// <returns><see langword="true"/> when the entry is planned.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The entry is absent.</exception>
    public bool SegmentIsRigid(int segment) => ((SegmentMetadata(segment: segment).Mode & SegmentRigidPlanFlag) != 0u);
    /// <summary>Reads the instruction range one segment-directory entry walks.</summary>
    /// <param name="segment">The zero-based directory entry, below <see cref="SkipSegmentCount"/>.</param>
    /// <returns>The entry's first instruction and the instruction after its last.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The entry is absent.</exception>
    public (int First, int End) SegmentInstructions(int segment) {
        var metadata = SegmentMetadata(segment: segment);

        return (metadata.First, metadata.End);
    }
    // The second vector of a directory entry: (mode with its plan flag, slot, first instruction, end instruction).
    private (uint Mode, int First, int End) SegmentMetadata(int segment) {
        var words = PackedWords;
        var segments = SegmentDirectoryWord(words: words);

        ArgumentOutOfRangeException.ThrowIfNegative(value: segment);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: segment, other: ((int)words[(segments + SegmentCountLane)]));
        var word = ((segments + ((DirectoryHeaderVectors + (BoundRecordVectors * segment)) * WordsPerVector)) + WordsPerVector);

        return (words[word], ((int)words[(word + 2)]), ((int)words[(word + 3)]));
    }

    /// <summary>Reads the packed skip sphere of one instruction. Only a <see cref="SdfOp.ShapeBlend"/> can carry one.</summary>
    /// <param name="instruction">The zero-based instruction index.</param>
    /// <returns>The sphere, with <see cref="BoundModeNone"/> when the shape always evaluates.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The index is absent.</exception>
    public SdfSkipSphere ShapeSkipSphere(int instruction) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: instruction);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: instruction, other: InstructionRows.Length);
        var words = PackedWords;

        return ReadSkipSphere(words: words, word: (BoundsWord(words: words) + ((BoundRecordVectors * instruction) * WordsPerVector)), modeMask: uint.MaxValue);
    }
    /// <summary>Reads the packed skip sphere of one segment-directory entry.</summary>
    /// <param name="segment">The zero-based directory entry, below <see cref="SkipSegmentCount"/>.</param>
    /// <returns>The sphere, with <see cref="BoundModeNone"/> when the segment always evaluates.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The entry is absent.</exception>
    public SdfSkipSphere SegmentSkipSphere(int segment) {
        var words = PackedWords;
        var segments = SegmentDirectoryWord(words: words);

        ArgumentOutOfRangeException.ThrowIfNegative(value: segment);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: segment, other: ((int)words[(segments + SegmentCountLane)]));

        return ReadSkipSphere(words: words, word: (segments + ((DirectoryHeaderVectors + (BoundRecordVectors * segment)) * WordsPerVector)), modeMask: SegmentBoundModeMask);
    }
    /// <summary>Reads an instance's live packed cost without re-emitting it or attributing shared tables to it.</summary>
    /// <param name="index">The zero-based instance ordinal.</param>
    /// <returns>The instance's exclusive word count and culling facts.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The ordinal is absent.</exception>
    public SdfInstanceCost InspectInstance(int index) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: index, other: m_instances.Length);
        var instance = m_instances[index];
        var instructionCount = (instance.End - instance.First);
        var words = PackedWords;
        var segments = SegmentDirectoryWord(words: words);
        var instances = (segments + ((DirectoryHeaderVectors + (BoundRecordVectors * ((int)words[(segments + SegmentCountLane)]))) * WordsPerVector));
        var entry = (instances + (((DirectoryHeaderVectors + (BoundRecordVectors * index)) + 1) * WordsPerVector));
        var firstSegment = ((int)words[(entry + 2)]);
        var endSegment = ((int)words[(entry + 3)]);
        var rigid = (((int)words[(segments + SegmentRigidPlanLane)]) * WordsPerVector);
        var vectors = (((((1 + InstructionDataVectors) + BoundRecordVectors) * instructionCount) + BoundRecordVectors)
            + ((BoundRecordVectors + 1) * (endSegment - firstSegment)));

        for (var segment = firstSegment; (segment < endSegment); segment++) {
            vectors += (3 * ((int)words[((rigid + (segment * WordsPerVector)) + 1)]));
        }
        foreach (var profile in m_convexPolygonProfiles) {
            if (Owns(instruction: profile.InstructionIndex)) { vectors += profile.Vertices.Length.CeilingDivide(divisor: 2); }
        }
        foreach (var curve in m_sweepCurves) {
            if (Owns(instruction: curve.InstructionIndex)) { vectors += SweepCurveVectorsPerEntry; }
        }
        foreach (var path in m_paths) {
            if (Owns(instruction: path.InstructionIndex)) { vectors += (path.Edges.Count * 2); }
        }
        var part = (((int)words[(instances + InstancePartProgramsLane)]) * WordsPerVector);

        if (part != 0) {
            var bindings = ((int)(words[((part + ((1 + index) * WordsPerVector)) + 2)] & PartLeafCountMask));

            vectors += (1 + bindings);
        }
        var shapes = 0;

        for (var instruction = instance.First; (instruction < instance.End); instruction++) {
            if (InstructionRows[instruction].Op == SdfOp.ShapeBlend) { shapes++; }
        }
        var clamps = 0;

        var rescale = FieldScopeExtent(instance.First, instance.End).Rescale;

        foreach (var clamp in FieldScopeClamps) {
            if (clamp.InstanceIndex == index) {
                clamps++;
            }
        }
        return new SdfInstanceCost(OwnedWords: checked((vectors * WordsPerVector)), Shapes: shapes, ScopeClamps: clamps,
            BoundRadius: m_instanceRadii[index],
            Halo: (SmoothHalo(index: index) + MaxScopedFieldReach(first: instance.First, end: instance.End)),
            Unmaskable: (m_instanceRadii[index] == UnmaskableBoundRadius),
            FieldRescale: rescale);

        bool Owns(int instruction) => ((instruction >= instance.First) && (instruction < instance.End));
    }

    /// <summary>Returns the bound radius an instance packs, the one the walk skips it by: its live radius with its blend
    /// halo and scoped reach, <see cref="UnmaskableBoundRadius"/> for an instance no finite sphere bounds, or a negative
    /// radius for a parked instance, which contributes nothing.</summary>
    /// <param name="index">The instance's index.</param>
    /// <returns>The radius, in the units of the instance's bound centre.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> names no instance.</exception>
    public float BoundRadiusOf(int index) => m_instanceRadii[index];

    // The first word of the per-instruction bound table, which follows the instruction data, then of the segment
    // directory that follows it: as the field interpreter finds them (sdfLoadProgramLayout).
    private int BoundsWord(ReadOnlySpan<uint> words) => (BoundsVectorOf(dataOffset: ((int)words[ProgramDataOffsetLane]), instructions: InstructionRows.Length) * WordsPerVector);
    private int SegmentDirectoryWord(ReadOnlySpan<uint> words) => (BoundsWord(words: words) + ((BoundRecordVectors * InstructionRows.Length) * WordsPerVector));
    private static SdfSkipSphere ReadSkipSphere(ReadOnlySpan<uint> words, int word, uint modeMask) => new(
        Mode: words[(word + WordsPerVector)] & modeMask,
        Slot: ((int)words[((word + WordsPerVector) + 1)]),
        Center: new Vector3(
            x: BitConverter.UInt32BitsToSingle(value: words[word]),
            y: BitConverter.UInt32BitsToSingle(value: words[(word + 1)]),
            z: BitConverter.UInt32BitsToSingle(value: words[(word + 2)])
        ),
        Radius: BitConverter.UInt32BitsToSingle(value: words[(word + 3)])
    );
}
