using Puck.Hosting;

namespace Puck.Shaders;

public static partial class SdfWorldPackage {
    /// <summary>The current render-grid color sampled by reconstruction.</summary>
    public const string CurrentColor = "currentColor";
    /// <summary>The spatial reconstruction sharpness in the resolve-only pass block.</summary>
    public const string UpscaleSharpness = "upscaleSharpness";
    /// <summary>Whether a temporal resolve has a separate lit output for current-frame glass (<c>uint</c>).</summary>
    public const string ResolveGlassOutput = "resolveGlassOutput";
    /// <summary>The final spatial or temporal reconstruction part.</summary>
    public const string Resolve = "resolve";
    /// <summary>The render-extent reactivity the resolve reads: one float a pixel, from zero, where history follows the
    /// pixel's motion, to one, where the current frame alone is trusted.</summary>
    public const string Reactivity = "reactivity";
    /// <summary>The reactivity buffer the views pass writes in a temporal view.</summary>
    public const string ReactivityWritten = "reactivityRW";
    /// <summary>The render samples' air as the resolve reads it: two words a render-extent pixel, laid out as the
    /// reactivity is, holding what the atmosphere does along the sample's own ray to its surface as a transport's four
    /// half floats (<c>shade/sdf-transport.hlsli</c>): the fog's in-scatter weight and the scaled inverse ray distance,
    /// then the haze's and the medium's weights; zero for a sample with no surface. The resolve scales it by the
    /// sample's coverage for the sample's transport, so it evaluates no atmosphere for a sample it gathers.</summary>
    public const string SampleAir = "sampleAir";
    /// <summary>The render samples' air as the views pass writes it, from the atmosphere it evaluates once a pixel for
    /// the pixel's transmittance, in a view whose fragment resolves.</summary>
    public const string SampleAirWritten = "sampleAirRW";
    /// <summary>The preceding frame's opaque color the temporal resolve reprojects, premultiplied by coverage, with
    /// coverage in alpha.</summary>
    public const string HistoryColor = "historyColor";
    /// <summary>The opaque history color the resolve writes, which the next frame's resolve reprojects. A view without
    /// glass reads it directly as its lit image.</summary>
    public const string HistoryColorWritten = "historyColorRW";
    /// <summary>The preceding frame's history surface: the part of each output pixel's history that follows its motion,
    /// read at the position the pixel's motion reaches. <see cref="HistorySurfaceWords"/> words an output pixel, stored as
    /// that many planes of one word a pixel, laid out by <c>frame/sdf-history-surface.hlsli</c> and read and written only
    /// through it: the receiver's visibility identity; its tangent-plane distance along the output ray with the gathered
    /// weight, the generation of its draw and two bits marking axes along which a low-contrast footprint can share
    /// shading; and the stationary window's phases, a nibble a jitter phase naming whether the window holds it and its
    /// coverage in <see cref="HistoryCoverageSteps"/> steps. It is history, so it keeps two allocations: the one this
    /// frame reads and the one it writes.</summary>
    public const string HistorySurface = "historySurface";
    /// <summary>The history surface the resolve writes for the next frame.</summary>
    public const string HistorySurfaceWritten = "historySurfaceRW";
    /// <summary>The words one output pixel holds in the history surface: its identity, its receiver word and its phases
    /// word. SdfIsaHlsl generates it into the kernels as <c>SDF_HISTORY_SURFACE_WORDS</c>.</summary>
    public const uint HistorySurfaceWords = 3;
    /// <summary>The steps a stationary phase's coverage is held at in its nibble of the history surface's phases word,
    /// so no coverage and full coverage are exact. SdfIsaHlsl generates it as <c>SDF_HISTORY_COVERAGE_STEPS</c>.</summary>
    public const uint HistoryCoverageSteps = 14;
    /// <summary>The stationary sample window the resolve updates in place: one allocation, never two, that only the
    /// invocation of its own output pixel reads or writes (<c>sdfHistoryWindowWord</c> in
    /// <c>passes/sdf-resolve.comp.hlsl</c>). <see cref="HistoryWindowWords"/> words an output pixel, in planes as the
    /// history surface's are: one jitter phase's color over its coverage, a shared-exponent word, per phase, then one
    /// sample's air in two words, which every phase composites the window's coverage with. Which phases the window holds, and their coverage, ride the
    /// history surface's phases word, so a zeroed surface holds an empty window. A pixel reads its window only while its
    /// history comes from its own position, so no invocation reads a word another invocation of the same dispatch writes;
    /// a pixel whose history comes from anywhere else restarts its window at this frame's phase.</summary>
    public const string HistoryWindowWritten = "historyWindowRW";
    /// <summary>The native grid's jitter cycle in samples.</summary>
    public const uint NativeTemporalPeriod = 8;
    /// <summary>The number of color words a compact stationary history keeps per pixel.</summary>
    public const uint CompactTemporalPeriod = 4;
    /// <summary>Returns the number of samples that bring a reduced grid up to the native sampling density.
    /// A quarter-size grid is the lowest supported scale.</summary>
    /// <param name="renderScale">The live render grid as a fraction of the display on each axis.</param>
    /// <returns>The nearest whole number of samples for a complete jitter cycle.</returns>
    public static uint TemporalPeriod(double renderScale) {
        var scale = Math.Clamp(renderScale, 0.25d, 1d);
        return (uint)Math.Round(NativeTemporalPeriod / (scale * scale), MidpointRounding.AwayFromZero);
    }
    /// <summary>The renders a temporal view takes from a restarted history until every phase of its window holds a render
    /// that read a preceding one: a period and one more. An epoch's first render has no preceding frame, so it reflects
    /// nothing on screen (the reflection pass reads the preceding frame's history colour); the render a period later
    /// takes its phase. A view stands, and a capture that restarts a history converges, only after this many.</summary>
    public const uint ConvergedRenders = (NativeTemporalPeriod + 1);
    /// <summary>The words one output pixel holds in the stationary window: a word a jitter phase and the air's two words.
    /// SdfIsaHlsl generates it into the kernels as <c>SDF_HISTORY_WINDOW_WORDS</c>.</summary>
    public const uint HistoryWindowWords = (NativeTemporalPeriod + 2);
    /// <summary>Color accumulator and air words in the compact resolve.</summary>
    public const uint CompactHistoryWindowWords = (CompactTemporalPeriod + 2);
    /// <summary>The stationary window of a footprint that shows glass, which the opaque window cannot hold since the
    /// opaque history must stay the opaque image for reprojection and reflections: a temporal resolve with glass keeps one
    /// in place, pooled by output tile (<see cref="ShaderPipelineStorageCounts.TileEdge"/> pixels a side). The buffer
    /// opens with a word for each output tile, naming its slot plus one, and a slot is <see cref="GlassWindowSlotWords"/>
    /// words: its owner word (the tile plus one and the frame it last held the slot), then
    /// <see cref="GlassWindowPixelWords"/> for each of its tile's pixels, in planes. A tile claims a free or
    /// lapsed slot as its pixels first need one and keeps it while they do; a pool too small for the glass on screen leaves
    /// the unslotted tiles showing the current glass, as a footprint in motion does (<c>passes/sdf-resolve.comp.hlsl</c>).</summary>
    public const string GlassWindowWritten = "glassWindowRW";
    /// <summary>The resolve's output-tile decisions.</summary>
    public const string ResolvedTilesWritten = "resolvedTilesRW";
    /// <summary>The words one output pixel holds in a slot of <see cref="GlassWindowWritten"/>: a jitter phase's
    /// premultiplied color, a shared-exponent word, per phase, its alpha as a half float two phases a word, and the word of
    /// the phases it holds. The glass image's alpha is not a coverage the opaque window's codes round without loss.</summary>
    public const uint GlassWindowPixelWords = (NativeTemporalPeriod + (NativeTemporalPeriod / 2) + 1);
    /// <summary>The words of one slot of <see cref="GlassWindowWritten"/>: the owner word, then
    /// <see cref="GlassWindowPixelWords"/> for each pixel of an output tile. SdfIsaHlsl generates it as
    /// <c>SDF_GLASS_WINDOW_SLOT_WORDS</c>.</summary>
    public const uint GlassWindowSlotWords = (1 + (GlassWindowPixelWords * ShaderPipelineStorageCounts.TileEdge * ShaderPipelineStorageCounts.TileEdge));
    /// <summary>The compact resolve's glass slot. It holds four sum words, two words for the last completed mean
    /// and one word of cycle state per pixel.</summary>
    public const uint CompactGlassWindowSlotWords = 1 + ((CompactTemporalPeriod + (CompactTemporalPeriod / 2) + 1) *
        ShaderPipelineStorageCounts.TileEdge * ShaderPipelineStorageCounts.TileEdge);

    /// <summary>The resolve interface: the common frame values, the render-grid color, the resolved lit image and surface
    /// transport it writes, the visibility records it reads the render grid through, and what the
    /// temporal mode reads and writes beside them: the reactivity, the history color and surface of the preceding frame
    /// and of this one, and the World group's tables <c>sdfReprojection</c> reads poses from. A spatial resolve binds a
    /// filler at each temporal member, and a temporal one a filler at the lit image, since its history color is the
    /// picture. It adds no bindings to native passes.</summary>
    public static IReadOnlyList<ShaderInterfaceMember> ResolveMembers => ResolveDeclaration.Members;

    private static class ResolveDeclaration {
        internal static readonly IReadOnlyList<ShaderInterfaceMember> Members = [
            .. Values,
            Value(name: UpscaleSharpness, type: ShaderValueType.Float),
            Value(name: ResolveGlassOutput, type: ShaderValueType.Uint),
            ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: CurrentColor, type: ShaderValueType.Float4),
            ShaderInterfaceMember.StorageImage(format: RenderGraphPackageCatalog.WorkingFormat, group: ShaderInterfaceGroup.Pass, name: Output, type: ShaderValueType.Float4),
            Read(element: ShaderValueType.Uint, name: VisibilityRecords),
            Read(element: ShaderValueType.Uint2, name: SampleAir),
            Written(element: ShaderValueType.Uint2, name: TransportWritten),
            Read(element: ShaderValueType.Float, name: Reactivity),
            ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: HistoryColor, type: ShaderValueType.Float4),
            Read(element: ShaderValueType.Uint, name: HistorySurface),
            ShaderInterfaceMember.StorageImage(format: RenderGraphPackageCatalog.WorkingFormat, group: ShaderInterfaceGroup.Pass, name: HistoryColorWritten, type: ShaderValueType.Float4),
            Written(element: ShaderValueType.Uint, name: HistorySurfaceWritten),
            Written(element: ShaderValueType.Uint, name: HistoryWindowWritten),
            // A view with no glass binds the tables' dummy, which holds no slot.
            Written(element: ShaderValueType.Uint, name: GlassWindowWritten),
            Written(element: ShaderValueType.Uint, name: ResolvedTilesWritten),
            // The render-grid color is the glass image where the glass tiles show a sample's tile (GlassTiles); a view with
            // no glass this frame binds the tables' dummy at both, which holds no tile.
            Read(element: ShaderValueType.Uint, name: GlassImage),
            Read(element: ShaderValueType.Uint, name: GlassTiles),
            // The bins carry the survey and actual shading rate together for the resolve. Any other view binds
            // the tables' dummy and reads none of it (sdfViewsRateDecides).
            Read(element: ShaderValueType.Uint, name: ViewsRateTiles),
            ShaderWorkCounters.BufferMember,
            Read(element: ShaderValueType.Uint, name: DrawThinning),
            .. Tables,
        ];
    }

    /// <summary>The reduced render-grid fragment. Traversal and shading use the render extent, and so does the color the
    /// views pass shades, which the resolve pass reads within the frame: one retained allocation every frame slot
    /// shares. The resolve writes the lit image and each output pixel's surface transport at the output extent, from the
    /// render grid's samples, and the sky and the composite run at the output extent over them;
    /// only the published color the composite writes has one image per frame slot. Native views use
    /// <see cref="NativeFragment"/> and allocate no resolve resources; a view that reconstructs over time uses
    /// <see cref="TemporalFragment"/>.</summary>
    public static RenderGraphPackageFragment Fragment => ResolveFragment.Value;
    /// <summary>The temporal fragment: <see cref="Fragment"/>'s passes at the view's render ceiling, native or reduced,
    /// with the reactivity buffer views writes at the render extent, and the history the resolve keeps at the output
    /// extent: the history color and the history surface, each two allocations, the one the next frame reads
    /// (<see cref="ResourceReference.PreviousFrame"/>) and the one it writes, zero until the resolve first writes it,
    /// and the stationary window (<see cref="HistoryWindowWritten"/>), one retained allocation the resolve updates in
    /// place (<see cref="RenderGraphPortAccess.ComputeReadWrite"/>), zeroed once. The resolve reads the
    /// visibility records to reproject each pixel through <c>sdfReprojection</c>, and writes the surface transport, the
    /// history color and the history surface. The composite reads the history color directly unless the fragment has
    /// glass, which resolves into a separate lit image (<see cref="WithGlass"/>). The sky never enters
    /// the history: it is evaluated and composited after the resolve. The preceding frame's history color is also what a
    /// reflecting view's reflection pass reads its mirror rays' hits from (<see cref="WithReflections"/>).</summary>
    public static RenderGraphPackageFragment TemporalFragment => TemporalDeclaration.Value;
    /// <summary>The temporal fragment with the compact resolve's stationary window. The window's declared size
    /// selects its compiled kernel, even when the device budget changes during a graph build.</summary>
    public static RenderGraphPackageFragment CompactTemporalFragment => TemporalDeclaration.Compact;

    public static partial class Parts {
        /// <summary>One word per output tile, written by the resolve.</summary>
        public const string ResolvedTiles = "resolvedTiles";
    }
    /// <summary>Returns whether a fragment reconstructs over time: it is <see cref="TemporalFragment"/> or one derived
    /// from it (with glass, bins, a rate (<see cref="WithRate"/>) or a display stage added), the fragments that
    /// keep the resolve's history color. Every view keeps the probe lookup's history (<see cref="ViewsProbeHistory"/>),
    /// so a history resource alone does not make a fragment temporal.</summary>
    /// <param name="fragment">The fragment.</param>
    /// <returns><see langword="true"/> when the fragment resolves its samples over its history.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="fragment"/> is <see langword="null"/>.</exception>
    public static bool IsTemporal(RenderGraphPackageFragment fragment) {
        ArgumentNullException.ThrowIfNull(argument: fragment);

        return fragment.Resources.Any(predicate: static resource => (resource.History && (resource.Name == Parts.HistoryColor)));
    }

    /// <summary>Returns a binned temporal fragment whose surface pass surveys its tiles each frame and decides which of
    /// them hold (<c>passes/sdf-views-rate.hlsli</c>), so no pass lights or shades a tile whose shading inputs did not
    /// change, except on its turn. The surface pass reads the preceding resolve's history surface and writes each tile's
    /// survey into <see cref="Parts.RateTiles"/>, one word a tile (<c>frame/sdf-view-tiles.hlsli</c>): a half of the
    /// word a frame, so a frame reads the half the frame before wrote, which needs the tiles to be the one allocation
    /// every frame slot shares, as the visibility records they are counted from are. The surface pass's own lighting
    /// jobs, the probe lookup, the reflection pass and the bins pass read the decision from the tiles, the bins pass copies it into each
    /// tile's decision word for the views filter, and the resolve reads it there: a held tile's pixels show their
    /// history, and a tile no draw moved in takes its motion from the decision rather than from each sample's draw. A
    /// view whose quality holds no tile surveys only each tile's materials and motion, for the bins pass and the
    /// resolve.</summary>
    /// <param name="fragment">The fragment, a temporal one that shades in bins (<see cref="WithBins"/>).</param>
    /// <returns>The fragment with the rate tiles, the surface pass reading the preceding frame's history surface and
    /// writing them, the bins pass, the probe lookup and any reflection pass reading them, and the resolve reading the
    /// decisions from the shade bins.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="fragment"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="fragment"/> is not temporal, has no surface pass or views
    /// bins, or already decides a rate.</exception>
    public static RenderGraphPackageFragment WithRate(RenderGraphPackageFragment fragment) {
        ArgumentNullException.ThrowIfNull(argument: fragment);

        if (!IsTemporal(fragment: fragment)) {
            throw new ArgumentException(message: "Only a temporal fragment keeps the history surface a rate is decided from.", paramName: nameof(fragment));
        }
        if ((fragment.Passes.SingleOrDefault(predicate: static pass => (pass.Name == Parts.ViewsBins)) is not { } bins) ||
            (fragment.Passes.SingleOrDefault(predicate: static pass => (pass.Name == Parts.Surface)) is not { } surface)) {
            throw new ArgumentException(message: "The fragment has no surface pass and views bins to decide a rate in.", paramName: nameof(fragment));
        }
        if (fragment.Resources.Any(predicate: static resource => (resource.Name == Parts.RateTiles))) {
            throw new ArgumentException(message: "The fragment already decides a rate.", paramName: nameof(fragment));
        }

        var visibility = fragment.Resources.Single(predicate: static resource => (resource.Name == Parts.Visibility));

        return fragment with {
            Passes = [.. fragment.Passes.Select(selector: pass => ReferenceEquals(objA: pass, objB: surface) ? pass with {
                Inputs = [.. pass.Inputs, new ResourceReference(Name: Parts.HistorySurface, PreviousFrame: true)],
                InputAccesses = [.. pass.InputAccesses, RenderGraphPortAccess.ComputeRead],
                Outputs = [.. pass.Outputs, new ResourceReference(Name: Parts.RateTiles)],
                OutputAccesses = [.. pass.OutputAccesses, RenderGraphPortAccess.ComputeWrite],
            } : (ReferenceEquals(objA: pass, objB: bins) || (pass.Name is Parts.ViewsProbes or Parts.ViewsReflections or Resolve)) ? pass with {
                Inputs = [.. pass.Inputs, new ResourceReference(Name: (pass.Name == Resolve ? Parts.ShadeBinned : Parts.RateTiles))],
                InputAccesses = [.. pass.InputAccesses, RenderGraphPortAccess.ComputeRead],
            } : pass)],
            Resources = [
                .. fragment.Resources,
                visibility with { Name = Parts.RateTiles, StrideBytes = sizeof(uint), Count = PerTile(pixels: visibility.Count!, elements: 1) },
            ],
        };
    }

    // The resolve's inputs in either mode, in port order: the render-grid color, then the visibility records the samples
    // are read through and the samples' air.
    private static string[] ResolveInputs => [CurrentColor, Parts.Visibility, Parts.SampleAir, Parts.DrawThinning];
    // The spatial resolve's outputs, in port order: the lit image, the surface transport and the output tile decisions.
    private static string[] ResolveOutputs => [Parts.Lit, Parts.Transport, Parts.ResolvedTiles];
    // The temporal resolve's outputs, in port order: the surface transport, then the history color it shows and the
    // history surface, the history this frame writes.
    private static string[] TemporalResolveOutputs => [Parts.Transport, Parts.HistoryColor, Parts.HistorySurface, Parts.ResolvedTiles];
    // The sky's inputs in either mode: the render-grid color views writes, whose coverage says where the sky is seen. The
    // sky evaluates its field runs on the render grid, and the composite reads them at the output extent.
    private static string[] SkyInputs => [CurrentColor];

    // The view's own scratch follows the package render grid, independently of a reconstructed image output or a
    // buffer producer's placeholder extent: frame-relative images and counted per-pixel storage take that basis, while
    // an image of fixed extent (a shadow cascade's) keeps its own.
    private static ShaderPipelineResource AtRenderExtent(ShaderPipelineResource resource) => resource with {
        Dimensions = ((resource.Dimensions is not { Mode: ShaderPipelineDimensionMode.Relative }) ? resource.Dimensions : ShaderPipelineDimensions.Render()),
        Count = ((resource.Count is null) ? null : [.. resource.Count.Select(selector: static term => term with {
            Per = [.. term.Per.Select(selector: static basis => basis switch {
                ShaderPipelineCountBasis.Extent => ShaderPipelineCountBasis.RenderExtent,
                ShaderPipelineCountBasis.ExtentTiles => ShaderPipelineCountBasis.RenderExtentTiles,
                _ => basis,
            })],
        })]),
    };

    private static class ResolveFragment {
        internal static readonly RenderGraphPackageFragment Value = new(
            InputVersions: [],
            OutputVersions: [Color],
            Resources: [
                .. NativeFragment.Resources
                    .Where(predicate: static resource => !IsOutputExtent(name: resource.Name))
                    .Select(selector: AtRenderExtent),
                Image(format: RenderGraphPackageCatalog.WorkingFormat, from: null, name: CurrentColor, retained: true) with { Dimensions = ShaderPipelineDimensions.Render() },
                Image(format: RenderGraphPackageCatalog.WorkingFormat, from: null, name: Parts.Lit, retained: true),
                Buffer(count: [Term(1, ShaderPipelineCountBasis.Extent, ShaderPipelineCountBasis.Viewports)], name: Parts.Transport, sizeBytes: null, strideBytes: (2 * sizeof(uint))),
                Buffer(count: [Term(1, ShaderPipelineCountBasis.ExtentTiles)], name: Parts.ResolvedTiles, sizeBytes: null, strideBytes: sizeof(uint)),
                Buffer(count: [Term(1, ShaderPipelineCountBasis.RenderExtent, ShaderPipelineCountBasis.Viewports)], name: Parts.SampleAir, sizeBytes: null, strideBytes: (2 * sizeof(uint))),
                .. SkyResources.Select(selector: static resource => resource with { Dimensions = ShaderPipelineDimensions.Render() }),
                Image(format: RenderGraphPackageCatalog.WorkingFormat, from: null, name: Color, retained: false),
            ],
            Passes: [
                .. NativeFragment.Passes.TakeWhile(predicate: static pass => (pass.Name != Parts.Sky)).Select(selector: static pass => ((pass.Name == Parts.Views)
                    ? pass with {
                        OutputAccesses = [.. pass.OutputAccesses, RenderGraphPortAccess.ComputeWrite],
                        Outputs = [
                            .. pass.Outputs.Select(selector: static output => ((output.Name == Parts.Lit) ? new ResourceReference(Name: CurrentColor) : output)),
                            new ResourceReference(Name: Parts.SampleAir),
                        ],
                    }
                    : pass)),
                Pass(inputs: ResolveInputs, name: Resolve, outputs: ResolveOutputs) with { Members = ResolveMembers },
                Pass(inputs: SkyInputs, name: Parts.Sky, outputs: SkyRuns) with { Members = SkyMembers },
                // The composite reads the render grid's visibility records for what it draws on surfaces after the
                // picture is made (the editor grid), beside the transport the resolve wrote at the output extent.
                Pass(inputs: [Parts.Lit, Parts.Transport, Parts.Visibility, Parts.ResolvedTiles, .. SkyRuns], name: Parts.Composite, outputs: [Color]) with { Members = SkyMembers },
            ]
        );

        // The native fragment's resources this fragment declares again: the lit image, which the resolve writes at the
        // output extent and views writes as the current color instead, the sky's runs, which it holds at the render
        // extent, and the color.
        private static bool IsOutputExtent(string name) =>
            ((name == Parts.Lit) || (name == Color) || SkyRuns.Contains(value: name));
    }
    private static class TemporalDeclaration {
        internal static readonly RenderGraphPackageFragment Value = new(
            InputVersions: [],
            OutputVersions: [Color],
            Resources: [
                .. ResolveFragment.Value.Resources.Where(predicate: static resource => (resource.Name != Parts.Lit)),
                Buffer(count: ReactivityCount, name: Parts.Reactivity, sizeBytes: null, strideBytes: sizeof(float)),
                new ShaderPipelineResource(
                    Dimensions: ShaderPipelineDimensions.Relative(),
                    Format: RenderGraphPackageCatalog.WorkingFormat.ToString(),
                    History: true,
                    Initialization: ShaderPipelineInitialization.Zero,
                    Name: Parts.HistoryColor
                ),
                new ShaderPipelineResource(
                    Count: [Term(HistorySurfaceWords, ShaderPipelineCountBasis.Extent, ShaderPipelineCountBasis.Viewports)],
                    History: true,
                    Initialization: ShaderPipelineInitialization.Zero,
                    Kind: ShaderPipelineResourceKind.Buffer,
                    Name: Parts.HistorySurface,
                    StrideBytes: sizeof(uint)
                ),
                Buffer(count: [Term(HistoryWindowWords, ShaderPipelineCountBasis.Extent, ShaderPipelineCountBasis.Viewports)], name: Parts.HistoryWindow, sizeBytes: null, strideBytes: sizeof(uint)) with {
                    Initialization = ShaderPipelineInitialization.Zero,
                },
            ],
            Passes: [
                .. ResolveFragment.Value.Passes.Select(selector: static pass => pass.Name switch {
                    Parts.Views => pass with {
                        OutputAccesses = [.. pass.OutputAccesses, RenderGraphPortAccess.ComputeWrite],
                        Outputs = [.. pass.Outputs, new ResourceReference(Name: Parts.Reactivity)],
                    },
                    Resolve => pass with {
                        InputAccesses = [.. Enumerable.Repeat(count: (ResolveInputs.Length + 3), element: RenderGraphPortAccess.ComputeRead), RenderGraphPortAccess.ComputeReadWrite],
                        Inputs = [
                            .. ResolveInputs.Select(selector: static input => new ResourceReference(Name: input)),
                            new ResourceReference(Name: Parts.Reactivity),
                            new ResourceReference(Name: Parts.HistoryColor, PreviousFrame: true),
                            new ResourceReference(Name: Parts.HistorySurface, PreviousFrame: true),
                            new ResourceReference(Name: Parts.HistoryWindow),
                        ],
                        OutputAccesses = [.. Enumerable.Repeat(count: TemporalResolveOutputs.Length, element: RenderGraphPortAccess.ComputeWrite)],
                        Outputs = [.. TemporalResolveOutputs.Select(selector: static output => new ResourceReference(Name: output))],
                    },
                    // The history color the resolve writes is the picture, read in the lit image's place.
                    Parts.Composite => pass with {
                        Inputs = [.. pass.Inputs.Select(selector: static input => ((input.Name == Parts.Lit) ? new ResourceReference(Name: Parts.HistoryColor) : input))],
                    },
                    _ => pass,
                }),
            ]
        );

        internal static readonly RenderGraphPackageFragment Compact = Value with {
            Resources = [.. Value.Resources.Select(static resource => resource.Name == Parts.HistoryWindow
                ? resource with { Count = [Term(CompactHistoryWindowWords, ShaderPipelineCountBasis.Extent, ShaderPipelineCountBasis.Viewports)] }
                : resource)],
        };

        // One float a render-extent pixel.
        private static IReadOnlyList<ShaderPipelineCountTerm> ReactivityCount => [Term(1, ShaderPipelineCountBasis.RenderExtent, ShaderPipelineCountBasis.Viewports)];
    }
}
