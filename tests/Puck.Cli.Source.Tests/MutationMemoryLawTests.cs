using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using Puck.Cli.Analysis;
using Xunit;

namespace Puck.Cli.Source.Tests;

// Synthetic child allocators and a reduced recorded TRX prove that a runaway mutant host stops promptly within its memory
// bound while normal hosts finish cleanly and keep headroom.
public sealed class MutationMemoryLawTests {
    private const long LimitBytes = (256L * 1024 * 1024);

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
    public async Task ANormalTestHostSucceedsUnderTheMemoryLimit() {
        var run = await RunChildAsync(
            memoryLimitBytes: LimitBytes,
            method: nameof(BoundedControlChild)
        );

        Assert.Empty(collection: run.Failed);
        Assert.Single(collection: run.Executed);
        if (OperatingSystem.IsWindows()) {
            Assert.NotNull(@object: run.PeakCommitMb);
            Assert.InRange(actual: run.PeakCommitMb!.Value, high: 256.0, low: 1.0);
        }
    }

    [Theory]
    [InlineData(CliTestRun.TestsFailed)]
    [InlineData(CliTestRun.ZeroTests)]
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
    public void RunawayManagedAllocatorChild() {
        var chunks = new List<byte[]>();

        for (var index = 0; (index < 4096); index++) {
            var chunk = new byte[1024 * 1024];

            chunk[0] = (byte)index;
            chunk[^1] = 1;
            chunks.Add(item: chunk);
        }
        GC.KeepAlive(obj: chunks);
    }

    [Fact(Explicit = true)]
    public void RunawayNativeAllocatorChild() {
        const int ChunkBytes = (4 * 1024 * 1024);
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
    public void BoundedControlChild() {
        var buffer = new byte[64 * 1024];

        buffer[0] = 42;
        Assert.Equal(expected: 42, actual: buffer[0]);
    }

    private static Task<MutationRun> RunChildAsync(string method, long memoryLimitBytes) {
        var assembly = typeof(MutationMemoryLawTests).Assembly;
        var directory = Path.GetDirectoryName(path: assembly.Location)!;
        var suite = assembly.GetName().Name!;
        var fullName = $"{typeof(MutationMemoryLawTests).FullName}.{method}";

        return MutationRun.ReadAsync(
            cancellationToken: TestContext.Current.CancellationToken,
            control: false,
            directory: directory,
            environment: MutateCommand.HostEnvironment(active: null, hits: null, memoryLimitBytes: memoryLimitBytes, temporary: Path.GetTempPath()),
            explicitOnly: true,
            memoryLimitBytes: memoryLimitBytes,
            methods: [fullName],
            suite: suite,
            timeout: TimeSpan.FromSeconds(seconds: 30)
        );
    }
}
