namespace Puck.SdfVm;

/// <summary>Captured probe relight packet shared with the compute kernel.</summary>
public static class SdfMeshProbeRelight {
    /// <summary>Geometry, level, offset, cached hit slot and its two-word allocation token for a selected probe.</summary>
    public const int SelectionInputWords = 8;
    /// <summary>Scene version, change limits and three spacings preceding the geometry changes.</summary>
    public const int SelectionHeaderRows = 5;
    /// <summary>Moving-light selection cycles between visits to a level's phase. Stable light takes full sweeps.</summary>
    public static int InterleaveOf(int level) => level == 0 ? 1 : level == 1 ? 4 : 8;
    /// <summary>A level's overload age target, scaled by its interleave; zero means no authored age target.</summary>
    public static float AgeBoundOf(int level, float target) => target * InterleaveOf(level);
    /// <summary>Eligibility after geometry and publication requirements: force age, otherwise visit the cell's phase.</summary>
    public static bool RelightDue(int sweep, int phase, int interleave, float age, float bound) =>
        (bound > 0 && age >= bound) || ((uint)sweep + (uint)phase) % (uint)interleave == 0;
    /// <summary>Two exact allocation-token words followed by the cached hit words.</summary>
    public const int CacheWords = CacheResultWord + OutputWords;
    /// <summary>The retained relight result after the allocation token and hit words.</summary>
    public const int CacheResultWord = 2 + SdfMeshProbeTrace.HitWords;
    /// <summary>The shares of a probe's hit texels its relights sample its radiance correction (<see cref="CorrectionWord"/>)
    /// from in turn: each relight one share, a parity class of the octahedral grid that spans the whole sphere, chosen by
    /// the draw's low bits, so every texel is sampled once in this many relights.</summary>
    public const int RadianceQuarters = 4;
    /// <summary>The samples a probe's radiance correction averages at most. Every relight shades each texel's fixed hit
    /// along its centre, which the convergence bound reads, and traces one ray jittered inside the cell of each texel of
    /// one quarter (<see cref="RadianceQuarters"/>) by the probe's draw (<see cref="DrawShift"/>): the quarter's jittered
    /// light less its centre light estimates the correction, the difference between the cells' whole light and the fixed
    /// rays', which blends into the history at one over the samples it holds. The correction removes the aliasing of one
    /// fixed ray set without slowing the bounce iteration: the bounce's relights under one lighting hold the correction
    /// and converge as the fixed rays alone do, and background relights then fill the history without holding the volume
    /// settling. A trace starts the history from no correction, and a lighting jump from the one held, each holding no
    /// sample, so the first sample replaces it; a multiple of <see cref="RadianceQuarters"/>, so a full history weighs
    /// every quarter alike.</summary>
    public const int HistoryLimit = 12;
    /// <summary>The R2 index stride separating neighbouring hit texels' jittered radiance draws
    /// (<see cref="HistoryLimit"/> over <see cref="RadianceQuarters"/>), so one full correction history draws disjoint
    /// consecutive R2 points across every texel without sharing a correlated offset.</summary>
    public const int RadianceStride = (HistoryLimit / RadianceQuarters);
    /// <summary>The flags bit clearing a probe's kept radiance and sky-light corrections without tracing new hits, so a
    /// converging drain's first pass (<c>pass == 0</c>) starts every probe from no correction as a fresh trace does.</summary>
    public const uint ClearCorrectionFlag = 16u;
    /// <summary>The first bit of a relight's flags word holding the samples its correction history holds with this
    /// relight's, one to <see cref="HistoryLimit"/>, or zero where the relight holds its correction and draws no quarter.</summary>
    public const int HistoryShift = 5;
    /// <summary>The bits of a relight's flags word holding its history.</summary>
    public const int HistoryBits = 4;
    /// <summary>The first bit of a relight's flags word holding its draw, whose low bits name the quarter it samples and
    /// whose rest is each texel's R2 index (<c>sdfProbeRadianceDirection</c>).</summary>
    public const int DrawShift = HistoryShift + HistoryBits;
    /// <summary>Relative per-channel convergence bound shared by host and device.</summary>
    public const float ConvergedShare = 0.02f;
    /// <summary>Absolute convergence bound in nits shared by host and device.</summary>
    public const float ConvergedFloor = 1.0e-3f;
    /// <summary>Six RGB radiance values, six local values, the traced-light list entries, six RGB sky-light values, then
    /// the radiance and sky-light corrections the radiance and sky-light values hold.</summary>
    public const int OutputWords = CorrectionWord + 36;
    /// <summary>The first word of a relight output's six RGB radiance corrections, which six RGB sky-light corrections
    /// follow (<see cref="HistoryLimit"/>).</summary>
    public const int CorrectionWord = SkyOutputWord + 18;
    /// <summary>The first word of a relight output's six RGB sky-light values.</summary>
    public const int SkyOutputWord = 36 + SdfMeshIrradianceProbe.LightWords;
    /// <summary>Flags, allocation token, cache slot, the previous output, the geometric record, then the selected light rows.</summary>
    public const int InputWords = SelectedLightsWord + SdfMeshIrradianceProbe.LightWords;
    /// <summary>The first word of the previous output a relight that reuses its local cube reads.</summary>
    public const int PreviousWord = 4;
    /// <summary>The geometric record supplied beside the relight inputs.</summary>
    public const int RecordInputWord = PreviousWord + OutputWords;
    /// <summary>The first word of a probe's pre-selected 1-based light row ordinals (<c>0</c> = none).</summary>
    public const int SelectedLightsWord = RecordInputWord + SdfMeshIrradianceProbe.ProbeWords;
    /// <summary>Threads per selection group.</summary>
    public const int SelectGroupSize = 64;
    /// <summary>The thread groups one probe's relight spreads over, each shading <see cref="SdfMeshProbeTrace.GroupSize"/>
    /// of its rays, one a lane (every hit texel's fixed hit, then one quarter's jittered rays), and every slice's share of
    /// the probe's selected light visibility rays, so a probe takes one texel's light loop rather than one lane's
    /// several.</summary>
    public const int Slices = ((SdfMeshProbeTrace.HitCount + (SdfMeshProbeTrace.HitCount / RadianceQuarters) + SdfMeshProbeTrace.GroupSize) - 1) / SdfMeshProbeTrace.GroupSize;
    /// <summary>One slice's partial relight, which the combine pass sums: six RGB varying sums, six local sums, the
    /// slice's packed traced-light entries, six RGB sky-light sums, then the six RGB radiance and sky-light correction
    /// sums.</summary>
    public const int PartialWords = PartialCorrectionWord + 36;
    /// <summary>The first word of a partial relight's correction sums.</summary>
    public const int PartialCorrectionWord = PartialSkyWord + 18;
    /// <summary>The first word of a partial relight's six RGB sky-light sums.</summary>
    public const int PartialSkyWord = 36 + SdfMeshIrradianceProbe.LightWords;
    /// <summary>The diagnostic lighting output followed by the GPU-packed publication record.</summary>
    public const int ResultWords = MovedWord + 1;
    /// <summary>The final result word: nonzero when either light cube moved beyond convergence.</summary>
    public const int MovedWord = OutputWords + SdfMeshIrradianceProbe.ProbeWords;
    /// <summary>One camera-meter answer: the light the sample receives along each of its six axes (+X, -X, +Y, -Y, +Z,
    /// -Z), RGB in nits (the radiance and sky-light cubes summed, as a probe's indirect light), then its sky visibility,
    /// then its source and trace flags.</summary>
    public const int CameraSampleOutputWords = 20;
    /// <summary>The header row whose third lane carries the lighting's epoch (<see cref="SdfMeshIrradianceProbe.EpochMask"/>),
    /// beside the last two axis totals, and whose fourth carries the count of emitting patches the rows hold after the
    /// lights (<see cref="EmitterRows"/>).</summary>
    public const int EpochRow = 10;
    /// <summary>The first of the float4 rows holding the sky's radiance about each hit texel's ray, gain applied, zero when
    /// the sky source is off: one row a texel.</summary>
    public const int SkyRow = 11;
    /// <summary>Float4 rows preceding materials: counts, sources, gains, three window pairs, axis totals and the sky's
    /// radiance per hit texel.</summary>
    public const int HeaderRows = SkyRow + SdfMeshProbeTrace.HitCount;
    /// <summary>Reflected RGB and wrap. A hit's emission is no material row: the relight samples every emitting patch from
    /// the probe's centre instead (<see cref="EmitterRows"/>).</summary>
    public const int MaterialRows = 1;
    /// <summary>Position/direction and range, colour and weight, cone, then bounce/index/shadow/kind.</summary>
    public const int LightRows = 4;
    /// <summary>One emitting patch, after the lights: its centroid and range, its area-weighted normal sum and area, then
    /// the radiance it emits in nits, the emission gain applied.</summary>
    public const int EmitterRows = 3;
}
