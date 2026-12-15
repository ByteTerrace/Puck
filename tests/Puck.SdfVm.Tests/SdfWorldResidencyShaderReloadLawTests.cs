using System.Text.RegularExpressions;
using Puck.Hosting;
using Puck.Shaders;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>
/// Laws for <see cref="SdfWorldResidency.RequestShaderReload"/> over <see cref="FakeGpuDevice"/>, from a kernel tree on
/// disk, the build's own SPIR-V kernels: a tree whose kernel was compiled against another instruction set, beside this
/// host's own <c>isa/sdf-isa.hlsli</c>, or binds the program words and the frame's instance grid, or the cull bounds and
/// the views' dispatch arguments (two buffers of one shape), in each other's places, is refused by the interface check, the request reports it failed and the residency keeps rendering with its kernels;
/// a tree whose changed kernel reads this host's interface applies. A tree carries only the kernels it replaces, as
/// bytecode or as sources the reload compiles; a source that does not compile fails the request with its file and line.
/// </summary>
public sealed class SdfWorldResidencyShaderReloadLawTests {
    private const uint Extent = 32;

    [Fact]
    public void AReloadWhoseKernelsDoNotReadTheHostsInterfaceFailsAndTheResidencyKeepsItsKernels() {
        using var scratch = new TemporaryDirectory(prefix: "puck-test-");
        var root = scratch.RootPath;

        var gpu = new FakeGpuDevice();
        using var retirement = new SdfTestRetirement(gpu);
        var context = Context(gpu);
        var changed = SdfTestPipelines.Kernels(mask: 2);
        using var node = Node();

        node.ProduceFirstFrame(context: in context);

        foreach (var (kernels, reason) in ((ReadOnlySpan<(SdfKernelSet, string)>)[
            (changed.With(
                bytecode: SpirvEdits.Renamed(
                    from: ("passGroup" + SdfWorldInterfaces.FieldStamp),
                    module: changed[SdfKernel.MeshBakeMask].Span,
                    to: ("passGroup" + SdfIsaHlsl.StampOf(fingerprint: SdfIsaFingerprint.Field ^ 1U))
                ),
                kernel: SdfKernel.MeshBakeMask
            ), "stamped"),
            (changed.With(
                bytecode: SpirvEdits.BindingsSwapped(
                    first: SdfWorldPackage.ProgramWords,
                    module: changed[SdfKernel.MeshBake].Span,
                    second: SdfWorldPackage.InstanceMasks
                ),
                kernel: SdfKernel.MeshBake
            ), SdfWorldPackage.ProgramWords),
            (changed.With(
                bytecode: SpirvEdits.BindingsSwapped(
                    first: SdfWorldPackage.MeshBakeSamplesWritten,
                    module: changed[SdfKernel.MeshBake].Span,
                    second: ShaderWorkCounters.Buffer
                ),
                kernel: SdfKernel.MeshBake
            ), SdfWorldPackage.MeshBakeSamplesWritten),
        ])) {
            Tree(
                kernels: kernels,
                root: root
            );

            var refused = Reload(
                context: in context,
                node: node,
                root: root
            );

            Assert.Equal(expected: ("failed", 0L, 0), actual: (refused.State, refused.Generation, refused.ChangedPipelines));
            Assert.Contains(actualString: refused.Error, expectedSubstring: reason);
            Assert.True(condition: node.Produce(context: in context));
        }

        Tree(
            kernels: changed,
            root: root
        );

        var applied = Reload(
            context: in context,
            node: node,
            root: root
        );

        Assert.Equal(expected: ("applied", 1L, 1), actual: (applied.State, applied.Generation, applied.ChangedPipelines));
        Assert.True(condition: node.Produce(context: in context));
    }
    [Fact]
    public void ATreeCarriesTheKernelsItReplacesAsBytecodeOrAsSourcesTheReloadCompiles() {
        using var scratch = new TemporaryDirectory(prefix: "puck-test-");
        var root = scratch.RootPath;

        var gpu = new FakeGpuDevice();
        using var retirement = new SdfTestRetirement(gpu);
        var context = Context(gpu);
        var passes = SdfKernelSet.PassesDirectory(tree: root);
        var mask = Path.Combine(
            path1: passes,
            path2: $"{SdfKernelSet.StemOf(kernel: SdfKernel.MeshBakeMask)}.comp.hlsl"
        );
        using var node = Node();

        node.ProduceFirstFrame(context: in context);
        Directory.CreateDirectory(path: passes);

        var empty = Reload(
            context: in context,
            node: node,
            root: root
        );

        Assert.Equal(expected: ("failed", 0L), actual: (empty.State, empty.Generation));
        Assert.Contains(actualString: empty.Error, expectedSubstring: "carries no kernel");

        // The changed bake mask alone: every other kernel keeps its bytecode.
        File.WriteAllBytes(
            bytes: SdfTestPipelines.Kernels(mask: 2)[SdfKernel.MeshBakeMask].ToArray(),
            path: Path.Combine(
                path1: passes,
                path2: $"{SdfKernelSet.StemOf(kernel: SdfKernel.MeshBakeMask)}.comp.spv"
            )
        );

        var bytecode = Reload(
            context: in context,
            node: node,
            root: root
        );

        Assert.Equal(expected: ("applied", 1L, 1), actual: (bytecode.State, bytecode.Generation, bytecode.ChangedPipelines));

        // A bake mask source in its place: the reload compiles it, replacing the bytecode it already installed.
        File.Delete(path: Path.Combine(path1: passes, path2: $"{SdfKernelSet.StemOf(kernel: SdfKernel.MeshBakeMask)}.comp.spv"));
        File.WriteAllText(
            contents: MaskSource(body: "sdfInstanceMasksRW[0] = passGroup.extent.x;"),
            path: mask
        );

        var compiled = Reload(
            context: in context,
            node: node,
            root: root
        );

        Assert.Equal(expected: ("applied", 2L, 1), actual: (compiled.State, compiled.Generation, compiled.ChangedPipelines));

        File.WriteAllText(
            contents: MaskSource(body: "sdfInstanceMasksRW[0] = passGroup.extent.w;"),
            path: mask
        );

        var broken = Reload(
            context: in context,
            node: node,
            root: root
        );

        Assert.Equal(expected: ("failed", 2L), actual: (broken.State, broken.Generation));
        Assert.Contains(actualString: broken.Error, expectedSubstring: $"{Path.GetFileName(path: mask)}:5:");
        Assert.True(condition: node.Produce(context: in context));
    }

    // A tuning constant retuned in the renderer's generated include moves no stamp, so the kernel compiled from the
    // retuned source reads this host's interface: the reload applies it and the pipeline's bytecode is the retuned one.
    // The irradiance gather's constant is read by the probe lookup's gathers kernel, the one kernel that gathers the volume:
    // the lookup itself resolves what the history kept and leaves every miss to it.
    [Fact]
    public void AReloadOfKernelsRetunedByATuningConstantApplies() {
        using var scratch = new TemporaryDirectory(prefix: "puck-test-");
        var source = RepositoryPaths.Resolve(relativePath: SdfKernelInterfaces.KernelDirectory);
        var tree = Path.Combine(path1: scratch.RootPath, path2: "Sdf");
        var views = $"{SdfKernelSet.StemOf(kernel: SdfKernel.ViewsProbeGathers)}.comp.hlsl";

        foreach (var file in Directory.EnumerateFiles(path: source, searchPattern: "*.hls*", searchOption: SearchOption.AllDirectories)) {
            var relative = Path.GetRelativePath(relativeTo: source, path: file);

            if (relative.StartsWith(value: "passes", comparisonType: StringComparison.Ordinal) && relative.EndsWith(value: ".comp.hlsl", comparisonType: StringComparison.Ordinal) && (Path.GetFileName(path: relative) != views)) {
                continue;
            }

            _ = Directory.CreateDirectory(path: Path.GetDirectoryName(path: Path.Combine(path1: tree, path2: relative))!);
            File.Copy(destFileName: Path.Combine(path1: tree, path2: relative), overwrite: true, sourceFileName: file);
        }

        var render = Path.Combine(path1: tree, path2: "isa", path3: SdfRenderHlsl.FileName);
        var retuned = Regex.Replace(
            input: SdfRenderHlsl.Generate(),
            pattern: @"(SDF_MESH_IRRADIANCE_BEHIND_SHARE\s+)\S+",
            replacement: "${1}0.0625"
        );

        Assert.NotEqual(actual: retuned, expected: SdfRenderHlsl.Generate());
        File.WriteAllText(contents: retuned, path: render);

        var gpu = new FakeGpuDevice();
        using var retirement = new SdfTestRetirement(gpu);
        var context = Context(gpu);
        using var node = Node();

        node.ProduceFirstFrame(context: in context);

        var applied = Reload(
            context: in context,
            node: node,
            root: tree
        );

        Assert.Equal(expected: ("applied", 1L, 1), actual: (applied.State, applied.Generation, applied.ChangedPipelines));
        Assert.True(condition: node.Produce(context: in context));
    }

    // A bake mask kernel that reads this host's bake interface and runs one statement, on its fifth line.
    private static string MaskSource(string body) =>
        $$"""
        #include "{{RepositoryPaths.Resolve(relativePath: SdfKernelInterfaces.KernelDirectory).Replace(newChar: '/', oldChar: '\\')}}/isa/sdf-mesh-bake.interface.hlsli"

        [numthreads(1, 1, 1)]
        void CSMain() {
            {{body}}
        }
        """;
    private static FrameContext Context(FakeGpuDevice gpu) => SdfTestFrames.Context(device: gpu, extent: Extent);
    private static SdfWorldResidency Node() {
        return new SdfWorldResidency(
            frameSource: new FixedFrameSource(frame: SdfTestFrames.Of(program: SdfTestFrames.UnitSphere(), extent: Extent)),
            height: Extent,
            kernels: SdfTestPipelines.Kernels(mask: 1),
            name: "world",
            pipelines: SdfTestPipelines.Cache(),
            width: Extent
        );
    }
    // Requests a reload of the tree and produces frames until it finishes.
    private static SdfShaderReloadStatus Reload(in FrameContext context, SdfWorldResidency node, string root) {
        var copy = context;

        Assert.True(condition: node.RequestShaderReload(
            compiler: new ShaderCompiler(cacheDirectory: Path.Combine(path1: Path.GetTempPath(), path2: "puck-test-shader-cache")),
            tree: root
        ));
        node.Until(
            step: () => {
                _ = node.Produce(context: in copy);

                return (node.ShaderReloadStatus.State != "pending");
            },
            reason: () => $"the reload is still {node.ShaderReloadStatus.State}"
        );

        return node.ShaderReloadStatus;
    }
    // Writes a kernel tree under the root: a kernel set's SPIR-V in its passes directory, and this host's own generated
    // instruction-set include beside it, which a reload never reads: kernels carry their instruction set themselves.
    private static void Tree(SdfKernelSet kernels, string root) {
        var passes = Directory.CreateDirectory(path: SdfKernelSet.PassesDirectory(tree: root)).FullName;
        var isa = Directory.CreateDirectory(path: Path.Combine(path1: root, path2: "isa")).FullName;

        foreach (var kernel in SdfKernelSet.Kernels) {
            File.WriteAllBytes(
                bytes: kernels[kernel].ToArray(),
                path: Path.Combine(
                    path1: passes,
                    path2: $"{SdfKernelSet.StemOf(kernel: kernel)}.comp.spv"
                )
            );
        }

        File.WriteAllText(
            contents: SdfIsaHlsl.Generate(),
            path: Path.Combine(path1: isa, path2: SdfIsaHlsl.FileName)
        );
    }

}
