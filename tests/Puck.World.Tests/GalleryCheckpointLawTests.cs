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
        using var runtime = WorldAddonRuntime.Create(definition: server.Definition, server: server);

        fixture.Step();
        var tick = server.CompletedTick;
        var hash = WorldStateHashComposition.HashAuthoritative(server: server, tick: tick);

        Assert.True(condition: server.TryCaptureCheckpoint(hostRow: WorldAuthorityHostRowCheckpoint.Empty, checkpoint: out var checkpoint, reason: out var reason), userMessage: reason);
        var bytes = WorldAuthorityCheckpointCodec.Encode(checkpoint: checkpoint!);

        Assert.True(condition: WorldAuthorityCheckpointCodec.TryDecode(bytes, out var restored, out reason), userMessage: reason);
        fixture.Step();
        server.RestoreCheckpoint(checkpoint: restored!);
        Assert.Equal(expected: tick, actual: server.CompletedTick);
        Assert.Equal(expected: hash, actual: WorldStateHashComposition.HashAuthoritative(server: server, tick: tick));
        output.WriteLine(message: $"Gallery checkpoint {bytes.Length:N0} bytes, tick {tick}, hash {hash:x16}");
    }
}
