using Puck.Abstractions.Gpu;
using Puck.SignedDistance.Illumination;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

// A ring slot's posed vertices stand while every input the pose kernel reads, and the buffer it writes, stand as they were
// when the slot was last posed; anything that moved, and a slot never posed, dispatches again.
public sealed class SdfPoseStandingLawTests {
    private static SdfPoseStanding Of(IGpuBuffer store, IGpuBuffer posed) => new(
        Draws: 4,
        Placement: 7,
        Pipeline: 11,
        Posed: posed,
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
        using var posed = gpu.Services.BufferFactory.CreateDeviceLocal(sizeBytes: 16, usage: GpuBufferUsage.Storage, name: default);
        var stood = Of(store: store, posed: posed);

        (stood with { Transforms = 10, Sampled = 4 }).NoteMoves(posed: stood);
        default(SdfPoseStanding).NoteMoves(posed: default);

        var moved = SdfCadenceMoves.Describe();

        Assert.Contains(expectedSubstring: "pose.slots", actualString: moved);
        Assert.Contains(expectedSubstring: "pose.displacements", actualString: moved);
        Assert.Contains(expectedSubstring: "pose.first", actualString: moved);
    }

    [Fact]
    public void ASlotStandsOnlyForTheInputsItWasLastPosedFrom() {
        var gpu = new FakeGpuDevice(holdFences: false);
        using var store = gpu.Services.BufferFactory.CreateDeviceLocal(sizeBytes: 16, usage: GpuBufferUsage.Storage, name: default);
        using var posed = gpu.Services.BufferFactory.CreateDeviceLocal(sizeBytes: 16, usage: GpuBufferUsage.Storage, name: default);
        using var replaced = gpu.Services.BufferFactory.CreateDeviceLocal(sizeBytes: 16, usage: GpuBufferUsage.Storage, name: default);
        var posedFrom = Of(store: store, posed: posed);

        Assert.True(condition: Of(store: store, posed: posed).Stands(posed: posedFrom), userMessage: "the same inputs stand");
        Assert.False(condition: Of(store: store, posed: posed).Stands(posed: default), userMessage: "a slot never posed does not");
        Assert.False(condition: default(SdfPoseStanding).Stands(posed: default), userMessage: "a stamp naming no posed buffer never stands");
        Assert.False(condition: (posedFrom with { Transforms = 10 }).Stands(posed: posedFrom), userMessage: "a transform moved");
        Assert.False(condition: (posedFrom with { Records = 3UL }).Stands(posed: posedFrom), userMessage: "a draw record moved");
        Assert.False(condition: (posedFrom with { Table = 6 }).Stands(posed: posedFrom), userMessage: "the pose table moved");
        Assert.False(condition: (posedFrom with { Sampled = 4 }).Stands(posed: posedFrom), userMessage: "a sampled value moved");
        Assert.False(condition: (posedFrom with { Program = 2 }).Stands(posed: posedFrom), userMessage: "the program moved");
        Assert.False(condition: (posedFrom with { Placement = 8 }).Stands(posed: posedFrom), userMessage: "a mesh moved in the store");
        Assert.False(condition: (posedFrom with { Pipeline = 12 }).Stands(posed: posedFrom), userMessage: "the kernel was reloaded");
        Assert.False(condition: (posedFrom with { Sets = 3 }).Stands(posed: posedFrom), userMessage: "a pose set was added");
        Assert.False(condition: (posedFrom with { Posed = replaced }).Stands(posed: posedFrom), userMessage: "the posed buffer was replaced");
        Assert.False(condition: (posedFrom with { Store = replaced }).Stands(posed: posedFrom), userMessage: "the store's buffer was replaced");
    }
}
