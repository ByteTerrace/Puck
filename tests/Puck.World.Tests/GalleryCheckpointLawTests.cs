using Puck.World.Addons;
using Puck.World.Server;
using Xunit;

namespace Puck.World.Tests;

[Collection(typeof(GalleryCollection))]
public sealed class GalleryCheckpointLawTests(GalleryDefinition gallery, ITestOutputHelper output) {
    [Fact]
    public void GalleryRootRestoresTheSameAuthoritativeHash() {
        using var fixture = gallery.Boot();
        var server = fixture.Server;
        using var runtime = WorldAddonRuntime.Create(server.Definition, server);
        fixture.Step();
        var tick = server.CompletedTick;
        var hash = WorldStateHashComposition.HashAuthoritative(server, tick);
        Assert.True(server.TryCaptureCheckpoint(WorldAuthorityHostRowCheckpoint.Empty, out var checkpoint, out var reason), reason);
        var bytes = WorldAuthorityCheckpointCodec.Encode(checkpoint!);
        Assert.True(WorldAuthorityCheckpointCodec.TryDecode(bytes, out var restored, out reason), reason);
        fixture.Step();
        server.RestoreCheckpoint(restored!);
        Assert.Equal(tick, server.CompletedTick);
        Assert.Equal(hash, WorldStateHashComposition.HashAuthoritative(server, tick));
        output.WriteLine($"Gallery checkpoint {bytes.Length:N0} bytes, tick {tick}, hash {hash:x16}");
    }
}
