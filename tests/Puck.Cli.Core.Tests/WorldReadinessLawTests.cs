using System.Diagnostics;
using System.Globalization;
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
        Assert.Empty(BakeReservations.Among(root: root, running: running));
    }

    // Each bake a ready World begins reserves its share of a whole cold bake the moment its start line is read, and releases
    // it when that residency's done line lands; the World stays ready and its profile stays warm throughout.
    [Fact]
    public void AReadyWorldsBakeIsReservedFromItsStartLineToItsDoneLine() {
        using var checkout = new TemporaryDirectory();

        GitScratchCheckout.Initialize(repository: checkout.RootPath);
        using var process = Process.GetCurrentProcess();
        var root = Path.Combine(path1: checkout.RootPath, path2: ".claude/leases");
        var key = (process.Id, ProcessInspection.StartTicks(processId: process.Id));
        var running = new Dictionary<int, long> { [key.Id] = key.Item2 };
        var warm = new HostStartProfile(Kind: HostStartKind.WindowedWorld);
        var readiness = WorldReadiness.For(process: process, opensDevice: true, checkout: checkout.RootPath, profile: warm);
        double? Share() => (BakeReservations.Among(root: root, running: running).TryGetValue(key: key, value: out var share) ? share : null);

        readiness.Observe(line: "[engine: ready at tick 1]", stdout: false);

        // A bake that only loads stored meshes reserves nothing.
        readiness.Observe(line: "[sdf.mesh-bake] start residency=a residency-id=r1 groups=8 baking=0 loading=8", stdout: false);
        Assert.Null(Share());

        readiness.Observe(line: "[sdf.mesh-bake] start residency=a residency-id=r2 groups=8 baking=2 loading=6 cause=resample", stdout: false);
        Assert.Equal(expected: 0.25, actual: Share());
        readiness.Observe(line: "[sdf.mesh-bake] start residency=b residency-id=r3 groups=4 baking=4 loading=0 cause=program", stdout: false);
        Assert.Equal(expected: 1.25, actual: Share());

        readiness.Observe(line: "[sdf.mesh-bake] done residency=a residency-id=r2 groups=8 meshes=2", stdout: false);
        Assert.Equal(expected: 1.0, actual: Share());
        readiness.Observe(line: "[sdf.mesh-bake] done residency=b residency-id=r3 groups=4 meshes=4", stdout: false);
        Assert.Null(Share());
        Assert.Equal(expected: (true, warm), actual: (readiness.Ready, StartProfiles.Among(root: root, running: running)[key]));
    }

    // Work that joins a running bake prints a grow line with the bake's whole count so far, which replaces its residency's
    // one entry rather than adding a second; the bake's one done line releases all of it.
    [Fact]
    public void AGrowLineReplacesItsResidencysReservationWithTheBakesWholeCount() {
        using var checkout = new TemporaryDirectory();

        GitScratchCheckout.Initialize(repository: checkout.RootPath);
        using var process = Process.GetCurrentProcess();
        var root = Path.Combine(path1: checkout.RootPath, path2: ".claude/leases");
        var key = (process.Id, ProcessInspection.StartTicks(processId: process.Id));
        var running = new Dictionary<int, long> { [key.Id] = key.Item2 };
        var readiness = WorldReadiness.For(process: process, opensDevice: true, checkout: checkout.RootPath, profile: new HostStartProfile(Kind: HostStartKind.WindowedWorld));
        double? Share() => (BakeReservations.Among(root: root, running: running).TryGetValue(key: key, value: out var share) ? share : null);

        readiness.Observe(line: "[engine: ready at tick 1]", stdout: false);
        readiness.Observe(line: "[sdf.mesh-bake] start residency=a residency-id=r1 groups=8 baking=2 loading=6 cause=resample", stdout: false);
        Assert.Equal(expected: 0.25, actual: Share());

        readiness.Observe(line: "[sdf.mesh-bake] grow residency=a residency-id=r1 groups=8 baking=6 added=4 cause=resample", stdout: false);
        Assert.Equal(expected: 0.75, actual: Share());

        readiness.Observe(line: "[sdf.mesh-bake] done residency=a residency-id=r1 groups=8 meshes=6", stdout: false);
        Assert.Null(Share());
    }
}
