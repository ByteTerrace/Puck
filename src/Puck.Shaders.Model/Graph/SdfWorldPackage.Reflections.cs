using Puck.Maths;

namespace Puck.Shaders;

public static partial class SdfWorldPackage {
    /// <summary>The screen-space reflection records: <see cref="ViewsReflectionWords"/> words a cell of the render extent,
    /// the cell a square of the pixels one mirror ray serves (<see cref="ReflectionCellOf"/>), laid out by cell
    /// (<c>passes/sdf-views-reflections.hlsli</c> owns the packing): the colour the cell's ray reaches, at the stored light
    /// scale (<see cref="LightScale"/>), the shares of the reflection it answers by that colour and by the open sky, how far
    /// the ray ran, and the tangent plane of the pixel it was traced from, by which the reflection pass answers each pixel
    /// from the cells about it (<see cref="ReflectionPixels"/>). The glass shading pass reads records of its own laid out
    /// alike.</summary>
    public const string ViewsReflections = "sdfViewsReflections";
    /// <summary>The screen-space reflection records as the reflection pass writes them.</summary>
    public const string ViewsReflectionsWritten = "sdfViewsReflectionsRW";
    /// <summary>The screen-space reflections as views reads them: <see cref="ReflectionPixelWords"/> words a pixel of the
    /// render extent (<c>passes/sdf-views-reflections.hlsli</c> owns the packing), the reflected colour under its share and
    /// the shares of the reflection it and the open sky answer, which the reflection pass's last step reconstructs for each
    /// pixel from the records (<see cref="ViewsReflections"/>) about it and views blends over the irradiance volume's
    /// reflection.</summary>
    public const string ReflectionPixels = "sdfReflectionPixels";
    /// <summary>The per-pixel reflections (<see cref="ReflectionPixels"/>) as the reflection pass writes them.</summary>
    public const string ReflectionPixelsWritten = "sdfReflectionPixelsRW";
    /// <summary>The reflection pass's tile survey as its kernels write and read it: per view a header word, nonzero where the
    /// survey listed any render tile, then a word a render tile, nonzero where any of its pixels may reflect the screen
    /// (<c>passes/sdf-views-reflections.hlsli</c> owns the layout). The pass's prefilter runs only for a view with a listed
    /// tile, and its tracing and answering kernels only over listed tiles.</summary>
    public const string ReflectionTilesWritten = "sdfReflectionTilesRW";
    /// <summary>The words of one pixel's reflection (<see cref="ReflectionPixels"/>). <c>SdfIsaHlsl</c> generates it as
    /// <c>SDF_REFLECTION_PIXEL_WORDS</c>.</summary>
    public const uint ReflectionPixelWords = 2;
    /// <summary>The preceding frame's resolved colour the reflection pass reads a mirror ray's hit from: the history colour
    /// (<see cref="HistoryColor"/>) of a temporal fragment, which holds the lit image premultiplied by coverage.</summary>
    public const string ReflectionHistory = "sdfReflectionHistory";
    /// <summary>The preceding frame's history colour prefiltered for the reflection pass, which its prefilter writes and its
    /// later kernels read: <see cref="ReflectionColorLevels"/> levels over the output extent, each texel the mean of its
    /// block of history pixels, premultiplied by coverage as the history is, two words of half-floats a texel, so a ray's
    /// hit reads the level its specular lobe's footprint spans in one filtered sample (<c>frame/sdf-reflection-color.hlsli</c>
    /// owns the layout).</summary>
    public const string ReflectionColorWritten = "sdfReflectionColorRW";
    /// <summary>The prefiltered history colour (<see cref="ReflectionColorWritten"/>) as a pass after the reflection pass
    /// reads it: the glass shading pass, whose panes trace the same mirror rays.</summary>
    public const string ReflectionColor = "sdfReflectionColor";
    /// <summary>The levels of the prefiltered history colour (<see cref="ReflectionColorWritten"/>) above the output extent,
    /// the coarsest a texel of 32 pixels a side: one group of the prefilter reduces a 32 by 32 block of history pixels to
    /// every level. <c>SdfIsaHlsl</c> generates it as <c>SDF_REFLECTION_COLOR_LEVELS</c>.</summary>
    public const uint ReflectionColorLevels = 5;
    // The words a tile of the output extent provides the prefiltered colour, two a texel: a level k texel spans 2^k pixels,
    // so level one takes at most sixteen a tile's ceiling, level two four, and every level from three one.
    private const uint ReflectionColorWordsPerTile = (2 * (16 + 4 + (ReflectionColorLevels - 2)));
    /// <summary>The depth pyramid the reflection pass marches its mirror rays through, which the pyramid pass writes in a
    /// fragment that reflects (<see cref="ReflectionDepthWritten"/>): levels one to <see cref="ReflectionDepthLevels"/> of the
    /// render extent, each texel the inverse forward depth of the nearest surface of its block, zero where none is
    /// covered (<c>frame/sdf-reflection-depth.hlsli</c> owns the layout).</summary>
    public const string ReflectionDepth = "sdfReflectionDepth";
    /// <summary>The pyramid pass's writable binding of <see cref="ReflectionDepth"/>.</summary>
    public const string ReflectionDepthWritten = "sdfReflectionDepthRW";
    /// <summary>The pass-group value holding the edge, in render pixels, of the square cell one mirror ray serves where
    /// the view's fragment holds the reflection pass (<see cref="Parts.ViewsReflections"/>), so views reads the records
    /// and the reflection pass traces a cell a ray; zero, views reflects the irradiance volume alone (<c>uint</c>).</summary>
    public const string ScreenReflections = "screenReflections";
    /// <summary>The pass-group value holding the least share of the light arriving from every side that a surface's
    /// reflection of the screen returns for its mirror ray to be traced, the view's tolerance in levels of 256
    /// (<c>float</c>); a share no surface returns where the view traces none.</summary>
    public const string ReflectionLeast = "reflectionLeast";
    /// <summary>The words of one cell's reflection record. <c>SdfIsaHlsl</c> generates it as
    /// <c>SDF_VIEWS_REFLECTION_WORDS</c>.</summary>
    public const uint ViewsReflectionWords = 4;
    /// <summary>Gets the outcomes a traced mirror ray answers, one named detail row of the reflection pass's work counters
    /// each, in row order, and the row of the pixels the pass answers from them: each ray counts as a texel and its pyramid
    /// reads as steps in the row of its outcome (<c>sdfReflectAlong</c>), so the rows before the last sum to the pass's
    /// rays and reads. <c>hit</c> read the surface it met from the
    /// preceding frame's history; <c>history-rejected</c> met a surface the history showed hidden behind a nearer one
    /// there; <c>hit-unread</c> met a surface it could not place in the history (no history yet, a cut, a face turned
    /// from the ray, or a place outside the preceding view); <c>faded</c> read one but the screen's edge or a walk behind
    /// an occluder left it no share; <c>behind-surface</c> met only what lies behind its own surface's plane;
    /// <c>open-sky</c> passed in front of everything and answered the open sky; <c>march-missed</c> passed to its end
    /// meeting nothing it could answer, or gave up behind an occluder; <c>march-exhausted</c> ran out of reads first; and
    /// <c>unmarched</c> had no segment on the screen to march. The last row, <c>re-aimed</c>, is the pass's answering kernel's:
    /// a pixel it answered counts as a texel, and each read of the history where a cell's ray re-aimed along the pixel's own
    /// mirror ray lands as a step. <c>SdfIsaHlsl</c> generates each row's index as
    /// <c>SDF_REFLECT_OUTCOME_&lt;LABEL&gt;</c>.</summary>
    public static IReadOnlyList<string> ReflectionOutcomes { get; } = [
        "hit", "history-rejected", "hit-unread", "faded", "behind-surface", "open-sky", "march-missed", "march-exhausted", "unmarched", "re-aimed",
    ];
    /// <summary>The levels of the reflection pyramid above the render extent, the coarsest a texel of 256 pixels a side.
    /// <c>SdfIsaHlsl</c> generates it as <c>SDF_REFLECTION_DEPTH_LEVELS</c>.</summary>
    public const uint ReflectionDepthLevels = 8;
    /// <summary>The level the pyramid pass reduces in each group's own memory, above which its groups gather the levels
    /// with atomics into words the recorder clears first: the level a group of 8 by 8 invocations of level one makes
    /// one texel of (<c>SdfReflectDepthGroupLevel</c>).</summary>
    public const uint ReflectionDepthGroupLevel = 4;
    /// <summary>The words of one texel's plane in the reflection pyramid's levels one to
    /// <see cref="ReflectionDepthGroupLevel"/>, which a group writes whole: the inverse forward depth at the texel's centre
    /// and its change per render pixel along each axis where the texel's block lies on one plane, zero at the centre where
    /// it does not. <c>SdfIsaHlsl</c> generates it as <c>SDF_REFLECTION_PLANE_WORDS</c>.</summary>
    public const uint ReflectionPlaneWords = 3;
    /// <summary>The words of one texel's plane in the reflection pyramid's levels above
    /// <see cref="ReflectionDepthGroupLevel"/>, which the groups gather with atomics into words the recorder clears: which
    /// kinds of child the texel holds, and the greatest and least of its planar children's centre and slopes, taken about
    /// the texel's centre (<c>frame/sdf-reflection-depth.hlsli</c> owns the layout). <c>SdfIsaHlsl</c> generates it as
    /// <c>SDF_REFLECTION_GATHERED_PLANE_WORDS</c>.</summary>
    public const uint ReflectionGatheredPlaneWords = 7;
    // The words a tile of the render extent provides the pyramid: a level k texel spans 2^k pixels, so level one takes at
    // most sixteen a tile's ceiling, level two four, and every level from three one; each level also holds a plane a
    // texel, whole to the group's level and gathered above it.
    private const uint ReflectionDepthWordsPerTile = ((16 + 4 + (ReflectionDepthLevels - 2))
        + (ReflectionGatheredPlaneWords * (ReflectionDepthLevels - ReflectionDepthGroupLevel))
        + (ReflectionPlaneWords * (16 + 4 + (ReflectionDepthGroupLevel - 2))));

    /// <summary>Returns the words of the reflection pyramid's levels below <paramref name="level"/>, from level one, for a
    /// render extent: the first word of that level, as <c>sdfReflectDepthBase</c> lays the levels out. The recorder clears
    /// the levels the pyramid pass gathers with atomics by it.</summary>
    /// <param name="width">The render width, in pixels.</param>
    /// <param name="height">The render height, in pixels.</param>
    /// <param name="level">The level, from one to one past <see cref="ReflectionDepthLevels"/>.</param>
    /// <returns>The words below the level.</returns>
    public static ulong ReflectionDepthWordsBelow(uint width, uint height, uint level) {
        var words = 0UL;

        for (var below = 1; (below < level); below++) {
            words += (((ulong)width).CeilingDivide(divisor: (1UL << below)) * ((ulong)height).CeilingDivide(divisor: (1UL << below)));
        }
        return words;
    }
    /// <summary>Returns the range of the reflection pyramid's words the pyramid pass gathers with atomics, for a render
    /// extent: the depths of the levels above <see cref="ReflectionDepthGroupLevel"/> and their planes, which lie after every
    /// level's depth, as <c>sdfReflectGatheredPlaneWord</c> lays them out. The recorder clears it to zero before the
    /// pass.</summary>
    /// <param name="width">The render width, in pixels.</param>
    /// <param name="height">The render height, in pixels.</param>
    /// <returns>The first word of the range and the word past its end.</returns>
    public static (ulong First, ulong End) ReflectionDepthGathered(uint width, uint height) {
        var first = ReflectionDepthWordsBelow(width: width, height: height, level: (ReflectionDepthGroupLevel + 1));
        var depths = ReflectionDepthWordsBelow(width: width, height: height, level: (ReflectionDepthLevels + 1));

        return (first, (depths + (ReflectionGatheredPlaneWords * (depths - first))));
    }
    /// <summary>Returns the edge, in render pixels, of the cell one mirror ray serves in a fragment whose reflection records
    /// are <paramref name="records"/>, read from the words it holds a tile (<see cref="WithReflections"/>), the one place the
    /// edge a graph allocated for is read back.</summary>
    /// <param name="records">The reflection records' resource as the fragment declares it.</param>
    /// <returns>The cell's edge in pixels.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="records"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="records"/> holds no cell's words a tile.</exception>
    public static uint ReflectionCellOf(ShaderPipelineResource records) {
        ArgumentNullException.ThrowIfNull(argument: records);

        var words = (records.Count is [var term, ..] ? term.Elements : 0UL);

        foreach (var cell in ReflectionCells) {
            if (words == ReflectionWordsPerTile(cell: cell)) {
                return cell;
            }
        }
        throw new ArgumentException(message: $"'{records.Name}' holds {words} words a tile, no reflection cell's.", paramName: nameof(records));
    }

    /// <summary>The cell edges a fragment may trace its mirror rays at, in render pixels: one ray a pixel, or one a 2 by 2
    /// block, whose pixels take turns casting it.</summary>
    public static IReadOnlyList<uint> ReflectionCells { get; } = [1, 2];

    // The words the records hold for a tile of the render extent at a cell edge.
    private static ulong ReflectionWordsPerTile(uint cell) =>
        (((ShaderPipelineStorageCounts.TileEdge / cell) * (ShaderPipelineStorageCounts.TileEdge / cell)) * ViewsReflectionWords);

    /// <summary>Returns a fragment whose views pass reads screen-space reflections: the pyramid pass also writes the
    /// reflection pyramid (<see cref="ReflectionDepth"/>), and <see cref="Parts.ViewsReflections"/> runs before views,
    /// prefiltering the preceding frame's history colour (<see cref="ReflectionColorWritten"/>) and then tracing one mirror
    /// ray a cell of <paramref name="cell"/> pixels a side through it, reading what each reaches from that colour at its
    /// lobe's footprint, which views blends over the irradiance volume's reflection. Only a fragment
    /// that keeps the history colour (<see cref="IsTemporal"/>) has a picture to read.</summary>
    /// <param name="fragment">A temporal fragment.</param>
    /// <param name="cell">The cell's edge, one of <see cref="ReflectionCells"/>.</param>
    /// <returns>The fragment with the reflection pass, its pyramid and its records.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="fragment"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="fragment"/> keeps no history colour, has no views or pyramid
    /// pass, or already reflects, or <paramref name="cell"/> is none of <see cref="ReflectionCells"/>.</exception>
    public static RenderGraphPackageFragment WithReflections(RenderGraphPackageFragment fragment, uint cell) {
        ArgumentNullException.ThrowIfNull(argument: fragment);

        if (!ReflectionCells.Contains(value: cell)) {
            throw new ArgumentException(message: $"A reflection cell is {string.Join(separator: " or ", values: ReflectionCells)} pixels a side, not {cell}.", paramName: nameof(cell));
        }
        if (!IsTemporal(fragment: fragment)) {
            throw new ArgumentException(message: "The fragment keeps no history colour to reflect.", paramName: nameof(fragment));
        }
        if (!fragment.Passes.Any(predicate: static pass => (pass.Name == Parts.Views)) || !fragment.Passes.Any(predicate: static pass => (pass.Name == Parts.Pyramid))) {
            throw new ArgumentException(message: "The fragment has no views or pyramid pass to reflect with.", paramName: nameof(fragment));
        }
        if (fragment.Passes.Any(predicate: static pass => (pass.Name == Parts.ViewsReflections))) {
            throw new ArgumentException(message: "The fragment already reflects.", paramName: nameof(fragment));
        }

        // The records and the pyramid follow the visibility record's extent basis, the render extent's in a temporal view,
        // counted per tile of it.
        var visibility = fragment.Resources.Single(predicate: static resource => (resource.Name == Parts.Visibility));
        var passes = new List<RenderGraphFragmentPass>(capacity: (fragment.Passes.Count + 1));

        foreach (var pass in fragment.Passes) {
            if (pass.Name == Parts.Pyramid) {
                passes.Add(item: pass with {
                    OutputAccesses = [.. pass.OutputAccesses, RenderGraphPortAccess.ComputeWrite],
                    Outputs = [.. pass.Outputs, new ResourceReference(Name: Parts.ReflectionDepth)],
                });
                continue;
            }
            if (pass.Name != Parts.Views) {
                passes.Add(item: pass);
                continue;
            }
            // The preceding frame's history surface names the receiver each history pixel shows, so a hit is read only
            // where the history shows that surface.
            passes.Add(item: new RenderGraphFragmentPass(
                CountsKernelWork: true,
                InputAccesses: [.. Enumerable.Repeat(count: 6, element: RenderGraphPortAccess.ComputeRead)],
                Inputs: [
                    new ResourceReference(Name: Parts.MeshTarget),
                    new ResourceReference(Name: Parts.Visibility),
                    new ResourceReference(Name: Parts.HistoryColor, PreviousFrame: true),
                    new ResourceReference(Name: Parts.HistorySurface, PreviousFrame: true),
                    new ResourceReference(Name: Parts.ReflectionDepth),
                    new ResourceReference(Name: Parts.DrawThinning),
                ],
                Name: Parts.ViewsReflections,
                OutputAccesses: [RenderGraphPortAccess.ComputeWrite, RenderGraphPortAccess.ComputeWrite, RenderGraphPortAccess.ComputeWrite, RenderGraphPortAccess.ComputeWrite],
                Outputs: [new ResourceReference(Name: Parts.Reflections), new ResourceReference(Name: Parts.ReflectionColor), new ResourceReference(Name: Parts.ReflectionPixels),
                    new ResourceReference(Name: Parts.ReflectionTiles)]
            ));
            passes.Add(item: pass with {
                InputAccesses = [.. pass.InputAccesses, RenderGraphPortAccess.ComputeRead],
                Inputs = [.. pass.Inputs, new ResourceReference(Name: Parts.ReflectionPixels)],
            });
        }

        return fragment with {
            Passes = passes,
            Resources = [
                .. fragment.Resources,
                visibility with { Name = Parts.Reflections, StrideBytes = sizeof(uint), Count = PerTile(pixels: visibility.Count!, elements: ReflectionWordsPerTile(cell: cell)) },
                visibility with {
                    Name = Parts.ReflectionPixels, StrideBytes = sizeof(uint),
                    Count = PerTile(pixels: visibility.Count!, elements: (ShaderPipelineStorageCounts.TileEdge * ShaderPipelineStorageCounts.TileEdge * ReflectionPixelWords)),
                },
                // The tile survey's header word a view, then a word a render tile.
                visibility with {
                    Name = Parts.ReflectionTiles, StrideBytes = sizeof(uint),
                    Count = [Term(1, ShaderPipelineCountBasis.Viewports), .. PerTile(pixels: visibility.Count!, elements: 1)],
                },
                // One pyramid serves the view's every viewport, as the occlusion's pyramid does.
                visibility with { Name = Parts.ReflectionDepth, StrideBytes = sizeof(uint), Count = PerTile(pixels: visibility.Count!, elements: ReflectionDepthWordsPerTile, perViewport: false) },
                // The prefiltered colour follows the history colour: the output extent, one for the view as the history is.
                Buffer(count: [Term(ReflectionColorWordsPerTile, ShaderPipelineCountBasis.ExtentTiles)], name: Parts.ReflectionColor, sizeBytes: null, strideBytes: sizeof(uint)),
            ],
        };
    }

    public static partial class Parts {
        /// <summary>The reflection pass: a mirror ray a cell, marched through the reflection pyramid, its hit read from
        /// the preceding frame's history colour, into the records views blends over the irradiance volume's
        /// reflection.</summary>
        public const string ViewsReflections = "views-reflections";
        /// <summary>The reflection records the reflection pass writes (<see cref="SdfWorldPackage.ViewsReflections"/>).</summary>
        public const string Reflections = "viewsReflections";
        /// <summary>The per-pixel reflections the reflection pass writes and views reads
        /// (<see cref="SdfWorldPackage.ReflectionPixels"/>).</summary>
        public const string ReflectionPixels = "reflectionPixels";
        /// <summary>The reflection pass's tile survey (<see cref="SdfWorldPackage.ReflectionTilesWritten"/>).</summary>
        public const string ReflectionTiles = "reflectionTiles";
        /// <summary>The reflection pyramid the pyramid pass writes (<see cref="SdfWorldPackage.ReflectionDepth"/>).</summary>
        public const string ReflectionDepth = "reflectionDepth";
        /// <summary>The prefiltered history colour the reflection pass writes and reads (<see cref="SdfWorldPackage.ReflectionColorWritten"/>).</summary>
        public const string ReflectionColor = "reflectionColor";
    }
}
