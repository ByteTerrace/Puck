using System.Numerics;
using Puck.Maths;
using Puck.SignedDistance;
using Puck.SignedDistance.Queries;
namespace Puck.SdfVm;
/// <summary>The shared CPU render-field sampler for offline contours and rigid seam fallback: each value from the
/// fixed-point evaluator's point walk, and each gradient by one rule (<see cref="Answer"/> and
/// <see cref="Gradients"/> both answer through it). A gradient is the field's exact slope from one forward-mode walk
/// (<see cref="SdfFieldEvaluator.TryExactGradient"/>), as the bake kernel's gradient walk answers it, wherever that walk
/// covers every op it meets; only a sample whose walk meets an op or formula without a fixed-point dual takes four
/// tetrahedral taps (<see cref="SdfMeshBakeTaps"/>) at <see cref="TapSpacing"/>, and each answer says which it took.</summary>
public sealed class SdfMeshCpuField : ISdfMeshLevelField, IDisposable {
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
    /// and for a points lattice that asks for gradients each sample's gradient by this field's one rule, written in the
    /// kernel's output layout (<see cref="SdfMeshBakeRequest.WriteSample"/>). Samples are answered in parallel, an
    /// evaluator a worker.</summary>
    /// <param name="field">The field the lattice samples, in the lattice's frame (<see cref="SdfMeshAudit.Field"/>).</param>
    /// <param name="lattice">The lattice.</param>
    /// <param name="output">The buffer the answer is written into.</param>
    /// <param name="offset">The byte offset of the lattice's output in <paramref name="output"/>; its
    /// <see cref="SdfMeshBakeRequest.OutputBytes"/> must fit.</param>
    /// <param name="tapped">The marks, one byte a sample in the lattice's order, set to one where the sample's gradient
    /// took the four taps and left alone elsewhere; empty to mark none.</param>
    /// <returns>The samples whose gradient took the four taps; zero for a lattice that asks no gradient.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="field"/> or <paramref name="output"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The lattice's output does not fit <paramref name="output"/> at
    /// <paramref name="offset"/>, or <paramref name="tapped"/> is neither empty nor long enough for every sample.</exception>
    public static int Answer(SdfProgram field, SdfMeshBakeRequest lattice, byte[] output, int offset, Memory<byte> tapped = default) {
        ArgumentNullException.ThrowIfNull(argument: field);
        ArgumentNullException.ThrowIfNull(argument: output);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: (long)offset + lattice.OutputBytes, other: output.LongLength);
        if (!tapped.IsEmpty) { ArgumentOutOfRangeException.ThrowIfLessThan(value: tapped.Length, other: lattice.Samples); }

        var gradients = (lattice.Gradients && !lattice.Points.IsEmpty);
        var count = 0;

        _ = Parallel.For(
            fromInclusive: 0,
            toExclusive: lattice.Samples,
            localInit: () => (Reader: new Reader(program: field), Tapped: 0),
            body: (local, _, worker) => {
                var position = lattice.SampleAt(local: local);
                var value = worker.Reader.Value(material: out var material, point: position);
                var gradient = Vector3.Zero;

                if (gradients) {
                    gradient = worker.Reader.Gradient(point: position, spacing: lattice.TapSpacing, tapped: out var took);
                    if (took) {
                        worker.Tapped++;
                        if (!tapped.IsEmpty) { tapped.Span[local] = 1; }
                    }
                }
                lattice.WriteSample(output.AsSpan(start: offset, length: lattice.OutputBytes), local, value, material, gradient);
                return worker;
            },
            localFinally: worker => Interlocked.Add(location1: ref count, value: worker.Tapped)
        );

        return count;
    }

    private const int Serial = 256;

    private readonly ThreadLocal<Reader> m_readers;

    /// <summary>Initializes a new instance of the <see cref="SdfMeshCpuField"/> class over a program's render field, one
    /// evaluator a thread that reads it.</summary>
    /// <param name="program">The program, in the frame its answers are asked in.</param>
    public SdfMeshCpuField(SdfProgram program) {
        m_readers = new(valueFactory: () => new Reader(program: program));
        StepScale = ((float)((double)m_readers.Value!.Field.StepScale));
    }

    /// <inheritdoc/>
    public float StepScale { get; }

    /// <summary>Releases the evaluators.</summary>
    public void Dispose() => m_readers.Dispose();
    /// <inheritdoc/>
    public void Values(ReadOnlySpan<Vector3> points, Span<float> values, Span<int> materials, SdfMeshLevelWork work) => _ = Read(gradients: default, materials: materials, points: points, spacing: 0f, values: values);
    /// <inheritdoc/>
    public int Gradients(ReadOnlySpan<Vector3> points, float spacing, Span<float> values, Span<Vector3> gradients, SdfMeshLevelWork work) => Read(gradients: gradients, materials: default, points: points, spacing: spacing, values: values);

    private int Read(ReadOnlySpan<Vector3> points, float spacing, Span<float> values, Span<int> materials, Span<Vector3> gradients) {
        var at = points.ToArray();
        var answers = new float[at.Length];
        var found = (materials.IsEmpty ? [] : new int[at.Length]);
        var slopes = (gradients.IsEmpty ? [] : new Vector3[at.Length]);
        var tapped = 0;

        void One(int index) {
            var reader = m_readers.Value!;

            answers[index] = reader.Value(material: out var material, point: at[index]);
            if (found.Length > 0) { found[index] = material; }
            if (slopes.Length > 0) {
                slopes[index] = reader.Gradient(point: at[index], spacing: spacing, tapped: out var took);
                if (took) { _ = Interlocked.Increment(location: ref tapped); }
            }
        }
        if (at.Length < Serial) {
            for (var index = 0; (index < at.Length); index++) { One(index: index); }
        } else {
            _ = Parallel.For(0, at.Length, One);
        }
        answers.CopyTo(destination: values);
        found.CopyTo(destination: materials);
        slopes.CopyTo(destination: gradients);
        return tapped;
    }

    // One worker's reader of the render field: its evaluator, and its distance as the taps read it.
    private sealed class Reader {
        // The value a point outside the evaluation frame reads: far outside every surface.
        private const float Far = 1000f;

        private readonly Func<Vector3, float> m_value;

        public Reader(SdfProgram program) {
            Field = new SdfFieldEvaluator(program: program, reading: SdfFieldReading.Render);
            m_value = point => Value(material: out _, point: point);
        }

        public SdfFieldEvaluator Field { get; }

        public float Value(Vector3 point, out int material) => (Field.TryDistance(distance: out var distance, material: out material, position: At(point: point)) ? (float)((double)distance) : Far);
        // The field's gradient at a point, in field units per metre: the exact walk's wherever it answers, which is the
        // kernel's rule too (it keeps even a zero slope), else the four taps at the spacing the evaluator resolves.
        public Vector3 Gradient(Vector3 point, float spacing, out bool tapped) {
            if (Field.TryExactGradient(gradient: out var exact, position: At(point: point))) {
                tapped = false;
                return exact.ToVector3();
            }
            tapped = true;
            return SdfMeshBakeTaps.Gradient(field: m_value, point: point, spacing: TapSpacing(requested: spacing));
        }

        private static FixedPosition At(Vector3 point) => FixedPosition.FromLocal(local: FixedVector3.FromVector3(value: point));
    }
}
