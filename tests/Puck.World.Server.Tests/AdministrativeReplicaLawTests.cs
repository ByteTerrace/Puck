using Puck.Commands;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

public sealed class AdministrativeReplicaLawTests {
    [Fact]
    public void AnAdministrativeCellEditReachesAnExistingReplicaBeforeSimulationResumes() {
        var definition = new WorldDefinition(Admission: [new WorldAdmissionEntry(Domain: "*",
            Mode: WorldAdmissionTrustMode.FederatedAuthority, Disclosure: WorldDisclosureTier.Replica,
            Grants: [new WorldAdmissionGrant(Capability: WorldCapability.Observe, Subject: GrantSubject.All, Budget: 100, EventBudget: 100)])])
            .WithWorldState(rows: [new WorldStateRow(Name: CellName.Parse(candidate: "value"), Kind: CellKind.Int, Min: 0, Max: 100,
                Cells: [new StateCell(Key: WorldStateRow.SlotKey, Value: CellValue.Int(value: 1))])]);
        using var fixture = Fixtures.FreshServer(definition: definition);
        var sink = new SessionReplica();
        using var observation = fixture.Server.TryObserveAsSession(refusal: out var refusal, sink: sink, sourceAuthority: "reader");

        Assert.NotNull(@object: observation);
        Assert.True(condition: string.IsNullOrEmpty(value: refusal), userMessage: refusal);
        Assert.Equal(actual: sink.ReadSlot(row: "value"), expected: 1);
        fixture.WriteSlot(row: "value", value: 7);
        Assert.True(condition: fixture.Server.DrainAdministrative());
        Assert.Equal(expected: 7, actual: fixture.SlotValue(row: "value"));
        Assert.Equal(actual: sink.ReadSlot(row: "value"), expected: 7);
        Assert.Equal(expected: 0UL, actual: fixture.Server.CompletedTick);
        fixture.Step();
        Assert.Equal(actual: sink.ReadSlot(row: "value"), expected: 7);
        fixture.WriteSlot(row: "value", value: 8);
        fixture.Step();
        Assert.Equal(actual: sink.ReadSlot(row: "value"), expected: 8);
    }
    // A paused world's edit is emitted at the tick the world stands at, which a sampled observer has already seen. The
    // observer takes it in record order and is sent it at once, whatever its cadence, and its stream stays attached.
    [Fact]
    public async Task AnAdministrativeEditReachesASampledFederationObserverAtTheUnchangedTick() {
        var ct = TestContext.Current.CancellationToken;
        var definition = new WorldDefinition().WithWorldState(rows: [new WorldStateRow(Name: CellName.Parse(candidate: "value"),
            Kind: CellKind.Int, Min: 0, Max: 100, Cells: [new StateCell(Key: WorldStateRow.SlotKey, Value: CellValue.Int(value: 1))])]);
        using var fixture = Fixtures.FreshServer(definition: definition);
        var current = true;
        var sink = new WorldFederationProjectionSink(WorldDisclosureTier.Replica,
            static () => new WorldSinkDisclosure(new WorldObserverDisclosure(UpdateSeconds: 1f), -1),
            server: fixture.Server, recipient: Principal.Peer(4, 1), isCurrent: () => current);
        using var attached = fixture.Server.AttachSink(sink);

        fixture.Step();
        Fixtures.DeliverComposedDocument(server: fixture.Server, sink: sink);
        fixture.Step();
        var paused = fixture.Server.CompletedTick;
        var queued = sink.PendingDeliveries;

        fixture.WriteSlot(row: "value", value: 7);
        Assert.True(condition: fixture.Server.DrainAdministrative());
        Assert.Null(@object: sink.DetachReason);
        Assert.Equal(expected: paused, actual: fixture.Server.CompletedTick);
        Assert.True(condition: (sink.PendingDeliveries > queued), userMessage: "the paused edit's snapshot was not sent");

        current = false;
        sink.DeliverDefinition(fixture.Server.Definition, fixture.Server.DocumentVersion, stream: default);
        using var wire = new MemoryStream();
        await sink.StreamAsync(wire, ct);
        wire.Position = 0;
        WorldSnapshot? last = null;
        while (wire.Position < wire.Length) {
            var frame = await WorldFederationCodec.ReadResponseAsync(wire, ct);
            Assert.True(condition: frame.Ok);
            if ((frame.Kind == (byte)WorldFederationResponse.Snapshot) &&
                WorldFederationCodec.TryDecodeSnapshot(body: frame.Body.Span[WorldFederationCodec.StreamStampBytes..], failure: out _, snapshot: out var decoded)) {
                last = decoded;
            }
        }
        Assert.NotNull(@object: last);
        Assert.Equal(expected: paused, actual: last.Value.Tick);
        Assert.Contains(collection: last.Value.DocumentCells.ToArray(), filter: static delta => delta.Image.Value == CellValue.Int(value: 7));
    }
}
