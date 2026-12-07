using System.Numerics;
using System.Runtime.InteropServices;

namespace Puck.SignedDistance.Tests;

/// <summary>Assembles a program from packed tables as <see cref="SdfProgramBuilder.Build"/> does: the palette and screen
/// surfaces become an <see cref="SdfAppearance"/>, which <see cref="SdfProgram.Of"/> joins to the field.</summary>
internal static class TestPrograms {
    /// <summary>Returns the program of the tables.</summary>
    /// <param name="instructions">The instructions.</param>
    /// <param name="materials">The palette.</param>
    /// <param name="instances">The instances, or none.</param>
    /// <param name="screenSurfaces">The screen surfaces, or none.</param>
    /// <param name="convexPolygonProfiles">The convex polygons' vertex lists, or none.</param>
    /// <param name="sweepCurves">The sweeps' curves, or none.</param>
    /// <param name="paths">The paths' edge tables, or none.</param>
    /// <param name="reservedPathWords">The words reserved for future path tables.</param>
    /// <param name="sampledBindings">The sampled instructions' fields, or none.</param>
    /// <returns>The program.</returns>
    public static SdfProgram Of(IReadOnlyList<SdfInstruction> instructions, IReadOnlyList<SdfMaterial> materials, IReadOnlyList<SdfInstanceRange>? instances = null, IReadOnlyList<SdfScreenSurface>? screenSurfaces = null, IReadOnlyList<(int InstructionIndex, Vector2[] Vertices)>? convexPolygonProfiles = null, IReadOnlyList<SdfSweepCurve>? sweepCurves = null, IReadOnlyList<SdfCompiledPath>? paths = null, int reservedPathWords = 0, IReadOnlyList<SdfSampledBinding>? sampledBindings = null) =>
        SdfProgram.Of(field: SdfFieldGraph.Admit(
            appearance: new SdfAppearance(materials: materials, screenSurfaces: screenSurfaces),
            emission: new SdfFieldEmission(Instructions: instructions) {
                ConvexPolygonProfiles = (convexPolygonProfiles ?? []),
                Instances = (instances ?? []),
                Paths = (paths ?? []),
                ReservedPathWords = reservedPathWords,
                SampledBindings = (sampledBindings ?? []),
                SweepCurves = (sweepCurves ?? []),
            }
        ));

    /// <summary>Rewrites a program's instructions through <see cref="SdfFieldGraph.Admit"/>, remapping its side tables
    /// and sampled bindings onto the rewritten indices.</summary>
    public static SdfProgram Rewrite(SdfProgram program, Func<int, SdfInstruction, IEnumerable<SdfInstruction>> rewrite) {
        var instructions = new List<SdfInstruction>(capacity: program.Instructions.Count);
        var polygons = new List<(int InstructionIndex, Vector2[] Vertices)>();
        var sweeps = new List<SdfSweepCurve>();
        var paths = new List<SdfCompiledPath>();
        var samples = new List<SdfSampledBinding>();

        for (var index = 0; (index < program.Instructions.Count); index++) {
            var source = program.Instructions[index];

            instructions.AddRange(collection: rewrite(arg1: index, arg2: source));

            var at = (instructions.Count - 1);

            if ((source.Op != SdfOp.ShapeBlend) || (at < 0)) { continue; }
            switch ((SdfShapeType)source.Shape) {
                case SdfShapeType.ConvexPolygon: {
                        var values = program.SideTableValues(instructionIndex: index);

                        if (!values.IsEmpty) {
                            polygons.Add(item: (at, MemoryMarshal.Cast<float, Vector2>(span: values).ToArray()));
                        }
                        break;
                    }
                case SdfShapeType.Sweep: {
                        var values = program.SideTableValues(instructionIndex: index);

                        if (values.Length == 12) {
                            sweeps.Add(item: new SdfSweepCurve(
                                A: new Vector3(x: values[0], y: values[1], z: values[2]),
                                B: new Vector3(x: values[3], y: values[4], z: values[5]),
                                Bulge: values[11],
                                C: new Vector3(x: values[6], y: values[7], z: values[8]),
                                InstructionIndex: at,
                                RadiusEnd: values[10],
                                RadiusStart: values[9]
                            ));
                        }
                        break;
                    }
                case SdfShapeType.Path: {
                        var values = program.SideTableValues(instructionIndex: index);

                        if (!values.IsEmpty) {
                            paths.Add(item: new SdfCompiledPath(InstructionIndex: at, Edges: MemoryMarshal.Cast<float, SdfPathEdge>(span: values).ToArray()));
                        }
                        break;
                    }
                case SdfShapeType.SampledRegion: {
                        var handle = ((int)BitConverter.SingleToUInt32Bits(value: source.Data1.Z));

                        if (((uint)handle) < ((uint)program.SampledFields.Count)) {
                            samples.Add(item: new SdfSampledBinding(Field: program.SampledFields[handle], InstructionIndex: at));
                        }
                        break;
                    }
            }
        }

        return SdfProgram.Of(field: SdfFieldGraph.Admit(
            appearance: program.Appearance,
            emission: new SdfFieldEmission(Instructions: instructions) {
                ConvexPolygonProfiles = polygons,
                GlyphAtlas = program.GlyphAtlas,
                GlyphStroke = program.GlyphStroke,
                Paths = paths,
                SampledBindings = samples,
                SweepCurves = sweeps,
            }
        ));
    }
}
