using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Puck.Cli.Host;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Harness.Tests;

/// <summary>CONTRACT UNDER TEST: <c>puck lease</c> runs a command under its lease and releases it however the command ends,
/// admits gpu and heavy holders through host admission without holding the lease, waits by one default for one meaning,
/// lists holders and the protocol, and reads the machine (<c>lease load</c>) by the thresholds admission itself judges by.
/// Every law injects its admission and its host readings.</summary>
public sealed class LeaseCommandLawTests : IDisposable {
    private static readonly HostAdmit AdmitAtOnce = (_, _, _, _, _, _, _, _, _) => Task.FromResult(result: true);
    private static readonly LeaseSettle NeverSettles = (_, _, _, _) => Task.FromResult(result: new LeaseSettled(Baseline: Puck.Hosting.ForeignLoad.Unknown, Refusal: "no sampler in this law"));

    private readonly TemporaryDirectory m_directory = new(prefix: "puck-lease-law-");

    private string Root => m_directory.PathOf(name: "leases");
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private RootCommand Lease(HostAdmit? admit = null, Func<HostSample>? read = null) =>
        CliRoot.Compose(description: "Lease law", verbs: [LeaseCommand.Create(admit: (admit ?? AdmitAtOnce), clock: TimeProvider.System, leaseRoot: Root, read: (read ?? (static () => throw new InvalidOperationException(message: "this law reads no machine"))), settle: NeverSettles)]);
    private static HostSample Reading(double cpu, double disk = 100) => new(At: DateTimeOffset.UnixEpoch, CpuPercent: cpu, FreeDiskGb: disk, FreeRamGb: 8, GpuHolder: null, ReuseNodes: 0);

    [Fact]
    public async Task TheCommandForwardsArgumentsAndFailureAndAlwaysReleases() {
        var command = Lease();
        var args = (OperatingSystem.IsWindows() ? new[] { "cmd.exe", "/c", "exit 7" } : new[] { "/bin/sh", "-c", "exit 7" });

        Assert.Equal(expected: 7, actual: await CliRoot.InvokeAsync(args: ["lease", "heavy", "--holder", "lease-law", "--", .. args], root: command));
        Assert.False(condition: Directory.Exists(path: Path.Combine(path1: Root, path2: "heavy")));
        Assert.Equal(expected: 2, actual: await CliRoot.InvokeAsync(args: ["lease", "gpu", "--holder", "lease-law", "--wait", "-1", "--", "dotnet", "--version"], root: command));
        Assert.Equal(expected: 2, actual: await CliRoot.InvokeAsync(args: ["lease", "gpu", "--holder", "lease-law", "--", "lease-law-missing-executable"], root: command));
        Assert.False(condition: Directory.Exists(path: Path.Combine(path1: Root, path2: "gpu")));
    }
    // Law: heavy and GPU admission wait unreserved and reserve only on a nonwaiting reading with the lease held, bounded by
    // what --wait left. A refusal starts nothing and releases the lease. The build lease and the quiet window (which settles
    // on the same readings) take no admission of their own.
    [Fact]
    public async Task HeavyAndGpuLeasesWaitWithoutTheirLeaseAndARefusalStartsNothing() {
        var asked = new List<(string Step, bool Device, bool Heavy, bool Held, bool Grant, TimeSpan? Bound)>();
        var refuse = false;
        HostAdmit admit = (_, step, device, heavySuite, bound, grant, _, _, _) => {
            asked.Add(item: (step, device, heavySuite, Directory.Exists(path: Path.Combine(path1: Root, path2: (device ? "gpu" : "heavy"))), grant, bound));

            return Task.FromResult(result: !refuse);
        };
        var command = Lease(admit: admit);
        var args = (OperatingSystem.IsWindows() ? new[] { "cmd.exe", "/c", "exit 0" } : new[] { "/bin/sh", "-c", "exit 0" });

        Assert.Equal(expected: 0, actual: await CliRoot.InvokeAsync(args: ["lease", "heavy", "--holder", "lease-law", "--wait", "60", "--", .. args], root: command));
        Assert.Equal(expected: 0, actual: await CliRoot.InvokeAsync(args: ["lease", "gpu", "--holder", "lease-law", "--", .. args], root: command));
        Assert.Equal(expected: 0, actual: await CliRoot.InvokeAsync(args: ["lease", "build", "--holder", "lease-law", "--", .. args], root: command));
        Assert.Equal(expected: 4, actual: asked.Count);
        Assert.Equal(expected: ("lease heavy lease-law", false, true, false), actual: (asked[0].Step, asked[0].Device, asked[0].Heavy, asked[0].Held));
        Assert.InRange(actual: asked[0].Bound!.Value, low: TimeSpan.FromSeconds(seconds: 50), high: TimeSpan.FromSeconds(seconds: 60));
        // Without --wait the gpu lease waits as every heavy verb does, CliLease.DefaultWait.
        Assert.Equal(expected: ("lease gpu lease-law", true, false, false), actual: (asked[2].Step, asked[2].Device, asked[2].Heavy, asked[2].Held));
        Assert.InRange(actual: asked[2].Bound!.Value, low: (CliLease.DefaultWait - TimeSpan.FromMinutes(minutes: 1)), high: CliLease.DefaultWait);
        Assert.Equal(expected: (true, false, true), actual: (asked[3].Device, asked[3].Heavy, asked[3].Held));
        Assert.Equal(expected: [false, true, false, true], actual: asked.Select(selector: item => item.Grant).ToArray());
        Assert.All(asked.Where(predicate: item => item.Grant), item => Assert.Equal(actual: item.Bound, expected: TimeSpan.Zero));

        refuse = true;
        var marker = Path.Combine(path1: Root, path2: "ran");
        var touch = (OperatingSystem.IsWindows() ? new[] { "cmd.exe", "/c", "mkdir", marker } : new[] { "/bin/mkdir", marker });

        Assert.Equal(expected: 2, actual: await CliRoot.InvokeAsync(args: ["lease", "gpu", "--holder", "lease-law", "--", .. touch], root: command));
        Assert.False(condition: Directory.Exists(path: marker));
        Assert.False(condition: Directory.Exists(path: Path.Combine(path1: Root, path2: "gpu")));
    }
    // Law: --wait has one meaning per wait and one default for it: an acquisition waits CliLease.DefaultWait, as every heavy
    // verb does (HeavyLease.WaitOption), and a quiet reservation, which holds every other lane's grants back while it
    // waits, CliLease.QuietWait. Before, `lease` refused at once by default while the heavy verbs waited two hours.
    [Fact]
    public void EachWaitHasOneDefault() {
        var lease = LeaseCommand.Create(admit: AdmitAtOnce, clock: TimeProvider.System, leaseRoot: Root, settle: NeverSettles);

        int Default(string subcommand) {
            var command = lease.Subcommands.Single(predicate: command => (command.Name == subcommand));
            var wait = ((Option<int>)command.Options.Single(predicate: option => (option.Name == "--wait")));

            return command.Parse(args: ["--holder", "law", "--", "x"]).GetValue(option: wait);
        }

        Assert.All(collection: ((string[])["build", "gpu", "heavy"]), action: name => Assert.Equal(expected: ((int)CliLease.DefaultWait.TotalSeconds), actual: Default(subcommand: name)));
        var heavyWait = HeavyLease.WaitOption();

        Assert.Equal(expected: ((int)CliLease.DefaultWait.TotalSeconds), actual: new Command(description: "A heavy verb.", name: "verb") { heavyWait }.Parse(args: []).GetValue(option: heavyWait));
        Assert.Equal(expected: ((int)CliLease.QuietWait.TotalSeconds), actual: Default(subcommand: "quiet"));
    }
    [Fact]
    public async Task CancellingTheCommandKillsItsChildBeforeReleasingTheLease() {
        _ = Directory.CreateDirectory(path: Root);
        var ready = new TaskCompletionSource<int>(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        using var watcher = new FileSystemWatcher(filter: "child-*", path: Root);

        watcher.Created += (_, change) => {
            if (int.TryParse(s: change.Name?[6..], result: out var pid)) { ready.TrySetResult(result: pid); }
        };
        watcher.EnableRaisingEvents = true;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token: Token);
        var marker = Path.Combine(path1: Root, path2: "child-");
        var args = (OperatingSystem.IsWindows()
            ? new[] { "powershell.exe", "-NoProfile", "-NonInteractive", "-Command", (("[void][IO.Directory]::CreateDirectory('" + marker.Replace(newValue: "''", oldValue: "'")) + "' + $PID); Start-Sleep -Seconds 60") }
            : new[] { "/bin/sh", "-c", (("mkdir '" + marker.Replace(newValue: "'\\''", oldValue: "'")) + "'$$; sleep 60") });
        var parsed = Lease().Parse(args: ["lease", "gpu", "--holder", "lease-law", "--", .. args]);
        var run = parsed.InvokeAsync(configuration: CliRoot.Invocation(), cancellationToken: cancellation.Token);
        int pid;

        try { pid = await ready.Task.WaitAsync(timeout: TimeSpan.FromSeconds(seconds: 15), cancellationToken: Token); } finally { await cancellation.CancelAsync(); }
        Assert.Equal(expected: 130, actual: await run);
        Assert.False(condition: Directory.Exists(path: Path.Combine(path1: Root, path2: "gpu")));
        try {
            using var child = Process.GetProcessById(processId: pid);

            Assert.True(condition: child.HasExited);
        } catch (ArgumentException) { }
    }
    [Fact]
    public void TheListSaysFirstThatTheDirectorySpeaksANewerProtocol() {
        _ = Directory.CreateDirectory(path: Root);
        Assert.DoesNotContain("protocol: ", LeaseCommand.Render(clock: TimeProvider.System, root: Root), StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(path1: Root, path2: "protocol"), (CliLease.Protocol.ToString(provider: CultureInfo.InvariantCulture) + "\n"));
        Assert.DoesNotContain("protocol: ", LeaseCommand.Render(clock: TimeProvider.System, root: Root), StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(path1: Root, path2: "protocol"), ((CliLease.Protocol + 1).ToString(provider: CultureInfo.InvariantCulture) + "\n"));

        Assert.StartsWith("protocol: ", LeaseCommand.Render(clock: TimeProvider.System, root: Root), StringComparison.Ordinal);
    }
    // Law: lease load reads the machine as admission judges it. It takes no thresholds of its own (host load's overrides
    // could print CAPACITY where admission refused), and its readings and help carry the thresholds this machine admits by.
    [Fact]
    public void LoadTakesNoThresholdsOfItsOwn() {
        var load = LeaseCommand.Create(admit: AdmitAtOnce, clock: TimeProvider.System, leaseRoot: Root, settle: NeverSettles).Subcommands.Single(predicate: command => (command.Name == "load"));
        var thresholds = HostLoadThresholds.ThisMachine;

        Assert.Equal(expected: ["--interval", "--json", "--watch", "--window"], actual: load.Options.Select(selector: static option => option.Name).Where(predicate: static name => name.StartsWith(comparisonType: StringComparison.Ordinal, value: "--")).Order(comparer: StringComparer.Ordinal));
        Assert.NotEmpty(collection: load.Parse(args: ["--capacity-cpu", "1"]).Errors);
        Assert.Contains(expectedSubstring: FormattableString.Invariant(formattable: $"under {thresholds.CapacityCpuPercent:0.#}%"), actualString: CliHelp.DetailOf(command: load));
    }
    [Fact]
    public async Task LoadJudgesEachReadingByTheThresholdsAdmissionUses() {
        var thresholds = HostLoadThresholds.ThisMachine;
        var capacity = thresholds.CapacityCpuPercent!.Value;

        async Task<JsonElement> Judge(HostSample sample) {
            var result = await ConsoleCapture.RunSplitAsync(run: () => CliRoot.InvokeAsync(args: ["lease", "load", "--json"], root: Lease(read: () => sample)));

            Assert.Equal(actual: result.ExitCode, expected: CliExit.Success);
            using var record = JsonDocument.Parse(json: result.Output);

            return record.RootElement.Clone();
        }

        var idle = await Judge(sample: Reading(cpu: (capacity - 1)) with { DeviceTotalGb = 12, DeviceUsedGb = 1.37 });

        Assert.Equal(expected: JsonValueKind.Null, actual: idle.GetProperty(propertyName: "gpuHolder").ValueKind);
        Assert.Equal(expected: 12, actual: idle.GetProperty(propertyName: "deviceTotalGb").GetDouble());
        Assert.Equal(expected: 1.4, actual: idle.GetProperty(propertyName: "deviceUsedGb").GetDouble());
        Assert.Equal(expected: thresholds.DeviceFullPercent, actual: idle.GetProperty(propertyName: "thresholds").GetProperty(propertyName: "deviceFullPercent").GetDouble());
        Assert.Equal(expected: "CAPACITY", actual: idle.GetProperty(propertyName: "admission").GetString());
        Assert.Equal(expected: capacity, actual: idle.GetProperty(propertyName: "thresholds").GetProperty(propertyName: "capacityCpuPercent").GetDouble());
        Assert.Equal(expected: thresholds.PressureDiskGb, actual: idle.GetProperty(propertyName: "thresholds").GetProperty(propertyName: "pressureDiskGb").GetDouble());
        Assert.Equal(expected: "LOADED", actual: (await Judge(sample: Reading(cpu: capacity))).GetProperty(propertyName: "admission").GetString());
        Assert.StartsWith(expectedStartString: "PRESSURE", actualString: (await Judge(sample: Reading(cpu: 0, disk: (thresholds.PressureDiskGb!.Value - 1)))).GetProperty(propertyName: "admission").GetString(), comparisonType: StringComparison.Ordinal);
    }
    [Fact]
    public async Task StatusMatchesListInTextAndJson() {
        var clock = VirtualClock.AtThePresent();
        using var held = await CliLease.AcquireAsync(checkout: Root, clock: clock, holder: "active-holder", name: "gpu", root: Root, wait: TimeSpan.Zero, cancellationToken: Token);
        using var cancel = new CancellationTokenSource();
        var queued = CliLease.AcquireAsync(checkout: Root, clock: clock, holder: "queued-waiter", name: "gpu", root: Root, wait: TimeSpan.FromMinutes(minutes: 1), cancellationToken: cancel.Token);

        await clock.WhenArmedAsync(count: 1, ct: Token, dueTime: TimeSpan.FromMilliseconds(milliseconds: 100));
        try {
            var command = Lease();
            var (listExit, listOut, _) = await ConsoleCapture.RunSplitAsync(run: () => CliRoot.InvokeAsync(args: ["lease", "list"], root: command));
            var (statusExit, statusOut, _) = await ConsoleCapture.RunSplitAsync(run: () => CliRoot.InvokeAsync(args: ["lease", "status"], root: command));

            Assert.Equal(actual: listExit, expected: CliExit.Success);
            Assert.Equal(actual: statusExit, expected: CliExit.Success);
            Assert.Equal(actual: statusOut, expected: listOut);

            var (listJsonExit, listJson, _) = await ConsoleCapture.RunSplitAsync(run: () => CliRoot.InvokeAsync(args: ["lease", "list", "--json"], root: command));
            var (statusJsonExit, statusJson, _) = await ConsoleCapture.RunSplitAsync(run: () => CliRoot.InvokeAsync(args: ["lease", "status", "--json"], root: command));

            Assert.Equal(actual: listJsonExit, expected: CliExit.Success);
            Assert.Equal(actual: statusJsonExit, expected: CliExit.Success);
            Assert.Equal(actual: statusJson, expected: listJson);

            var records = statusJson.Split(separator: '\n', options: StringSplitOptions.RemoveEmptyEntries)
                .Select(selector: static line => JsonDocument.Parse(json: line).RootElement)
                .ToArray();

            Assert.Equal(expected: ["quiet", "build", "gpu", "heavy"], actual: records.Select(selector: static record => record.GetProperty(propertyName: "lease").GetString()));
            Assert.All(collection: records, action: static record => Assert.Equal(expected: CliLease.Protocol, actual: record.GetProperty(propertyName: "protocol").GetInt32()));
            var gpu = records[2];

            Assert.Equal(expected: "active-holder", actual: gpu.GetProperty(propertyName: "holder").GetString());
            var waiter = gpu.GetProperty(propertyName: "queue")[0];

            Assert.Equal(expected: "queued-waiter", actual: waiter.GetProperty(propertyName: "holder").GetString());
            // The only waiter is next: no ticket ahead of it, and its lane first of one.
            Assert.Equal(expected: (0, 1, 1), actual: (waiter.GetProperty(propertyName: "ahead").GetInt32(), waiter.GetProperty(propertyName: "position").GetInt32(), waiter.GetProperty(propertyName: "lanes").GetInt32()));
        } finally {
            await cancel.CancelAsync();
            try { using var abandoned = await queued; } catch (OperationCanceledException) { }
        }
    }
    [Fact]
    public async Task HolderDefaultsToLaneOrCheckoutName() {
        var steps = new List<string>();
        HostAdmit admit = (_, step, _, _, _, _, _, _, _) => {
            steps.Add(item: step);

            return Task.FromResult(result: true);
        };
        var command = Lease(admit: admit);
        var args = (OperatingSystem.IsWindows() ? new[] { "cmd.exe", "/c", "exit 0" } : new[] { "/bin/sh", "-c", "exit 0" });
        var expectedCheckoutLane = CliLease.LaneOf(checkout: (RepositoryPaths.FindRoot() ?? Environment.CurrentDirectory));

        Assert.Equal(expected: 0, actual: await CliRoot.InvokeAsync(args: ["lease", "build", "--", .. args], root: command));
        Assert.Equal(expected: 0, actual: await CliRoot.InvokeAsync(args: ["lease", "heavy", "--", .. args], root: command));
        Assert.Equal(expected: 0, actual: await CliRoot.InvokeAsync(args: ["lease", "heavy", "--lane", "custom-lane", "--", .. args], root: command));
        Assert.Contains(expectedSubstring: $"lease heavy {expectedCheckoutLane}", actualString: steps[0]);
        Assert.Contains(expectedSubstring: "lease heavy custom-lane", actualString: steps[^1]);
    }
    public void Dispose() => m_directory.Dispose();
}
