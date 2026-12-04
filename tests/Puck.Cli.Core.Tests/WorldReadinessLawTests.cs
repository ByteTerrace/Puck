using System.Diagnostics;
using System.Globalization;
using Puck.Hosting;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Core.Tests;

/// <summary>A failed readiness mark stays retryable until a later readiness report publishes it.</summary>
public sealed class WorldReadinessLawTests {
    [Fact]
    public void AnUnwritableMarkDirectoryIsRetriedOnTheNextReadinessLine() {
        using var checkout = new TemporaryDirectory();

        GitScratchCheckout.Initialize(repository: checkout.RootPath);
        using var process = Process.GetCurrentProcess();
        var folder = checkout.PathOf(name: ".claude/leases/world-ready");

        Directory.CreateDirectory(path: Path.GetDirectoryName(path: folder)!);
        File.WriteAllText(contents: "blocks directory creation", path: folder);
        var readiness = WorldReadiness.For(process: process, opensDevice: true, checkout: checkout.RootPath);
        var mark = Path.Combine(path1: folder, path2: string.Create(provider: CultureInfo.InvariantCulture,
            handler: $"{process.Id}-{ProcessInspection.StartTicks(processId: process.Id)}"));

        readiness.Observe(line: "[engine: ready at tick 1]", stdout: false);
        Assert.False(condition: readiness.Ready);
        Assert.False(condition: File.Exists(path: mark));

        File.Delete(path: folder);
        readiness.Observe(line: "[bakes: settled at tick 2]", stdout: false);
        Assert.True(condition: readiness.Ready);
        Assert.True(condition: File.Exists(path: mark));
    }

    // The launch records the profile it expects of a World, and the World's own report of baking meshes makes its store cold,
    // so the peak the bake reaches is learned under the cold profile whatever the launch predicted.
    [Fact]
    public void AWorldThatReportsBakingMarksItsProfileCold() {
        using var checkout = new TemporaryDirectory();

        GitScratchCheckout.Initialize(repository: checkout.RootPath);
        using var process = Process.GetCurrentProcess();
        var root = Path.Combine(path1: checkout.RootPath, path2: ".claude/leases");
        var running = new Dictionary<int, long> { [process.Id] = ProcessInspection.StartTicks(processId: process.Id) };
        var warm = new HostStartProfile(Kind: HostStartKind.WindowedWorld, Device: "vulkan");
        var readiness = WorldReadiness.For(process: process, opensDevice: true, checkout: checkout.RootPath, profile: warm);

        Assert.Equal(expected: warm, actual: StartProfiles.Among(root: root, running: running)[(process.Id, running[process.Id])]);

        // A boot that loads every mesh it needs bakes none.
        readiness.Observe(line: "[sdf.mesh-bake] start residency=a groups=4 baking=0 loading=4 shared=0", stdout: false);
        Assert.Equal(expected: warm, actual: StartProfiles.Among(root: root, running: running)[(process.Id, running[process.Id])]);

        // A bake begun before ready reserves nothing of its own: the growth toward the expected peak covers it.
        readiness.Observe(line: "[sdf.mesh-bake] start residency=a residency-id=r1 groups=4 baking=3 loading=1 shared=0", stdout: false);
        Assert.Equal(expected: warm.Cold, actual: StartProfiles.Among(root: root, running: running)[(process.Id, running[process.Id])]);
        Assert.Empty(HostPromises.Among(root: root, running: running));
    }

    // A World's promise line records exactly the bytes it names, the latest replacing the last; a promise of nothing reads as
    // none. Bake lines reserve nothing, before or after ready: the World's account prices its bake and promises what it admits.
    [Fact]
    public void AWorldsPromiseLineRecordsTheBytesItNamesAndBakeLinesReserveNothing() {
        using var checkout = new TemporaryDirectory();

        GitScratchCheckout.Initialize(repository: checkout.RootPath);
        using var process = Process.GetCurrentProcess();
        var root = Path.Combine(path1: checkout.RootPath, path2: ".claude/leases");
        var key = (process.Id, ProcessInspection.StartTicks(processId: process.Id));
        var running = new Dictionary<int, long> { [key.Id] = key.Item2 };
        var warm = new HostStartProfile(Kind: HostStartKind.WindowedWorld);
        var readiness = WorldReadiness.For(process: process, opensDevice: true, checkout: checkout.RootPath, profile: warm);
        long? Promised() => (HostPromises.Among(root: root, running: running).TryGetValue(key: key, value: out var bytes) ? bytes : null);

        readiness.Observe(line: "[engine: ready at tick 1]", stdout: false);
        readiness.Observe(line: "[sdf.mesh-bake] start residency=a residency-id=r1 groups=8 baking=2 loading=6 cause=resample", stdout: false);
        Assert.Null(Promised());

        readiness.Observe(line: Puck.Hosting.Jobs.MemoryPromiseLine.Of(bytes: 3_000_000_000L), stdout: false);
        Assert.Equal(expected: 3_000_000_000L, actual: Promised());
        readiness.Observe(line: Puck.Hosting.Jobs.MemoryPromiseLine.Of(bytes: 70_000_000L), stdout: false);
        Assert.Equal(expected: 70_000_000L, actual: Promised());
        readiness.Observe(line: Puck.Hosting.Jobs.MemoryPromiseLine.Of(bytes: 0L), stdout: false);
        Assert.Null(Promised());
        Assert.Equal(expected: (true, warm), actual: (readiness.Ready, StartProfiles.Among(root: root, running: running)[key]));
    }
}
