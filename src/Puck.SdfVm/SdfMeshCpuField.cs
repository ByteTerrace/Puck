using System.Numerics;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Jobs;
using Puck.Maths;
using Puck.SignedDistance;
using Puck.SignedDistance.Baking;
using Puck.SignedDistance.Queries;
namespace Puck.SdfVm;
/// <summary>The shared CPU render-field sampler for offline contours and rigid seam fallback: each value from the
/// fixed-point evaluator's point walk, and each gradient by one rule (<see cref="Answer"/> and
/// <see cref="Gradients"/> both answer through it). A gradient comes from one forward-mode walk
/// (<see cref="SdfFieldEvaluator.TryGradient"/>), as the bake kernel's gradient walk answers it, wherever that walk
/// covers every op it meets; only a sample whose walk meets an op or formula without a fixed-point dual takes four
/// tetrahedral taps (<see cref="SdfMeshBakeTaps"/>) at <see cref="TapSpacing"/>, and each answer says which it took.</summary>
public sealed class SdfMeshCpuField : ISdfMeshLevelField {
    /// <summary>The narrowest spacing, in metres, the evaluator answers a gradient tap at: it reads positions and values in
    /// 2⁻¹⁶ m steps, and four taps closer than a few steps read that rounding as slope, which a loose field (a flare's
    /// slope near a fifth) multiplies.</summary>
    public const float ResolutionSpacing = (8f / 65536f);

    /// <summary>The distance between unit gradient directions that a four-tap gradient's own resolution accounts for: one
    /// 2⁻¹⁶ step of error in a tap's value across <see cref="ResolutionSpacing"/> is an eighth of a unit slope. A
    /// comparison against a gradient that took the taps judges within it; one against an exact gradient judges within its
    /// own tolerance. A loose field multiplies the taps' error by the reciprocal of its slope, so near a flare this is a
    /// floor, not a ceiling.</summary>
    public const float GradientDirectionBound = ((1f / 65536f) / ResolutionSpacing);

    /// <summary>Returns the spacing a CPU answer places a lattice's gradient taps at, where a sample takes them: the
    /// lattice's own (<see cref="SdfMeshBakeRequest.TapSpacing"/>), as the bake kernel places them, except where that is
    /// narrower than <see cref="ResolutionSpacing"/>. There the taps straddle every crease within this spacing of a sample
    /// and read a blend of its two faces where the kernel reads one.</summary>
    /// <param name="requested">The lattice's tap spacing, in metres.</param>
    /// <returns>The spacing, in metres.</returns>
    public static float TapSpacing(float requested) => MathF.Max(x: ResolutionSpacing, y: requested);

    /// <summary>Answers one bake lattice on the CPU as the bake kernel answers it: every sample's distance and material,
    /// for a points lattice that asks for gradients each sample's gradient by this field's one rule, and for a surface
    /// lattice each row's search (<see cref="SdfMeshBakeRequest.Search"/>), written in the kernel's output layout
    /// (<see cref="SdfMeshBakeRequest.WriteSample"/>). Samples are answered in fixed runs forked on the engine's job pool
    /// (the calling worker's, else the one the field was given), one shared evaluator for all workers.</summary>
    /// <param name="lattice">The lattice.</param>
    /// <param name="output">The buffer the answer is written into.</param>
    /// <param name="offset">The byte offset of the lattice's output in <paramref name="output"/>; its
    /// <see cref="SdfMeshBakeRequest.OutputBytes"/> must fit.</param>
    /// <param name="tapped">The marks, one byte a sample in the lattice's order, set to one where the sample's gradient
    /// (any of a surface row's probes) took the four taps and left alone elsewhere; empty to mark none.</param>
    /// <returns>The samples whose gradient took the four taps (for a surface lattice, the probes); zero for a lattice
    /// that asks no gradient.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="output"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The lattice's output does not fit <paramref name="output"/> at
    /// <paramref name="offset"/>, or <paramref name="tapped"/> is neither empty nor long enough for every sample.</exception>
    public int Answer(SdfMeshBakeRequest lattice, byte[] output, int offset, Memory<byte> tapped = default) {
        ArgumentNullException.ThrowIfNull(argument: output);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: (long)offset + lattice.OutputBytes, other: output.LongLength);
        if (!tapped.IsEmpty) { ArgumentOutOfRangeException.ThrowIfLessThan(value: tapped.Length, other: lattice.Samples); }

        Work.Count(kind: Lattices);
        if (lattice.Searches) {
            var probe = Probe(spacing: lattice.TapSpacing, out var taps);
            var probes = lattice.Search(output: output.AsSpan(start: offset, length: lattice.OutputBytes), probe: probe, tapped: tapped.Span);
            var took = taps();

            Work.Add(amount: lattice.Samples, kind: SurfaceRows);
            Work.Add(amount: lattice.SearchedRows, kind: SearchedRows);
            Work.Add(amount: probes, kind: SurfaceProbes);
            Work.Add(amount: took, kind: Tapped);
            return took;
        }

        var gradients = (lattice.Gradients && !lattice.Points.IsEmpty);

        Work.Add(amount: lattice.Samples, kind: (gradients ? GradientSamples : ValueSamples));
        var count = 0;
        var (partitions, run) = PoolFork.Runs(count: lattice.Samples, least: Serial);

        // Each partition answers its own run of samples, each written at its own place in the output, and adds the taps
        // it counted once.
        Forks.Fork(partitions: partitions, body: new DelegatedPartitions(body: partition => {
            var end = (int)Math.Min(val1: lattice.Samples, val2: (((long)partition * run) + run));
            var taps = 0;

            for (var local = (partition * run); (local < end); local++) {
                var position = lattice.SampleAt(local: local);
                var value = m_reader.Value(material: out var material, point: position);
                var gradient = Vector3.Zero;

                if (gradients) {
                    gradient = m_reader.Gradient(point: position, spacing: lattice.TapSpacing, tapped: out var took);
                    if (took) {
                        taps++;
                        if (!tapped.IsEmpty) { tapped.Span[local] = 1; }
                    }
                }
                lattice.WriteSample(output.AsSpan(start: offset, length: lattice.OutputBytes), local, value, material, gradient);
            }
            _ = Interlocked.Add(location1: ref count, value: taps);
        }));
        Work.Add(amount: count, kind: Tapped);

        return count;
    }

    /// <summary>Gets the kind counting the bake lattices answered on the CPU (<see cref="Answer"/>).</summary>
    public static WorkKind Lattices { get; } = new(name: "sdf.mesh-cpu.lattices", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the samples of lattices that ask a value and material alone.</summary>
    public static WorkKind ValueSamples { get; } = new(name: "sdf.mesh-cpu.value-samples", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the samples of points lattices that also ask a gradient.</summary>
    public static WorkKind GradientSamples { get; } = new(name: "sdf.mesh-cpu.gradient-samples", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the rows of surface lattices, searched edges and plain samples together.</summary>
    public static WorkKind SurfaceRows { get; } = new(name: "sdf.mesh-cpu.surface-rows", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the surface rows that search an edge for its root.</summary>
    public static WorkKind SearchedRows { get; } = new(name: "sdf.mesh-cpu.searched-rows", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the probes the surface rows' searches took, each a value and a gradient.</summary>
    public static WorkKind SurfaceProbes { get; } = new(name: "sdf.mesh-cpu.surface-probes", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the gradients that took four taps where the exact walk met an op it has no dual of.</summary>
    public static WorkKind Tapped { get; } = new(name: "sdf.mesh-cpu.tapped", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the process-wide work of every CPU answer of a bake lattice, counted once a lattice. The field walks
    /// each sample takes count in the evaluator's own sources (<see cref="SdfFieldEvaluator.PointWork"/>,
    /// <see cref="SdfQueryWork.ProcessWork"/>).</summary>
    public static WorkCounterSet Work { get; } = new(name: "sdf.mesh-cpu", kinds: [Lattices, ValueSamples, GradientSamples, SurfaceRows, SearchedRows, SurfaceProbes, Tapped]);

    // The fewest samples or points a partition of an answer's fork holds, and the fewest points a read forks at all.
    private const int Serial = 256;

    private readonly Reader m_reader;
    private readonly IForkPool? m_jobs;

    /// <summary>Initializes a new instance of the <see cref="SdfMeshCpuField"/> class over a projected render field, one
    /// shared evaluator with a bounded regional index.</summary>
    /// <param name="projection">The projected field, in the frame its answers are asked in.</param>
    /// <param name="glyphAtlas">The atlas bound for glyphs in the field.</param>
    /// <param name="glyphCell">The bake's minimum cell for lettering in metres.</param>
    /// <param name="jobs">The job pool its answers fork their samples across from a thread no pool runs, or
    /// <see langword="null"/> for the offline pool a bake no host composed runs on; on a pool's worker an answer forks on
    /// that worker's pool (<see cref="PoolFork.Pool"/>).</param>
    public SdfMeshCpuField(SdfFieldProjection projection, Puck.Text.FontAtlasImageData? glyphAtlas = null, float glyphCell = 0f, IForkPool? jobs = null) {
        m_reader = new Reader(projection: projection, glyphAtlas: glyphAtlas, glyphCell: glyphCell);
        m_jobs = jobs;
        StepScale = ((float)((double)m_reader.Field.StepScale));
    }

    // The pool an answer forks on: the one whose worker asks, so nested work stays on its pool, else the one given, else
    // the offline pool.
    private IForkPool Forks => (PoolFork.Pool ?? m_jobs ?? SdfMeshJobs.Offline);

    /// <inheritdoc/>
    public float StepScale { get; }

    /// <inheritdoc/>
    public void Values(ReadOnlySpan<Vector3> points, Span<float> values, Span<int> materials, SdfMeshLevelWork work) => _ = Read(gradients: default, marks: default, materials: materials, points: points, spacing: 0f, values: values);
    /// <inheritdoc/>
    public int Gradients(ReadOnlySpan<Vector3> points, float spacing, Span<float> values, Span<Vector3> gradients, SdfMeshLevelWork work) => Read(gradients: gradients, materials: default, points: points, spacing: spacing, values: values, marks: default);

    /// <summary>Returns this field's reader for a CPU search of surface rows (<see cref="SdfEdgeRoot.Search"/>): each
    /// probe's value and gradient by the rule <see cref="Gradients"/> answers, its taps at <paramref name="spacing"/>.</summary>
    /// <param name="spacing">The spacing a probe's four taps lie at, in metres, as a lattice's
    /// <see cref="SdfMeshBakeRequest.TapSpacing"/> asks.</param>
    /// <param name="taps">Returns how many probes the reader has answered with the four taps so far.</param>
    /// <returns>The reader.</returns>
    public SdfEdgeRootProbe Probe(float spacing, out Func<int> taps) {
        var count = 0;

        taps = () => Volatile.Read(location: ref count);
        return (points, values, gradients, tapped) => _ = Interlocked.Add(location1: ref count, value: Read(gradients: gradients, marks: tapped, materials: default, points: points, spacing: spacing, values: values));
    }

    private int Read(ReadOnlySpan<Vector3> points, float spacing, Span<float> values, Span<int> materials, Span<Vector3> gradients, Span<byte> marks) {
        var at = points.ToArray();
        var answers = new float[at.Length];
        var found = (materials.IsEmpty ? [] : new int[at.Length]);
        var slopes = (gradients.IsEmpty ? [] : new Vector3[at.Length]);
        var took = (marks.IsEmpty ? [] : new byte[at.Length]);
        var tapped = 0;

        void One(int index) {
            answers[index] = m_reader.Value(material: out var material, point: at[index]);
            if (found.Length > 0) { found[index] = material; }
            if (slopes.Length > 0) {
                slopes[index] = m_reader.Gradient(point: at[index], spacing: spacing, tapped: out var tappedOne);
                if (tappedOne) {
                    _ = Interlocked.Increment(location: ref tapped);
                    if (took.Length > 0) { took[index] = 1; }
                }
            }
        }
        if (at.Length < Serial) {
            for (var index = 0; (index < at.Length); index++) { One(index: index); }
        } else {
            var (partitions, run) = PoolFork.Runs(count: at.Length, least: Serial);

            Forks.Fork(partitions: partitions, body: new DelegatedPartitions(body: partition => {
                var end = (int)Math.Min(val1: at.Length, val2: (((long)partition * run) + run));

                for (var index = (partition * run); (index < end); index++) { One(index: index); }
            }));
        }
        answers.CopyTo(destination: values);
        found.CopyTo(destination: materials);
        slopes.CopyTo(destination: gradients);
        took.CopyTo(destination: marks);
        return tapped;
    }

    // The shared render field and its distance as the taps read it. The evaluator owns thread-local walk scratch.
    private sealed class Reader {
        // The value a point outside the evaluation frame reads: far outside every surface.
        private const float Far = 1000f;

        private readonly Func<Vector3, float> m_value;

        public Reader(SdfFieldProjection projection, Puck.Text.FontAtlasImageData? glyphAtlas, float glyphCell) {
            Field = SdfMeshAudit.RenderEvaluator(projection: projection, glyphAtlas: glyphAtlas, glyphCell: glyphCell);
            m_value = point => Value(material: out _, point: point);
        }

        public SdfFieldEvaluator Field { get; }

        public float Value(Vector3 point, out int material) => (Field.TryDistance(distance: out var distance, material: out material, position: SdfMeshAudit.Fixed(point: point)) ? (float)((double)distance) : Far);
        // The field's gradient at a point, in field units per metre: the exact walk's wherever it answers, which is the
        // kernel's rule too (it keeps even a zero slope), else the four taps at the spacing the evaluator resolves.
        public Vector3 Gradient(Vector3 point, float spacing, out bool tapped) {
            var localSpacing = FixedQ4816.Max(x: FixedQ4816.Epsilon, y: FixedQ4816.FromDouble(value: spacing));
            if (Field.TryGradient(gradient: out var walked, position: SdfMeshAudit.Fixed(point: point), localSpacing: localSpacing)) {
                tapped = false;
                return walked.ToVector3();
            }
            tapped = true;
            return SdfMeshBakeTaps.Gradient(field: m_value, point: point, spacing: TapSpacing(requested: spacing));
        }
    }
}
