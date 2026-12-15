using Puck.Commands;
using Puck.World.Client;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

public sealed class ReloadDeltaLawTests {
    [Fact]
    public void OnePlacementChangeInALargeSectionKeepsItsOtherRowsAndReplays() {
        var placements = Enumerable.Range(0, 11000)
            .Select(i => new WorldPlacement($"place{i}", "sample", System.Numerics.Vector3.Zero, 0f, 1f)).ToArray();
        var previous = new WorldDefinition { PlacementRowsRaw = placements };
        var fresh = placements.Select(row => row with { }).ToArray();
        fresh[17] = fresh[17] with { YawDegrees = 90f };
        var next = previous with { PlacementRowsRaw = fresh };
        var delta = WorldReloadDelta.Between(previous, next);
        var bytes = Puck.Abstractions.Counting.AllocationWindow.Total(() => {
            var basis = previous with { };
            delta = WorldReloadDelta.Between(basis, next with { });
            Assert.True(delta.TryReconstruct(basis, out var reconstructed, out var reason), reason);
            Assert.Same(placements[18], reconstructed.Placements[18]);
            Assert.True(delta.TryMergeOver(basis, reconstructed, basis, out var merged, out var conflicts, out _, out reason), reason);
            Assert.Empty(conflicts);
            Assert.Equal(90f, merged.Placements[17].YawDegrees);
            Assert.Same(placements[18], merged.Placements[18]);
        });
        Assert.True(bytes <= 50 * 1024 * 1024, $"Editing one placement allocated {bytes} bytes.");
        Assert.True(WorldReloadDelta.TryApplyPatch(previous, delta.Patch, null, out var replayed, out var error), error);
        Assert.Equal(WorldDefinitionMembers.Of(next).Pin, WorldDefinitionMembers.Of(replayed!).Pin);
    }

    [Fact]
    public void OneShapeEditStreamsTheOtherCreationsAndReplaysOverAnIndependentEdit() {
        var reader = new System.Text.Json.Utf8JsonReader("""{"shapes":[{"type":"Box"}]}"""u8);
        var sample = Puck.World.Authoring.CreationDocumentJson.Read(ref reader)!;
        var shape = sample.Shapes![0];
        var shapes = Enumerable.Range(0, 120).Select(i => shape with { Id = i }).ToArray();
        var document = sample with { Shapes = shapes };
        var prototypes = Enumerable.Range(0, 160).Select(i => new WorldPrototype($"row{i}", document)).ToArray();
        var previous = new WorldDefinition(CreationsRaw: prototypes);
        var fresh = prototypes.Select(row => row with { Document = document with { } }).ToArray();
        fresh[3] = fresh[3] with { Document = document with { Shapes = [shape with { Rounding = 0.01f }, .. shapes.Skip(1)] } };
        var next = previous with { CreationsRaw = fresh };
        var live = previous with { CreationsRaw = [prototypes[0] with { LocalMaterials = true }, .. prototypes.Skip(1)] };
        var size = WorldDefinitionSerialization.SerializeCompact(previous).Length;
        Assert.True(size > 2 * 1024 * 1024);
        var warm = WorldReloadDelta.Between(previous, next);
        var delta = warm;
        var bytes = Puck.Abstractions.Counting.AllocationWindow.Total(() =>
            delta = WorldReloadDelta.Between(previous with { }, next with { }));
        Assert.True(bytes < 16 * 1024 * 1024, $"Editing a shape in {size} bytes allocated {bytes} bytes.");
        Assert.Equal(warm.Patch, delta.Patch);
        Assert.True(delta.TryReconstruct(previous, out var reconstructed, out var reason), reason);
        Assert.Same(previous.Creations[1], reconstructed.Creations[1]);
        Assert.True(delta.TryMergeOver(previous, reconstructed, live, out var candidate, out var conflicts, out var accepted, out reason), reason);
        Assert.Empty(conflicts);
        Assert.Same(live.Creations[0], candidate.Creations[0]);
        Assert.Equal(0.01f, candidate.Creations[3].Document.Shapes![0].Rounding);
        Assert.True(WorldReloadDelta.TryApplyPatch(live, accepted, null, out var replayed, out reason), reason);
        Assert.Equal(WorldDefinitionMembers.Of(candidate).Pin, WorldDefinitionMembers.Of(replayed!).Pin);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AReplicaInstallsOrRemovesMetadataWithoutRebuildingItsSimulation(bool remove) {
        var metadata = new WorldMetadataSection(Title: "Spring", Tags: ["first"]);
        var world = Fixtures.BuildGradientUpDocument(gradientUp: false) with { Metadata = remove ? metadata : null };
        var target = world with { Metadata = remove ? null : metadata };
        var rows = WorldPresentationRows.Between(world, target);
        Assert.Equal(1, rows.Count);
        Assert.True(WorldPresentationRows.TryDeserialize(rows.Payload.Span, out var received));
        Assert.True(received.TryApply(world, out var applied));
        Assert.Equal(target.Metadata?.Title, applied.Metadata?.Title);
        Assert.Same(world.StateRaw, applied.StateRaw);

        using var instance = Fixtures.FreshServer(world);
        var mirror = new WorldSessionMirror(placeholder: WorldProjection.Undisclosed);
        using var subscription = instance.Server.AttachSink(mirror);
        instance.Step();
        var delta = WorldReloadDelta.Between(instance.Server.SourceRevision.Definition, target);
        var hash = WorldDefinitionFileSource.ComputeContentHash(WorldDefinitionSerialization.Serialize(target));
        var request = new WorldRebuildRequest(WorldRebuildKind.Reload, null, new WorldRebuildOrigin.File("metadata.world.json"), false, hash, delta);
        var work = new WorldBootWork();
        using var count = WorldBootWork.Attribute(work);
        new LoopbackTransport(instance.Server).SubmitRebuild(request, Principal.Console);
        instance.Step();
        Assert.Equal(1L, work.Read(WorldBootWork.PresentationInstalls));
        Assert.Equal(1L, work.Read(WorldBootWork.PresentationRowsDelivered));
        Assert.Equal(target.Metadata?.Title, instance.Server.Definition.Metadata?.Title);
        Assert.Equal(target.Metadata?.Title, mirror.Document.Definition.Metadata?.Title);
        Assert.Equal(target.Metadata?.Tags, mirror.Document.Definition.Metadata?.Tags);
    }

    [Fact]
    public void AProjectionOnlyReceivesPublicMetadataWhenTheReplicaReplacesTheSection() {
        var world = Fixtures.BuildDocument();
        using var instance = Fixtures.FreshServer(world);
        var document = instance.Server.Definition;
        var view = new WorldRecipientView(() => document, () => instance.Server.Arena, null,
            WorldDisclosureTier.Presentation, () => true, new WorldDisclosureImages(), "boot", () => instance.Server.DeliveryTime);
        var cursor = new WorldDeliveryCursor();
        var feed = new WorldProjectionFeed(recipient: null);
        _ = feed.Compose(view, cursor);
        var before = document;
        document = document with { Metadata = new WorldMetadataSection(Title: "Hills", Tags: ["private-tag"]) };
        var rows = WorldPresentationRows.Between(before, document);
        var delivery = feed.ComposeAppearance(view, cursor, rows);
        var payload = System.Text.Encoding.UTF8.GetString(delivery.Payload);
        Assert.Contains("Hills", payload);
        Assert.DoesNotContain("private-tag", payload);
    }

    [Fact]
    public void APaletteDeltaCrossesTheWireAndMatchesWholeDocumentReloadState() {
        var world = Fixtures.BuildGradientUpDocument(gradientUp: false);
        var original = world.Creations[0];
        original = CreationFixtures.Prototype(original.Document with { Palette = CreationFixtures.Grey }, original.Id);
        world = world with { CreationsRaw = [original] };
        var recoloured = CreationFixtures.Prototype(original.Document with {
            Palette = [new("#6B8299", null, null, null)],
        }, original.Id);
        Assert.True(recoloured.DiffersInShadingAlone(original));
        var target = world with { CreationsRaw = [recoloured, .. world.Creations.Skip(1)] };
        var rows = WorldPresentationRows.Between(world, target);
        Assert.Single(rows.Creations);
        Assert.True(WorldPresentationRows.TryDeserialize(rows.Payload.Span, out var receivedRows));
        Assert.True(receivedRows!.TryApply(world, out var applied));
        Assert.Equal("#6B8299", applied!.Creations[0].Document.Palette![0].Color);
        using var deltaWorld = Fixtures.FreshServer(world);
        using var wholeWorld = Fixtures.FreshServer(world);
        var mirror = new WorldSessionMirror(placeholder: WorldProjection.Undisclosed);
        using var subscription = deltaWorld.Server.AttachSink(mirror);
        var work = new WorldBootWork();
        using var count = WorldBootWork.Attribute(work);
        deltaWorld.Step();
        wholeWorld.Step();
        var hash = WorldDefinitionFileSource.ComputeContentHash(WorldDefinitionSerialization.Serialize(target));
        var delta = WorldReloadDelta.Between(deltaWorld.Server.SourceRevision.Definition, target);
        var request = new WorldRebuildRequest(WorldRebuildKind.Reload, null, new WorldRebuildOrigin.File("palette.world.json"), false, hash, delta);
        Assert.True(WorldSubmissionCodec.TryEncodeRebuild(request, out var bytes, out var failure), failure.ToString());
        Assert.True(WorldSubmissionCodec.TryDecodeRebuild(bytes, out var decoded, out failure), failure.ToString());
        new LoopbackTransport(deltaWorld.Server).SubmitRebuild(decoded!, Principal.Console);
        // The old in-process rebuild is the oracle, independent of the delta reconstruction and its wire cap.
        wholeWorld.Server.EnqueueRebuild(request with { Definition = target, Delta = null }, Principal.Console);
        deltaWorld.Step();
        wholeWorld.Step();
        Assert.Equal("#6B8299", deltaWorld.Server.Definition.Creations[0].Document.Palette![0].Color);
        var actual = WorldStateHashComposition.HashAuthoritative(deltaWorld.Server, 2);
        var expected = WorldStateHashComposition.HashAuthoritative(wholeWorld.Server, 2);
        Assert.Equal(expected, actual);
        Assert.Equal("#6B8299", mirror.Document.Definition.Creations[0].Document.Palette![0].Color);
        Assert.Equal(1L, work.Read(WorldBootWork.PresentationRowsDelivered));
        // The mirror is in the process, which hands it the rows themselves: only a wire encoder counts bytes.
        Assert.Equal(0L, work.Read(WorldBootWork.PresentationBytesDelivered));
        Console.WriteLine($"reload-delta parity: whole={expected:x16} delta={actual:x16} payload={bytes.Length}");
    }

    // A null in a delta removes the member on merge, so a member that becomes an explicit null cannot be reached
    // member by member: the diff replaces the object that holds it. A creation a mutation upserted is installed with
    // members its source holds as null written out, and the reload back to that source is such a change.
    [Theory]
    [InlineData("""{"shapes":[{"name":"a","blend":"Union","smooth":0}]}""", """{"shapes":[{"name":"a","blend":null,"smooth":null}]}""")]
    [InlineData("""{"look":{"wrap":0.5}}""", """{"look":{"wrap":null}}""")]
    [InlineData("""{"look":{}}""", """{"look":{"wrap":null}}""")]
    public void ADeltaReachesATargetThatHoldsAMemberAsNull(string basisJson, string targetJson) {
        var basis = System.Text.Json.Nodes.JsonNode.Parse(basisJson)!.AsObject();
        var target = System.Text.Json.Nodes.JsonNode.Parse(targetJson)!.AsObject();
        var delta = WorldDocumentBasis.Diff(basis, target);

        Assert.True(WorldDocumentBasis.TryMerge(basis, delta, out var merged, out var reason), reason);
        Assert.Equal(target.ToJsonString(), merged!.ToJsonString());
    }

    // A journal replay of a value edit reads the edited row alone: every other row stays the document's instance, and the
    // patched document writes the same bytes as the revision the patch was cut to.
    [Fact]
    public void AReplayedValuePatchReadsOnlyTheRowItChanged() {
        static WorldStateRow Row(int index, string value) => new(
            Name: CellName.Parse(candidate: $"ink{index}"),
            Kind: CellKind.Text,
            Capacity: 4,
            Cells: [new StateCell(Key: CellName.Parse(candidate: "recorded"), Value: CellValue.Text(value: value))]
        );
        var rows = Enumerable.Range(start: 0, count: 40).Select(selector: index => Row(index: index, value: "#000000")).ToArray();
        var previous = Fixtures.BuildDocument().WithWorldState(rows: rows);
        var next = previous.WithWorldState(rows: [.. rows.Select(selector: (row, index) => (index == 7) ? Row(index: 7, value: "#112233") : row)]);
        var delta = WorldReloadDelta.Between(previous, next);
        var work = new WorldBootWork();

        using (WorldBootWork.Attribute(work: work)) {
            Assert.True(WorldReloadDelta.TryApplyPatch(previous, delta.Patch, next.DocumentDirectory, out var patched, out var reason), reason);
            Assert.Equal(1L, work.Read(WorldBootWork.PatchRowsRead));
            Assert.Equal(WorldDefinitionSerialization.Serialize(next), WorldDefinitionSerialization.Serialize(patched!));
            for (var index = 0; (index < rows.Length); index++) {
                Assert.Equal(expected: (index != 7), actual: ReferenceEquals(previous.StateRaw!.World![index], patched!.StateRaw!.World![index]));
            }
        }
    }

    // A reload whose source changes a state row the session also edited merges into the owned list the section holds (an
    // immutable array the model enumerates only as objects): the source wins that row and is named, every other row stays
    // the live instance, and the accepted patch replays the merge over the live document.
    [Fact]
    public void AReloadOverALiveEditedOwnedListRowTakesTheSourceRow() {
        static WorldStateRow Row(int index, string value) => new(
            Name: CellName.Parse(candidate: $"ink{index}"),
            Kind: CellKind.Text,
            Capacity: 4,
            Cells: [new StateCell(Key: CellName.Parse(candidate: "recorded"), Value: CellValue.Text(value: value))]
        );
        var rows = Enumerable.Range(start: 0, count: 8).Select(selector: index => Row(index: index, value: "#000000")).ToArray();
        var previous = Fixtures.BuildDocument().WithWorldState(rows: rows);
        var live = previous.WithWorldState(rows: [.. previous.StateRaw!.World!.Select(selector: (row, index) => (index == 5) ? Row(index: 5, value: "#AAAAAA") : row)]);
        var next = previous.WithWorldState(rows: [.. previous.StateRaw!.World!.Select(selector: (row, index) => (index == 5) ? Row(index: 5, value: "#112233") : row)]);
        var delta = WorldReloadDelta.Between(previous, next);

        Assert.True(delta.TryMergeOver(previous, next, live, out var candidate, out var conflicts, out var accepted, out var reason), reason);
        Assert.Equal(expected: "$.state.world[name=\"ink5\"]", actual: Assert.Single(conflicts));
        Assert.Equal(WorldDefinitionSerialization.Serialize(next), WorldDefinitionSerialization.Serialize(candidate));
        for (var index = 0; (index < rows.Length); index++) {
            Assert.Equal(expected: (index != 5), actual: ReferenceEquals(live.StateRaw!.World![index], candidate.StateRaw!.World![index]));
        }
        Assert.True(WorldReloadDelta.TryApplyPatch(live, accepted, live.DocumentDirectory, out var replayed, out reason), reason);
        Assert.Equal(WorldDefinitionSerialization.Serialize(candidate), WorldDefinitionSerialization.Serialize(replayed!));
    }

    [Theory]
    [InlineData("base", WorldReloadDelta.StaleBaseCode)]
    [InlineData("target", WorldReloadDelta.TargetMismatchCode)]
    public void TheAuthorityRefusesADeltaWhosePinsDoNotAgree(string fault, string code) {
        using var fixture = Fixtures.FreshServer();
        var current = fixture.Server.Definition;
        var delta = WorldReloadDelta.Between(fixture.Server.SourceRevision.Definition, current);
        delta = fault switch {
            "base" => delta with { BaseHash = "wrong" },
            _ => delta with { TargetHash = "wrong" },
        };
        var echoes = new List<WorldEditEcho>();
        fixture.Server.EchoTap += echoes.Add;
        var link = new LoopbackTransport(fixture.Server);
        link.SubmitRebuild(new(WorldRebuildKind.Reload, null, new WorldRebuildOrigin.File("palette.world.json"), false, "source", delta), Principal.Console);
        fixture.Step();
        var refusal = Assert.Single(echoes, echo => echo.Kind == WorldEditEchoKind.Rebuild);
        Assert.True(refusal.Rejected);
        Assert.Contains(code, refusal.Message);
        Assert.Same(current, fixture.Server.Definition);
        Console.WriteLine(refusal.Message);
    }

    // The delta is cut between two source revisions and merged over the live document, so an install queued ahead of
    // it does not make it stale: it merges over whatever stands.
    [Fact]
    public void AnInstallBetweenPreparationAndApplyMergesTheQueuedDelta() {
        using var fixture = Fixtures.FreshServer();
        var server = fixture.Server;
        var delta = WorldReloadDelta.Between(server.SourceRevision.Definition, server.SourceRevision.Definition);
        var echoes = new List<WorldEditEcho>();
        server.EchoTap += echoes.Add;
        server.EnqueueRebuild(new(WorldRebuildKind.Reset, null, null, false), Principal.Console);
        server.EnqueueRebuild(new(WorldRebuildKind.Reload, null, new WorldRebuildOrigin.File("palette.world.json"), false, "source", delta), Principal.Console);
        fixture.Step();
        Assert.Contains(echoes, echo => !echo.Rejected && echo.Message.StartsWith("world.reload applied", StringComparison.Ordinal));
    }

    // A file edit and a live edit to different rows both stand; a row both changed takes the file's value and is
    // named, so the author sees which live edit the save replaced.
    [Fact]
    public void ASourceChangeMergesOverLiveEditsAndNamesTheRowsBothChanged() {
        var previous = System.Text.Json.Nodes.JsonNode.Parse("""{"rows":[{"id":"a","v":1},{"id":"b","v":1},{"id":"c","v":1}],"look":{"wrap":1,"tint":1}}""");
        var live = System.Text.Json.Nodes.JsonNode.Parse("""{"rows":[{"id":"a","v":2},{"id":"b","v":1},{"id":"c","v":5},{"id":"d","v":1}],"look":{"wrap":2,"tint":1}}""");
        var next = System.Text.Json.Nodes.JsonNode.Parse("""{"rows":[{"id":"a","v":1},{"id":"b","v":3},{"id":"c","v":4}],"look":{"wrap":1,"tint":3}}""");
        var conflicts = new List<string>();

        var merged = WorldDocumentBasis.MergeThree(previous, live, next, "$", conflicts);

        Assert.Equal("""{"rows":[{"id":"a","v":2},{"id":"b","v":3},{"id":"c","v":4},{"id":"d","v":1}],"look":{"wrap":2,"tint":3}}""", merged!.ToJsonString());
        Assert.Equal(["$.rows[id=\"c\"]"], conflicts);
    }

    // A shade program is keyed by its content, so a changed program removes one key and adds another; the delta carries
    // that as a removal and an addition the root merge applies.
    [Fact]
    public void AShadingChangeMergesAsARemovedAndAnAddedProgram() {
        var basis = System.Text.Json.Nodes.JsonNode.Parse("""{"shades":{"k1":{"body":"a"},"k2":{"body":"b"}}}""")!.AsObject();
        var target = System.Text.Json.Nodes.JsonNode.Parse("""{"shades":{"k1":{"body":"a"},"k3":{"body":"c"}}}""")!.AsObject();
        var delta = WorldDocumentBasis.Diff(basis, target);

        Assert.True(WorldDocumentBasis.TryMerge(basis, delta, out var merged, out var reason), reason);
        Assert.Equal(target.ToJsonString(), merged!.ToJsonString());
    }
}
