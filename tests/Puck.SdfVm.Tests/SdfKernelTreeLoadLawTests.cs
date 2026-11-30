using Puck.Shaders;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>
/// A reload reads a kernel tree wherever it lies: a copy of the sources in a scratch directory, however deep, compiles with
/// every include found, because the compile's snapshot lays each tree out below a short root of its own
/// (<see cref="ShaderCompiler.SnapshotLayoutBudget"/>). Its shared headers are the tree's own when it has a checkout's
/// shape, a <c>src/Puck.Shaders/Assets/Shaders</c> beside its <c>src/Puck.SdfVm</c>, and the running application's otherwise
/// (<see cref="ShaderIncludeDirectories.Of"/>).
/// </summary>
public sealed class SdfKernelTreeLoadLawTests {
    private const SdfKernel Subject = SdfKernel.BloomDown;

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
        var tree = CopyKernelTree(checkout: Path.Combine(path1: root, path2: "ab"));
        var kernelSource = Path.Combine(path1: SdfKernelSet.PassesDirectory(tree: tree), path2: $"{Stem}.hlsl");

        // No sibling headers: the application's own are used.
        Assert.Equal(expected: [Path.Combine(path1: AppContext.BaseDirectory, path2: "Assets", path3: "Shaders")], actual: ShaderIncludeDirectories.Of(sourcePath: kernelSource));


        var (ready, failure) = Load(scratch: scratch, tree: tree);

        Assert.Null(@object: failure);
        Assert.Contains(collection: ready, filter: kernel => (kernel == Subject));
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void AKernelTreeWithACheckoutsShapeCompilesAgainstItsOwnSharedHeaders(bool edited) {
        Assert.SkipWhen(
            condition: (new ShaderToolchain().Locate(name: ShaderCompiler.DxcTool) is null),
            reason: "DXC is required to compile a kernel."
        );
        using var scratch = new TemporaryDirectory(prefix: "puck-reload-");
        var checkout = Path.Combine(path1: scratch.RootPath, path2: "ab");
        var tree = CopyKernelTree(checkout: checkout);
        var kernelSource = Path.Combine(path1: SdfKernelSet.PassesDirectory(tree: tree), path2: $"{Stem}.hlsl");
        var applicationShaders = Path.Combine(path1: AppContext.BaseDirectory, path2: "Assets", path3: "Shaders");

        // The shared header the kernel includes, which the sibling copy carries, edited in the one that must be read.
        var included = ShaderSourceClosure.Collect(
            includeDirectories: ShaderIncludeDirectories.Of(sourcePath: kernelSource),
            limits: ShaderSourceLimits.Default,
            sources: [(kernelSource, File.ReadAllText(path: kernelSource))]
        ).Includes.Select(selector: static include => include.Path).First(predicate: static path => path.Contains(value: $"{Path.DirectorySeparatorChar}{ShaderIncludeDirectories.SharedDirectoryName}{Path.DirectorySeparatorChar}"));
        var relative = Path.GetRelativePath(path: included, relativeTo: applicationShaders);
        var sibling = Path.Combine(path1: checkout, path2: ShaderIncludeDirectories.CheckoutDirectory);

        foreach (var file in Directory.EnumerateFiles(path: Path.Combine(path1: applicationShaders, path2: ShaderIncludeDirectories.SharedDirectoryName), searchPattern: "*", searchOption: SearchOption.AllDirectories)) {
            var copy = Path.Combine(path1: sibling, path2: Path.GetRelativePath(path: file, relativeTo: applicationShaders));

            _ = Directory.CreateDirectory(path: Path.GetDirectoryName(path: copy)!);
            File.Copy(destFileName: copy, sourceFileName: file);
        }

        var siblingHeader = Path.Combine(path1: sibling, path2: relative);

        if (edited) { File.AppendAllText(contents: "\n#error the sibling header is the one compiled\n", path: siblingHeader); }

        Assert.Equal(expected: [Path.GetFullPath(path: sibling)], actual: ShaderIncludeDirectories.Of(sourcePath: kernelSource));

        var (ready, failure) = Load(scratch: scratch, tree: tree);

        if (edited) {
            Assert.NotNull(@object: failure);
            Assert.Contains(expectedSubstring: Path.GetFullPath(path: siblingHeader), actualString: failure, comparisonType: StringComparison.OrdinalIgnoreCase);
            Assert.Contains(expectedSubstring: "the sibling header is the one compiled", actualString: failure);
        } else {
            Assert.Null(@object: failure);
            Assert.Contains(collection: ready, filter: kernel => (kernel == Subject));
        }
    }

    private static string Stem => $"{SdfKernelSet.StemOf(kernel: Subject)}.comp";

    // Every source and header of the deployed tree below a checkout's src/Puck.SdfVm, and only the one kernel's entry point
    // among the sources; returns the tree.
    private static string CopyKernelTree(string checkout) {
        var tree = SdfKernelSet.SourceTree(checkout: checkout);

        foreach (var file in Directory.EnumerateFiles(path: SdfKernelSet.DeployedTree, searchPattern: "*.hlsl*", searchOption: SearchOption.AllDirectories)) {
            var name = Path.GetFileName(path: file);

            if (name.EndsWith(value: ".comp.hlsl", comparisonType: StringComparison.Ordinal) && !string.Equals(a: name, b: $"{Stem}.hlsl", comparisonType: StringComparison.Ordinal)) { continue; }

            var copy = Path.Combine(path1: tree, path2: Path.GetRelativePath(path: file, relativeTo: SdfKernelSet.DeployedTree));

            _ = Directory.CreateDirectory(path: Path.GetDirectoryName(path: copy)!);
            File.Copy(destFileName: copy, sourceFileName: file);
        }

        return tree;
    }
    private static (IReadOnlyList<SdfKernel> Ready, string? Failure) Load(TemporaryDirectory scratch, string tree) {
        using var load = SdfKernelTreeLoad.Start(
            compiler: new ShaderCompiler(cacheDirectory: Path.Combine(path1: scratch.RootPath, path2: "cache")),
            directory: SdfKernelSet.PassesDirectory(tree: tree),
            target: (OperatingSystem.IsWindows() ? ShaderTarget.Dxil : ShaderTarget.Spirv)
        );

        load.WaitFinished(cancellationToken: TestContext.Current.CancellationToken);
        return ([.. load.TakeReady().Select(selector: static ready => ready.Kernel)], load.FailureOf());
    }
}
