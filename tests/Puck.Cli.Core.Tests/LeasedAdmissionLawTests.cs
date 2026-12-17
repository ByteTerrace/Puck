using Puck.Confinement;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Core.Tests;

public sealed class LeasedAdmissionLawTests : IDisposable {
    private readonly string m_root = Path.Combine(Path.GetTempPath(), "lease1-admission-" + Guid.NewGuid().ToString("N"));
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("build", false)]
    [InlineData("gpu", false)]
    [InlineData("heavy", false)]
    [InlineData("build", true)]
    [InlineData("gpu", true)]
    [InlineData("heavy", true)]
    public async Task AdmissionWaitHoldsNoResourceAndRetainsItsTicketAndTurn(string resource, bool loseHeadroom) {
        var clock = new VirtualClock();
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clear = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var preflights = 0;
        var reservations = 0;
        HostAdmit admit = async (_, _, _, _, bound, grant, _, _, token) => {
            if (grant) {
                Assert.Equal(TimeSpan.Zero, bound);
                Assert.True(CliLease.Inspect(m_root, resource, clock.GetUtcNow()).HolderAlive);
                return !loseHeadroom || ++reservations > 1;
            }
            Assert.False(CliLease.Inspect(m_root, resource, clock.GetUtcNow()).HolderAlive);
            if (loseHeadroom && ++preflights == 1) { return true; }
            blocked.SetResult();
            return await clear.Task.WaitAsync(token);
        };
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var first = LeasedAdmission.AcquireAsync(m_root, resource, "a first", "a", admit, m_root, "first",
            resource == "gpu", resource == "heavy", clock, TimeSpan.FromMinutes(1), TextWriter.Null, null, cancel.Token);
        await blocked.Task.WaitAsync(Token);
        var ticket = Assert.Single(CliLease.Inspect(m_root, resource, clock.GetUtcNow()).Queue).Id;
        using (var second = await CliLease.AcquireAsync(m_root, resource, "b run", TimeSpan.Zero, clock, m_root, Token, lane: "b")) {
            Assert.Equal("b run", CliLease.Inspect(m_root, resource, clock.GetUtcNow()).Holder);
        }
        Assert.Equal(ticket, Assert.Single(CliLease.Inspect(m_root, resource, clock.GetUtcNow()).Queue).Id);

        // b queues another turn and a queues a younger ticket. Clearing admission must restore a's
        // original oldest ticket ahead of both, without a lost reservation counting as service.
        using var blocker = await CliLease.AcquireAsync(m_root, resource, "c run", TimeSpan.Zero, clock, m_root, Token, lane: "c");
        var later = CliLease.AcquireAsync(m_root, resource, "b later", TimeSpan.FromMinutes(1), clock, m_root, cancel.Token, lane: "b");
        var younger = CliLease.AcquireAsync(m_root, resource, "a younger", TimeSpan.FromMinutes(1), clock, m_root, cancel.Token, lane: "a");
        clear.SetResult(true);
        try {
            await clock.WhenArmedAsync(count: 3, ct: Token, dueTime: TimeSpan.FromMilliseconds(100));
            blocker.Dispose();
            clock.Advance(TimeSpan.FromMilliseconds(100));
            using var resumed = await first.WaitAsync(Token);
            Assert.False(later.IsCompleted);
            Assert.False(younger.IsCompleted);
            Assert.Equal("a first", CliLease.Inspect(m_root, resource, clock.GetUtcNow()).Holder);
        } finally {
            cancel.Cancel();
            try { using var abandoned = await later; } catch (OperationCanceledException) { }
            try { using var abandoned = await younger; } catch (OperationCanceledException) { }
        }
    }

    [Fact]
    public async Task CancellationAndFailedReservationReleaseTheGuardAndRemoveBlockedTickets() {
        // Synthetic fixture: injected admission delegates trigger both cancellation and a refused reservation.
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        HostAdmit admit = (_, _, _, _, _, grant, _, _, _) => grant ? throw new OperationCanceledException(cancel.Token) : Task.FromResult(true);
        await Assert.ThrowsAsync<OperationCanceledException>(() => LeasedAdmission.AcquireAsync(m_root, "heavy", "a", "a", admit,
            m_root, "law", false, true, TimeProvider.System, TimeSpan.Zero, TextWriter.Null, null, cancel.Token));
        Assert.False(CliLease.Inspect(m_root, "heavy", DateTimeOffset.UtcNow).HolderAlive);
        Assert.Empty(CliLease.Inspect(m_root, "heavy", DateTimeOffset.UtcNow).Queue);

        HostAdmit refuse = (_, _, _, _, _, _, _, _, _) => Task.FromResult(false);
        await Assert.ThrowsAsync<HostAdmissionRefusedException>(() => LeasedAdmission.AcquireAsync(m_root, "heavy", "refused", "refused", refuse,
            m_root, "law", false, true, TimeProvider.System, TimeSpan.Zero, TextWriter.Null, null, Token));
        Assert.False(CliLease.Inspect(m_root, "heavy", DateTimeOffset.UtcNow).HolderAlive);
        Assert.Empty(CliLease.Inspect(m_root, "heavy", DateTimeOffset.UtcNow).Queue);
        var blocked = Path.Combine(m_root, "heavy.queue.blocked");
        if (Directory.Exists(blocked)) { Assert.Empty(Directory.EnumerateFileSystemEntries(blocked)); }

        using var next = await CliLease.AcquireAsync(m_root, "heavy", "b", TimeSpan.Zero, TimeProvider.System, m_root, Token);
    }

    // Admitted heavy and gpu holds share their lease's slots, each recording its device for other processes'
    // admission; an exclusive hold (a timing leg) and a quiet window wait for every slot to drain, and a shared hold waits
    // while an exclusive one runs.
    [InlineData("heavy")]
    [InlineData("gpu")]
    [Theory]
    public async Task AdmittedHoldsShareTheLeaseWhileExclusiveAndQuietHoldsWaitForAllToDrain(string resource) {
        var gpu = (resource == "gpu");
        HostAdmit admit = (_, _, _, _, _, _, _, _, _) => Task.FromResult(true);
        Task<CliLease> Take(string lane, TimeSpan wait, bool exclusive = false, bool device = false) => LeasedAdmission.AcquireAsync(m_root, resource, lane + " run", lane, admit,
            m_root, lane, (gpu || device), !gpu, TimeProvider.System, wait, TextWriter.Null, null, Token, exclusive);

        using (var a = await Take("a", TimeSpan.Zero))
        using (var b = await Take("b", TimeSpan.Zero, device: true)) {
            Assert.Equal(["a run", "b run"], CliLease.Inspect(m_root, resource, DateTimeOffset.UtcNow).Holders.Select(held => held.Holder));
            Assert.Equal([(resource, "a run", (gpu ? HostStartKind.WindowedWorld : HostStartKind.HeavySuite), gpu), (resource, "b run", HostStartKind.WindowedWorld, true)],
                CliLease.AdmittedHolds(m_root, DateTimeOffset.UtcNow).Select(hold => (hold.Lease, hold.Holder, hold.Kind, hold.Device)));
            await Assert.ThrowsAsync<TimeoutException>(() => Take("c", TimeSpan.Zero, exclusive: true));
            await Assert.ThrowsAsync<TimeoutException>(() => CliLease.AcquireQuietAsync(m_root, "measurement", TimeSpan.Zero, TimeProvider.System, m_root, Token));
        }
        using (var alone = await Take("c", TimeSpan.Zero, exclusive: true)) {
            Assert.True(Assert.Single(CliLease.Inspect(m_root, resource, DateTimeOffset.UtcNow).Holders).Exclusive);
            await Assert.ThrowsAsync<TimeoutException>(() => Take("d", TimeSpan.Zero));
        }
        // A hold without an admission has nothing measuring whether a second fits, so it runs alone.
        using (var unmeasured = await CliLease.AcquireAsync(m_root, resource, "e run", TimeSpan.Zero, TimeProvider.System, m_root, Token)) {
            await Assert.ThrowsAsync<TimeoutException>(() => Take("d", TimeSpan.Zero));
        }
        using var d = await Take("d", TimeSpan.Zero);
    }
    // Only a hold an admission granted is listed for other processes' admission, with whether its work opens a device.
    [Fact]
    public async Task OnlyAnAdmittedHoldIsListedForOtherProcessesAdmission() {
        HostAdmit admit = (_, _, _, _, _, _, _, _, _) => Task.FromResult(true);

        using (var unadmitted = await CliLease.AcquireAsync(m_root, "gpu", "plain run", TimeSpan.Zero, TimeProvider.System, m_root, Token)) {
            Assert.Empty(CliLease.AdmittedHolds(m_root, DateTimeOffset.UtcNow));
        }
        using var hold = await LeasedAdmission.AcquireAsync(m_root, "gpu", "a run", "a", admit, m_root, "a", true, false, TimeProvider.System, TimeSpan.Zero, TextWriter.Null, null, Token);

        var listed = Assert.Single(CliLease.AdmittedHolds(m_root, DateTimeOffset.UtcNow));

        Assert.Equal(("gpu", "a run", true, HostStartKind.WindowedWorld), (listed.Lease, listed.Holder, listed.Device, listed.Kind));
    }

    public void Dispose() => ConfinedDirectory.RemoveTree(m_root);
}
