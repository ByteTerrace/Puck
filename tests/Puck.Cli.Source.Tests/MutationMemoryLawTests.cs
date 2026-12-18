using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Puck.Abstractions;
using Puck.Cli.Analysis;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Source.Tests;

// Synthetic child allocators and a reduced recorded TRX prove that a runaway mutant host stops promptly within its memory
// bound while normal hosts finish cleanly and keep headroom.
public sealed class MutationMemoryLawTests {
    // The real child fits a small inherited heap. The arithmetic law covers multi-gigabyte suites.
    private const int PayloadMebibytes = 64;
    private const long LimitBytes = ((256L * 1024) * 1024);

    [Fact]
    public async Task ARunawayManagedMutantEndsPromptlyWithMemoryLimitWhileKeepingHeadroom() {
        var watch = Stopwatch.StartNew();
        var refused = await Assert.ThrowsAsync<MutationMemoryLimitException>(testCode: () => RunChildAsync(
            memoryLimitBytes: LimitBytes,
            method: nameof(RunawayManagedAllocatorChild)
        ));

        watch.Stop();

        Assert.True(condition: (watch.Elapsed < TimeSpan.FromSeconds(seconds: 15)), userMessage: $"took {watch.Elapsed}");
        Assert.NotEmpty(collection: refused.Message);
    }
    [Fact]
    public void TheLimitIsWhatTheHealthySuiteHeldTwiceOverAndNeverLess() {
        Assert.Null(@object: MutateCommand.MemoryLimitFor(peakCommitMb: null));
        Assert.Equal(actual: MutateCommand.MemoryLimitFor(peakCommitMb: 100), expected: ((456L * 1024) * 1024));
        // No ceiling stands above it: a suite that holds much is given more.
        Assert.Equal(actual: MutateCommand.MemoryLimitFor(peakCommitMb: 30_000), expected: ((60_256L * 1024) * 1024));
    }
    // The measure, the same suite under the limit it gives, and an edit that runs away under that same limit.
    [Fact]
    public async Task AMeasuredChildPassesUnderItsOwnLimitAndARunawayStillEndsAlone() {
        // A control inherits the caller's heap budget before the runner has a measurement to size it by.
        var measured = await RunChildAsync(memoryLimitBytes: null, method: nameof(HealthyAllocatorChild),
            inherited: MutateCommand.HostEnvironment(active: null, hits: null, memoryLimitBytes: LimitBytes));

        Assert.Single(collection: measured.Executed);
        Assert.Empty(collection: measured.Failed);
        Assert.NotNull(@object: measured.PeakCommitMb);
        Assert.True(condition: (measured.PeakCommitMb.Value >= PayloadMebibytes));
        var limit = MutateCommand.MemoryLimitFor(peakCommitMb: measured.PeakCommitMb);

        _ = await Assert.ThrowsAsync<MutationMemoryLimitException>(testCode: () => RunChildAsync(memoryLimitBytes: limit, method: nameof(RunawayManagedAllocatorChild)));
        // The same parent can launch a healthy host under the same limit even after the runaway died.
        var healthy = await RunChildAsync(memoryLimitBytes: limit, method: nameof(HealthyAllocatorChild));

        Assert.Equal(measured.Executed, healthy.Executed);
        Assert.Empty(collection: healthy.Failed);
    }
    [Fact]
    public async Task ARunawayNativeMutantEndsPromptlyAtTheJobMemoryLimit() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows job memory limits enforce unmanaged commit caps."); }

        var watch = Stopwatch.StartNew();
        var refused = await Assert.ThrowsAsync<MutationMemoryLimitException>(testCode: () => RunChildAsync(
            memoryLimitBytes: LimitBytes,
            method: nameof(RunawayNativeAllocatorChild)
        ));

        watch.Stop();

        Assert.True(condition: (watch.Elapsed < TimeSpan.FromSeconds(seconds: 15)), userMessage: $"took {watch.Elapsed}");
        Assert.Contains(expectedSubstring: "exceeded memory limit", actualString: refused.Message);
    }
    [Fact]
    public async Task AHostCanUseItsOwnGitRepositoryButDroppingTheRepositoryCannotReachTheCaller() {
        using var outer = new TemporaryDirectory();
        var initialized = await ChildProcess.RunAsync(fileName: "git", arguments: ["-C", outer.RootPath, "init", "--quiet"],
            removeEnvironmentPrefix: "GIT_", cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(0, initialized.ExitCode);
        var config = outer.PathOf(name: ".git/config");
        var before = File.ReadAllBytes(path: config);
        var run = await RunChildAsync(
            inherited: new Dictionary<string, string?> {
                ["GIT_DIR"] = outer.PathOf(name: ".git"),
                ["GIT_WORK_TREE"] = outer.RootPath,
                ["GIT_CONFIG_GLOBAL"] = outer.WriteText(name: "global", text: "[fixture]\n global = inherited\n"),
                ["GIT_CONFIG_SYSTEM"] = outer.WriteText(name: "system", text: "[fixture]\n system = inherited\n"),
                ["GIT_CONFIG_COUNT"] = "1",
                ["GIT_CONFIG_KEY_0"] = "fixture.override",
                ["GIT_CONFIG_VALUE_0"] = "inherited",
            },
            memoryLimitBytes: LimitBytes,
            method: nameof(BoundedControlChild)
        );

        Assert.Equal(before, File.ReadAllBytes(path: config));
        Assert.Empty(collection: run.Failed);
        Assert.Single(collection: run.Executed);
        if (OperatingSystem.IsWindows()) {
            Assert.NotNull(@object: run.PeakCommitMb);
            Assert.InRange(actual: run.PeakCommitMb!.Value, high: 256.0, low: 1.0);
        }
    }
    // The report a host was writing when its memory ran out is no report: reading it as one blamed the XML, and the edit
    // that ran away was counted as a host error.
    [Theory]
    [InlineData("")]
    [InlineData("<TestRun xmlns=\"http://microsoft.com/schemas/VisualStudio/TeamTest/2010\"><Results>")]
    public void AReportTheHostDidNotFinishIsNone(string written) {
        using var directory = new TemporaryDirectory();

        Assert.Null(@object: MutationRun.ReadReport(path: directory.WriteText(name: "run.trx", text: written)));
        Assert.Null(@object: MutationRun.ReadReport(path: directory.PathOf(name: "absent.trx")));
        Assert.NotNull(@object: MutationRun.ReadReport(path: directory.WriteText(name: "whole.trx", text: "<TestRun />")));
    }
    [InlineData(CliTestRun.TestsFailed)]
    [InlineData(CliTestRun.ZeroTests)]
    [Theory]
    public void AnOutOfMemoryFailureInTrxIsRecordedAsMemoryLimit(int exit) {
        // Reduced from RunawayManagedAllocatorChild on .NET 11. MTP printed "Zero tests ran" and exited 8.
        var report = XDocument.Parse(text: """
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
              <TestDefinitions>
                <UnitTest id="1">
                  <TestMethod className="Puck.Cli.Source.Tests.MutationMemoryLawTests" name="RunawayManagedAllocatorChild" />
                </UnitTest>
              </TestDefinitions>
              <Results>
                <UnitTestResult testId="1" testName="Puck.Cli.Source.Tests.MutationMemoryLawTests.RunawayManagedAllocatorChild" outcome="Failed">
                  <Output>
                    <ErrorInfo>
                      <Message>System.OutOfMemoryException : Exception of type 'System.OutOfMemoryException' was thrown.</Message>
                    </ErrorInfo>
                  </Output>
                </UnitTestResult>
              </Results>
              <ResultSummary outcome="Failed"><Counters total="1" executed="1" failed="1" error="1" /></ResultSummary>
            </TestRun>
            """);
        var refused = Assert.Throws<MutationMemoryLimitException>(testCode: () => MutationRun.Read(exit: exit, milliseconds: 10, report: report));

        Assert.Equal(expected: [$"{typeof(MutationMemoryLawTests).FullName}.{nameof(RunawayManagedAllocatorChild)}"], actual: refused.Failed);
        // An assertion mentioning the exception must not turn a platform failure into a detection.
        report.Descendants().Single(predicate: node => (node.Name.LocalName == "Message")).Value = "Assert.Throws() Failure: Expected System.OutOfMemoryException";
        Assert.Throws<InvalidDataException>(testCode: () => MutationRun.Read(exit: CliTestRun.ZeroTests, milliseconds: 10, report: report));
    }
    [Fact(Explicit = true)]
    public void HealthyAllocatorChild() {
        var held = new byte[((PayloadMebibytes * 1024) * 1024)];

        for (var offset = 0; (offset < held.Length); offset += 4096) { held[offset] = 1; }
        Assert.Equal(actual: held[0], expected: 1);
        GC.KeepAlive(obj: held);
    }
    // Past any limit a healthy fixture here gives.
    [Fact(Explicit = true)]
    public void RunawayManagedAllocatorChild() {
        var chunks = new List<byte[]>();

        for (var index = 0; (index < 16_384); index++) {
            var chunk = new byte[(1024 * 1024)];

            chunk[0] = ((byte)index);
            chunk[^1] = 1;
            chunks.Add(item: chunk);
        }
        GC.KeepAlive(obj: chunks);
    }
    [Fact(Explicit = true)]
    public void RunawayNativeAllocatorChild() {
        const int ChunkBytes = ((4 * 1024) * 1024);
        var allocations = new List<nint>();

        for (var index = 0; (index < 1024); index++) {
            try {
                var block = Marshal.AllocHGlobal(cb: ChunkBytes);

                for (var offset = 0; (offset < ChunkBytes); offset += 4096) {
                    Marshal.WriteByte(ofs: offset, ptr: block, val: 1);
                }
                allocations.Add(item: block);
            } catch (OutOfMemoryException) {
                // Keep pressure alive briefly until the job watcher terminates the host.
                Thread.Sleep(millisecondsTimeout: 50);
            }
        }
        GC.KeepAlive(obj: allocations);
    }
    [Fact(Explicit = true)]
    public async Task BoundedControlChild() {
        var token = TestContext.Current.CancellationToken;
        // A synthetic git wrapper mutant drops both -C and its argument. Probe before the write so even a
        // broken runner cannot write to the developer's checkout when the law is run by itself.
        var probe = await ChildProcess.RunAsync(fileName: "git", arguments: ["rev-parse", "--git-dir"], cancellationToken: token);

        Assert.True(condition: (probe.ExitCode != 0), userMessage: $"git in {Environment.CurrentDirectory} reached {probe.Stdout}");
        var write = await ChildProcess.RunAsync(fileName: "git", arguments: ["config", "--local", "core.hooksPath", "wrong"], cancellationToken: token);

        Assert.NotEqual(0, write.ExitCode);
        using var scratch = new TemporaryDirectory();

        Assert.Equal(0, CliGit.Run(scratch.RootPath, "init", "--quiet").ExitCode);
        Assert.Equal(1, CliGit.Run(scratch.RootPath, "config", "--get-regexp", "^fixture\\.").ExitCode);
        Assert.Equal(0, CliGit.Run(scratch.RootPath, "config", "--local", "core.hooksPath", ".githooks").ExitCode);
        Assert.Equal(".githooks", CliGit.Run(scratch.RootPath, "config", "--local", "--get", "core.hooksPath").Stdout.Trim());
    }

    private static Task<MutationRun> RunChildAsync(string method, long? memoryLimitBytes, Dictionary<string, string?>? inherited = null) {
        var assembly = typeof(MutationMemoryLawTests).Assembly;
        var directory = Path.GetDirectoryName(path: assembly.Location)!;
        var suite = assembly.GetName().Name!;
        var fullName = $"{typeof(MutationMemoryLawTests).FullName}.{method}";
        var environment = MutateCommand.HostEnvironment(active: null, hits: null, memoryLimitBytes: memoryLimitBytes);

        foreach (var (key, value) in (inherited ?? [])) { environment[key] = value; }

        return MutationRun.ReadAsync(
            cancellationToken: TestContext.Current.CancellationToken,
            control: true,
            directory: directory,
            environment: environment,
            explicitOnly: true,
            memoryLimitBytes: memoryLimitBytes,
            methods: [fullName],
            suite: suite,
            timeout: TimeSpan.FromSeconds(seconds: 30)
        );
    }
}
