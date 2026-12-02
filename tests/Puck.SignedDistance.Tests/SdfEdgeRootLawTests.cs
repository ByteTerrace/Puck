using System.Numerics;
using Puck.SignedDistance.Baking;
using Xunit;

namespace Puck.SignedDistance.Tests;

/// <summary>
/// Laws over the edge-root search the host and the bake kernel both lower from one definition (<see cref="SdfEdgeRoot"/>),
/// read through its host lowering: a root lands where the field changes sign along its edge, a smooth field's to within
/// the search's tolerance and with its value's residual within the convergence bound, thin sheets and roots at an end
/// included; a search whose slopes give no Newton step still closes its bracket within its rounds; and a plain row
/// probes its point once.
/// </summary>
public sealed class SdfEdgeRootLawTests {
    // The edge's length, along x from the origin.
    private const float Length = 0.25f;

    // Searches one edge whose field is `field` of the distance along it, its gradient `slope`'s; returns the row's answer
    // and the probes it took.
    private static (float Value, Vector3 Gradient, float Position, float Flags, long Probes) Search(Func<float, float> field, Func<float, float> slope, Vector4 edge, Vector4 point = default) {
        var values = new float[1];
        var answers = new float[(int)SdfEdgeRoot.AnswerWords];
        var probes = SdfEdgeRoot.Search(answers: answers, edges: [edge], points: [point], values: values, probe: (points, probed, gradients, tapped) => {
            for (var index = 0; (index < points.Length); index++) {
                probed[index] = field(arg: points[index].X);
                gradients[index] = new Vector3(x: slope(arg: points[index].X), y: 0f, z: 0f);
            }
        });

        return (values[0], new Vector3(x: answers[0], y: answers[1], z: answers[2]), answers[3], answers[4], probes);
    }
    private static Vector4 Edge(Func<float, float> field) => SdfEdgeRoot.EdgeRow(axis: 0, endMeasured: true, endValue: field(arg: Length), length: Length, startMeasured: true, startValue: field(arg: 0f));

    // Smooth fields along an edge whose ends differ in sign: a plane, a steep step no distance (tanh), a cubic with three
    // roots on the edge, a thin sheet (two roots a 500th of the edge apart near its start, then a third), and a root within
    // a tolerance of the edge's end. Any root of the edge is an answer.
    public static TheoryData<int> Smooth => [0, 1, 2, 3, 4];

    private static (Func<float, float> Field, Func<float, float> Slope) SmoothField(int shape) => shape switch {
        0 => (static x => (x - 0.0731f), static x => 1f),
        1 => (static x => MathF.Tanh(x: (40f * (x - 0.07f))), static x => (40f * (1f - (MathF.Tanh(x: (40f * (x - 0.07f))) * MathF.Tanh(x: (40f * (x - 0.07f))))))),
        2 => (static x => (400f * (x - 0.03f) * (x - 0.11f) * (x - 0.2f)), static x => (400f * ((((x - 0.11f) * (x - 0.2f)) + ((x - 0.03f) * (x - 0.2f))) + ((x - 0.03f) * (x - 0.11f))))),
        3 => (static x => (4000f * (x - 0.0100f) * (x - 0.0105f) * (x - 0.2f)), static x => (4000f * ((((x - 0.0105f) * (x - 0.2f)) + ((x - 0.0100f) * (x - 0.2f))) + ((x - 0.0100f) * (x - 0.0105f))))),
        _ => (static x => (x - (Length - 0.00001f)), static x => 1f),
    };

    // A smooth root lands where the field changes sign within the search's tolerance of the edge, in at most its probes,
    // and both ends of its bracket are measured.
    [MemberData(nameof(Smooth))]
    [Theory]
    public void ASmoothRootLandsAtASignChangeWithinTheTolerance(int shape) {
        var (field, slope) = SmoothField(shape: shape);
        var (value, gradient, position, flags, probes) = Search(edge: Edge(field: field), field: field, slope: slope);
        var (before, after) = (field(arg: (MathF.Max(x: 0f, y: (position - SdfEdgeRoot.Tolerance)) * Length)), field(arg: (MathF.Min(x: 1f, y: (position + SdfEdgeRoot.Tolerance)) * Length)));

        Assert.InRange(actual: position, high: 1f, low: 0f);
        Assert.True(condition: ((before < 0f) != (after < 0f)), userMessage: $"the root at {position} of the edge reads {before} and {after} a tolerance either side");
        Assert.True(condition: (MathF.Abs(x: (value - field(arg: (position * Length)))) <= (SdfEdgeRoot.Converged * Length * MathF.Abs(x: slope(arg: (position * Length))))), userMessage: $"the root's value {value} strays from the field's {field(arg: (position * Length))} there");
        Assert.True(condition: (gradient.X != 0f), userMessage: "the root kept no gradient");
        Assert.InRange(actual: probes, high: SdfEdgeRoot.MostProbes, low: 1L);
        Assert.Equal(expected: SdfEdgeRoot.BracketedFlag, actual: (flags % 2f));
    }

    // A field whose slopes run against its ends' signs gives no Newton step, so every round bisects or cuts in thirds: the
    // search still closes its bracket to the tolerance within its rounds, about the field's own sign change.
    [Fact]
    public void ASearchWithNoNewtonStepClosesItsBracketWithinItsRounds() {
        static float Field(float x) => (x - 0.1618f);
        var (_, _, position, _, probes) = Search(edge: Edge(field: Field), field: Field, slope: static x => -1f);

        Assert.True(condition: (MathF.Abs(x: (position - (0.1618f / Length))) <= SdfEdgeRoot.Tolerance), userMessage: $"the root at {position} of the edge lies off the sign change at {0.1618f / Length}");
        Assert.InRange(actual: probes, high: SdfEdgeRoot.MostProbes, low: 1L);
    }

    // A row whose edge row is zero is a plain sample: one probe at its point, whose value and gradient are its answer.
    [Fact]
    public void APlainRowProbesItsPointOnce() {
        var point = new Vector4(x: 0.07f, y: 0f, z: 0f, w: 1f);
        var (value, gradient, position, flags, probes) = Search(edge: Vector4.Zero, field: static x => (3f * x), point: point, slope: static x => 3f);

        Assert.Equal(expected: 1L, actual: probes);
        Assert.Equal(expected: (3f * 0.07f), actual: value);
        Assert.Equal(expected: new Vector3(x: 3f, y: 0f, z: 0f), actual: gradient);
        Assert.Equal(expected: 0f, actual: position);
        Assert.Equal(expected: 0f, actual: flags);
    }
}
