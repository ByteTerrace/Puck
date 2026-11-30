using Puck.Abstractions.Gpu;
using Puck.SignedDistance.Illumination;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

// The posed vertices stand while every input the pose kernel reads stands as it was when a buffer was last posed;
// anything that moved dispatches again.
public sealed class SdfPoseStandingLawTests {
    private static SdfPoseStanding Of(IGpuBuffer store) => new(
        Draws: 4,
        Placement: 7,
        Pipeline: 11,
        Program: 1,
        Records: 2,
        Sampled: 3,
        Sets: 2,
        Store: store,
        Table: 5,
        Transforms: 9
    );

    // A posed vertex's normal is one 16-bit signed octahedral word, the code the mesh's own vertex normals carry
    // (SdfMeshVertexGrid.NormalCode), so the pose kernel's word and a mesh's agree and the error below is the same one a
    // normal already met once.
    [Fact]
    public void APosedNormalSurvivesItsCodeWithinSeventyMicroradians() {
        const int Points = 40000;
        var worst = 0d;

        for (var index = 0; (index < Points); index++) {
            // A Fibonacci lattice covers the sphere evenly; the poles, the axes and the octahedron's fold are added below.
            var z = (1d - ((2d * (index + 0.5d)) / Points));
            var radius = Math.Sqrt(d: (1d - (z * z)));
            var angle = (index * 2.399963229728653d);

            worst = Math.Max(val1: worst, val2: ErrorOf(direction: new Double3(X: (radius * Math.Cos(d: angle)), Y: (radius * Math.Sin(a: angle)), Z: z)));
        }
        foreach (var axis in new[] { new Double3(1, 0, 0), new Double3(-1, 0, 0), new Double3(0, 1, 0), new Double3(0, -1, 0), new Double3(0, 0, 1), new Double3(0, 0, -1) }) {
            worst = Math.Max(val1: worst, val2: ErrorOf(direction: axis));
        }

        Assert.True(condition: (worst < 7e-5), userMessage: $"worst angular error {worst:E3} rad");

        static double ErrorOf(Double3 direction) {
            var back = SdfOctahedral.UnpackSigned(bits: 16, word: SdfOctahedral.PackSigned(bits: 16, direction: direction));

            return Math.Acos(d: Math.Clamp(value: Double3.Dot(a: direction, b: back), min: -1d, max: 1d));
        }
    }

    [Fact]
    public void ADispatchNamesTheInputsThatMovedItAsTheCadenceLedgerDoes() {
        var gpu = new FakeGpuDevice(holdFences: false);
        using var store = gpu.Services.BufferFactory.CreateDeviceLocal(sizeBytes: 16, usage: GpuBufferUsage.Storage, name: default);
        var stood = Of(store: store);

        var moves = new SdfCadenceMoves();
        var other = new SdfCadenceMoves();

        (stood with { Transforms = 10, Sampled = 4 }).NoteMoves(held: stood, moves: moves);

        var moved = moves.Describe();

        Assert.Contains(expectedSubstring: "pose.slots", actualString: moved);
        Assert.Contains(expectedSubstring: "pose.displacements", actualString: moved);
        Assert.DoesNotContain(expectedSubstring: "pose.slots", actualString: other.Describe());
    }

    [Fact]
    public void ABufferHoldsThePosedVerticesOnlyForTheInputsItWasPosedFrom() {
        var gpu = new FakeGpuDevice(holdFences: false);
        using var store = gpu.Services.BufferFactory.CreateDeviceLocal(sizeBytes: 16, usage: GpuBufferUsage.Storage, name: default);
        using var replaced = gpu.Services.BufferFactory.CreateDeviceLocal(sizeBytes: 16, usage: GpuBufferUsage.Storage, name: default);
        var posedFrom = Of(store: store);

        Assert.Equal(expected: Of(store: store), actual: posedFrom);
        Assert.NotEqual(expected: posedFrom, actual: (posedFrom with { Transforms = 10 }));
        Assert.NotEqual(expected: posedFrom, actual: (posedFrom with { Records = 3UL }));
        Assert.NotEqual(expected: posedFrom, actual: (posedFrom with { Table = 6 }));
        Assert.NotEqual(expected: posedFrom, actual: (posedFrom with { Sampled = 4 }));
        Assert.NotEqual(expected: posedFrom, actual: (posedFrom with { Program = 2 }));
        Assert.NotEqual(expected: posedFrom, actual: (posedFrom with { Placement = 8 }));
        Assert.NotEqual(expected: posedFrom, actual: (posedFrom with { Pipeline = 12 }));
        Assert.NotEqual(expected: posedFrom, actual: (posedFrom with { Sets = 3 }));
        Assert.NotEqual(expected: posedFrom, actual: (posedFrom with { Landing = 1L }));
        Assert.NotEqual(expected: posedFrom, actual: (posedFrom with { Store = replaced }));
    }
}
