using System.Numerics;
using System.Reflection;
using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed class SdfProbeStagingLawTests : SdfMeshIrradianceTestBase {
    [Fact]
    public void RelightsOwnIndependentNativeStagesUntilTheLastBatchReturns() {
        const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        var volume = Volume();
        var answers = typeof(SdfMeshIrradiance).GetProperty("GpuAnswer", Private)!.GetValue(volume)!;
        var begin = answers.GetType().GetMethod("BeginStage", Private)!;
        var owner = Assert.IsType<MemoryAccount.Owner>(answers.GetType().GetField("m_owner", Private)!.GetValue(answers));
        Assert.Same(expected: Account, actual: owner.Account);
        OwnedBuffer<uint> Input(int index, int count) {
            var stage = begin.Invoke(answers, [index, count, true])!;
            return Assert.IsType<OwnedBuffer<uint>>(stage.GetType().GetField("Input", Private)!.GetValue(stage));
        }

        var first = Input(0, 8192);
        first.GetSpan().Fill(uint.MaxValue);
        var second = Input(1, 8192);
        Assert.False(second.GetSpan().ContainsAnyExcept(0u));
        Assert.False(first.GetSpan().ContainsAnyExcept(uint.MaxValue));
        Assert.True(owner.Bytes >= 2L * first.Length * sizeof(uint));
        Assert.Same(first, Input(0, 17));
        Assert.Equal(17 * SdfMeshProbeRelight.InputWords, first.Length);
        Assert.False(first.GetSpan().ContainsAnyExcept(0u));
        var prior = owner.Bytes;
        var place = answers.GetType().GetMethod("BeginPlacement", Private)!;
        var (origins, parameters, slots) = Assert.IsType<(Memory<Vector4>, Memory<Vector4>, Memory<uint>)>(
            place.Invoke(answers, [8192]));
        Assert.Equal(8192, origins.Length);
        Assert.Equal(8192, parameters.Length);
        Assert.Equal(8192, slots.Length);
        Assert.False(origins.Span.Overlaps(parameters.Span));
        Assert.True(owner.Bytes >= prior + 8192L * (8 * sizeof(float) + sizeof(uint)));
        answers.GetType().GetMethod("Free", Private)!.Invoke(answers, null);
        Assert.Equal(0, first.Capacity);
        Assert.Equal(0, second.Capacity);
        Assert.Equal(0L, owner.Bytes);
        Assert.Same(first, Input(0, 1));
        Assert.True(owner.Bytes > 0);
    }
}
