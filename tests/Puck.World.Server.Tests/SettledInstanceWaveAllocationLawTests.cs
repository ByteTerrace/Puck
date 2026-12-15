using Puck.Commands;
using Puck.Testing;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

[Collection(AllocationCollection.Name)]
public sealed class SettledInstanceWaveAllocationLawTests {
    [Theory]
    [InlineData(null)]
    [InlineData(WorldInstanceHost.TransferScope.Body)]
    [InlineData(WorldInstanceHost.TransferScope.Party)]
    public void SteppingTwoStandingRowsDoesNotAllocateOnThePump(WorldInstanceHost.TransferScope? held) {
        using var files = new TemporaryDirectory();
        using var first = HostRow.Build(name: "a");
        using var second = HostRow.Build(name: "b");
        using var host = new WorldInstanceHost(WorldEmbodiedSeats.None, new WorldSessionResolver(), Guid.NewGuid(),
            new WorldStateRoot(files.RootPath), TestContext.Current.CancellationToken, Fixtures.MachineHostFactory);
        host.Admit(second.Instance);
        host.Admit(first.Instance);
        if (held is { } scope) {
            Assert.True(first.Server.ApplySession(new SessionRequest.Join(IdentityName: null, Principal: Principal.Seat(0), Slot: 0)).Accepted);
            // Queue the crossing without running the separate drain. The boundary scan must derive
            // the same hold from the queue on every tick while both authorities keep stepping.
            _ = host.EnqueueTransfer(sourceInstance: first.Instance.Name, scope: scope, sourceSlot: 0,
                destination: WorldInstanceHost.TransferDestination.Existing(second.Instance.Name), actingPrincipal: Principal.Console,
                frozenCohortSlots: scope == WorldInstanceHost.TransferScope.Body ? [0] : null);
        }
        // The first whole snapshot owes no runs. Fill the mirror's 64-slot body-change journal
        // before measuring 128 more turns through the same slots on the pump thread.
        const int Measured = 8192;
        for (var tick = 0; tick < 96; tick++) { host.StepInstances(Fixtures.StepTicks); }
        var at = first.Instance.CompletedTicks;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var tick = 0; tick < Measured; tick++) { host.StepInstances(Fixtures.StepTicks); }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal(at + Measured, first.Instance.CompletedTicks);
        Assert.Equal(at + Measured, second.Instance.CompletedTicks);
        if (held.HasValue) { Assert.True(first.Server.Population.IsActive(0)); }
    }

    [Fact]
    public void LabelledRowsKeepTheirCapturedScopeAndRestoreTheCallerOnFault() {
        using var files = new TemporaryDirectory();
        using var first = HostRow.Build(name: "a");
        using var second = HostRow.Build(name: "b");
        using var host = new WorldInstanceHost(WorldEmbodiedSeats.None, new WorldSessionResolver(), Guid.NewGuid(),
            new WorldStateRoot(files.RootPath), TestContext.Current.CancellationToken, Fixtures.MachineHostFactory) {
            LabelsNarration = true,
        };
        host.Admit(second.Instance);
        host.Admit(first.Instance);
        ExecutionContext? captured = null;
        first.Instance.PublishTick = _ => captured = ExecutionContext.Capture();
        var failure = new InvalidOperationException("publish");
        second.Instance.PublishTick = _ => {
            Assert.Equal("b", WorldNarrationScope.Current);
            throw failure;
        };

        var previous = WorldNarrationScope.Current;
        try {
            WorldNarrationScope.Current = "caller";
            Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => host.StepInstances(Fixtures.StepTicks)));
            Assert.Equal("caller", WorldNarrationScope.Current);
            Assert.NotNull(captured);
            ExecutionContext.Run(captured, static _ => Assert.Equal("a", WorldNarrationScope.Current), null);
            Assert.Equal("caller", WorldNarrationScope.Current);
        } finally {
            WorldNarrationScope.Current = previous;
        }
    }
}
