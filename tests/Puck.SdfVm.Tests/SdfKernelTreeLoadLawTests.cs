using Puck.Shaders;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>
/// A reload reads a kernel tree wherever it lies: a copy of the sources in a scratch directory, however deep, compiles
/// against the application's own headers (<see cref="ShaderIncludeDirectories.Of"/>) with every include found, because the
/// compile's snapshot lays each tree out below a short root of its own (<see cref="ShaderCompiler.SnapshotLayoutBudget"/>).
/// </summary>
public sealed class SdfKernelTreeLoadLawTests {
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void AKernelTreeCopiedUnderAScratchDirectoryCompilesWhereverItLies(bool deep) {
        Assert.SkipWhen(
            condition: (new ShaderToolchain().Locate(name: ShaderCompiler.DxcTool) is null),
            reason: "DXC is required to compile a kernel."
        );
        using var scratch = new TemporaryDirectory(prefix: "puck-reload-");
        var root = (deep
            ? Path.Combine(paths: [scratch.RootPath, .. Enumerable.Range(start: 0, count: 14).Select(selector: static index => $"scratch{index:D2}xxxx")])
            : scratch.RootPath);
        var tree = SdfKernelSet.SourceTree(checkout: Path.Combine(path1: root, path2: "ab"));
        var kernel = SdfKernel.BloomDown;
        var stem = $"{SdfKernelSet.StemOf(kernel: kernel)}.comp";

        // Every source and header of the deployed tree, and only the one kernel's entry point among the sources.
        foreach (var file in Directory.EnumerateFiles(path: SdfKernelSet.DeployedTree, searchPattern: "*.hlsl*", searchOption: SearchOption.AllDirectories)) {
            var name = Path.GetFileName(path: file);

            if (name.EndsWith(value: ".comp.hlsl", comparisonType: StringComparison.Ordinal) && !string.Equals(a: name, b: $"{stem}.hlsl", comparisonType: StringComparison.Ordinal)) { continue; }

            var copy = Path.Combine(path1: tree, path2: Path.GetRelativePath(path: file, relativeTo: SdfKernelSet.DeployedTree));

            _ = Directory.CreateDirectory(path: Path.GetDirectoryName(path: copy)!);
            File.Copy(destFileName: copy, sourceFileName: file);
        }

        var target = (OperatingSystem.IsWindows() ? ShaderTarget.Dxil : ShaderTarget.Spirv);
        using var load = SdfKernelTreeLoad.Start(
            compiler: new ShaderCompiler(cacheDirectory: Path.Combine(path1: scratch.RootPath, path2: "cache")),
            directory: SdfKernelSet.PassesDirectory(tree: tree),
            target: target
        );

        load.WaitFinished(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Null(@object: load.FailureOf());
        Assert.Contains(collection: load.TakeReady(), filter: ready => (ready.Kernel == kernel));
    }
}
