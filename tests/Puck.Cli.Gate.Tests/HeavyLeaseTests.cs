using Puck.Hosting;
using Xunit;

namespace Puck.Cli.Gate.Tests;

// Synthetic contention in a disposable Git checkout exercises real leases without blocking another checkout.
public sealed class HeavyLeaseTests {
    private static readonly HostAdmit Admit = (_, _, _, _, _, _, _, _, _) => Task.FromResult(true);

    // Keeps a test independent of other suites' real machine lease. The outer guard is real; its metadata names this
    // process's live parent, modelling an enclosing `puck lease heavy` process.
    private static async Task<CliLease> OuterLeaseAsync(string root, CancellationToken cancellationToken) {
        var leaseRoot = await CliLease.RootAsync(checkout: root, cancellationToken: cancellationToken);
        var outer = await CliLease.AcquireAsync(checkout: root, root: leaseRoot, name: "heavy", holder: "doctrine-outer", wait: TimeSpan.Zero, clock: TimeProvider.System, cancellationToken: cancellationToken);
        var metadataPath = Path.Combine(path1: leaseRoot, path2: "heavy/holder");
        var metadata = File.ReadAllLines(path: metadataPath);
        var parent = ProcessInspection.ParentId(processId: Environment.ProcessId);

        metadata[2] = parent.ToString(provider: System.Globalization.CultureInfo.InvariantCulture);
        metadata[3] = ProcessInspection.StartTicks(processId: parent).ToString(provider: System.Globalization.CultureInfo.InvariantCulture);
        File.WriteAllLines(contents: metadata, path: metadataPath);
        return outer;
    }
    private static CancellationTokenSource Bounded() {
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token: TestContext.Current.CancellationToken);

        cancellation.CancelAfter(delay: TimeSpan.FromSeconds(seconds: 30));
        return cancellation;
    }

    [Fact]
    public async Task HeavyAdmissionSerializesSiblingsEvenInsideAnOuterLease() {
        using var checkout = new GitScratchCheckout();
        var root = checkout.Root;
        using var cancellation = Bounded();
        using var outer = await OuterLeaseAsync(cancellationToken: cancellation.Token, root: root);
        using var first = HeavyLease.Acquire(repositoryRoot: root, holder: "doctrine-first", clock: TimeProvider.System, admit: Admit, cancellationToken: cancellation.Token);
        var entered = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = Task.Run(function: () => {
            entered.SetResult();
            return HeavyLease.Acquire(repositoryRoot: root, holder: "doctrine-second", clock: TimeProvider.System, admit: Admit, cancellationToken: cancellation.Token);
        }, cancellationToken: cancellation.Token);

        await entered.Task.WaitAsync(cancellationToken: cancellation.Token);
        await Task.Delay(delay: TimeSpan.FromMilliseconds(milliseconds: 250), cancellationToken: cancellation.Token);
        Assert.False(condition: waiting.IsCompleted);
        first.Dispose();
        using var second = await waiting;
    }

    [Fact]
    public async Task AHeavyVerbBeneathAnExclusiveAncestorHoldNeverWaitsOnIt() {
        // A raw outer lease holds the heavy lease exclusively, as `puck lease heavy --exclusive` does: a verb beneath it
        // takes the child lease at once, with no wait to spend.
        using var checkout = new GitScratchCheckout();
        var root = checkout.Root;
        using var cancellation = Bounded();
        using var outer = await OuterLeaseAsync(cancellationToken: cancellation.Token, root: root);
        using var verb = HeavyLease.Hold(admit: Admit, cancellationToken: cancellation.Token, clock: TimeProvider.System, repositoryRoot: root, verb: "mesh audit", wait: TimeSpan.Zero);
        var leaseRoot = await CliLease.RootAsync(checkout: root, cancellationToken: cancellation.Token);

        Assert.Equal(expected: "mesh audit", actual: CliLease.Inspect(name: "heavy.child", now: DateTimeOffset.UtcNow, root: leaseRoot).Holder);
    }

    [Fact]
    public async Task AHeavyVerbInsideAProcessHoldingTheLeaseReusesItsHold() {
        using var checkout = new GitScratchCheckout();
        var root = checkout.Root;
        using var cancellation = Bounded();
        var leaseRoot = await CliLease.RootAsync(checkout: root, cancellationToken: cancellation.Token);
        int Holders() => CliLease.Inspect(name: "heavy", now: DateTimeOffset.UtcNow, root: leaseRoot).Holders.Count;

        using (var suite = HeavyLease.Acquire(admit: Admit, cancellationToken: cancellation.Token, clock: TimeProvider.System, holder: "doctrine-suite", repositoryRoot: root)) {
            using var verb = HeavyLease.Hold(admit: Admit, cancellationToken: cancellation.Token, clock: TimeProvider.System, repositoryRoot: root, verb: "creation preview", wait: TimeSpan.Zero);

            Assert.Equal(expected: 1, actual: Holders());
        }
        Assert.Equal(expected: 0, actual: Holders());
        using (var alone = HeavyLease.Hold(admit: Admit, cancellationToken: cancellation.Token, clock: TimeProvider.System, repositoryRoot: root, verb: "creation preview", wait: TimeSpan.Zero)) {
            Assert.Equal(expected: 1, actual: Holders());
        }
    }
}
