using System.Numerics;
using Puck.Maths;
using Puck.SignedDistance;
using Puck.SignedDistance.Queries;
namespace Puck.SdfVm;
/// <summary>The shared CPU render-field sampler for offline contours and rigid seam fallback.</summary>
public sealed class SdfMeshCpuField : ISdfMeshLevelField, IDisposable {
    /// <summary>The narrowest spacing, in metres, the evaluator answers a gradient tap at: it reads positions and values in
    /// 2⁻¹⁶ m steps, and four taps closer than a few steps read that rounding as slope, which a loose field (a flare's
    /// slope near a fifth) multiplies.</summary>
    public const float ResolutionSpacing = (8f / 65536f);

    /// <summary>Returns the spacing a CPU answer places a lattice's gradient taps at: the lattice's own
    /// (<see cref="SdfMeshBakeRequest.TapSpacing"/>), as the bake kernel places them, except where that is narrower than
    /// <see cref="ResolutionSpacing"/>. There the taps straddle every crease within this spacing of a sample and read a blend
    /// of its two faces where the kernel reads one, so a CPU bake's normals near such a crease are not the device's.</summary>
    /// <param name="requested">The lattice's tap spacing, in metres.</param>
    /// <returns>The spacing, in metres.</returns>
    public static float TapSpacing(float requested) => MathF.Max(x: ResolutionSpacing, y: requested);

    /// <summary>Reads one value and material, with a positive far value outside the evaluation frame.</summary>
    public static float Sample(SdfFieldEvaluator field, Vector3 point, out int material) => (field.TryDistance(FixedPosition.FromLocal(local: FixedVector3.FromVector3(value: point)), out var distance, out material) ? (float)((double)distance) : 1000f);
    /// <summary>Pairs an evaluator with its distance reader once per worker.</summary>
    public static (SdfFieldEvaluator Field, Func<Vector3, float> Read) Tapped(SdfFieldEvaluator field) => (field, point => Sample(field: field, material: out _, point: point));

    /// <summary>Answers one bake lattice on the CPU as the bake kernel answers it: every sample's distance and material,
    /// and for a points lattice that asks for gradients the gradient from four taps at <see cref="TapSpacing"/> of the
    /// lattice's spacing, written in the kernel's output layout (<see cref="SdfMeshBakeRequest.WriteSample"/>). Samples are
    /// answered in parallel, an evaluator a worker.</summary>
    /// <param name="field">The field the lattice samples, in the lattice's frame (<see cref="SdfMeshAudit.Field"/>).</param>
    /// <param name="lattice">The lattice.</param>
    /// <param name="output">The buffer the answer is written into.</param>
    /// <param name="offset">The byte offset of the lattice's output in <paramref name="output"/>; its
    /// <see cref="SdfMeshBakeRequest.OutputBytes"/> must fit.</param>
    /// <exception cref="ArgumentNullException"><paramref name="field"/> or <paramref name="output"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The lattice's output does not fit <paramref name="output"/> at
    /// <paramref name="offset"/>.</exception>
    public static void Answer(SdfProgram field, SdfMeshBakeRequest lattice, byte[] output, int offset) {
        ArgumentNullException.ThrowIfNull(argument: field);
        ArgumentNullException.ThrowIfNull(argument: output);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: (long)offset + lattice.OutputBytes, other: output.LongLength);

        var spacing = TapSpacing(requested: lattice.TapSpacing);
        var gradients = (lattice.Gradients && !lattice.Points.IsEmpty);

        _ = Parallel.For(
            fromInclusive: 0,
            toExclusive: lattice.Samples,
            localInit: () => Tapped(field: new SdfFieldEvaluator(program: field, reading: SdfFieldReading.Render)),
            body: (local, _, tapped) => {
                var position = lattice.SampleAt(local: local);
                var value = Sample(field: tapped.Field, material: out var material, point: position);
                var gradient = (gradients ? SdfMeshBakeTaps.Gradient(field: tapped.Read, point: position, spacing: spacing) : Vector3.Zero);

                lattice.WriteSample(output.AsSpan(start: offset, length: lattice.OutputBytes), local, value, material, gradient);
                return tapped;
            },
            localFinally: static _ => { }
        );
    }

    private const int Serial = 256;

    private readonly ThreadLocal<(SdfFieldEvaluator Field, Func<Vector3, float> Read)> m_evaluators;

    public SdfMeshCpuField(SdfProgram program) {

        m_evaluators = new(valueFactory: () => SdfMeshCpuField.Tapped(field: new SdfFieldEvaluator(program: program, reading: SdfFieldReading.Render)));
        StepScale = ((float)((double)m_evaluators.Value.Field.StepScale));
    }

    public float StepScale { get; }

    public void Dispose() => m_evaluators.Dispose();
    /// <inheritdoc/>
    public void Values(ReadOnlySpan<Vector3> points, Span<float> values, Span<int> materials, SdfMeshLevelWork work) => Read(gradients: default, materials: materials, points: points, spacing: 0f, values: values);
    /// <inheritdoc/>
    public void Gradients(ReadOnlySpan<Vector3> points, float spacing, Span<float> values, Span<Vector3> gradients, SdfMeshLevelWork work) => Read(points, TapSpacing(requested: spacing), values, default, gradients);

    private void Read(ReadOnlySpan<Vector3> points, float spacing, Span<float> values, Span<int> materials, Span<Vector3> gradients) {
        var at = points.ToArray();
        var answers = new float[at.Length];
        var found = (materials.IsEmpty ? [] : new int[at.Length]);
        var slopes = (gradients.IsEmpty ? [] : new Vector3[at.Length]);

        void One(int index) {
            var (field, read) = m_evaluators.Value;
            answers[index] = Sample(field, at[index], out var material);
            if (found.Length > 0) { found[index] = material; }
            if (slopes.Length > 0) { slopes[index] = SdfMeshBakeTaps.Gradient(field: read, point: at[index], spacing: spacing); }
        }
        if (at.Length < Serial) {
            for (var index = 0; (index < at.Length); index++) { One(index: index); }
        } else {
            _ = Parallel.For(0, at.Length, One);
        }
        answers.CopyTo(destination: values);
        found.CopyTo(destination: materials);
        slopes.CopyTo(destination: gradients);
    }
}
