using Puck.Abstractions.Gpu;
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
        Assert.False(condition: (posedFrom with { Records = 3 }).Stands(posed: posedFrom), userMessage: "a draw record moved");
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
