using System.Runtime.InteropServices;

namespace Puck.SignedDistance;

/// <summary>The buffer capacity a program needs, measured from a builder's emission without packing it
/// (<see cref="SdfProgramBuilder.MeasureCapacity"/>).</summary>
/// <param name="Words">The packed words to reserve: at least the <see cref="SdfProgram.PartCompilationWordCapacity"/>
/// of the program <see cref="SdfProgramBuilder.Build"/> would return from the same emission.</param>
/// <param name="Instances">The instances that program declares.</param>
public readonly record struct SdfProgramCapacity(int Words, int Instances);

public sealed partial class SdfProgramBuilder {
    /// <summary>Measures the capacity the program this builder holds would need, without building it. The segment count
    /// and every table the emission states (materials, instances, polygon profiles, sweep curves, paths, reserved path
    /// words) are exact; the counts only analysis decides are bounded above: world segments by the segments, and the
    /// field heap (rigid leaves, side tables, part leaves and bindings) by the bound a segment states for its instructions
    /// (<c>SdfProgram.HeapVectorBoundOf</c>). The words are therefore never below the built
    /// program's <see cref="SdfProgram.PartCompilationWordCapacity"/>, through the one layout
    /// (<c>SdfProgram.Layout</c>) the program packs by. A capacity probe measures with it, so it allocates no packed
    /// stream and runs none of the build's analysis.</summary>
    /// <returns>The capacity.</returns>
    public SdfProgramCapacity MeasureCapacity() {
        var instructions = m_instructions.Count;
        // SegmentRanges' rule: a segment starts at the first instruction, at each ResetPoint, and at every instance's
        // first and end instruction.
        var boundaries = new bool[(instructions + 1)];

        foreach (var instance in m_instances) {
            boundaries[instance.First] = true;
            boundaries[instance.End] = true;
        }

        var segments = 0;

        for (var index = 0; (index < instructions); index++) {
            if ((index == 0) || (m_instructions[index].Op == SdfOp.ResetPoint) || boundaries[index]) {
                segments++;
            }
        }

        var layout = SdfProgram.Layout.Ceiling(
            heapVectors: SdfProgram.HeapVectorBoundOf(
                curves: CollectionsMarshal.AsSpan(list: m_sweepCurves),
                instructions: CollectionsMarshal.AsSpan(list: m_instructions),
                paths: CollectionsMarshal.AsSpan(list: m_paths),
                polygons: CollectionsMarshal.AsSpan(list: m_convexPolygonProfiles)
            ),
            instances: m_instances.Count,
            instructions: instructions,
            segments: segments
        );

        return new SdfProgramCapacity(
            Instances: m_instances.Count,
            Words: layout.CapacityWords(appearanceVectors: SdfAppearance.VectorsOf(materials: m_materials), reservedPathWords: m_reservedPathWords)
        );
    }
}
