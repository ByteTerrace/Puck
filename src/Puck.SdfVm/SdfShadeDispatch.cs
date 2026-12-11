using Puck.Abstractions.Collections;
using Puck.Abstractions.Gpu;
using Puck.Maths;
using Puck.Shaders;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>Sizes and records every views and glass shading dispatch: unsplit jobs of whole groups including padding, or a
/// binned view's jobs of whole tiles of one bin, read indirectly. A job's predicted work never exceeds
/// <see cref="MaxJobWork"/>, so a view whose programs are ordinary shades each bin in one dispatch a kernel, and only a
/// program priced near its admission bound is split.</summary>
public sealed class SdfShadeDispatch {
    /// <summary>One admitted rectangle of complete 8 by 8 groups.</summary>
    public readonly record struct Job(uint FirstGroup, uint Groups, ulong Work);
    /// <summary>One bin of a binned plan: the groups one of its jobs dispatches at most, the jobs it records (enough for
    /// the bin to hold every tile of the extent), the work one of its tiles is priced at, and the tiles one of its groups
    /// shades: one at full rate, <c>SdfWorldPackage.ShadeQuarterTiles</c> in a quarter bin, whose groups shade one sample a
    /// 2 by 2 cell. Every group shades one sample a lane, so a group's work is <see cref="TileWork"/> times
    /// <see cref="TilesPerGroup"/> in either.</summary>
    public readonly record struct Bin(uint Width, uint Jobs, ulong TileWork, uint TilesPerGroup = 1u);

    // The key that decides whether an existing plan stands for the next call to For/ForEngine without replanning. A plan
    // prices the scene's shading programs alone, so it keys on the scene's appearance, which holds them, never on the
    // program: a plan a view keeps while it stops rendering must not keep a replaced program's words alive.
    // A view that binds its materials a program of its own (SdfViewShade) prices its bindings' programs alone, and keys on
    // them in place of the palette.
    private readonly struct PlanKey(SdfAppearance? scene, SdfShadeProgram? fallback, bool enabled, uint width, uint height, uint lights, bool glass, IReadOnlyList<SdfShadeProgram>? glassPrograms, bool binned, SdfShadeTier tier, SdfViewShade.Bindings? bindings = null, bool rated = false) : IEquatable<PlanKey> {
        public readonly SdfAppearance? Scene = scene;
        public readonly SdfShadeProgram? Fallback = fallback;
        public readonly SdfViewShade.Bindings? Bindings = bindings;
        public readonly IReadOnlyList<SdfShadeProgram>? GlassPrograms = glassPrograms;
        public readonly uint Width = width;
        public readonly uint Height = height;
        public readonly uint Lights = lights;
        public readonly SdfShadeTier Tier = tier;
        public readonly bool Enabled = enabled;
        public readonly bool Glass = glass;
        public readonly bool Binned = binned;
        public readonly bool Rated = rated;

        public bool Equals(PlanKey other) =>
            ReferenceEquals(objA: Scene, objB: other.Scene) &&
            ReferenceEquals(objA: Fallback, objB: other.Fallback) &&
            ReferenceEquals(objA: Bindings, objB: other.Bindings) &&
            ReferenceEquals(objA: GlassPrograms, objB: other.GlassPrograms) &&
            (Width == other.Width) &&
            (Height == other.Height) &&
            (Lights == other.Lights) &&
            (Tier == other.Tier) &&
            (Enabled == other.Enabled) &&
            (Glass == other.Glass) &&
            (Binned == other.Binned) &&
            (Rated == other.Rated);
    }

    // The pixels of one tile, which a group shades.
    private const ulong TilePixels = (SdfVisibility.GroupEdgePixels * SdfVisibility.GroupEdgePixels);
    // The first bit of a binned job's pushed index above its bin, how its kernel owns pixels and the owner whose tiles it
    // shades: its first entry in its range fills the rest (sdf-pixel-entry.hlsli).
    private const int EntryShift = SdfShadeHlsl.EntryShift;
    // The bit of a binned job's pushed index, above its bin's, that has the plain kernel own every pixel of its tiles
    // (SdfShadeHlsl.OwnsAllBit).
    internal const uint OwnsAllBit = SdfShadeHlsl.OwnsAllBit;
    // The most groups one dispatch names on an axis, on both backends.
    private const ulong MaxGroups = 65535UL;
    /// <summary>The most priced work one dispatch holds: 128 groups at the admission bound
    /// (<see cref="SdfShadeProgram.MaxWork"/> a group). A dispatch is the unit a device preempts at, so the bound keeps one
    /// dispatch of the costliest admitted program a fraction of a second on the slowest supported device; it is not a
    /// frame-time control. The price is the worst case (every pixel the costliest program under the walk's whole light
    /// bound), which measured shading runs far under, so a view of ordinary programs shades each bin in one dispatch a
    /// kernel: a 1920 by 1080 view of programs priced at a hundred thousand units a pixel holds about 2^38 units.</summary>
    public const ulong MaxJobWork = (SdfShadeProgram.MaxWork << 7);

    // The backing arrays, which the recording doors iterate without an enumerator; callers read the read-only views.
    private readonly Job[] m_jobs;
    private readonly Bin[] m_bins;
    private readonly IReadOnlyList<Job> m_jobsView;
    private readonly IReadOnlyList<Bin> m_binsView;
    private readonly IReadOnlyList<string> m_identities;
    // The extent's tiles, a binned job's argument record's stride between bins.
    private readonly uint m_tiles;
    private PlanKey m_key;
    private bool m_hasKey;

    private SdfShadeDispatch(Job[] jobs, Bin[] bins, string[] identities, uint tiles) {
        m_jobs = jobs;
        m_bins = bins;
        m_jobsView = Array.AsReadOnly(jobs);
        m_binsView = Array.AsReadOnly(bins);
        m_identities = Array.AsReadOnly(identities);
        m_tiles = tiles;
    }

    /// <summary>The unsplit plan's bounded jobs, in raster order; empty for a binned plan.</summary>
    public IReadOnlyList<Job> Jobs => m_jobsView;
    /// <summary>The binned plan's bins in bin order (<c>SdfWorldPackage.ShadeBins</c> at most); empty for an unsplit
    /// plan.</summary>
    public IReadOnlyList<Bin> Bins => m_binsView;
    /// <summary>Whether the plan shades in bins.</summary>
    public bool Binned => (m_bins.Length != 0);
    /// <summary>The canonical identities any job may execute, retained through submission retirement.</summary>
    public IReadOnlyList<string> Identities => m_identities;

    /// <summary>The kernels whose work the plan bounds: <see cref="SdfShadeTier.Neutral"/> for a plan that prices no program,
    /// <see cref="SdfShadeTier.Straight"/> for one priced at the specialized kernels' straight-line arms
    /// (<see cref="SdfShadeStraight.Costs"/>), <see cref="SdfShadeTier.Interpreted"/> at the interpreter. A plan records only
    /// with a tier no later than its own (<c>SdfShadeSlots.RecordSelection</c>).</summary>
    public SdfShadeTier Tier { get; private set; }

    /// <summary>Returns whether the plan bounds the work of the kernels a residency at a tier records with: a plan priced
    /// at that tier or a later one. A plan that does not cover the residency's tier records only with its own kernels
    /// (<c>SdfShadeSlots.RecordSelection</c>), and the pass that writes its arguments records again
    /// (<c>SdfWorldPasses.SignatureOf</c>).</summary>
    /// <param name="tier">The residency's tier (<c>SdfWorldResidency.ShadeTier</c>).</param>
    /// <returns>Whether the plan covers it.</returns>
    public bool Covers(SdfShadeTier tier) => (Tier >= tier);

    /// <summary>Returns a frame's plan for a pass of the given extent, reusing <paramref name="previous"/> without
    /// allocating whenever every input in the key still holds. Prices each pixel's walk at the view's light-walk
    /// bound (<see cref="WalkBound"/>), clamped to <see cref="SdfShadeProgram.MaxLightWalk"/> and rounded up to a multiple
    /// of <see cref="WalkStep"/>.</summary>
    /// <param name="previous">The prior plan to reuse on a key match, or <see langword="null"/>.</param>
    /// <param name="frame">The frame being shaded.</param>
    /// <param name="view">The shaded view's index in the frame, whose own bindings (<see cref="SdfFrame.ShadeBindingsOf"/>)
    /// are what its pixels run where it carries a program of its own.</param>
    /// <param name="width">The extent's width, in pixels.</param>
    /// <param name="height">The extent's height, in pixels.</param>
    /// <param name="tableLights">The lights the shaded table holds (<see cref="SdfWorldTables.Lights"/>).</param>
    /// <param name="selectedLights">The count of lights the view selects (<see cref="SdfWorldTables.SelectedLightCountOf"/>).</param>
    /// <param name="glass">Whether the pass shades glass, pricing every interface a pixel shades (<see cref="SdfShadeProgram.GlassInterfaces"/>).</param>
    /// <param name="tier">The kernel tier the residency records the frame with.</param>
    /// <param name="binned">Whether to produce a binned plan when the tier runs programs.</param>
    /// <param name="glassPrograms">The narrowed list of shading programs referenced by glass materials, or <see langword="null"/> to price the full scene list.</param>
    /// <returns>The standing or newly built plan.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="frame"/> is <see langword="null"/>.</exception>
    public static SdfShadeDispatch For(SdfShadeDispatch? previous, SdfFrame frame, int view, uint width, uint height, int tableLights, int selectedLights, bool glass, SdfShadeTier tier, bool binned = false, IReadOnlyList<SdfShadeProgram>? glassPrograms = null) {
        ArgumentNullException.ThrowIfNull(argument: frame);

        // A pixel whose glass interfaces use different programs stays on the interpreter. Its work must remain
        // bounded even after every individual program's straight-line permutation is ready.
        if (glass && tier == SdfShadeTier.Straight) { tier = SdfShadeTier.Interpreted; }

        var lights = WalkBound(selectedLights: selectedLights, tableLights: tableLights);
        var narrowedGlass = (glass ? glassPrograms : null);
        var glassNarrowed = (narrowedGlass is not null);
        var bindings = frame.ShadeBindingsOf(view: view);
        // A binned view whose quality asks for a coarser rate records the quarter bins its filter pass may fill
        // (passes/sdf-views-rate.hlsli). The filter rates a tile only while the plan records them, reading their widths
        // from the same committed plan the bins pass writes (SdfWorldPassRecorder.WriteCommittedBins), so a plan without
        // them (unrated, or unsplit for want of a program) never meets a quarter tile.
        var rated = (binned && !glass && (frame.Settings.ViewsRate is { MaxRate: > 1 }));
        var key = new PlanKey(
            bindings: bindings,
            binned: binned,
            rated: rated,
            enabled: frame.ShadePrograms,
            fallback: frame.ShadeDefault,
            glass: glass,
            glassPrograms: narrowedGlass,
            height: height,
            lights: lights,
            scene: frame.Program.Appearance,
            tier: tier,
            width: width
        );

        if ((previous is not null) && previous.m_hasKey && previous.m_key.Equals(other: key)) {
            return previous;
        }

        var usePrograms = (frame.ShadePrograms && (tier != SdfShadeTier.Neutral));
        // A view's own bindings hold every program its pixels run, the default's composition included.
        var appearancePrograms = (usePrograms ? (glassNarrowed ? glassPrograms! : (bindings?.Programs ?? frame.Program.Appearance.ShadingPrograms)) : []);
        var fallback = ((usePrograms && !glassNarrowed && (bindings is null)) ? frame.ShadeDefault : null);
        var hasPrograms = ((appearancePrograms.Count != 0) || (fallback is not null));
        var straight = (tier == SdfShadeTier.Straight);
        var (pixelWork, identities) = PriceList(appearancePrograms: appearancePrograms, fallback: fallback, lights: lights, straight: straight);
        var plan = ((binned && hasPrograms)
            ? BuildBins(height: height, identities: identities, lights: lights, rated: rated, shadedWork: pixelWork, straight: straight, width: width)
            : BuildUnsplit(glass: glass, height: height, identities: identities, pixelWork: pixelWork, straight: straight, width: width));

        plan.m_key = key;
        plan.m_hasKey = true;

        return plan;
    }
    // The plan of an extent's pass that runs no program (a binned view's filter): one dispatch of its groups.
    internal static SdfShadeDispatch ForEngine(SdfShadeDispatch? previous, uint width, uint height) {
        var key = new PlanKey(
            binned: false,
            enabled: false,
            fallback: null,
            glass: false,
            glassPrograms: null,
            height: height,
            lights: 0u,
            scene: null,
            tier: SdfShadeTier.Neutral,
            width: width
        );

        if ((previous is not null) && previous.m_hasKey && previous.m_key.Equals(other: key)) {
            return previous;
        }

        var plan = BuildUnsplit(glass: false, height: height, identities: [], pixelWork: DefaultWork(lights: 0u), straight: false, width: width);

        plan.m_key = key;
        plan.m_hasKey = true;

        return plan;
    }

    /// <summary>Plans an unsplit extent, conservatively pricing every padded pixel at its largest admitted program.
    /// Glass prices every interface a pixel shades. Splitting within a group is unrepresentable. An extent with no program runs only the
    /// engine's fixed stage, which <see cref="SdfShadeProgram.MaxWork"/> does not bound (it bounds what an authored program
    /// adds), so it is one dispatch within the backend's group-count limit, as every engine pass is.</summary>
    /// <param name="width">The extent's width, in pixels.</param>
    /// <param name="height">The extent's height, in pixels.</param>
    /// <param name="programs">The admitted programs the frame runs.</param>
    /// <param name="lights">The lights each pixel's walk may visit, at most <see cref="SdfShadeProgram.MaxLightWalk"/>.</param>
    /// <param name="glass">Whether the pass shades glass, pricing every interface a pixel shades (<see cref="SdfShadeProgram.GlassInterfaces"/>).</param>
    /// <param name="straight">Whether a specialized selection records the plan, pricing its straight-line arms.</param>
    /// <returns>The plan.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="programs"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lights"/> exceeds
    /// <see cref="SdfShadeProgram.MaxLightWalk"/>.</exception>
    public static SdfShadeDispatch Plan(uint width, uint height, IEnumerable<SdfShadeProgram> programs, uint lights, bool glass, bool straight = false) {
        ArgumentNullException.ThrowIfNull(programs);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(lights, SdfShadeProgram.MaxLightWalk);
        var (pixelWork, identities) = Price(lights: lights, programs: programs, straight: straight);

        return BuildUnsplit(glass: glass, height: height, identities: identities, pixelWork: pixelWork, straight: straight, width: width);
    }
    /// <summary>Plans a binned views extent: bin zero, the tiles no pixel of which has a program, which run only the
    /// engine's fixed stage and are bounded by the group-count limit alone; bin one, every other tile, priced at the
    /// largest admitted program, its jobs at most as many groups as keep a job's work within
    /// <see cref="MaxJobWork"/>; and, for a rated plan, their quarter twins, whose groups shade
    /// <c>SdfWorldPackage.ShadeQuarterTiles</c> tiles one sample a 2 by 2 cell each. Each bin records enough jobs to shade
    /// every tile of the extent, since a bin's count exists only on the GPU when the frame records; a job past its bin's
    /// count dispatches no group.</summary>
    /// <param name="width">The extent's width, in pixels.</param>
    /// <param name="height">The extent's height, in pixels.</param>
    /// <param name="programs">The admitted programs the frame runs.</param>
    /// <param name="lights">The lights each pixel's walk may visit, at most <see cref="SdfShadeProgram.MaxLightWalk"/>.</param>
    /// <param name="straight">Whether a specialized selection records the plan, pricing its straight-line arms.</param>
    /// <param name="rated">Whether the view decides a shading rate, so the plan records the quarter bins.</param>
    /// <returns>The plan.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="programs"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="lights"/> exceeds
    /// <see cref="SdfShadeProgram.MaxLightWalk"/>.</exception>
    public static SdfShadeDispatch PlanBins(uint width, uint height, IEnumerable<SdfShadeProgram> programs, uint lights, bool straight = false, bool rated = false) {
        ArgumentNullException.ThrowIfNull(programs);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(lights, SdfShadeProgram.MaxLightWalk);
        var (shadedWork, identities) = Price(lights: lights, programs: programs, straight: straight);

        return BuildBins(height: height, identities: identities, lights: lights, rated: rated, shadedWork: shadedWork, straight: straight, width: width);
    }
    /// <summary>Returns whether a bin of a binned plan holds the tiles no pixel of which has a program, which the plain
    /// kernel shades once, ahead of every program's permutation: bin zero and its quarter twin.</summary>
    /// <param name="bin">The bin's index, below <c>SdfWorldPackage.ShadeBins</c>.</param>
    /// <returns>Whether the bin is a plain one.</returns>
    public static bool IsPlainBin(int bin) => ((((uint)bin) & ~SdfWorldPackage.ShadeBinQuarter) == 0u);
    private static SdfShadeDispatch BuildUnsplit(uint width, uint height, ulong pixelWork, string[] identities, bool glass, bool straight) {
        var groupWork = checked(pixelWork * TilePixels * (glass ? SdfShadeProgram.GlassInterfaces : 1UL));
        if (groupWork > SdfShadeProgram.MaxWork) { throw new InvalidOperationException("An admitted shade group exceeds MaxWork."); }
        var total = Tiles(width: width, height: height);
        var capacity = (uint)Math.Min(MaxGroups, ((identities.Length == 0) ? MaxGroups : (MaxJobWork / groupWork)));
        var jobCount = ((total == 0u) ? 0u : total.CeilingDivide(divisor: capacity));
        var jobs = ((jobCount == 0u) ? [] : new Job[jobCount]);

        for (uint slot = 0u, first = 0u; (slot < jobCount); slot++, first += capacity) {
            var count = Math.Min(capacity, total - first);
            jobs[slot] = new(first, count, checked(count * groupWork));
        }

        return new(jobs, [], identities, total) { Tier = TierOf(identities: identities, straight: straight) };
    }
    private static SdfShadeDispatch BuildBins(uint width, uint height, ulong shadedWork, string[] identities, uint lights, bool straight, bool rated) {
        var tiles = Tiles(width: width, height: height);
        var plainWork = DefaultWork(lights: lights);
        Bin[] bins = (rated
            ? [
                BinOf(authored: false, pixelWork: plainWork, tiles: tiles, quarter: false), BinOf(authored: true, pixelWork: shadedWork, tiles: tiles, quarter: false),
                BinOf(authored: false, pixelWork: plainWork, tiles: tiles, quarter: true), BinOf(authored: true, pixelWork: shadedWork, tiles: tiles, quarter: true),
            ]
            : [BinOf(authored: false, pixelWork: plainWork, tiles: tiles, quarter: false), BinOf(authored: true, pixelWork: shadedWork, tiles: tiles, quarter: false)]);

        return new([], bins, identities, tiles) { Tier = TierOf(identities: identities, straight: straight) };
    }
    private static SdfShadeTier TierOf(string[] identities, bool straight) =>
        ((identities.Length == 0) ? SdfShadeTier.Neutral : (straight ? SdfShadeTier.Straight : SdfShadeTier.Interpreted));

    // Only these doors record a shade dispatch. The pushed ordinal remaps whole groups into the original 2D grid,
    // preserving the views filter's local lanes, apron and barrier even across a partial group row.
    internal void Record(in RenderGraphPackageRecording recording, IGpuComputePipeline pipeline) {
        foreach (var job in m_jobs) {
            recording.Recorder.DispatchStep(commandBufferHandle: recording.CommandBuffer, pipelineLayoutHandle: pipeline.LayoutHandle, index: job.FirstGroup, groupCountX: job.Groups);
        }
    }
    /// <summary>Gets the most groups one job of an unsplit plan dispatches, which every job but the last does; zero for a
    /// plan with no job.</summary>
    public uint JobWidth => ((m_jobs.Length == 0) ? 0u : m_jobs[0].Groups);
    // The unsplit plan's jobs over a list of tiles whose length exists only on the GPU, each reading its group count from
    // the arguments the glass tiles pass wrote at this plan's widths (passes/sdf-glass-tiles.comp.hlsl), a record a job:
    // the job's pushed index is its first entry in the list, and a job past the list's length dispatches no group.
    internal void RecordIndirect(in RenderGraphPackageRecording recording, IGpuComputePipeline pipeline) {
        for (var job = 0; (job < m_jobs.Length); job++) {
            DispatchIndirect(index: m_jobs[job].FirstGroup, pipeline: pipeline, record: (ulong)job, recording: in recording);
        }
    }
    // A bin's jobs, each reading its group count from the arguments the bins pass wrote from the bin's count
    // (sdf-world-views-bins.comp.hlsl), a record a tile a bin, its pushed index naming the bin and the job's first entry
    // in the bin's tile list: a job shades its width's groups' tiles.
    // A plain kernel's job may own every pixel of its tiles (`ownsAll`, OwnsAllBit). A kernel whose pixels one owner marks
    // (`owner`, SdfWorldPackage.ShadeOwners) in a listed bin (the shaded bin and its quarter twin) walks that owner's tiles
    // alone: its jobs read the owner's records past the bins' own, which the bins pass wrote from the owner's count, or
    // from the whole bin's where the owner list overflowed. A bin of more jobs than an owner's records hold, or a kernel of
    // several owners (-1), walks the whole bin.
    internal void RecordBin(in RenderGraphPackageRecording recording, int bin, IGpuComputePipeline pipeline, bool ownsAll = false, int owner = -1) {
        var plan = m_bins[bin];
        var jobTiles = (plan.Width * plan.TilesPerGroup);
        var listed = ((owner >= 0) && !ownsAll && IsListedBin(bin: bin) && (plan.Jobs <= SdfWorldPackage.ShadeOwnerJobs));
        var flags = (((uint)bin) | (ownsAll ? OwnsAllBit : 0u) | (listed ? (((uint)owner + 1u) << SdfShadeHlsl.OwnerShift) : 0u));
        var first = (listed
            ? (((ulong)SdfWorldPackage.ShadeBins * m_tiles) + (((ulong)(((uint)bin >> 1) * SdfWorldPackage.ShadeOwners) + (uint)owner) * SdfWorldPackage.ShadeOwnerJobs))
            : ((ulong)(uint)bin * m_tiles));

        for (var job = 0U; (job < plan.Jobs); job++) {
            DispatchIndirect(index: (flags | ((job * jobTiles) << EntryShift)), pipeline: pipeline, record: (first + job), recording: in recording);
        }
    }
    // Whether a bin's tiles are listed by owner: the shaded bin and its quarter twin (SdfWorldPackage.ShadeOwnerBins).
    private static bool IsListedBin(int bin) => ((bin & 1) != 0);
    // One indirect job: its pushed index, then the dispatch whose group counts the recording's arguments hold at a record.
    private static void DispatchIndirect(in RenderGraphPackageRecording recording, IGpuComputePipeline pipeline, uint index, ulong record) {
        var arguments = (recording.Arguments ?? throw new InvalidOperationException(message: "An indirect shading pass records with no indirect arguments."));

        recording.Recorder.PushIndex(bindPoint: GpuBindPoint.Compute, commandBufferHandle: recording.CommandBuffer, index: index,
            pipelineLayoutHandle: pipeline.LayoutHandle, stageFlags: GpuShaderStage.Compute);
        recording.Recorder.DispatchIndirect(commandBufferHandle: recording.CommandBuffer, argumentBufferHandle: arguments.BufferHandle,
            argumentBufferOffset: (ShaderPipelineDispatch.ArgumentBytes * record));
    }

    /// <summary>The lights a plan's walk bound is rounded up to a multiple of: a view's mask that moves within a step
    /// keeps its plan.</summary>
    public const uint WalkStep = 8u;

    /// <summary>Returns the light-walk pricing bound for a view: <paramref name="selectedLights"/> clamped to
    /// <paramref name="tableLights"/> and <see cref="SdfShadeProgram.MaxLightWalk"/>, rounded up to a multiple of
    /// <see cref="WalkStep"/>.</summary>
    /// <param name="selectedLights">The lights the view selects.</param>
    /// <param name="tableLights">The lights the frame's table holds.</param>
    /// <returns>The walk's bound, in lights.</returns>
    public static uint WalkBound(int selectedLights, int tableLights) {
        var limit = Math.Min(val1: (uint)Math.Max(val1: tableLights, val2: 0), val2: SdfShadeProgram.MaxLightWalk);
        var held = Math.Min(val1: limit, val2: (uint)Math.Max(val1: selectedLights, val2: 0));

        return Math.Min(val1: limit, val2: (held.CeilingDivide(divisor: WalkStep) * WalkStep));
    }

    // The light walk's and composition's default work beside the stage's fixed work: a pixel with no program.
    private static ulong DefaultWork(uint lights) => checked(SdfShadeProgram.EngineWork + (ulong)lights * SdfShadeProgram.DefaultLightWork + SdfShadeProgram.DefaultComposeWork);
    // A pixel's largest work over the programs, never below the default's, and the sorted distinct identities.
    private static (ulong PixelWork, string[] Identities) Price(uint lights, IEnumerable<SdfShadeProgram> programs, bool straight) {
        if (programs is IReadOnlyList<SdfShadeProgram> list) {
            return PriceList(appearancePrograms: list, fallback: null, lights: lights, straight: straight);
        }

        var pixelWork = DefaultWork(lights: lights);
        var collected = new List<string>();

        foreach (var program in programs) {
            collected.Add(item: program.Identity);
            pixelWork = Math.Max(pixelWork, program.PixelWork(lights: lights, straight: straight));
        }

        return (pixelWork, DistinctSorted(identities: ((collected.Count == 0) ? [] : collected.ToArray())));
    }
    private static (ulong PixelWork, string[] Identities) PriceList(IReadOnlyList<SdfShadeProgram> appearancePrograms, SdfShadeProgram? fallback, uint lights, bool straight) {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(lights, SdfShadeProgram.MaxLightWalk);

        var count = (appearancePrograms.Count + ((fallback is not null) ? 1 : 0));
        var pixelWork = DefaultWork(lights: lights);

        if (count == 0) {
            return (pixelWork, []);
        }
        if (count == 1) {
            var single = ((appearancePrograms.Count == 1) ? appearancePrograms[0] : fallback!);

            return (Math.Max(pixelWork, single.PixelWork(lights: lights, straight: straight)), [single.Identity]);
        }

        var identities = new string[count];

        for (var index = 0; (index < appearancePrograms.Count); index++) {
            var program = appearancePrograms[index];

            identities[index] = program.Identity;
            pixelWork = Math.Max(pixelWork, program.PixelWork(lights: lights, straight: straight));
        }
        if (fallback is not null) {
            identities[appearancePrograms.Count] = fallback.Identity;
            pixelWork = Math.Max(pixelWork, fallback.PixelWork(lights: lights, straight: straight));
        }

        return (pixelWork, DistinctSorted(identities: identities));
    }
    private static string[] DistinctSorted(string[] identities) {
        if (identities.Length < 2) {
            return identities;
        }

        Array.Sort(array: identities, comparer: StringComparer.Ordinal);
        var unique = SpanDistinct.Sorted(sorted: identities.AsSpan());

        if (unique != identities.Length) {
            Array.Resize(array: ref identities, newSize: unique);
        }

        return identities;
    }
    // A bin whose tiles run no authored program is bounded by the group-count limit alone, as an unsplit extent with no
    // program is (Plan). Every group shades a sample a lane, a tile's pixels at full rate or a quarter bin's tiles' cells,
    // so a group's work, and the width it bounds, are the same in both.
    private static Bin BinOf(bool authored, ulong pixelWork, uint tiles, bool quarter) {
        var groupWork = checked(pixelWork * TilePixels);
        if (groupWork > SdfShadeProgram.MaxWork) { throw new InvalidOperationException("An admitted shade group exceeds MaxWork."); }
        var perGroup = (quarter ? SdfWorldPackage.ShadeQuarterTiles : 1u);
        var width = (uint)Math.Min(MaxGroups, (authored ? (MaxJobWork / groupWork) : MaxGroups));
        return new(Jobs: tiles.CeilingDivide(divisor: (width * perGroup)), TileWork: (groupWork / perGroup), Width: width, TilesPerGroup: perGroup);
    }
    private static uint Tiles(uint width, uint height) =>
        checked(width.CeilingDivide(divisor: SdfVisibility.GroupEdgePixels) * height.CeilingDivide(divisor: SdfVisibility.GroupEdgePixels));
}
