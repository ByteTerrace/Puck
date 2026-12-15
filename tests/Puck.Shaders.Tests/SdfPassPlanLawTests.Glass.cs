using Puck.Abstractions.Gpu;
using Puck.Hosting;

namespace Puck.Shaders.Tests;

// The glass contract (SdfWorldPackage.WithGlass): the clear, raster, tile listing, probe lookup
// and shading passes after views, over storages of their own; every later pass that reads the lit image views wrote reads
// the glass image and the glass tiles beside it, as a resolved composite does for the sky filter, and a temporal view's
// resolve keeps its opaque history separate from the lit image. The raster draws with no attachment, and the sums and the image are
// the glass pool's slots (ShaderPipelineCountBasis.GlassTiles). The planner orders the sums from the clear's compute write
// to the raster's fragment-stage accumulation, to the tiles pass's resolve of each pixel's front face, to the compute
// reads after it.
public sealed partial class SdfPassPlanLawTests {
    private static RenderGraphPlan GlassPlan(RenderGraphPackageFragment fragment) => FragmentPlan(fragment: SdfWorldPackage.WithGlass(fragment: fragment));
    // The plan of a graph running the world package as a fragment, compiled as the runtime compiles an instance's graph,
    // which throws for a graph the planner refuses.
    private static RenderGraphPlan FragmentPlan(RenderGraphPackageFragment fragment) => new RenderGraphCompiler(packages: new RenderGraphPackageCatalog(packages: [
        RenderGraphPackageCatalog.Engine.Packages.Single(predicate: static item => (item.Id == RenderGraphPackageCatalog.SdfWorld)) with { Fragment = fragment },
    ])).Compile(definition: new RenderGraphDefinition(Name: "glass", Schema: RenderGraphSchemas.Graph,
        Outputs: [SdfWorldPackage.Color], Resources: [new ShaderPipelineResource(Name: SdfWorldPackage.Color,
            Format: RenderGraphPackageCatalog.WorkingFormat.ToString(), Dimensions: ShaderPipelineDimensions.Relative())],
        Packages: [new RenderGraphPackagePass(Name: Sdf, Package: RenderGraphPackageCatalog.SdfWorld, Outputs: [SdfWorldPackage.Color])]));

    [Fact]
    public void TheGlassPassesFollowViewsAndEveryLaterReaderOfTheLitImageReadsTheGlassBesideIt() {
        foreach (var fragment in new[] { SdfWorldPackage.NativeFragment, SdfWorldPackage.Fragment, SdfWorldPackage.TemporalFragment }) {
            var glassed = SdfWorldPackage.WithGlass(fragment: fragment);
            var names = glassed.Passes.Select(selector: static pass => pass.Name).ToArray();
            var views = Array.IndexOf(array: names, value: SdfWorldPackage.Parts.Views);
            var lit = fragment.Passes.Single(predicate: static pass => (pass.Name == SdfWorldPackage.Parts.Views)).Outputs[0].Name;
            var temporal = ReferenceEquals(objA: fragment, objB: SdfWorldPackage.TemporalFragment);

            Assert.Equal(
                actual: names.Skip(count: views).Take(count: 6),
                expected: [SdfWorldPackage.Parts.Views, SdfWorldPackage.Parts.GlassClear, SdfWorldPackage.Parts.Glass, SdfWorldPackage.Parts.GlassTiles, SdfWorldPackage.Parts.GlassProbes, SdfWorldPackage.Parts.GlassShade]
            );
            Assert.Equal(actual: names.Take(count: views), expected: fragment.Passes.Select(selector: static pass => pass.Name).Take(count: views));
            Assert.Equal(actual: names.Skip(count: (views + 6)), expected: fragment.Passes.Select(selector: static pass => pass.Name).Skip(count: (views + 1)));

            var clear = glassed.Passes.Single(predicate: static pass => (pass.Name == SdfWorldPackage.Parts.GlassClear));
            var raster = glassed.Passes.Single(predicate: static pass => (pass.Name == SdfWorldPackage.Parts.Glass));
            var tiles = glassed.Passes.Single(predicate: static pass => (pass.Name == SdfWorldPackage.Parts.GlassTiles));
            var shade = glassed.Passes.Single(predicate: static pass => (pass.Name == SdfWorldPackage.Parts.GlassShade));

            // The clear reads the raster's one input, so the two stand or record together.
            Assert.Equal(expected: raster.Inputs.Select(selector: static input => input.Name), actual: clear.Inputs.Select(selector: static input => input.Name));
            Assert.Equal(expected: [SdfWorldPackage.Parts.GlassSumsCleared, SdfWorldPackage.Parts.GlassTilesCleared], actual: clear.Outputs.Select(selector: static output => output.Name));
            Assert.Equal(expected: [RenderGraphPortAccess.ComputeWrite, RenderGraphPortAccess.ComputeWrite], actual: clear.OutputAccesses);
            Assert.Same(expected: SdfWorldPackage.GlassMembers, actual: clear.Members);
            Assert.Equal(expected: [SdfWorldPackage.Parts.Visibility], actual: raster.Inputs.Select(selector: static input => input.Name));
            Assert.Equal(expected: [RenderGraphPortAccess.FragmentSampled], actual: raster.InputAccesses);
            Assert.Equal(expected: [SdfWorldPackage.Parts.GlassSums, SdfWorldPackage.Parts.GlassTilesMarked], actual: raster.Outputs.Select(selector: static output => output.Name));
            Assert.Equal(expected: [RenderGraphPortAccess.FragmentWrite, RenderGraphPortAccess.FragmentWrite], actual: raster.OutputAccesses);
            // The tiles pass resolves each pixel's front face into the sums against the visibility records' opaque hit.
            Assert.Equal(expected: [SdfWorldPackage.Parts.Visibility], actual: tiles.Inputs.Select(selector: static input => input.Name));
            Assert.Equal(expected: [SdfWorldPackage.Parts.GlassTilesListed, SdfWorldPackage.Parts.GlassArguments, SdfWorldPackage.Parts.GlassSumsResolved], actual: tiles.Outputs.Select(selector: static output => output.Name));
            Assert.Equal(expected: [lit, SdfWorldPackage.Parts.Visibility, SdfWorldPackage.Parts.GlassSumsResolved, SdfWorldPackage.Parts.GlassProbes], actual: shade.Inputs.Select(selector: static input => input.Name));
            Assert.Equal(expected: [SdfWorldPackage.Parts.GlassImage, SdfWorldPackage.Parts.GlassTilesShaded], actual: shade.Outputs.Select(selector: static output => output.Name));
            var lookup = glassed.Passes.Single(predicate: static pass => (pass.Name == SdfWorldPackage.Parts.GlassProbes));

            Assert.Equal(expected: [SdfWorldPackage.Parts.Visibility, SdfWorldPackage.Parts.GlassProbeHistory, SdfWorldPackage.Parts.GlassSumsResolved, SdfWorldPackage.Parts.GlassTilesListed], actual: lookup.Inputs.Select(selector: static input => input.Name));
            Assert.True(condition: lookup.Inputs[1].PreviousFrame);
            Assert.Equal(expected: [SdfWorldPackage.Parts.GlassProbes, SdfWorldPackage.Parts.GlassProbeHistory], actual: lookup.Outputs.Select(selector: static output => output.Name));
            // The lookup's records and history are the glass pool's, a slot each a tile the glass covers, and it runs a group
            // for each listed block from the glass arguments.
            foreach (var pooled in ((ReadOnlySpan<string>)[SdfWorldPackage.Parts.GlassProbes, SdfWorldPackage.Parts.GlassProbeHistory])) {
                var name = pooled;
                var count = glassed.Resources.Single(predicate: resource => (resource.Name == name)).Count!;

                Assert.All(collection: count, action: static term => Assert.Equal(expected: [ShaderPipelineCountBasis.GlassTiles], actual: term.Per));
            }
            Assert.Equal(expected: ShaderPipelineDispatch.Indirect(arguments: SdfWorldPackage.Parts.GlassArguments), actual: lookup.Dispatch);
            Assert.Equal(expected: ShaderPipelineDispatch.Indirect(arguments: SdfWorldPackage.Parts.GlassArguments), actual: shade.Dispatch);
            Assert.Same(expected: SdfWorldPackage.GlassMembers, actual: shade.Members);

            // Every pass after the glass that reads the lit image views wrote reads the glass image and the tiles beside it.
            foreach (var pass in glassed.Passes.Skip(count: (views + 6))) {
                if (pass.Inputs.Any(predicate: input => (input.Name == lit))) {
                    Assert.Contains(collection: pass.Inputs, filter: static input => (input.Name == SdfWorldPackage.Parts.GlassImage));
                    Assert.Contains(collection: pass.Inputs, filter: static input => (input.Name == SdfWorldPackage.Parts.GlassTilesShaded));
                }
            }
            Assert.Contains(collection: glassed.Passes.Single(predicate: static pass => (pass.Name == SdfWorldPackage.Parts.Sky)).Inputs, filter: static input => (input.Name == SdfWorldPackage.Parts.GlassImage));
            var composite = glassed.Passes.Single(predicate: static pass => (pass.Name == SdfWorldPackage.Parts.Composite));

            // Every composite reads the image's sky filter beside the tiles.
            Assert.Contains(collection: composite.Inputs, filter: static input => (input.Name == SdfWorldPackage.Parts.GlassTilesShaded));
            Assert.Contains(collection: composite.Inputs, filter: static input => (input.Name == SdfWorldPackage.Parts.GlassImage));
            if (temporal) {
                var resolve = glassed.Passes.Single(predicate: static pass => (pass.Name == SdfWorldPackage.Resolve));

                Assert.Contains(collection: resolve.Inputs, filter: static input => (input.Name == SdfWorldPackage.Parts.Reactivity));
                // The temporal history stays opaque. Glass reaches only the composite through the separate overlay.
                foreach (var version in new[] { SdfWorldPackage.Parts.HistoryColor, SdfWorldPackage.Parts.GlassOverlay }) {
                    Assert.Contains(collection: resolve.Outputs, filter: output => (output.Name == version));
                    Assert.Contains(collection: composite.Inputs, filter: input => (input.Name == version));
                }
                Assert.DoesNotContain(collection: composite.Inputs, filter: static input => (input.Name == SdfWorldPackage.Parts.Lit));
            }

            // The sums and the tiles forward their clear as preserving versions; the sums and the image are a slot each a
            // tile of the pool. Only the temporal overlay needs another image.
            var sums = glassed.Resources.Single(predicate: static resource => (resource.Name == SdfWorldPackage.Parts.GlassSums));
            var cleared = glassed.Resources.Single(predicate: static resource => (resource.Name == SdfWorldPackage.Parts.GlassSumsCleared));
            var image = glassed.Resources.Single(predicate: static resource => (resource.Name == SdfWorldPackage.Parts.GlassImage));
            var marked = glassed.Resources.Single(predicate: static resource => (resource.Name == SdfWorldPackage.Parts.GlassTilesMarked));
            var shaded = glassed.Resources.Single(predicate: static resource => (resource.Name == SdfWorldPackage.Parts.GlassTilesShaded));

            Assert.Equal(expected: SdfWorldPackage.Parts.GlassSumsCleared, actual: sums.From);
            Assert.True(condition: sums.PreservesPredecessor);
            var resolved = glassed.Resources.Single(predicate: static resource => (resource.Name == SdfWorldPackage.Parts.GlassSumsResolved));

            Assert.Equal(expected: SdfWorldPackage.Parts.GlassSums, actual: resolved.From);
            Assert.True(condition: resolved.PreservesPredecessor);
            Assert.True(condition: cleared.Retained);
            Assert.Equal(expected: sizeof(uint), actual: ((int)cleared.StrideBytes!.Value));
            Assert.Equal(expected: [new ShaderPipelineCountTerm(Elements: SdfWorldPackage.GlassSlotWords, Per: [ShaderPipelineCountBasis.GlassTiles])], actual: cleared.Count!);
            Assert.Equal(expected: [new ShaderPipelineCountTerm(Elements: SdfWorldPackage.GlassImageSlotWords, Per: [ShaderPipelineCountBasis.GlassTiles])], actual: image.Count!);
            Assert.Equal(expected: ShaderPipelineResourceKind.Buffer, actual: image.Kind);
            Assert.Equal(expected: SdfWorldPackage.Parts.GlassTilesCleared, actual: marked.From);
            Assert.True(condition: marked.PreservesPredecessor);
            Assert.Equal(expected: SdfWorldPackage.Parts.GlassTilesListed, actual: shaded.From);
            Assert.True(condition: shaded.PreservesPredecessor);

            // Two complete indirect argument records beyond the one-job-per-tile upper bound.
            var arguments = glassed.Resources.Single(predicate: static resource => resource.Name == SdfWorldPackage.Parts.GlassArguments);

            Assert.Equal(expected: 1u, actual: SdfWorldPackage.GlassProbeArgumentsRecord);
            Assert.Equal(expected: 2u, actual: SdfWorldPackage.GlassReflectionArgumentsRecord);
            Assert.Equal(expected: 6UL, actual: arguments.Count!.Last().Elements);
            Assert.Equal(expected: [ShaderPipelineCountBasis.Viewports], actual: arguments.Count!.Last().Per);
            Assert.Equal(expected: SdfWorldPackage.Parts.GlassTilesMarked, actual: glassed.Resources.Single(predicate: static resource => (resource.Name == SdfWorldPackage.Parts.GlassTilesListed)).From);
            Assert.True(condition: glassed.Resources.Single(predicate: static resource => (resource.Name == SdfWorldPackage.Parts.GlassTilesCleared)).Retained);
            if (temporal) {
                var overlay = Assert.Single(collection: glassed.Resources, predicate: static resource => (resource.Name == SdfWorldPackage.Parts.GlassOverlay));

                Assert.NotEqual(expected: ShaderPipelineResourceKind.Buffer, actual: overlay.Kind);
                Assert.True(condition: overlay.Retained);
            }
            Assert.Equal(expected: (fragment.Resources.Count(predicate: static resource => (resource.Kind != ShaderPipelineResourceKind.Buffer)) + (temporal ? 1 : 0)),
                actual: glassed.Resources.Count(predicate: static resource => (resource.Kind != ShaderPipelineResourceKind.Buffer)));
            _ = Assert.Throws<ArgumentException>(testCode: () => SdfWorldPackage.WithGlass(fragment: glassed));
        }
    }
    // Every glass fragment a view can select compiles: each base fragment, binned or not, the binned temporal one also
    // deciding a rate, with the display stage or without, glass added where SdfWorldPasses adds it (after the bins and the
    // rate, before the display).
    [Fact]
    public void EveryGlassFragmentAViewSelectsCompiles() {
        foreach (var source in new[] { SdfWorldPackage.NativeFragment, SdfWorldPackage.Fragment, SdfWorldPackage.TemporalFragment }) {
            var binned = SdfWorldPackage.WithBins(fragment: source);
            var variants = (SdfWorldPackage.IsTemporal(fragment: source) ? new[] { source, binned, SdfWorldPackage.WithRate(fragment: binned) } : [source, binned]);

            foreach (var variant in variants) {
                var glassed = SdfWorldPackage.WithGlass(fragment: variant);

                Assert.NotNull(@object: FragmentPlan(fragment: glassed));
                Assert.NotNull(@object: FragmentPlan(fragment: SdfWorldPackage.WithDisplay(fragment: glassed, quality: Puck.Hosting.BloomQuality.High)));
            }
        }
    }
    [Fact]
    public void ThePlannerOrdersTheSumsFromTheClearThroughTheRasterToTheShadingPass() {
        foreach (var fragment in new[] { SdfWorldPackage.NativeFragment, SdfWorldPackage.TemporalFragment }) {
            var plan = GlassPlan(fragment: fragment);
            var passes = plan.Pipeline.Passes;
            var sums = plan.Pipeline.Storages.Single(predicate: static storage => storage.Versions.Contains(value: $"{Sdf}${SdfWorldPackage.Parts.GlassSums}"));
            var probes = plan.Pipeline.Storages.Single(predicate: static storage => storage.Versions.Contains(value: $"{Sdf}${SdfWorldPackage.Parts.GlassProbes}"));
            var shade = passes.Single(predicate: static pass => (pass.Package!.Part == SdfWorldPackage.Parts.GlassShade));

            Assert.Contains(collection: shade.Accesses, filter: access => ((access.Storage == probes.Index)
                && (access.PriorKind == ShaderPipelinePriorKind.Pass)
                && (passes[access.PriorPass].Package!.Part == SdfWorldPackage.Parts.GlassProbes)
                && ((access.Barrier.SourceAccess & GpuAccess.ShaderWrite) != 0)
                && ((access.Barrier.DestinationAccess & GpuAccess.ShaderRead) != 0)));
            var edges = new List<(string Producer, string Consumer)>();

            foreach (var pass in passes) {
                foreach (var access in pass.Accesses) {
                    if ((access.Storage != sums.Index) || (access.PriorKind != ShaderPipelinePriorKind.Pass) || (access.Barrier.Kind == ShaderPipelineBarrierKind.None)) {
                        continue;
                    }
                    edges.Add(item: (passes[access.PriorPass].Package!.Part!, pass.Package!.Part!));
                    Assert.True(condition: ((access.Barrier.SourceAccess & GpuAccess.ShaderWrite) != 0));
                }
            }

            Assert.Equal(
                actual: edges,
                expected: [
                    (SdfWorldPackage.Parts.GlassClear, SdfWorldPackage.Parts.Glass),
                    (SdfWorldPackage.Parts.Glass, SdfWorldPackage.Parts.GlassTiles),
                    (SdfWorldPackage.Parts.GlassTiles, SdfWorldPackage.Parts.GlassProbes),
                ]
            );
            Assert.Equal(
                actual: passes.Select(selector: static pass => pass.Package!.Part).Where(predicate: static part => part!.StartsWith(comparisonType: StringComparison.Ordinal, value: "glass")),
                expected: [SdfWorldPackage.Parts.GlassClear, SdfWorldPackage.Parts.Glass, SdfWorldPackage.Parts.GlassTiles, SdfWorldPackage.Parts.GlassProbes, SdfWorldPackage.Parts.GlassShade]
            );
        }
    }
}
