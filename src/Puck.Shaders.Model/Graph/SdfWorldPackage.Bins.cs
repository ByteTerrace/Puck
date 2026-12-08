using Puck.Hosting;

namespace Puck.Shaders;

public static partial class SdfWorldPackage {
    /// <summary>The views filter's record as the binned views pass reads it: <see cref="ViewsFilterWords"/> words a
    /// render-extent pixel, the pixel's filtered occlusion and four shadow visibilities, then its edges, then the key
    /// light's filtered transmitted colour
    /// (<c>sdf-views-filter.hlsli</c> owns the packing), addressed like the visibility record.</summary>
    public const string ViewsFilterRecords = "sdfViewsFilterRecords";
    /// <summary>The views filter's record as the filter pass writes it.</summary>
    public const string ViewsFilterRecordsWritten = "sdfViewsFilterRecordsRW";
    /// <summary>The rate tiles as the views filter reads them: one survey word a tile of the render extent, a view after
    /// another, which says whether the tile shows one surface and whether it holds still on a smooth history
    /// (<c>passes/sdf-views-rate.hlsli</c> owns the bits). The surface pass writes every tile's word in a frame whose view
    /// decides its rate, and the filter reads them only in such a frame.</summary>
    public const string ViewsRateTiles = "sdfViewsRateTiles";
    /// <summary>The rate tiles as the surface pass writes them.</summary>
    public const string ViewsRateTilesWritten = "sdfViewsRateTilesRW";
    /// <summary>The shade bins as the binned views pass reads them: per view a header of <see cref="ShadeTileHeaderWords"/>
    /// words (each bin's tile count, its first entry in the tile list, the scatter's cursor, and the view's light-pool
    /// cursor), each tile's program mask, each tile's bin (<see cref="ShadeTilePlanes"/>), the tile list sorted by bin,
    /// each tile's two depth-cluster headers and occluder mask
    /// (<see cref="ShadeTileClusterWords"/> words a tile) and each tile's traced-light shares
    /// (<see cref="ShadeTileShareWords"/> words a tile); then each view's light-index pool, as many words as the host fits
    /// it to (<see cref="ShaderPipelineCountBasis.ShadeLightPool"/>; <c>sdf-views-filter.hlsli</c> owns the
    /// layout). The filter pass's recorder clears only each view's header, whose counts and pool cursor groups add to;
    /// every other word is written before it is read. The filter pass writes a tile's program mask and bin whatever its
    /// view shades; when the view shades finally (<c>worldFinalShadingMode</c>, uniform across the view), every group also
    /// writes its tile's nine cluster words and all <see cref="ShadeTileShareWords"/> share words (each lane stores
    /// one, <c>sdfViewsStoreTileShares</c>), and the binned views kernels read those only under the same condition; the
    /// bins pass writes the tile list, and a pool word is read only through a range its tile's cluster words name.</summary>
    public const string ShadeTiles = "sdfShadeTiles";
    /// <summary>The shade bins as the filter pass (tile bins, counts and cluster light lists) and the bins pass (offsets
    /// and the tile list) write them.</summary>
    public const string ShadeTilesWritten = "sdfShadeTilesRW";
    /// <summary>The binned views pass's indirect dispatch arguments as the bins pass writes them: per view, for each bin a
    /// record of three group counts for every tile, a bin's jobs in order, since a bin of jobs one tile wide holds a job a
    /// tile; then for each listed bin and owner <see cref="ShadeOwnerJobs"/> records of that owner's jobs.</summary>
    public const string ShadeArgumentsWritten = "sdfShadeArgumentsRW";
    /// <summary>The pass-group value holding each bin's job width in groups (zero for a bin the frame does not record),
    /// one component a bin, which the bins pass's arguments and the binned views pass's jobs share, and whose quarter bins
    /// gate the views filter's rate (<c>sdfShadeQuarterRecorded</c>).</summary>
    public const string ShadeBinWidths = "shadeBinWidths";
    /// <summary>The bins one binned views pass shades with, at most four (one component of
    /// <see cref="ShadeBinWidths"/> each): bin zero runs the plain kernel over tiles no pixel of which has a program,
    /// bin one the frame's shading selection over every other tile, and bins two and three are their quarter twins
    /// (<see cref="ShadeBinQuarter"/>). <c>SdfIsaHlsl</c> generates it as <c>SDF_SHADE_BINS</c>.</summary>
    public const uint ShadeBins = 4;
    /// <summary>The bit of a bin's index that makes it the quarter twin of its full-rate bin: its tiles are those whose
    /// shading rate the filter pass qualified (<c>passes/sdf-views-rate.hlsli</c>), and each of its groups shades one
    /// sample a 2 by 2 cell, the sample the jitter's phase picks, over <see cref="ShadeQuarterTiles"/> tiles, writing it to
    /// the whole cell. <c>SdfIsaHlsl</c> generates it as <c>SDF_SHADE_BIN_QUARTER</c>.</summary>
    public const uint ShadeBinQuarter = 2;
    /// <summary>The tiles one group of a quarter bin shades: a tile's sixteen cells take sixteen of the group's 64 lanes.
    /// <c>SdfIsaHlsl</c> generates it as <c>SDF_SHADE_QUARTER_TILES</c>.</summary>
    public const uint ShadeQuarterTiles = 4;
    /// <summary>The planes of one word a tile at the head of a view's shade bins after its header: each tile's program
    /// mask, each tile's bin, and the tile list sorted by bin. <c>SdfIsaHlsl</c> generates it as
    /// <c>SDF_SHADE_TILE_PLANES</c>.</summary>
    public const uint ShadeTilePlanes = 3;
    /// <summary>The word of a view's shade-bins header that holds its light-index pool cursor, after each bin's tile count,
    /// its offset in the tile list and its scatter cursor: once the views filter pass has run, the words every tile of the
    /// view asked the pool for, those it found no room for included. <c>SdfIsaHlsl</c> generates it as
    /// <c>SDF_SHADE_LIGHT_POOL_CURSOR_WORD</c>.</summary>
    public const uint ShadeLightPoolCursorWord = (3 * ShadeBins);
    /// <summary>The owners a shaded bin's tiles are listed by, one bit of a tile's program mask each: a program's identity
    /// bit (<c>SdfShadeHlsl.TileBit</c>, thirty of them), the plain kernel's and the interpreter's. A kernel whose pixels
    /// one owner's bit marks dispatches over that owner's tiles alone rather than walking the whole bin.
    /// <c>SdfIsaHlsl</c> generates it as <c>SDF_SHADE_OWNERS</c>.</summary>
    public const uint ShadeOwners = 32;
    /// <summary>The bins listed by owner: the shaded bin and its quarter twin (bins one and three), in that order. The
    /// plain bin needs no owner lists, since only the plain kernel walks it. <c>SdfIsaHlsl</c> generates it as
    /// <c>SDF_SHADE_OWNER_BINS</c>.</summary>
    public const uint ShadeOwnerBins = 2;
    /// <summary>The first word of a view's shade-bins header that holds each owner's tile count in each listed bin,
    /// <see cref="ShadeOwners"/> a bin; then each one's first entry in the owner list
    /// (<see cref="ShadeOwnerOffsetWord"/>), each one's scatter cursor (<see cref="ShadeOwnerCursorWord"/>), and the word
    /// that says the owner list overflowed (<see cref="ShadeOwnerOverflowWord"/>). <c>SdfIsaHlsl</c> generates each.</summary>
    public const uint ShadeOwnerCountWord = (ShadeLightPoolCursorWord + 1);
    /// <summary>The first header word of the owners' first entries in the owner list (<see cref="ShadeOwnerCountWord"/>).</summary>
    public const uint ShadeOwnerOffsetWord = (ShadeOwnerCountWord + (ShadeOwnerBins * ShadeOwners));
    /// <summary>The first header word of the owners' scatter cursors (<see cref="ShadeOwnerCountWord"/>).</summary>
    public const uint ShadeOwnerCursorWord = (ShadeOwnerOffsetWord + (ShadeOwnerBins * ShadeOwners));
    /// <summary>The header word that is non-zero once the owners' tiles outnumber the owner list
    /// (<see cref="ShadeOwnerEntries"/> a tile): every owner's jobs then walk their whole bin, as a kernel of several owners
    /// always does.</summary>
    public const uint ShadeOwnerOverflowWord = (ShadeOwnerCursorWord + (ShadeOwnerBins * ShadeOwners));
    /// <summary>The words of a view's shade-bins header: each bin's tile count, its offset in the tile list, its scatter
    /// cursor, the view's light-index pool cursor (<see cref="ShadeLightPoolCursorWord"/>), and the owners' counts,
    /// offsets, cursors and overflow word (<see cref="ShadeOwnerCountWord"/>). <c>SdfIsaHlsl</c> generates it as
    /// <c>SDF_SHADE_TILE_HEADER_WORDS</c>.</summary>
    public const uint ShadeTileHeaderWords = (ShadeOwnerOverflowWord + 1);
    /// <summary>The owner list's entries a tile of the view: a shaded tile is listed once for each owner its program mask
    /// marks, so the list holds tiles of up to this many owners on average over the whole view before it overflows
    /// (<see cref="ShadeOwnerOverflowWord"/>). <c>SdfIsaHlsl</c> generates it as <c>SDF_SHADE_OWNER_ENTRIES</c>.</summary>
    public const uint ShadeOwnerEntries = 4;
    /// <summary>The most jobs one owner of a listed bin records, each a record of indirect arguments after the bins' own
    /// (<see cref="ShadeArgumentsWritten"/>). A bin whose plan records more jobs has its kernels walk the whole bin.
    /// <c>SdfIsaHlsl</c> generates it as <c>SDF_SHADE_OWNER_JOBS</c>.</summary>
    public const uint ShadeOwnerJobs = 256;
    /// <summary>The most lights one depth cluster of a views or glass tile lists in its group memory; the cluster's lights
    /// past them are dropped and counted. <c>SdfIsaHlsl</c> generates it as <c>SDF_MAX_CLUSTER_LIGHTS</c>.</summary>
    public const uint ClusterLights = 256;
    /// <summary>The words of one tile's depth-cluster headers and occluder mask in the shade bins: <c>(offset, count)</c>
    /// for the near cluster, <c>(offset, count)</c> for the far cluster, the depth split float bits, then four words of
    /// the analytic occluder mask. <c>SdfIsaHlsl</c> generates it as <c>SDF_SHADE_TILE_CLUSTER_WORDS</c>.</summary>
    public const uint ShadeTileClusterWords = 9;
    /// <summary>The words of one tile's traced-light shares in the shade bins, after every tile's cluster headers: four
    /// words of up to <see cref="ShadeTileSharedLights"/> packed 16-bit <c>(lightIndex + 1)</c> identifiers, then for each
    /// cell of the four by four the tile's pixels blend, two UNORM16 shares a word for each of those lights in list order.
    /// <c>SdfIsaHlsl</c> generates it as <c>SDF_SHADE_TILE_SHARE_WORDS</c>.</summary>
    public const uint ShadeTileShareWords = (4 + (16 * (ShadeTileSharedLights / 2)));
    /// <summary>The most traced lights a tile's shares resolve (<see cref="ShadeTileShareWords"/>); a tile's walk reads any
    /// other traced light's share from its pixels' slots. <c>SdfIsaHlsl</c> generates it as
    /// <c>SDF_SHADE_TILE_SHARED_LIGHTS</c>.</summary>
    public const uint ShadeTileSharedLights = 8;
    /// <summary>The words of one pixel's views filter record. <c>SdfIsaHlsl</c> generates it as
    /// <c>SDF_VIEWS_FILTER_WORDS</c>.</summary>
    public const uint ViewsFilterWords = 4;

    /// <summary>Returns a fragment whose views pass shades in bins, for a view whose frame runs authored programs: the
    /// views filter's tile gather moves into <see cref="Parts.ViewsFilter"/>, which writes each pixel's filtered
    /// occlusion and shadows into a record of its own and each 8 by 8 tile's bin and light masks into the shade bins;
    /// <see cref="Parts.ViewsBins"/> counts the bins into offsets, the indirect arguments of each bin's jobs and the tile
    /// list sorted by bin; and <see cref="Parts.Views"/> dispatches each bin's jobs indirectly with that bin's kernel, so
    /// a tile with no program never carries the registers of one. A view of a frame with no program runs the fragment as
    /// it stands and allocates none of this.</summary>
    /// <param name="fragment">The fragment, any of the package's.</param>
    /// <returns>The fragment with the filter and bins passes and their storages.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="fragment"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="fragment"/> has no views pass, or already shades in
    /// bins.</exception>
    public static RenderGraphPackageFragment WithBins(RenderGraphPackageFragment fragment) {
        ArgumentNullException.ThrowIfNull(argument: fragment);

        if (!fragment.Passes.Any(predicate: static pass => (pass.Name == Parts.Views))) {
            throw new ArgumentException(message: "The fragment has no views pass to bin.", paramName: nameof(fragment));
        }
        if (fragment.Passes.Any(predicate: static pass => (pass.Name == Parts.ViewsFilter))) {
            throw new ArgumentException(message: "The fragment already shades in bins.", paramName: nameof(fragment));
        }

        // Every storage follows the visibility record's extent basis, the render extent's in a reduced or temporal view.
        var visibility = fragment.Resources.Single(predicate: static resource => (resource.Name == Parts.Visibility));
        var pixels = visibility.Count!;
        // Each tile's program mask, its bin, its entry in the tile list, its cluster headers, its traced-light shares and
        // its owners' entries, then each view's light pool.
        ShaderPipelineCountTerm[] bins = [
            Term(ShadeTileHeaderWords, ShaderPipelineCountBasis.Viewports),
            .. PerTile(pixels: pixels, elements: (((ShadeTilePlanes + ShadeTileClusterWords) + ShadeTileShareWords) + ShadeOwnerEntries)),
            Term(1, ShaderPipelineCountBasis.Viewports, ShaderPipelineCountBasis.ShadeLightPool),
        ];
        var passes = new List<RenderGraphFragmentPass>(capacity: (fragment.Passes.Count + 2));

        foreach (var pass in fragment.Passes) {
            if (pass.Name != Parts.Views) {
                passes.Add(item: pass);
                continue;
            }
            // The filter reads the probe records for the lights each tile's probes see.
            passes.Add(item: Pass(inputs: [Parts.Visibility, Parts.Probes], name: Parts.ViewsFilter, outputs: [Parts.Filter, Parts.ShadeTiles]));
            passes.Add(item: Pass(name: Parts.ViewsBins, outputs: [Parts.ShadeBinned, Parts.ShadeArguments]));
            passes.Add(item: pass with {
                Dispatch = ShaderPipelineDispatch.Indirect(arguments: Parts.ShadeArguments),
                InputAccesses = [.. pass.InputAccesses, RenderGraphPortAccess.ComputeRead, RenderGraphPortAccess.ComputeRead],
                Inputs = [.. pass.Inputs, new ResourceReference(Name: Parts.Filter), new ResourceReference(Name: Parts.ShadeBinned)],
            });
        }

        return fragment with {
            Passes = passes,
            Resources = [
                .. fragment.Resources,
                visibility with { Name = Parts.Filter, StrideBytes = sizeof(uint), Count = [.. pixels.Select(selector: static term => term with { Elements = ViewsFilterWords })] },
                visibility with { Name = Parts.ShadeTiles, StrideBytes = sizeof(uint), Count = bins },
                new ShaderPipelineResource(
                    Count: bins,
                    From: Parts.ShadeTiles,
                    Kind: ShaderPipelineResourceKind.Buffer,
                    Name: Parts.ShadeBinned,
                    PreservesPredecessor: true,
                    StrideBytes: sizeof(uint)
                ),
                Buffer(
                    count: [
                        .. PerTile(pixels: pixels, elements: (ShadeBins * 3)),
                        Term((ShadeOwnerBins * ShadeOwners * ShadeOwnerJobs * 3), ShaderPipelineCountBasis.Viewports),
                    ],
                    name: Parts.ShadeArguments,
                    sizeBytes: null,
                    strideBytes: sizeof(uint)
                ),
            ],
        };
    }

    public static partial class Parts {
        /// <summary>The views filter pass of a binned view: the views filter's averages into the filter record and each
        /// tile's bin, count and light masks into the shade bins.</summary>
        public const string ViewsFilter = "views-filter";
        /// <summary>The bins pass of a binned view: each bin's offset, its jobs' indirect arguments and the tile list
        /// sorted by bin.</summary>
        public const string ViewsBins = "views-bins";
        /// <summary>The views filter record the filter pass writes.</summary>
        public const string Filter = "viewsFilter";
        /// <summary>The rate tiles of a fragment that decides its shading rate (<see cref="WithRate"/>), which the surface
        /// pass writes and the views filter reads.</summary>
        public const string RateTiles = "rateTiles";
        /// <summary>The shade bins as the filter pass leaves them: each tile's bin and light masks and each bin's
        /// count.</summary>
        public const string ShadeTiles = "shadeTiles";
        /// <summary>The shade bins as the bins pass leaves them: with each bin's offset and the tile list.</summary>
        public const string ShadeBinned = "shadeBins";
        /// <summary>The binned views pass's indirect dispatch arguments.</summary>
        public const string ShadeArguments = "shadeArguments";
    }
}
