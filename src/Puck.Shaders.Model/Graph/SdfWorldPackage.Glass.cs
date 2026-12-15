using Puck.Hosting;

namespace Puck.Shaders;

public static partial class SdfWorldPackage {
    /// <summary>The glass raster pass's writable binding of the glass sums: a pool of slots, one a tile of the render grid
    /// the frame's glass covers, which the raster claims as it first writes in the tile. The buffer holds every slot's
    /// header first, densely (its owner word, the tile it holds plus one or zero while free, and a spare word), then each
    /// slot's sums: for each of the tile's <see cref="GlassTilePixels"/> pixels the signed path length, winding, RGB
    /// optical depth, the layer list of its nearest front faces, signed material key and nearest exit, and the front words
    /// the glass tiles pass resolves the nearest front face into (<see cref="GlassSumWords"/>). The raster
    /// integrates oriented crossings up to the opaque hit in integer arithmetic so draw order does not change the result.
    /// See <c>frame/sdf-glass.hlsli</c> for the packing, the clipping rules and the claim.</summary>
    public const string GlassSumsWritten = "sdfGlassSumsRW";
    /// <summary>The glass raster pass's 64-bit view of the glass sums' buffer, through which a front face enters the
    /// pixel's layer list (<see cref="GlassLayers"/> entries, each one atomically ordered key). See
    /// <c>frame/sdf-glass.hlsli</c>.</summary>
    public const string GlassLayersWritten = "sdfGlassLayersRW";
    /// <summary>The glass sums as the glass probe lookup and the glass shading pass read them: the layer list's first entry
    /// names the nearest visible front face, whose ray distance and normals the glass tiles pass resolved into the
    /// pixel's front words, which those passes take their interface from.</summary>
    public const string GlassSums = "sdfGlassSums";
    /// <summary>The glass sums as the glass tiles' upkeep reads and writes them (<c>passes/sdf-glass-tiles.comp.hlsl</c>):
    /// the glass clear zeroes the slots of the tiles the preceding raster listed, and the glass tiles pass counts the
    /// pool's slots and resolves each listed pixel's front interface into its front words.</summary>
    public const string GlassSumsUpkeepWritten = "sdfGlassSumsUpkeepRW";
    /// <summary>The glass tiles as the glass probe lookup, the sky, the resolve and the composite read them: the header (the
    /// tiles and the blocks listed), the marked and shown masks of the render grid's 8 by 8 tiles, the tile list, each
    /// tile's slot word (its slot in the glass pool plus one, zero for a tile no slot holds) and the slot word it held the
    /// frame before, and the marked mask and list of the blocks of tiles the probe lookup's groups cover,
    /// <c>frame/sdf-glass-tiles.hlsli</c> owning the layout. The glass raster marks every tile it writes sums in and claims
    /// its slot, the glass tiles pass lists the marked tiles in tile order and the blocks holding a slotted one, and the glass
    /// shading pass shades only the listed tiles that hold a slot, shows each where some pixel needs glass and writes the
    /// glass image and the sky filter of every pixel of a tile it shows; the readers take them only where the shown mask
    /// holds the pixel's tile, and the lit image views wrote everywhere else. A reader binds them only in a frame whose glass
    /// passes ran (<c>SdfWorldPasses.GlassSeen</c>), the tables' dummy otherwise, which holds no tile.</summary>
    public const string GlassTiles = "sdfGlassTiles";
    /// <summary>The glass tiles as the glass clear, the glass raster, the glass tiles pass and the glass shading pass write
    /// them (<see cref="GlassTiles"/>).</summary>
    public const string GlassTilesWritten = "sdfGlassTilesRW";
    /// <summary>The glass passes' indirect dispatch arguments as the glass tiles pass writes them: a record of three group
    /// counts for each job of the shading pass's plan, followed by a record for paired reflection tiles
    /// (<see cref="GlassReflectionArgumentsRecord"/>) and one for probe blocks (<see cref="GlassProbeArgumentsRecord"/>).</summary>
    public const string GlassArgumentsWritten = "sdfGlassArgumentsRW";
    /// <summary>The glass reflections, in a fragment that reflects: records laid out as the views' reflection records
    /// (<see cref="ViewsReflections"/>), at their cell, each what the screen-space mirror ray off its representative
    /// pixel's nearest pane face answered, which the glass shading pass traces in its first dispatch
    /// (<c>passes/sdf-glass-reflections.comp.hlsl</c>) and reads as views read theirs as it shades.</summary>
    public const string GlassReflectionsWritten = "sdfGlassReflectionsRW";
    /// <summary>The pass-group value holding the glass shading plan's jobs: the tiles one job dispatches at most, and the
    /// jobs it records, which the glass tiles pass writes the arguments of and the shading pass dispatches.</summary>
    public const string GlassJobs = "glassJobs";
    /// <summary>The glass image as the sky, the resolve and the composite read it: a slot of the glass pool's for each tile
    /// the glass tiles show, at the slot the tile's slot word names (<see cref="GlassTiles"/>), holding each of the tile's
    /// pixels' glass-shaded colour as four halves in two words, then each pixel's sky filter, written only in the tiles
    /// the shading pass shows (<c>frame/sdf-glass-tiles.hlsli</c>). Its slots are the glass sums' slots, so a tile's sums and
    /// image share one slot number.</summary>
    public const string GlassImage = "sdfGlassImage";
    /// <summary>The glass image as the glass shading pass writes it (<see cref="GlassImage"/>).</summary>
    public const string GlassImageWritten = "sdfGlassImageRW";
    /// <summary>The words one render-extent pixel holds in the glass sums: the thickness and the RGB optical depth (eight
    /// words of 64-bit sums), the layer list's <see cref="GlassLayers"/> 64-bit entries, the material key, the nearest
    /// exit and the winding, then the front words the glass tiles pass resolves the nearest front face into: its ray
    /// distance, its shading normal and its geometric normal. Even, so every pixel's layer list lies on 64-bit words.
    /// <c>SdfIsaHlsl</c> generates it as <c>SDF_GLASS_SUM_WORDS</c>.</summary>
    public const uint GlassSumWords = ((8 + (2 * GlassLayers)) + 6);
    /// <summary>The pixels of one glass tile, an 8 by 8 group of the render grid, as the views' groups are
    /// (<see cref="ShaderPipelineStorageCounts.TileEdge"/> a side).</summary>
    public const uint GlassTilePixels = (ShaderPipelineStorageCounts.TileEdge * ShaderPipelineStorageCounts.TileEdge);
    /// <summary>The words of the glass tiles' header, before the masks: the count of tiles listed, the count of blocks
    /// listed, then spare words. <c>SdfIsaHlsl</c> generates it as <c>SDF_GLASS_TILE_HEADER_WORDS</c>.</summary>
    public const uint GlassTileHeaderWords = 4;
    /// <summary>The words the glass tiles hold for each tile of the render grid: a word of each of the tile masks' regions
    /// (of which the mask uses one bit), its list entry, its slot word, the slot word it held the frame before, and a word
    /// of the block mask's and the block list's regions, which a block's first tile's number bounds.
    /// <c>SdfIsaHlsl</c> generates it as <c>SDF_GLASS_TILE_WORDS</c>.</summary>
    public const uint GlassTileWords = 7;
    /// <summary>The words each glass sums slot's header holds, in the dense run of headers before the slots' sums: the
    /// owner word the raster claims the slot through, and a spare word, so the headers end on a 64-bit word and every
    /// pixel's layer list lies on 64-bit words. <c>SdfIsaHlsl</c> generates it as <c>SDF_GLASS_SLOT_HEADER_WORDS</c>.</summary>
    public const uint GlassSlotHeaderWords = 2;
    /// <summary>The words the glass sums hold for one slot: its header and a tile's pixels' sums. <c>SdfIsaHlsl</c>
    /// generates it as <c>SDF_GLASS_SLOT_WORDS</c>.</summary>
    public const uint GlassSlotWords = (GlassSlotHeaderWords + (GlassTilePixels * GlassSumWords));
    /// <summary>The words of one glass image slot: five a pixel, its colour as four halves in two, its sky filter with a
    /// bit marking the presence of a transparent surface or medium, then two through words (where the glass starts along
    /// the ray, where its refraction sends the ray, how wide its frost blurs and how much it passes), by which the composite
    /// shows a particle behind the glass. <c>SdfIsaHlsl</c> generates it as <c>SDF_GLASS_IMAGE_SLOT_WORDS</c>.</summary>
    public const uint GlassImageSlotWords = (5 * GlassTilePixels);
    /// <summary>The share of the render grid's tiles one step of the glass pool's capacity is, and so the least it holds
    /// while a view's program has glass: the pool is fitted in whole steps, so a bound that moves a little fits the same
    /// size (<c>SdfGlassPool</c>).</summary>
    public const uint GlassPoolFloorDivisor = 64;
    /// <summary>The record of the glass arguments the glass probe lookup dispatches by, counted from the buffer's end: the
    /// last (<see cref="GlassArgumentsWritten"/>).</summary>
    public const uint GlassProbeArgumentsRecord = 1;
    /// <summary>The glass reflection dispatch record counted from the buffer's end. A group traces two listed tiles.</summary>
    public const uint GlassReflectionArgumentsRecord = 2;
    /// <summary>The front faces a pixel's layer list holds: the nearest that many visible glass entries, ordered by
    /// distance whatever order they rasterized in, each of which the glass shading pass shades as an interface of its
    /// own. Every glass face still absorbs through the sums however many lie along the ray. <c>SdfIsaHlsl</c> generates
    /// it as <c>SDF_GLASS_LAYERS</c>.</summary>
    public const uint GlassLayers = 4;
    /// <summary>The steps a world unit a glass face's distance is quantized to in the thickness and optical depth sums:
    /// 2^15, so a distance up to 65535 world units (the clamp the raster applies) is below 2^31.
    /// <c>SdfIsaHlsl</c> generates it as <c>SDF_GLASS_DEPTH_DISTANCE_SCALE</c>.</summary>
    public const float GlassDepthDistanceScale = 32768f;
    /// <summary>The steps a unit of absorption (per world unit) is quantized to in the optical depth sums: 2^16, so an
    /// absorption up to 32767 a world unit (the clamp the raster applies; one millimetre of it passes e^-32) is below
    /// 2^31 and one face's product with its distance below 2^62. <c>SdfIsaHlsl</c> generates it as
    /// <c>SDF_GLASS_ABSORPTION_SCALE</c>.</summary>
    public const float GlassAbsorptionScale = 65536f;

    /// <summary>Returns the tiles a glass tiles buffer of <paramref name="bytes"/> holds room for: the one statement of
    /// its capacity, which every kernel derives the same way from the bound buffer's length (<c>sdfGlassTileCapacity</c>
    /// in <c>frame/sdf-glass-tiles.hlsli</c>).</summary>
    /// <param name="bytes">The buffer's length in bytes.</param>
    /// <returns>The tiles it lays out.</returns>
    public static ulong GlassTileCapacity(ulong bytes) {
        var words = (bytes / sizeof(uint));

        return ((words > GlassTileHeaderWords) ? ((words - GlassTileHeaderWords) / GlassTileWords) : 0UL);
    }
    /// <summary>Returns the words the glass clear zeroes in a glass tiles buffer of <paramref name="capacity"/> tiles, so the
    /// raster marks from nothing and no tile shows before the shading pass says so: the header and the used words of the
    /// three masks (the twin of <c>sdfGlassTileClearWords</c> in <c>frame/sdf-glass-tiles.hlsli</c>).</summary>
    /// <param name="capacity">The tiles the buffer lays out (<see cref="GlassTileCapacity"/>).</param>
    /// <returns>The words, which the clear's second step dispatches an invocation each for.</returns>
    public static ulong GlassTileClearWords(ulong capacity) => (GlassTileHeaderWords + (3UL * ((capacity + 31UL) / 32UL)));

    // The count of a storage the glass pool holds a run of for each slot: `words` words for each pixel of a tile. Every
    // storage counted this way is addressed through the tile's slot word (the slot, then the pixel's place in the tile,
    // frame/sdf-glass-tiles.hlsli's sdfGlassSlotPixelWord), so a per-pixel answer of the glass joins the pool by stating
    // its count here and its words there, and the pool's capacity, the claim and the clear need no change.
    private static ShaderPipelineCountTerm[] PerGlassSlot(uint words) => [Term((words * GlassTilePixels), ShaderPipelineCountBasis.GlassTiles)];

    /// <summary>The glass passes' interface: the common frame values, the lit image views wrote (sampled), the visibility
    /// records and the glass sums it reads, the resolved probe slots, the glass tiles it shades and marks, the glass image it writes, the work
    /// counters and the World group's tables. The glass clear and the glass tiles pass read the same interface
    /// (<c>passes/sdf-glass-tiles.comp.hlsl</c>): the sums they zero or count the slots of, the tiles they read and the
    /// arguments they write, with the plan's jobs (<see cref="GlassJobs"/>).</summary>
    public static IReadOnlyList<ShaderInterfaceMember> GlassMembers => GlassDeclaration.Members;

    private static class GlassDeclaration {
        internal static readonly IReadOnlyList<ShaderInterfaceMember> Members = [
            .. Values,
            Value(name: GlassJobs, type: ShaderValueType.Uint2),
            ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: LitImage, type: ShaderValueType.Float4),
            Read(element: ShaderValueType.Uint, name: VisibilityRecords),
            Read(element: ShaderValueType.Uint, name: GlassSums),
            Read(element: ShaderValueType.Uint, name: ViewsProbeRecords),
            Written(element: ShaderValueType.Uint, name: GlassTilesWritten),
            Written(element: ShaderValueType.Uint, name: GlassSumsUpkeepWritten),
            Written(element: ShaderValueType.Uint, name: GlassArgumentsWritten),
            Written(element: ShaderValueType.Uint, name: GlassImageWritten),
            ShaderWorkCounters.BufferMember,
            // The screen-space mirror ray a pane's nearest face traces (frame/sdf-reflection-march.hlsli) in a fragment
            // that reflects; the tables' fillers in any other.
            ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: MeshVisibility, type: ShaderValueType.Float4),
            Read(element: ShaderValueType.Uint, name: ReflectionDepth),
            Read(element: ShaderValueType.Uint, name: ReflectionColor),
            ShaderInterfaceMember.SampledImage(group: ShaderInterfaceGroup.Pass, name: ReflectionHistory, type: ShaderValueType.Float4),
            Read(element: ShaderValueType.Uint, name: HistorySurface),
            Written(element: ShaderValueType.Uint, name: GlassReflectionsWritten),
            // The world's shelter, which a glass program's surface.sheltered filters.
            MeshShadowCoverMember,
            Read(element: ShaderValueType.Uint, name: DrawThinning),
            .. Tables,
        ];
    }

    /// <summary>Returns a fragment with the glass contract added after its views pass, for a view of a program that
    /// holds a glass shape (<c>SdfProgram.HasGlass</c>); a view of any other program runs the fragment as it stands and
    /// pays nothing. The glass passes follow views:
    /// <see cref="Parts.GlassClear"/> zeroes the sums slots of the tiles the preceding frame listed, their slot words and
    /// the tiles' masks; <see cref="Parts.Glass"/> rasterizes the glass draws with no attachment, every face accumulating
    /// its signed ray distance into the sums where it lies before the opaque hit and every visible front face entering
    /// the pixel's layer list, and every tile it writes in marked in the glass tiles and given a slot of the pool;
    /// <see cref="Parts.GlassTiles"/> lists the marked tiles in tile order and writes the shading pass's indirect arguments
    /// from their count, lists the blocks of tiles that hold a slot, and resolves each listed pixel's nearest front face
    /// (the layer list's first entry) into its front words once, which every later glass pass reads in place of resolving
    /// it again; <see cref="Parts.GlassProbes"/> resolves spatially shared lighting at those faces, a group for each listed
    /// block; and
    /// <see cref="Parts.GlassShade"/> shades each listed tile's pixels into the glass image:
    /// the opaque image sampled along the refracted ray and absorbed over the distance through the glass, the sky reflected
    /// by Fresnel, the lights' highlights, frosted by the material's roughness. The sky, a temporal view's resolve and a
    /// native view's composite read the glass image and its sky filter where the tiles show a pixel's tile and the lit image
    /// views wrote elsewhere. A temporal resolve writes a lit output with the current glass in place and keeps the opaque
    /// history for reprojection and reflections. The sums, the image and the probe lookup's records and history are a pool of
    /// <see cref="ShaderPipelineCountBasis.GlassTiles"/> slots, which the host sizes for the tiles the view's glass can cover
    /// (<c>SdfGlassPool</c>), a tile's slot word naming its run in each. The sums' and the tiles' versions declare their
    /// predecessors preserved: the clear and the raster record on one signature and one input (the geometry's, and the
    /// visibility records), so a raster never accumulates onto a clear it did not see.</summary>
    /// <param name="fragment">The fragment, any of the package's, with or without its cascades.</param>
    /// <returns>The fragment with the glass passes and their storages.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="fragment"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="fragment"/> has no views pass, or already holds the glass
    /// passes.</exception>
    public static RenderGraphPackageFragment WithGlass(RenderGraphPackageFragment fragment) {
        ArgumentNullException.ThrowIfNull(argument: fragment);

        var views = fragment.Passes.FirstOrDefault(predicate: static pass => (pass.Name == Parts.Views));

        if (views is null) {
            throw new ArgumentException(message: "The fragment has no views pass to shade glass after.", paramName: nameof(fragment));
        }
        if (fragment.Passes.Any(predicate: static pass => (pass.Name == Parts.GlassShade))) {
            throw new ArgumentException(message: "The fragment already holds the glass passes.", paramName: nameof(fragment));
        }

        var lit = views.Outputs[0].Name;
        var reflected = fragment.Passes.Any(predicate: static pass => (pass.Name == Parts.ViewsReflections));
        var temporal = IsTemporal(fragment: fragment);
        var compact = temporal && fragment.Resources.Single(static resource => resource.Name == Parts.HistoryWindow)
            .Count![0].Elements == CompactHistoryWindowWords;
        var visibility = fragment.Resources.Single(predicate: static resource => (resource.Name == Parts.Visibility));
        // The glass shades one view, so its storages follow the render grid's tiles once, whatever the viewports. The sums,
        // the image, the probe lookup's records and its history are the pool's: a slot each a tile the glass can cover, as
        // the host counts them, one slot number naming a tile's run in each.
        ShaderPipelineCountTerm[] sumCount = [Term(GlassSlotWords, ShaderPipelineCountBasis.GlassTiles)];
        var imageCount = PerGlassSlot(words: (GlassImageSlotWords / GlassTilePixels));
        ShaderPipelineCountTerm[] probeCount = [Term((ViewsProbeWords * ViewsProbeCellsPerTile), ShaderPipelineCountBasis.GlassTiles)];
        ShaderPipelineCountTerm[] probeHistoryCount = [Term((ViewsProbeHistoryWords * ViewsProbeCellsPerTile), ShaderPipelineCountBasis.GlassTiles)];
        // A count term scales with a basis, so the header scales with the viewports, as the shade bins' does: at one viewport
        // it is the header, and at more the capacity a kernel derives from the length only grows into the extra words.
        ShaderPipelineCountTerm[] tileCount = [Term(GlassTileHeaderWords, ShaderPipelineCountBasis.Viewports), .. PerTile(pixels: visibility.Count!, elements: GlassTileWords, perViewport: false)];
        // A shading job holds at least one tile. Reserve two additional records for reflections and probe lookup.
        ShaderPipelineCountTerm[] argumentCount = [.. PerTile(pixels: visibility.Count!, elements: 3, perViewport: false), Term((3UL * GlassReflectionArgumentsRecord), ShaderPipelineCountBasis.Viewports)];
        var probeHistory = fragment.Resources.Single(predicate: static resource => (resource.Name == Parts.ProbeHistory));
        var passes = new List<RenderGraphFragmentPass>(capacity: (fragment.Passes.Count + 5));
        var after = false;

        foreach (var pass in fragment.Passes) {
            if (pass.Name == Parts.Views) {
                after = true;
                passes.Add(item: pass);
                // The clear reads the visibility records only to record whenever the raster does: the raster's one input,
                // so the two stand or record together and the raster never accumulates onto sums the clear did not zero.
                passes.Add(item: new RenderGraphFragmentPass(
                    CountsKernelWork: true,
                    InputAccesses: [RenderGraphPortAccess.ComputeRead],
                    Inputs: [new ResourceReference(Name: Parts.Visibility)],
                    Members: GlassMembers,
                    Name: Parts.GlassClear,
                    OutputAccesses: [RenderGraphPortAccess.ComputeWrite, RenderGraphPortAccess.ComputeWrite],
                    Outputs: [new ResourceReference(Name: Parts.GlassSumsCleared), new ResourceReference(Name: Parts.GlassTilesCleared)]
                ));
                // The raster draws with no attachment: its one product is what it writes through its bindings.
                passes.Add(item: new RenderGraphFragmentPass(
                    CountsKernelWork: true,
                    InputAccesses: [RenderGraphPortAccess.FragmentSampled],
                    Inputs: [new ResourceReference(Name: Parts.Visibility)],
                    Name: Parts.Glass,
                    OutputAccesses: [RenderGraphPortAccess.FragmentWrite, RenderGraphPortAccess.FragmentWrite],
                    Outputs: [new ResourceReference(Name: Parts.GlassSums), new ResourceReference(Name: Parts.GlassTilesMarked)]
                ));
                // The tiles pass compacts the marked mask into the list in place, a version preserving the marks, counts
                // the pool's slots beside those claimed, and resolves each listed pixel's front interface into the sums, a
                // version preserving the raster's words, against the opaque hit the visibility records hold.
                passes.Add(item: Pass(inputs: [Parts.Visibility], name: Parts.GlassTiles, outputs: [Parts.GlassTilesListed, Parts.GlassArguments, Parts.GlassSumsResolved]) with { Members = GlassMembers });
                // The lookup reads each pixel's nearest glass face from the sums' front words, through its tile's slot, a
                // group for each block of tiles the tiles pass listed, from the arguments' last record.
                passes.Add(item: ProbeLookup with {
                    Dispatch = ShaderPipelineDispatch.Indirect(arguments: Parts.GlassArguments),
                    Name = Parts.GlassProbes,
                    Inputs = [new ResourceReference(Name: Parts.Visibility), new ResourceReference(Name: Parts.GlassProbeHistory, PreviousFrame: true), new ResourceReference(Name: Parts.GlassSumsResolved), new ResourceReference(Name: Parts.GlassTilesListed)],
                    InputAccesses = [RenderGraphPortAccess.ComputeRead, RenderGraphPortAccess.ComputeRead, RenderGraphPortAccess.ComputeRead, RenderGraphPortAccess.ComputeRead],
                    Outputs = [new ResourceReference(Name: Parts.GlassProbes), new ResourceReference(Name: Parts.GlassProbeHistory)],
                });
                var shade = Pass(
                    inputs: [lit, Parts.Visibility, Parts.GlassSumsResolved],
                    name: Parts.GlassShade,
                    outputs: [Parts.GlassImage]
                );

                // The shading reads the lookup's resolved slots, writes the image and its sky filter and takes back empty
                // tiles. In a fragment that reflects, a pane's nearest face traces the views' mirror ray, through the same
                // pyramid, mesh target and prefiltered colour, read where the preceding history shows the hit.
                ResourceReference[] reflects = (reflected
                    ? [
                        new ResourceReference(Name: Parts.MeshTarget),
                        new ResourceReference(Name: Parts.ReflectionDepth),
                        new ResourceReference(Name: Parts.ReflectionColor),
                        new ResourceReference(Name: Parts.HistoryColor, PreviousFrame: true),
                        new ResourceReference(Name: Parts.HistorySurface, PreviousFrame: true),
                        new ResourceReference(Name: Parts.DrawThinning),
                    ]
                    : []);

                passes.Add(item: shade with {
                    Dispatch = ShaderPipelineDispatch.Indirect(arguments: Parts.GlassArguments),
                    InputAccesses = [.. shade.InputAccesses, RenderGraphPortAccess.ComputeRead, .. reflects.Select(selector: static _ => RenderGraphPortAccess.ComputeRead)],
                    Inputs = [.. shade.Inputs, new ResourceReference(Name: Parts.GlassProbes), .. reflects],
                    Members = GlassMembers,
                    OutputAccesses = [.. shade.OutputAccesses, RenderGraphPortAccess.ComputeWrite, .. (reflected ? [RenderGraphPortAccess.ComputeWrite] : Array.Empty<RenderGraphPortAccess>())],
                    Outputs = [.. shade.Outputs, new ResourceReference(Name: Parts.GlassTilesShaded), .. (reflected ? [new ResourceReference(Name: Parts.GlassReflections)] : Array.Empty<ResourceReference>())],
                });
                continue;
            }
            if (!after) {
                passes.Add(item: pass);
                continue;
            }

            // A pass after the glass that reads the lit image views wrote reads the glass image and the tiles beside it,
            // selecting the glass where the tiles show a pixel's tile. A temporal composite reads its opaque resolve
            // and the separate overlay selected by the resolve's output tiles.
            var readsLit = pass.Inputs.Any(predicate: input => (input.Name == lit));
            var resolved = temporal ? pass.Name switch {
                Resolve => pass with {
                    Inputs = [.. pass.Inputs, new ResourceReference(Name: Parts.GlassWindow)],
                    InputAccesses = [.. pass.InputAccesses, RenderGraphPortAccess.ComputeReadWrite],
                    Outputs = [.. pass.Outputs, new ResourceReference(Name: Parts.GlassOverlay)],
                    OutputAccesses = [.. pass.OutputAccesses, RenderGraphPortAccess.ComputeWrite],
                },
                Parts.Composite => pass with {
                    Inputs = [.. pass.Inputs, new ResourceReference(Name: Parts.GlassOverlay)],
                    InputAccesses = [.. pass.InputAccesses, RenderGraphPortAccess.ComputeRead],
                },
                _ => pass,
            } : pass;
            ResourceReference[] glassReads = ((readsLit || (resolved.Name == Parts.Composite))
                ? [new ResourceReference(Name: Parts.GlassImage), new ResourceReference(Name: Parts.GlassTilesShaded)]
                : []);

            passes.Add(item: ((glassReads.Length == 0)
                ? resolved
                : resolved with {
                    InputAccesses = [.. resolved.InputAccesses, .. glassReads.Select(selector: static _ => RenderGraphPortAccess.ComputeRead)],
                    Inputs = [.. resolved.Inputs, .. glassReads],
                }));
        }

        return fragment with {
            Passes = passes,
            Resources = [
                .. fragment.Resources,
                .. (temporal
                    ? [
                        Image(format: RenderGraphPackageCatalog.WorkingFormat, from: null, name: Parts.GlassOverlay, retained: true),
                        // A slot word an output tile, then the pool's slots, as many as the glass pool's.
                        Buffer(count: [Term(1, ShaderPipelineCountBasis.ExtentTiles), Term(compact ? CompactGlassWindowSlotWords : GlassWindowSlotWords, ShaderPipelineCountBasis.GlassTiles)], name: Parts.GlassWindow, sizeBytes: null, strideBytes: sizeof(uint)) with {
                            Initialization = ShaderPipelineInitialization.Zero,
                        },
                    ]
                    : Array.Empty<ShaderPipelineResource>()),
                Buffer(count: imageCount, name: Parts.GlassImage, sizeBytes: null, strideBytes: sizeof(uint)),
                probeHistory with { Count = probeHistoryCount, Name = Parts.GlassProbeHistory },
                Buffer(count: probeCount, name: Parts.GlassProbes, sizeBytes: null, strideBytes: sizeof(uint)),
                Buffer(count: sumCount, name: Parts.GlassSumsCleared, sizeBytes: null, strideBytes: sizeof(uint)),
                new ShaderPipelineResource(
                    Count: sumCount,
                    From: Parts.GlassSumsCleared,
                    Kind: ShaderPipelineResourceKind.Buffer,
                    Name: Parts.GlassSums,
                    PreservesPredecessor: true,
                    StrideBytes: sizeof(uint)
                ),
                new ShaderPipelineResource(
                    Count: sumCount,
                    From: Parts.GlassSums,
                    Kind: ShaderPipelineResourceKind.Buffer,
                    Name: Parts.GlassSumsResolved,
                    PreservesPredecessor: true,
                    StrideBytes: sizeof(uint)
                ),
                Buffer(count: tileCount, name: Parts.GlassTilesCleared, sizeBytes: null, strideBytes: sizeof(uint)),
                new ShaderPipelineResource(
                    Count: tileCount,
                    From: Parts.GlassTilesCleared,
                    Kind: ShaderPipelineResourceKind.Buffer,
                    Name: Parts.GlassTilesMarked,
                    PreservesPredecessor: true,
                    StrideBytes: sizeof(uint)
                ),
                new ShaderPipelineResource(
                    Count: tileCount,
                    From: Parts.GlassTilesMarked,
                    Kind: ShaderPipelineResourceKind.Buffer,
                    Name: Parts.GlassTilesListed,
                    PreservesPredecessor: true,
                    StrideBytes: sizeof(uint)
                ),
                new ShaderPipelineResource(
                    Count: tileCount,
                    From: Parts.GlassTilesListed,
                    Kind: ShaderPipelineResourceKind.Buffer,
                    Name: Parts.GlassTilesShaded,
                    PreservesPredecessor: true,
                    StrideBytes: sizeof(uint)
                ),
                Buffer(count: argumentCount, name: Parts.GlassArguments, sizeBytes: null, strideBytes: sizeof(uint)),
                // Laid out as the views' records, at their cell (ReflectionCellOf reads it back from the allocation).
                .. (reflected
                    ? [fragment.Resources.Single(predicate: static resource => (resource.Name == Parts.Reflections)) with { Name = Parts.GlassReflections }]
                    : Array.Empty<ShaderPipelineResource>()),
            ],
        };
    }

    public static partial class Parts {
        /// <summary>The pass zeroing the sums slots of the tiles the preceding frame listed, their slot words and the glass
        /// tiles' masks, ahead of the glass raster pass.</summary>
        public const string GlassClear = "glass-clear";
        /// <summary>The glass raster pass: the frame's glass draws, with no attachment, into the glass sums, the glass
        /// tiles' marked mask and the slots it claims for the tiles it writes in.</summary>
        public const string Glass = "glass";
        /// <summary>The glass tiles pass: the marked tiles listed in tile order, the glass shading pass's indirect
        /// arguments from their count, and each listed pixel's nearest front face resolved into the sums.</summary>
        public const string GlassTiles = "glass-tiles";
        /// <summary>The glass shading pass: each listed tile's pixels shaded over the opaque image behind them into the
        /// glass image.</summary>
        public const string GlassShade = "glass-shade";
        /// <summary>The spatial lookup of resolved lighting at the nearest glass interfaces.</summary>
        public const string GlassProbes = "glass-probes";
        /// <summary>The glass sums as the clear leaves them: zero in every word of every slot.</summary>
        public const string GlassSumsCleared = "glassSumsCleared";
        /// <summary>The glass sums as the raster pass leaves them: each claimed slot's owner and its pixels' sums
        /// (<see cref="SdfWorldPackage.GlassSumsWritten"/>).</summary>
        public const string GlassSums = "glassSums";
        /// <summary>The glass sums as the glass tiles pass leaves them: the raster's words, with each listed tile's pixels'
        /// nearest front face resolved into their front words, which the glass probe lookup and shading pass read.</summary>
        public const string GlassSumsResolved = "glassSumsResolved";
        /// <summary>The glass tiles as the clear leaves them: no tile marked, listed or shown.</summary>
        public const string GlassTilesCleared = "glassTilesCleared";
        /// <summary>The glass tiles as the raster pass leaves them: every tile it wrote sums in marked.</summary>
        public const string GlassTilesMarked = "glassTilesMarked";
        /// <summary>The glass tiles as the glass tiles pass leaves them: every marked tile listed, in tile order.</summary>
        public const string GlassTilesListed = "glassTilesListed";
        /// <summary>The glass tiles as the glass shading pass leaves them: the listed tiles that show glass shown, which the
        /// passes after it read (<see cref="SdfWorldPackage.GlassTiles"/>).</summary>
        public const string GlassTilesShaded = "glassTilesShaded";
        /// <summary>The glass shading pass's indirect dispatch arguments.</summary>
        public const string GlassArguments = "glassArguments";
        /// <summary>The glass image: a pool slot for each tile the glass tiles show, holding its pixels shaded through the
        /// glass and their sky filter (<see cref="SdfWorldPackage.GlassImage"/>), written only in those tiles.</summary>
        public const string GlassImage = "glassImage";
        /// <summary>The output-resolution glass picture, held only where the resolve marks the tile.</summary>
        public const string GlassOverlay = "glassOverlay";
        /// <summary>The glass lookup's history of gathers at the nearest interfaces, in the shared probe-history layout.</summary>
        public const string GlassProbeHistory = "glassProbeHistory";
        /// <summary>The glass reflections the glass shading pass writes and reads in a fragment that reflects
        /// (<see cref="SdfWorldPackage.GlassReflectionsWritten"/>).</summary>
        public const string GlassReflections = "glassReflections";
    }
}
