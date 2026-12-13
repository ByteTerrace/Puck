using Puck.Maths;
using Puck.Shaders;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

/// <summary>
/// The counted cost of an <c>sdf.world</c> pass's constant data, held to the generated interface: every pass block is
/// the world interface's pass block, which holds the view and frame values and no light or sky table, and each kernel
/// the build deploys binds the lights table and the sky's block and tables only when its pass reads them (the lights
/// views, the sky block and layers their evaluating passes, the coefficients
/// views alone, and the environment map its radiance readers), as its optimized bytecode reflects.
/// </summary>
public sealed class SdfPassBindingLawTests {
    // The views pass's kernels: the unsplit interpreter and its plain counterpart, and the binned shading kernel and its
    // plain counterpart. Each of a pass's variants reads what the pass reads; the binned filter and bins passes shade
    // nothing and read no light or sky table.
    private static readonly SdfKernel[] ViewsKernels = [SdfKernel.Views, SdfKernel.ViewsPlain, SdfKernel.ViewsShade, SdfKernel.ViewsShadePlain];
    private static readonly SdfKernel[] GlassKernels = [SdfKernel.Glass, SdfKernel.GlassPlain];
    // The composite's kernels: the full grid a diagnostic view composes, and the ordinary and deferred output tiles of a
    // final one, each reading what the composite reads. The survey before them classifies each output tile against the
    // sky's layers, so it reads the sky block and its layers alone.
    private static readonly SdfKernel[] CompositeKernels = [SdfKernel.Composite, SdfKernel.CompositeOrdinary, SdfKernel.CompositeDeferred];
    // The kernels each light and sky table is bound by, and no other.
    // The glass shading pass lights its highlights from the lights table, reflects the environment map and reads the
    // atmosphere's lanes of the sky block.
    // The probe lookup reads the lights table too: a slot drops a traced light that reaches none of the points its pixels
    // shade (sdfViewsProbesStoreSlot, sdfLightReachesBox); so does a binned view's filter pass, which decides each tile's
    // lights for the shade bins (sdfViewsTileLights). The views' and the glass's screen-space reflections read the sky
    // block and its environment for the air's in-scatter the composite added where a ray lands, which the history colour
    // does not hold. The resolve reads no sky: the composite applies the air.
    private static readonly SdfKernel[] ReflectionKernels = [SdfKernel.ViewsReflections, SdfKernel.ViewsReflectionsAnswer, SdfKernel.GlassReflections];
    private static readonly (string Table, SdfKernel[] Readers)[] Readers = [
        // The particle pass lights each particle by the scene's lights, the air's directional lights in the sky block and
        // the environment map overhead (sdfParticleIncident), and takes the air's transmittance from the sky block on the
        // way to the eye (sdf-particles.comp.hlsl).
        // The probe lookup's gathers resolve each miss's slot, which walks the lights as the lookup's own resolve does.
        (SdfKernelInterfaces.Lights, [SdfKernel.ViewsProbes, SdfKernel.GlassProbes, SdfKernel.ViewsProbeGathers, SdfKernel.GlassProbeGathers, SdfKernel.ViewsFilter, SdfKernel.Particles, SdfKernel.ParticlesPlain, .. GlassKernels, .. ViewsKernels]),
        (SdfKernelInterfaces.Sky, [SdfKernel.Sky, SdfKernel.CompositeSurvey, .. CompositeKernels, SdfKernel.SkyEnvironment, SdfKernel.Particles, SdfKernel.ParticlesPlain, .. ReflectionKernels, .. GlassKernels, .. ViewsKernels]),
        (SdfKernelInterfaces.SkyLayers, [SdfKernel.Sky, SdfKernel.CompositeSurvey, .. CompositeKernels, SdfKernel.SkyEnvironment, .. GlassKernels, .. ViewsKernels]),
        (SdfKernelInterfaces.SkyCoefficients, [.. GlassKernels, .. ViewsKernels]),
        (SdfKernelInterfaces.SkyEnvironment, [.. CompositeKernels, SdfKernel.SkyEnvironmentReduce, SdfKernel.SkyEnvironmentPublish, SdfKernel.Particles, SdfKernel.ParticlesPlain, .. ReflectionKernels, .. GlassKernels, .. ViewsKernels]),
    ];

    private static ShaderInterfaceGroupLayout Group(ShaderInterfaceLayout layout, ShaderInterfaceGroup group) =>
        layout.Groups.Single(predicate: candidate => (candidate.Group == group));
    // The 16-aligned byte length of a pass block holding the extent and the package's pass-block values in ordinal name
    // order, with each member aligned by the interface layout rule.
    private static uint PassBlockBytes(IReadOnlyList<ShaderInterfaceMember> values) {
        const uint RowBytes = 16;
        var cursor = ShaderValueType.Uint2.SizeBytes();

        foreach (var member in values.OrderBy(comparer: StringComparer.Ordinal, keySelector: static member => member.Name)) {
            var type = member.Type!.Value;
            var length = (member.Length ?? 0u);
            var alignment = ((length != 0u)
                ? RowBytes
                : type.ComponentCount() switch {
                    1 => 4u,
                    2 => 8u,
                    _ => RowBytes,
                });
            var offset = cursor.AlignUp(alignment: alignment);

            cursor = (offset + ((length != 0u)
                ? (length * RowBytes)
                : type.SizeBytes()));
        }

        return cursor.AlignUp(alignment: RowBytes);
    }

    [Fact]
    public void ThePassBlockIsTheGeneratedBlockAndCarriesNoLightOrSkyTable() {
        var pass = Group(group: ShaderInterfaceGroup.Pass, layout: SdfWorldInterfaces.WorldLayout);
        var passBlockBytes = PassBlockBytes(values: SdfWorldPackage.Values);
        var tables = SdfKernelInterfaces.LightAndSkyTables.Select(selector: static member => member.Name).ToHashSet(comparer: StringComparer.Ordinal);

        Assert.Equal(expected: passBlockBytes, actual: pass.BlockSizeBytes);
        Assert.Equal(expected: ((int)passBlockBytes), actual: SdfFrameBlock.SizeBytes);
        Assert.Equal(
            actual: pass.BlockMembers
                .Where(predicate: static member => !member.Name.StartsWith(comparisonType: StringComparison.Ordinal, value: "_pad"))
                .Select(selector: static member => member.Name),
            expected: [ShaderFrameInterface.Extent, .. SdfWorldPackage.Values.Select(selector: static member => member.Name).Order(comparer: StringComparer.Ordinal)]
        );
        Assert.DoesNotContain(collection: pass.BlockMembers, filter: member => tables.Contains(item: member.Name));
        // The tables are World-group records, written once a frame into regions, never a pass's constant data.
        Assert.All(
            action: table => Assert.Contains(collection: Group(group: ShaderInterfaceGroup.World, layout: SdfWorldInterfaces.WorldLayout).Resources, filter: resource => (resource.Member.Name == table)),
            collection: tables
        );
    }
    // The bake's mask and sampler read a pass block of their own, holding the batch they sample and nothing of the view,
    // and every pass group member the bake declares is one it reads: a value or resource another pass gains is no member
    // of it, so the bake kernels' declarations, whose bytecode keys the stored meshes, stay as they were.
    [Fact]
    public void TheBakePassBlockHoldsTheBatchAlone() {
        var pass = Group(group: ShaderInterfaceGroup.Pass, layout: SdfWorldInterfaces.MeshBakeLayout);
        var bakeBlockBytes = PassBlockBytes(values: SdfWorldPackage.BakeValues);

        Assert.Equal(expected: bakeBlockBytes, actual: pass.BlockSizeBytes);
        Assert.Equal(expected: ((int)bakeBlockBytes), actual: SdfMeshBakeBlock.SizeBytes);
        Assert.Equal(
            actual: pass.BlockMembers.Select(selector: static member => member.Name),
            expected: [ShaderFrameInterface.Extent, SdfWorldPackage.InstanceMaskWordCount, SdfWorldPackage.MeshBakeCount, SdfWorldPackage.MeshBakeLattices, ShaderWorkCounters.Row, ShaderWorkCounters.DetailRow]
        );
        Assert.Equal(
            actual: pass.Resources.Select(selector: static resource => resource.Member.Name),
            expected: [SdfWorldPackage.InstanceMasks, SdfWorldPackage.InstanceMasksWritten, SdfWorldPackage.MeshBakeSamplesWritten, ShaderWorkCounters.Buffer]
        );
        // The world interface holds none of the bake's own values or resources.
        Assert.DoesNotContain(
            collection: Group(group: ShaderInterfaceGroup.Pass, layout: SdfWorldInterfaces.WorldLayout).BlockMembers,
            filter: static member => (member.Name is SdfWorldPackage.InstanceMaskWordCount or SdfWorldPackage.MeshBakeCount or SdfWorldPackage.MeshBakeLattices)
        );
    }
    // The bake's parts bind the residency's World set too, so their World group is the world interface's; the field's
    // tables lead it, so a table added after them moves no binding the bake kernels read.
    [Fact]
    public void TheBakePartsLayOutTheWorldGroupTheyBindWithTheFieldsTablesFirst() {
        var world = Group(group: ShaderInterfaceGroup.World, layout: SdfWorldInterfaces.WorldLayout);

        Assert.Equal(
            actual: Group(group: ShaderInterfaceGroup.World, layout: SdfWorldInterfaces.MeshBakeLayout).Bindings,
            expected: world.Bindings
        );
        Assert.Equal(
            actual: world.Resources.Take(count: SdfWorldPackage.FieldTables.Count).Select(selector: static resource => resource.Member.Name),
            expected: SdfWorldPackage.FieldTables.Select(selector: static member => member.Name)
        );
    }
    // Every pass of a view binds the residency's one World set, the resolve, sky and composite passes among them, so the World group its
    // pipeline is created from is the world interface's, binding for binding; a group missing a table is a set layout
    // the bound set does not match.
    [Fact]
    public void TheResolvePassLaysOutTheWorldGroupItBinds() =>
        Assert.Equal(
            actual: Group(group: ShaderInterfaceGroup.World, layout: SdfWorldInterfaces.ResolveParameters.Layout).Bindings,
            expected: Group(group: ShaderInterfaceGroup.World, layout: SdfWorldInterfaces.WorldLayout).Bindings
        );
    [Fact]
    public void TheSkyAndCompositePassesLayOutTheWorldGroupTheyBind() =>
        Assert.Equal(
            actual: Group(group: ShaderInterfaceGroup.World, layout: SdfWorldInterfaces.SkyParameters.Layout).Bindings,
            expected: Group(group: ShaderInterfaceGroup.World, layout: SdfWorldInterfaces.WorldLayout).Bindings
        );
    // Only optimized bytecode reflects what a kernel reads: DXIL compiles at -O3, while SPIR-V at -O0
    // (ShaderCompiler.DefaultSpirvOptimization) keeps every binding its interface declares, read or not.
    [Fact]
    public void EachDeployedKernelBindsALightOrSkyTableOnlyWhenItsPassReadsIt() {
        ShaderTarget? optimized = (OperatingSystem.IsWindows()
            ? ShaderTarget.Dxil
            : ((ShaderCompiler.ConfiguredSpirvOptimization > 0) ? ShaderTarget.Spirv : null));

        if (optimized is not { } target) {
            Assert.Skip(reason: "this host builds no DXIL, and its SPIR-V compiles at -O0, which reflects every declared binding");

            return;
        }

        var kernels = SdfKernelSet.Load(target: target);
        using var reflector = SdfTestPipelines.Reflector();
        var mismatches = new List<string>();

        foreach (var kernel in SdfKernelSet.Kernels) {
            var reflected = reflector.Read(bytecode: kernels[kernel].Span);

            // The kernel's bindings are its interface's, stamp included.
            Assert.Null(@object: SdfKernelSet.InterfaceMismatch(kernel: kernel, reflected: reflected));

            foreach (var (table, readers) in Readers) {
                var binds = SdfKernelSet.LayoutOf(kernel: kernel).Groups.Any(predicate: group =>
                    group.Resources.Any(predicate: resource => ((resource.Member.Name == table) &&
                        reflected.Any(predicate: candidate => ((candidate.Set == group.Set) && (candidate.Binding == resource.Binding))))));

                if (binds != readers.Contains(value: kernel)) { mismatches.Add(item: $"{kernel} {(binds ? "binds" : "does not bind")} {table}"); }
            }
        }
        // Every kernel that disagrees with its pass, named at once.
        Assert.True(condition: (mismatches.Count == 0), userMessage: string.Join(separator: "; ", values: mismatches));
    }
}
