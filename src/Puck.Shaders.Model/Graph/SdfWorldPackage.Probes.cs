using Puck.Hosting;

namespace Puck.Shaders;

public static partial class SdfWorldPackage {
    /// <summary>The frames between two shadings of a held tile (<c>SdfViewsRate.Interval</c>); one in a pass that binds
    /// the rate tiles (<see cref="Parts.RateTiles"/>, or the decisions the bins pass copies from them) and zero in any
    /// other; and the output extent of the history a pass reads, in pixels, zero in a pass that reads none.</summary>
    public const string ViewsRate = "viewsRate";
    /// <summary>The bounds a pixel's history stands within. First the levels of 255 its light may move on the display
    /// before it restarts (<c>SdfTolerance.Value</c>), which the resolve reads through the display's curve
    /// (<see cref="ViewsRateTone"/>); zero in a view that holds no tile, which restarts by the share in the last
    /// component instead. Then, for a view that moved, the most detail a carried pixel may show
    /// (<c>SdfViewsRate.Detail</c>) and the most of a material's lobe the eye may cross (<c>SdfViewsRate.Lobe</c>), both
    /// zero in a view that holds no tile. Last the relative change of light that stands where no display value applies
    /// (<c>SdfViewsRate.LightChange</c>): a carried pixel's agreement with its history, and every restart of a view that
    /// holds no tile.</summary>
    public const string ViewsRateBounds = "viewsRateBounds";
    /// <summary>The display's curve as the resolve reads it to weigh a change of light in levels: the tone curve's peak,
    /// contrast, linear start and linear length (<c>float4</c>, <c>SdfToneCurve</c>); a zero peak applies no curve.</summary>
    public const string ViewsRateTone = "viewsRateTone";
    /// <summary>The toe power of <see cref="ViewsRateTone"/> (<c>float</c>).</summary>
    public const string ViewsRateToe = "viewsRateToe";
    /// <summary>The probe lookup's records as views reads them: <see cref="ViewsProbeWords"/> words a cell of
    /// <see cref="ViewsProbeRate"/> by <see cref="ViewsProbeRate"/> render-extent pixels. Each cell holds a record of
    /// <see cref="ViewsProbeRecordWords"/> words, addressed by cell like the visibility record by pixel, then its share
    /// of the pool of extra slots, then a mix a pixel (<c>sdf-views-probes.hlsli</c> owns the layout).</summary>
    public const string ViewsProbeRecords = "sdfViewsProbeRecords";
    /// <summary>The probe lookup's records as the probe lookup pass writes them.</summary>
    public const string ViewsProbeRecordsWritten = "sdfViewsProbeRecordsRW";
    /// <summary>The edge, in render-extent pixels, of the square cell one probe lookup serves: the view gathers the
    /// irradiance volume's probes once a cell, at its representative pixel, and each pixel blends the representatives
    /// of the four cells about it whose receivers are compatible with its own. It divides
    /// <see cref="ShaderPipelineStorageCounts.TileEdge"/>, the edge of the tile the records are counted per, so a tile
    /// holds whole cells. <c>SdfIsaHlsl</c> generates it as <c>SDF_VIEWS_PROBE_RATE</c>.</summary>
    public const uint ViewsProbeRate = 4;
    /// <summary>The words of one slot: everything a shading sample reads of one gather of the irradiance volume, which
    /// the probe lookup resolves so that no shading kernel holds a gather. Its share and flags, its blended six-axis
    /// cubes in fourteen words (the light a surface receives and the radiance a reflection adds, a shared-exponent
    /// colour a face, and the sky shares), its traced lights' agreement in nine (the light bits every measured corner
    /// holds, those any holds and those corners' summed weight) and four words listing the lights its corners disagree
    /// on with each one's share. <c>SdfIsaHlsl</c> generates it as <c>SDF_VIEWS_PROBE_SLOT_WORDS</c>.</summary>
    public const uint ViewsProbeSlotWords = 28;
    /// <summary>The words of one cell's record: its representative's slot, then the pool slot of the first of the cell's
    /// extras. <c>SdfIsaHlsl</c> generates it as <c>SDF_VIEWS_PROBE_RECORD_WORDS</c>.</summary>
    public const uint ViewsProbeRecordWords = (ViewsProbeSlotWords + 1);
    /// <summary>The words a cell adds to the pool of extra slots, which follows the records in the same buffer: a count of
    /// the slots taken, which <c>SdfWorldPassRecorder</c> zeroes before each lookup, then the slots. A pixel that no
    /// representative about it serves shares one with the pixels of its cell compatible with it; a slot a cell holds an
    /// extra for every cell, and a group of cells the pool has no room for keeps none, its pixels reading their
    /// representatives'. <c>SdfIsaHlsl</c> generates it as <c>SDF_VIEWS_PROBE_POOL_WORDS</c>.</summary>
    public const uint ViewsProbePoolWords = ViewsProbeSlotWords;
    /// <summary>The words a cell's pixels' mixes take, which follow the pool: one a pixel, naming the slots the pixel
    /// blends and their shares.</summary>
    public const uint ViewsProbeMixWords = (ViewsProbeRate * ViewsProbeRate);
    /// <summary>The words a cell adds to the lookup's misses, which follow the mixes: a count of the jobs no history entry
    /// served, which <c>SdfWorldPassRecorder</c> zeroes before each lookup, then a word a job, which the gathers kernel
    /// gathers and resolves. Two a cell hold every representative's job and every pool slot's, the most one dispatch
    /// sends. <c>SdfIsaHlsl</c> generates it as <c>SDF_VIEWS_PROBE_MISS_WORDS</c>.</summary>
    public const uint ViewsProbeMissWords = 2;
    /// <summary>The words the records' buffer holds for each cell: its record, its share of the pool, its pixels' mixes
    /// and its share of the misses. <c>SdfIsaHlsl</c> generates it as <c>SDF_VIEWS_PROBE_WORDS</c>.</summary>
    public const uint ViewsProbeWords = (((ViewsProbeRecordWords + ViewsProbePoolWords) + ViewsProbeMixWords) + ViewsProbeMissWords);
    /// <summary>The most groups of the probe lookup's gathers kernel, which <c>SdfWorldPassRecorder</c> dispatches after
    /// the lookup and whose lanes stride the lookup's misses: enough to fill the device when every job misses (a cold
    /// view), few enough that a frame whose history served every job costs little more than their launch. A view whose
    /// misses fit fewer groups dispatches only those (<see cref="ViewsProbeGatherGroupsOf"/>). <c>SdfIsaHlsl</c>
    /// generates it as <c>SDF_VIEWS_PROBE_GATHER_GROUPS</c>.</summary>
    public const uint ViewsProbeGatherGroups = 256;
    /// <summary>The lanes of one group of the probe lookup's gathers kernel.</summary>
    public const uint ViewsProbeGatherLanes = 64;

    /// <summary>Returns the groups the probe lookup's gathers kernel dispatches over records of a given size: as many as
    /// the misses the records hold room for need, at most <see cref="ViewsProbeGatherGroups"/>. KEEP IN SYNC with
    /// <c>sdfViewsProbeGatherGroups</c> (<c>sdf-views-probes.hlsli</c>), whose lanes stride by the groups this
    /// returns.</summary>
    /// <param name="recordsWords">The words of the records' buffer.</param>
    /// <returns>The group count, at least one.</returns>
    public static uint ViewsProbeGatherGroupsOf(ulong recordsWords) {
        var misses = Math.Max((recordsWords / ViewsProbeWords) * ViewsProbeMissWords, 1UL) - 1UL;

        return (uint)Math.Clamp((misses + (ViewsProbeGatherLanes - 1UL)) / ViewsProbeGatherLanes, 1UL, ViewsProbeGatherGroups);
    }

    /// <summary>The preceding render's probe gathers a view's probe lookup reuses: <see cref="ViewsProbeHistoryWords"/>
    /// words a cell, the gather the cell's representative read and the receiver and volume state it was taken at
    /// (<c>sdf-views-probe-history.hlsli</c> owns the packing). Every view keeps one at its own render extent, a nested
    /// view's at the share of the display it is shown at, since a kept gather validates itself against the receiver it
    /// was taken at and needs no jittered history. It is history, so it keeps two allocations: the one this render reads
    /// and the one it writes.</summary>
    public const string ViewsProbeHistory = "sdfViewsProbeHistory";
    /// <summary>The probe gathers the probe lookup writes for the next frame.</summary>
    public const string ViewsProbeHistoryWritten = "sdfViewsProbeHistoryRW";
    /// <summary>The words of one history entry: the receiver's point and normal, the gather's cages, weights and flags,
    /// the level it chose, and the volume's two serials (<c>sdf-probe-history.hlsli</c>). The opaque and glass lookups
    /// bind independent histories through the same interface. <c>SdfIsaHlsl</c> generates this as
    /// <c>SDF_VIEWS_PROBE_HISTORY_WORDS</c>.</summary>
    public const uint ViewsProbeHistoryWords = 17;

    // The cells of one tile of the extent, the basis the records are counted on.
    private const uint ViewsProbeCellsPerTile = ((ShaderPipelineStorageCounts.TileEdge / ViewsProbeRate) * (ShaderPipelineStorageCounts.TileEdge / ViewsProbeRate));

    // The probe lookup's history: an entry a cell, every view's cells, at the records' basis (a reduced or temporal view's
    // render extent through AtRenderExtent), two allocations, zero until the lookup first writes it (a zero entry holds no
    // gather).
    private static ShaderPipelineResource ProbeHistory => new(
        Count: [Term((ViewsProbeHistoryWords * ViewsProbeCellsPerTile), ShaderPipelineCountBasis.ExtentTiles, ShaderPipelineCountBasis.Viewports)],
        History: true,
        Initialization: ShaderPipelineInitialization.Zero,
        Kind: ShaderPipelineResourceKind.Buffer,
        Name: Parts.ProbeHistory,
        StrideBytes: sizeof(uint)
    );

    // The probe lookup pass: the visibility records and the preceding render's history in, the records and this render's
    // history out.
    private static RenderGraphFragmentPass ProbeLookup => new(
        CountsKernelWork: true,
        InputAccesses: [RenderGraphPortAccess.ComputeRead, RenderGraphPortAccess.ComputeRead],
        Inputs: [new ResourceReference(Name: Parts.Visibility), new ResourceReference(Name: Parts.ProbeHistory, PreviousFrame: true)],
        Name: Parts.ViewsProbes,
        OutputAccesses: [RenderGraphPortAccess.ComputeWrite, RenderGraphPortAccess.ComputeWrite],
        Outputs: [new ResourceReference(Name: Parts.Probes), new ResourceReference(Name: Parts.ProbeHistory)]
    );

    // The probe lookup's records: a record a cell, every view's cells, at the visibility record's extent basis.
    private static ShaderPipelineResource ProbeRecords => Buffer(
        count: [Term((ViewsProbeWords * ViewsProbeCellsPerTile), ShaderPipelineCountBasis.ExtentTiles, ShaderPipelineCountBasis.Viewports)],
        name: Parts.Probes,
        sizeBytes: null,
        strideBytes: sizeof(uint)
    );

    public static partial class Parts {
        /// <summary>The probe lookup pass: the irradiance volume's gather once a cell of the render extent, into the
        /// probe records views reads.</summary>
        public const string ViewsProbes = "views-probes";
        /// <summary>The probe records the probe lookup pass writes.</summary>
        public const string Probes = "viewsProbes";
        /// <summary>The probe lookup's history of gathers (<see cref="ViewsProbeHistory"/>).</summary>
        public const string ProbeHistory = "viewsProbeHistory";
    }
}
