using Puck.Commands;
using Puck.World.Client;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

public sealed class ReloadReconnectGraceLawTests {
    private static WorldDefinition World(int rate = 240) {
        var original = Fixtures.BuildDocument();
        return original with {
            Simulation = new WorldSimulationDefaults(RateHz: rate),
            PopulationRaw = original.Population with {
                CapacityRaw = WorldBodiesLimits.LocalSeatCount + 2,
                NetworkPlayers = 2,
                ReconnectGraceSeconds = 3,
            },
        };
    }

    private static void Reload(WorldServer server, WorldDefinition target) {
        var delta = WorldReloadDelta.Between(server.SourceRevision.Definition, target);
        var hash = WorldDefinitionFileSource.ComputeContentHash(WorldDefinitionSerialization.Serialize(target));
        var request = new WorldRebuildRequest(WorldRebuildKind.Reload, null,
            new WorldRebuildOrigin.File("grace.world.json"), false, hash, delta);
        Assert.True(WorldSubmissionCodec.TryEncodeRebuild(request, out var bytes, out var failure), failure.ToString());
        Assert.True(WorldSubmissionCodec.TryDecodeRebuild(bytes, out var decoded, out failure), failure.ToString());
        new LoopbackTransport(server).SubmitRebuild(decoded!, Principal.Console);
    }

    private static int Park(WorldPopulation population, ulong tick) {
        Assert.True(population.TryAdmitRemotePeer(source: IntentSource.Idle, grantTemplates: [], identityDomain: string.Empty,
            identitySubject: string.Empty, admitted: out var admitted, refusal: out var refusal), refusal);
        population.ApplyPeerDisconnected(admitted, tick);
        return admitted.BodyIndex;
    }

    [Fact]
    public void AReplicaGetsTheGraceScalarAndAProjectionMatchesAFreshComposition() {
        using var instance = Fixtures.FreshServer(World() with { Metadata = new WorldMetadataSection(Title: "Game", Tags: ["private-tag"]) });
        var document = instance.Server.Definition;
        WorldRecipientView Recipient() => new(() => document, () => instance.Server.Arena, null,
            WorldDisclosureTier.Presentation, () => true, new WorldDisclosureImages(), "boot", () => instance.Server.DeliveryTime);
        var view = Recipient();
        var cursor = new WorldDeliveryCursor();
        var feed = new WorldProjectionFeed(recipient: null);
        _ = feed.Compose(view, cursor);
        var before = document;
        document = before with { PopulationRaw = before.Population with { ReconnectGraceSeconds = 17f } };
        var rows = WorldPresentationRows.Between(before, document);
        Assert.Equal(1, rows.Count);
        Assert.True(WorldPresentationRows.TryDeserialize(rows.Payload.Span, out var received));
        Assert.True(received.TryApply(before, out var applied));
        Assert.Equal(17f, applied.Population.ReconnectGraceSeconds);
        Assert.Equal(before.Population with { ReconnectGraceSeconds = 17f }, applied.Population);
        Assert.Same(before.StateRaw, applied.StateRaw);
        var delivery = feed.ComposeAppearance(view, cursor, rows);
        Assert.Equal(WorldProjectionDeliveryKind.Delta, delivery.Kind);
        var clean = new WorldProjectionFeed(recipient: null).Compose(Recipient(), new WorldDeliveryCursor());
        Assert.Null(feed.Verify(Recipient()));
        var expected = clean.Projection!.Population.ReconnectGraceSeconds;
        Assert.Equal(17f, expected);
        using var patch = System.Text.Json.JsonDocument.Parse(delivery.Payload);
        Assert.Equal(expected, patch.RootElement.GetProperty("population").GetProperty("reconnectGraceSeconds").GetSingle());
        Assert.DoesNotContain("private-tag", System.Text.Encoding.UTF8.GetString(clean.Payload));
        Assert.DoesNotContain("private-tag", System.Text.Encoding.UTF8.GetString(delivery.Payload));

        var invalid = new WorldPresentationRows([], [], false, false) { ReconnectGraceSeconds = 601f };
        Assert.False(invalid.TryApply(before, out _));
        Assert.False(WorldPresentationRows.TryDeserialize(invalid.Payload.Span, out _));
    }

    [Theory]
    [InlineData(240, 5f)]
    [InlineData(240, 0f)]
    [InlineData(0, 5f)]
    public void AGraceEditOnlyRetimesFutureParks(int rate, float grace) {
        var world = World(rate);
        using var fixture = Fixtures.FreshServer(world);
        var server = fixture.Server;
        var mirror = new WorldSessionMirror(placeholder: WorldProjection.Undisclosed);
        using var attached = server.AttachSink(mirror);
        fixture.Step();
        var first = Park(server.Population, 100);
        var earlier = server.Population.ParkedRemainingTicks(first, 100);
        var target = world with { PopulationRaw = world.Population with { ReconnectGraceSeconds = grace } };
        var work = new WorldBootWork();
        var echoes = new List<WorldEditEcho>();
        server.EchoTap += echoes.Add;
        using (WorldBootWork.Attribute(work)) {
            Reload(server, target);
            fixture.Step();
        }
        var verdict = Assert.Single(echoes, echo => echo.Kind == WorldEditEchoKind.Rebuild);
        Assert.False(verdict.Rejected, verdict.Message);
        Assert.Contains("reconnect grace updated", verdict.Message);
        Assert.Equal(1, work.Read(WorldBootWork.Validations));
        Assert.Equal(1, work.Read(WorldBootWork.PresentationRowsDelivered));
        Assert.Equal(0, work.Read(WorldBootWork.RuleCompilations));
        Assert.Equal(grace, server.Definition.Population.ReconnectGraceSeconds);
        Assert.Equal(grace, mirror.Document.Definition.Population.ReconnectGraceSeconds);
        Assert.Equal(earlier, server.Population.ParkedRemainingTicks(first, 100));
        var second = Park(server.Population, 100);
        Assert.Equal(grace > 0, server.Population.IsParked(second));
        if (grace > 0) {
            Assert.Equal(rate == 0 ? null : (long?)(rate * grace), server.Population.ParkedRemainingTicks(second, 100));
        }
    }

    [Theory]
    [InlineData(-1f, false)]
    [InlineData(601f, false)]
    [InlineData(5f, true)]
    public void InvalidGraceOrAnotherPopulationChangeStillRunsItsChecks(float grace, bool changeCapacity) {
        var world = World();
        using var fixture = Fixtures.FreshServer(world);
        var server = fixture.Server;
        var echoes = new List<WorldEditEcho>();
        server.EchoTap += echoes.Add;
        var previous = server.SourceRevision;
        var target = world with {
            PopulationRaw = world.Population with {
                ReconnectGraceSeconds = grace,
                CapacityRaw = changeCapacity ? 1 : world.Population.CapacityRaw,
            },
        };
        Assert.False(WorldDefinitionValidator.TryValidateLocally(target, out var reason));
        Reload(server, target);
        fixture.Step();
        var refusal = Assert.Single(echoes, echo => echo.Kind == WorldEditEchoKind.Rebuild);
        Assert.True(refusal.Rejected, refusal.Message);
        Assert.Contains(reason, refusal.Message);
        Assert.Same(previous.Definition, server.SourceRevision.Definition);
        var parked = Park(server.Population, 100);
        Assert.Equal(720L, server.Population.ParkedRemainingTicks(parked, 100));
    }

    [Fact]
    public void UndoAndRedoInstallTheGraceForTheNextDisconnect() {
        var world = World();
        using var fixture = Fixtures.FreshServer(world);
        var server = fixture.Server;
        Reload(server, world with { PopulationRaw = world.Population with { ReconnectGraceSeconds = 8 } });
        fixture.Step();
        Assert.Equal(8f, server.Definition.Population.ReconnectGraceSeconds);
        server.EnqueueUndo(count: 1, principal: Principal.Console);
        fixture.Step();
        Assert.Equal(3f, server.Definition.Population.ReconnectGraceSeconds);
        var first = Park(server.Population, 100);
        Assert.Equal(720L, server.Population.ParkedRemainingTicks(first, 100));
        server.EnqueueUndo(count: 1, principal: Principal.Console, redo: true);
        fixture.Step();
        Assert.Equal(8f, server.Definition.Population.ReconnectGraceSeconds);
        var second = Park(server.Population, 100);
        Assert.Equal(1920L, server.Population.ParkedRemainingTicks(second, 100));
    }
}
