using System.Numerics;
using System.Runtime.CompilerServices;
using Puck.Abstractions.Presentation;
using Puck.SignedDistance;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfWorldTablesWorkLawTests {
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ReadSkyEnvironment")]
    private static extern void CompleteSky(SdfWorldTables tables, ReadOnlySpan<byte> bytes, DeliveryLabel label, long sequence);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ReadScreenMeans")]
    private static extern void CompleteOpening(SdfWorldTables tables, ReadOnlySpan<byte> bytes, DeliveryLabel label, ReadOnlySpan<Vector4> windows);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "m_screenMeansLabel")]
    private static extern ref DeliveryLabel OpeningLabel(SdfWorldTables tables);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADelayedLightingCopyCannotReplaceCurrentLightAfterNarrowingOrRevocation(bool revoke) {
        using var rig = new Rig();
        var source = new DeliverySpanSource();
        var old = DeliveryLabel.Of(source.Span);
        // The older copy has left the queue, but its fence hasn't been polled.
        if (revoke) { source.Close(); }
        else { _ = source.Advance(); }
        var current = revoke ? DeliveryLabel.ForSource(DeliveryPublicSource.Host) : DeliveryLabel.Of(source.Span);
        var map = new byte[SdfSkyEnvironment.Texels * SdfSkyEnvironment.TexelBytes];
        var means = new byte[16];
        CompleteSky(rig.Engine, map, current, 1);
        CompleteOpening(rig.Engine, means, current, [new Vector4(0f, 0f, 1f, 1f)]);
        Assert.Equal(current, rig.Engine.SkyReading(out _)!.Label);
        Assert.Equal(current, OpeningLabel(rig.Engine));

        // Even a newer sequence does not confer permission to install.
        CompleteSky(rig.Engine, map, old, 2);
        CompleteOpening(rig.Engine, means, old, [new Vector4(0.5f, 0f, 1f, 1f)]);
        Assert.Equal(current, rig.Engine.SkyReading(out _)!.Label);
        Assert.Equal(current, OpeningLabel(rig.Engine));
    }
}
