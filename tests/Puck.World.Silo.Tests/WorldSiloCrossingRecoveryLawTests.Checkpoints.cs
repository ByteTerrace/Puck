using Puck.Commands;
using Puck.World.Protocol;
using Puck.World.Server;
using Xunit;

namespace Puck.World.Silo.Tests;

public sealed partial class WorldSiloCrossingRecoveryLawTests {
    // The store pauses at its first root read, before it can publish the captured checkpoint. A crossing begins
    // while that upload is pending. The pump is free: the drain sends the crossing's records and returns while the
    // upload still waits, the destination's records queue behind it, and recovery retains the arrival.
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public async Task ADelayedCheckpointUploadKeepsThePumpFreeAndTheLaterArrivalRecoverable(bool cadence) {
        using var pair = await SiloPair.ArrangeAsync();
        var original = pair.NewHost();
        using var instances = original.Instances;

        await ActivateAsync(host: original, identity: pair.Source);
        await ActivateAsync(host: original, identity: pair.Destination);
        Assert.True(condition: instances.TryGet(instance: out var rowA, name: "rowa"));
        Assert.True(condition: rowA!.Server.Population.TryAdmitRemotePeerAt(
            admitted: out _,
            grantTemplates: [],
            identityDomain: "example.test",
            identitySubject: "traveler",
            refusal: out _,
            slot: Slot,
            source: IntentSource.Live
        ));
        var traveler = rowA.Server.Population.ResolveIncarnation(authority: rowA.Server.AuthorityIdentity, index: Slot)!.Value;
        var sourceCheckpoint = original.CheckpointNowAsync(pair.Source, TestContext.Current.CancellationToken);

        await PumpAsync(host: original, operation: sourceCheckpoint);
        Assert.True(condition: await sourceCheckpoint);

        using var held = pair.Store.HoldNextRootRead(world: "rowb");
        var capturedOn = new TaskCompletionSource<int>(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>? checkpoint = null;

        // A dedicated pump thread cannot be reused by a queued upload after capture returns.
        var pump = new Thread(start: () => {
            try {
                if (cadence) {
                    // The armed cadence captures one row a master step in ordinal name order: the source at the step
                    // that arms it, and the destination, whose upload the store holds, at the next.
                    original.NoteMasterStep(stepTicks: WorldAuthorityCheckpointCadence.EngineTicks);
                    original.NoteMasterStep(stepTicks: Fixtures.StepTicks);
                } else {
                    checkpoint = original.CheckpointNowAsync(pair.Destination, TestContext.Current.CancellationToken);
                    original.DrainActivationMailbox();
                }
                capturedOn.TrySetResult(result: Environment.CurrentManagedThreadId);
            } catch (Exception error) { capturedOn.TrySetException(exception: error); }
        });

        pump.Start();
        var pumpThread = await capturedOn.Task.WaitAsync(cancellationToken: TestContext.Current.CancellationToken);
        // Bounded, so a capture that never reaches the destination fails the law rather than hanging the run.
        var uploadThread = await held.Started.Task.WaitAsync(timeout: TimeSpan.FromMinutes(value: 5), cancellationToken: TestContext.Current.CancellationToken);

        // An async store may do synchronous work before yielding. That work must never run on the pump.
        Assert.NotEqual(actual: uploadThread, expected: pumpThread);
        var uploads = original.WaitForCheckpointUploadsAsync(ct: TestContext.Current.CancellationToken);

        original.DrainActivationMailbox();
        Assert.False(condition: uploads.IsCompleted);
        var allocation = pair.Store.ObserveNextJournalWrite(world: "rowa");

        _ = instances.EnqueueTransfer(
            actingPrincipal: Principal.Console,
            destination: WorldInstanceHost.TransferDestination.Existing(name: "rowb"),
            scope: WorldInstanceHost.TransferScope.Body,
            sourceInstance: "rowa",
            sourceSlot: Slot
        );

        try {
            // The drain returns at once: the source's first record is in flight, and nothing waits for the store.
            instances.DrainPendingTransfers();
            await allocation.WaitAsync(cancellationToken: TestContext.Current.CancellationToken);
            Assert.False(condition: uploads.IsCompleted);
        } finally {
            held.Dispose();
        }
        await SiloCrossings.DriveAsync(
            done: () => !rowA.Server.Population.IsActive(index: Slot) && (CountTraveler(host: original, traveler: traveler) == 1) && (instances.CaptureRow(row: rowA).InDoubtTransfers.Count == 0),
            host: original,
            rows: ["rowa", "rowb"]
        );
        await PumpAsync(host: original, operation: uploads);
        Assert.True(condition: await uploads);
        if (checkpoint is not null) { Assert.True(condition: await checkpoint); }

        var recovery = (await pair.Backend.LoadRecoveryAsync(pair.Destination, TestContext.Current.CancellationToken))!.Value;

        Assert.True(condition: WorldAuthorityCheckpointCodec.TryDecode(
            bytes: recovery.Checkpoint!.Value.Encoded.Span,
            checkpoint: out var captured,
            reason: out var reason
        ), userMessage: reason);
        Assert.Empty(collection: captured!.Population.Entries);
        // The destination's journal holds the arrival's lease and the arrival.
        var records = recovery.Journal.Entries.Select(selector: entry => {
            Assert.Equal(expected: WorldAuthorityJournalEntryKind.Crossing, actual: entry.Kind);
            Assert.True(condition: WorldAuthorityCheckpointCodec.TryDecodeCrossingEntry(
                bytes: entry.Encoded.Span,
                entry: out var decoded,
                reason: out var decodeReason
            ), userMessage: decodeReason);
            return decoded.Record.GetType();
        }).ToArray();

        Assert.Equal(expected: [typeof(WorldCrossingRecord.Lease), typeof(WorldCrossingRecord.Arrival)], actual: records);

        var replacement = pair.NewHost();
        using var recoveredInstances = replacement.Instances;

        await ActivateAsync(host: replacement, identity: pair.Source);
        await ActivateAsync(host: replacement, identity: pair.Destination);
        recoveredInstances.DrainPendingTransfers();
        Assert.Equal(expected: 1, actual: CountTraveler(host: replacement, traveler: traveler));
        Assert.True(condition: recoveredInstances.TryGet(instance: out var recoveredSource, name: "rowa"));
        Assert.Empty(collection: recoveredInstances.CaptureRow(row: recoveredSource!).InDoubtTransfers);
        Assert.False(condition: recoveredSource!.Server.Population.IsActive(index: Slot));
    }
}
