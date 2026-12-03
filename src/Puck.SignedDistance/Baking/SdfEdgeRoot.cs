using System.Numerics;
using Puck.Abstractions.Memory;

namespace Puck.SignedDistance.Baking;

/// <summary>Answers the field's value and gradient at a run of points: the probe a CPU search of surface rows
/// (<see cref="SdfEdgeRoot.Search"/>) reads the field through.</summary>
/// <param name="points">The points, in the frame the rows are in.</param>
/// <param name="values">The field's value at each point: negative inside.</param>
/// <param name="gradients">The field's gradient at each point, in field units per unit of the rows' frame.</param>
/// <param name="tapped">One byte a point, zero on entry: set to one where the point's gradient took the four-tap stencil
/// rather than one forward-mode walk.</param>
public delegate void SdfEdgeRootProbe(ReadOnlySpan<Vector3> points, Span<float> values, Span<Vector3> gradients, Span<byte> tapped);

/// <summary>
/// One surface row's search: a sign-changing lattice edge's root, or a plain sample's one probe. The rule (its bracket,
/// tolerance, round limit and step rule) is defined once, in <c>SdfFieldFormulas.EdgeRoot</c>, which generates both
/// this struct's procedures, the host's reader, and the bake kernel's (<c>isa/sdf-edge-root.hlsli</c>, through
/// <see cref="GenerateHlsl"/>), so the CPU and the GPU search alike.
/// <para>A row is a point (its edge's start, in the lattice's frame) and an edge row (<see cref="EdgeRow"/>); a plain
/// sample's edge row is all zero, which probes its point once. A row's answer is the field's value at its root and
/// <see cref="AnswerWords"/> words: the gradient there, the root's position along the edge as a share of it, and its
/// flags (<see cref="BracketedFlag"/>, <see cref="MeasuredFlag"/>).</para>
/// </summary>
[SdfFormulaMachine(definition: "EdgeRoot")]
public partial struct SdfEdgeRoot {
    /// <summary>The kernels' reader's file name (<see cref="GenerateHlsl"/>), in the kernels' <c>isa</c> directory.</summary>
    public const string HlslFileName = "sdf-edge-root.hlsli";

    /// <summary>Returns a searched edge's row of the surface rows' edge table.</summary>
    /// <param name="startValue">The value the edge's start reads, as the lattice holds it.</param>
    /// <param name="endValue">The value the edge's end reads; of the other sign from <paramref name="startValue"/>.</param>
    /// <param name="length">The edge's length, in units of the lattice's frame; positive.</param>
    /// <param name="axis">The edge's axis: zero x, one y, two z.</param>
    /// <param name="startMeasured">Whether <paramref name="startValue"/> was measured rather than interpolated.</param>
    /// <param name="endMeasured">Whether <paramref name="endValue"/> was measured rather than interpolated.</param>
    /// <returns>The row: the two values, the length, and the axis with each measured end's code.</returns>
    public static Vector4 EdgeRow(float startValue, float endValue, float length, int axis, bool startMeasured, bool endMeasured) =>
        new(x: startValue, y: endValue, z: length, w: (axis + (startMeasured ? StartMeasuredCode : 0u) + (endMeasured ? EndMeasuredCode : 0u)));

    // A row's start moved a distance along its edge's axis, as the bake kernel moves it (sdfBakeAlong,
    // passes/sdf-mesh-bake-stage.hlsli): one addition to one component, so both readers probe the same point.
    private static Vector3 Along(Vector4 start, uint axis, float distance) =>
        new(x: (start.X + ((axis == 0u) ? distance : 0f)), y: (start.Y + ((axis == 1u) ? distance : 0f)), z: (start.Z + ((axis == 2u) ? distance : 0f)));

    /// <summary>Searches surface rows on the CPU as the bake kernel searches them: every row's probes in the order
    /// the kernel takes them, the rows still searching probed together a round at a time, so the probe reads the field
    /// in runs. Each row's answer depends only on its own probes' answers.</summary>
    /// <param name="points">The rows' point rows, in the lattice's frame.</param>
    /// <param name="edges">The rows' edge rows (<see cref="EdgeRow"/>), one a point row; all zero for a plain sample.</param>
    /// <param name="probe">The field's reader.</param>
    /// <param name="values">The field's value at each row's root.</param>
    /// <param name="answers"><see cref="AnswerWords"/> words a row: the gradient at its root, its position along the edge
    /// and its flags.</param>
    /// <param name="tapped">One byte a row, set to one where any of its probes took the four-tap stencil and left alone
    /// elsewhere; empty to mark none.</param>
    /// <param name="stepScale">The field's step scale in the rows' frame: the reciprocal of its Lipschitz bound, so a
    /// value times it bounds the distance to the surface from below; zero where none is known. A measured end whose
    /// value proves no root lies within the edge ends the row's search at once.</param>
    /// <returns>The probes taken.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="probe"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The rows' tables differ in length, or an output is shorter than they ask.</exception>
    public static long Search(ReadOnlySpan<Vector4> points, ReadOnlySpan<Vector4> edges, SdfEdgeRootProbe probe, Span<float> values, Span<float> answers, Span<byte> tapped = default, float stepScale = 0f) {
        ArgumentNullException.ThrowIfNull(argument: probe);

        var count = points.Length;

        if ((edges.Length != count) || (values.Length < count) || (answers.Length < (count * (long)AnswerWords)) || (!tapped.IsEmpty && (tapped.Length < count))) {
            throw new ArgumentException(message: "A search holds one edge row per point row, and room for each row's value and answer.");
        }

        // A chunk's rows run to hundreds of thousands, so the search's workspace is native and leaves no garbage.
        using var scope = new RentedScope();
        Span<SdfEdgeRoot> states = scope.Buffer<SdfEdgeRoot>(clear: true, length: count);
        Span<Vector3> kept = scope.Buffer<Vector3>(clear: true, length: count);
        Span<int> live = scope.Buffer<int>(length: count);
        Span<Vector3> at = scope.Buffer<Vector3>(length: count);
        Span<float> probed = scope.Buffer<float>(length: count);
        Span<Vector3> gradients = scope.Buffer<Vector3>(length: count);
        Span<byte> marks = scope.Buffer<byte>(length: count);
        Span<uint> walks = scope.Buffer<uint>(clear: true, length: count);
        var probes = 0L;

        for (var row = 0; (row < count); row++) {
            var code = (uint)edges[row].W;

            Start(state: ref states[row], startValue: edges[row].X, endValue: edges[row].Y, startMeasured: ((code & StartMeasuredCode) != 0u), endMeasured: ((code & EndMeasuredCode) != 0u), stepScale: stepScale, length: edges[row].Z);
            live[row] = row;
        }
        for (var searching = count; (searching > 0);) {
            for (var index = 0; (index < searching); index++) {
                var row = live[index];

                at[index] = Along(axis: (((uint)edges[row].W) & AxisMask), distance: Probe(state: ref states[row], length: edges[row].Z), start: points[row]);
            }
            marks[..searching].Clear();
            probe(at[..searching], probed[..searching], gradients[..searching], marks[..searching]);
            probes += searching;

            var still = 0;

            for (var index = 0; (index < searching); index++) {
                var row = live[index];
                var gradient = gradients[index];
                var axis = (((uint)edges[row].W) & AxisMask);
                var along = ((axis == 0u) ? gradient.X : ((axis == 1u) ? gradient.Y : gradient.Z));

                if (Take(state: ref states[row], value: probed[index], gradient: along, length: edges[row].Z)) { kept[row] = gradient; }
                // A probe is one walk, or five where it took the four taps, as the kernel's loop walks it.
                walks[row] += ((marks[index] != 0) ? 5u : 1u);
                if ((marks[index] != 0) && !tapped.IsEmpty) { tapped[row] = 1; }
                if (!states[row].Settled) { live[still++] = row; }
            }
            searching = still;
        }
        for (var row = 0; (row < count); row++) {
            var answer = answers.Slice(start: (row * (int)AnswerWords), length: (int)AnswerWords);

            values[row] = states[row].Value;
            (answer[0], answer[1], answer[2]) = (kept[row].X, kept[row].Y, kept[row].Z);
            answer[3] = states[row].Position;
            // A plain sample is the gradient kernel's row, not a search, and counts no walks.
            answer[4] = (Flags(state: ref states[row]) + ((edges[row] == Vector4.Zero) ? 0u : (WalkUnit * walks[row])));
        }

        return probes;
    }
}
