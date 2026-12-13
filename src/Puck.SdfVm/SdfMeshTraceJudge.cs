using System.Numerics;

using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;

namespace Puck.SdfVm;

/// <summary>
/// The bake-time lighting check that admits a bake group's floor as the mesh the irradiance volume traces in place of
/// the tier its view draws (<see cref="SdfMeshDraw.Trace"/>): the floor stands for the group's geometry only where it
/// has lost no part, closed no hole and joined no two surfaces at the scale the finest probes resolve.
/// <para>The invariant it measures: every witness of each mesh lies within <see cref="Tolerance"/> of a triangle of the
/// other. A triangle's witnesses are its centroid where no edge is longer than the tolerance, and otherwise a grid of
/// the tolerance over it, since a floor's triangles and a planar-merged face's span many cells. A part the floor lost
/// leaves the finer mesh's witnesses far from it; a hole it closed or two surfaces it joined leaves its own bridge's
/// witnesses far from the finer mesh. The guarantee stops at the witness spacing and at what the finer mesh itself
/// resolves: the check compares two baked tiers, never the field.</para>
/// </summary>
internal static class SdfMeshTraceJudge {
    /// <summary>The distance, in metres, the check holds the two meshes to: a quarter of the finest probe spacing any
    /// indirect tier lays out (<see cref="SdfMeshIrradianceProbe.FinestSpacing"/>), the scale below which a probe's
    /// surface map cannot tell surfaces apart. A constant, so the bake, which runs the check, reads nothing of the
    /// volume's own code.</summary>
    public const float Tolerance = (0.25f * SdfMeshIrradianceProbe.FinestSpacing);
    /// <summary>The most witnesses one check measures over both directions; a pair past it is declined, since a check it
    /// cannot finish admits nothing.</summary>
    public const long MostWitnesses = 4_000_000L;

    // The witnesses (or triangles counted) a check's step measures between readings of its budget: a witness is one grid
    // query, which a cold bake measured at up to tens of microseconds where a floor's grid cells hold many triangles.
    private const int WitnessesPerCheck = 32;

    // The identity of the judge's own code in the running build: every member the check reaches, walked as the bake's
    // closure is. A verdict is kept under it, so a verdict an earlier judge gave is never read by a later one.
    private static readonly Lazy<UInt128> Code = new(valueFactory: static () => SdfMeshBakeClosure.Of(
        directory: AppContext.BaseDirectory,
        roots: [("Puck.SdfVm", typeof(SdfMeshTraceJudge).FullName!, null)]).Hash);

    /// <summary>Gets the identity of the judge's own code in the running build. A verdict is a function of the two
    /// meshes and the judge alone, so the mesh store keeps it beside the meshes, under their bake's identity, keyed by
    /// this and the two geometries (<see cref="SdfMeshLibrary.TraceVerdict"/>). The first read walks the running
    /// build's modules, so it is made off the frame's thread.</summary>
    public static UInt128 CodeIdentity => Code.Value;

    /// <summary>Returns whether a floor stands for a finer mesh of the same group within <see cref="Tolerance"/> both
    /// ways, the check (<see cref="Judging"/>) run to its end at once. Reads both meshes' positions and level-zero
    /// indices, piece by piece; the caller holds a claim on each.</summary>
    /// <param name="floor">The group's mesh at its coarsest tier.</param>
    /// <param name="finer">A mesh of the same geometry at a finer tier, in the same frame.</param>
    /// <returns>Whether the floor is admitted; <see langword="false"/> also for a pair past <see cref="MostWitnesses"/>.</returns>
    public static bool Admits(SdfMesh floor, SdfMesh finer) {
        using var judging = new Judging(finer: finer, floor: floor);

        while (!judging.Advance(budget: WorkBudget.Unbounded)) { }
        return judging.Admitted;
    }

    /// <summary>
    /// The check of one floor against a finer mesh as resumable work (<see cref="IResumableWork"/>), which the bake's
    /// floor judgement runs across its units on a pool worker: the meshes' holds and joins, the witness count, then each
    /// direction's grid of the other mesh (<see cref="SdfMeshTriangleGrid.Build"/>) and its witnesses, with a resume point
    /// every <see cref="WitnessesPerCheck"/> witnesses (inside a triangle's grid of them too) and between a grid's
    /// triangles. Its verdict is the one-shot check's whatever budgets cut it: the witnesses are measured in the same order
    /// and the first one farther than the tolerance ends it. The meshes' planes stay resident under a need from the first
    /// step to <see cref="Dispose"/>; the caller's claims on the meshes stay its own.
    /// </summary>
    /// <param name="floor">The group's mesh at its coarsest tier.</param>
    /// <param name="finer">A mesh of the same geometry at a finer tier, in the same frame.</param>
    internal sealed class Judging(SdfMesh floor, SdfMesh finer) : IResumableWork, IDisposable {
        private Phase m_phase;
        // Whether the first step took each mesh's need, which Release gives back; and their joined planes.
        private bool m_floorNeed;
        private bool m_finerNeed;
        private Joined m_floor;
        private Joined m_finer;
        // The witnesses counted so far. The mesh a step reads (0: the floor; 1: the finer mesh): the one counted, or the
        // one whose witnesses are measured against the other's grid; and where it stands: its triangle, and the row and
        // column of a wide triangle's grid of witnesses.
        private long m_witnesses;
        private int m_direction;
        private SdfMeshTriangleGrid? m_grid;
        private int m_triangle;
        private int m_row;
        private int m_column;

        private enum Phase { Start, Count, Grid, Within, Ended }

        /// <summary>Gets the verdict, once <see cref="Advance"/> has answered <see langword="true"/>.</summary>
        public bool Admitted { get; private set; }

        /// <inheritdoc/>
        public bool Advance(WorkBudget budget) {
            var done = 0;

            while (m_phase != Phase.Ended) {
                switch (m_phase) {
                    case Phase.Start:
                        Start();
                        break;
                    case Phase.Count:
                        if (!Count(budget: budget, done: ref done)) { return false; }
                        if (m_witnesses > MostWitnesses) {
                            End(admitted: false);
                            break;
                        }
                        (m_phase, m_direction) = (Phase.Grid, 0);
                        break;
                    case Phase.Grid: {
                        var (positions, indices) = Planes(mesh: (1 - m_direction));

                        m_grid ??= new SdfMeshTriangleGrid(cellSize: Tolerance, triangleCount: (indices.Length / 3));
                        if (!m_grid.Build(budget: budget, indices: indices.Span, positions: positions.Span)) { return false; }
                        (m_phase, m_triangle, m_row, m_column) = (Phase.Within, 0, 0, 0);
                        break;
                    }
                    case Phase.Within:
                        if (Within(budget: budget, done: ref done) is not { } within) { return false; }
                        m_grid!.Dispose();
                        m_grid = null;
                        if (!within || (m_direction == 1)) {
                            End(admitted: within);
                            break;
                        }
                        (m_phase, m_direction) = (Phase.Grid, 1);
                        break;
                }
            }
            return true;
        }
        /// <summary>Releases the check's needs on the meshes' planes and its workspace, whether it ended or not.</summary>
        public void Dispose() {
            m_phase = Phase.Ended;
            Release();
        }

        // Holds both meshes' planes and joins their pieces, or ends the check here: a mesh whose planes are lost, or one
        // empty and the other not, or both empty.
        private void Start() {
            // The holds' needs keep both meshes' planes, which their pieces share, resident until Release.
            var floorHeld = floor.Hold();

            m_floorNeed = true;

            var finerHeld = finer.Hold();

            m_finerNeed = true;
            if (!floorHeld.Readable || !finerHeld.Readable) {
                End(admitted: false);
                return;
            }
            m_floor = new Joined(held: in floorHeld);
            m_finer = new Joined(held: in finerHeld);
            if ((m_floor.Indices.Length == 0) || (m_finer.Indices.Length == 0)) {
                End(admitted: (m_floor.Indices.Length == m_finer.Indices.Length));
                return;
            }
            (m_phase, m_direction, m_triangle) = (Phase.Count, 0, 0);
        }
        // Counts both meshes' witnesses on from where the last step stopped; false where the budget stopped it.
        private bool Count(WorkBudget budget, ref int done) {
            for (; (m_direction < 2); (m_direction, m_triangle) = ((m_direction + 1), 0)) {
                var (positions, indices) = Planes(mesh: m_direction);

                while (m_triangle < (indices.Length / 3)) {
                    var (a, b, c) = SdfMeshTriangle.Corners(indices: indices.Span, positions: positions.Span, triangle: m_triangle);
                    var steps = (long)StepsOf(a: a, b: b, c: c);

                    m_witnesses += (((steps + 1) * (steps + 2)) / 2);
                    m_triangle++;
                    if (Stops(budget: budget, done: ref done)) { return false; }
                }
            }
            return true;
        }
        // Whether every witness of the direction's mesh lies within the tolerance of a triangle of the other, measured on
        // from where the last step stopped: true or false once answered, null where the budget stopped it.
        private bool? Within(WorkBudget budget, ref int done) {
            var fromPositions = Planes(mesh: m_direction).Positions.Span;
            var fromIndices = Planes(mesh: m_direction).Indices.Span;
            var toPositions = Planes(mesh: (1 - m_direction)).Positions.Span;
            var toIndices = Planes(mesh: (1 - m_direction)).Indices.Span;
            var grid = m_grid!;

            while (m_triangle < (fromIndices.Length / 3)) {
                var (a, b, c) = SdfMeshTriangle.Corners(indices: fromIndices, positions: fromPositions, triangle: m_triangle);
                var steps = StepsOf(a: a, b: b, c: c);

                // A triangle no wider than the tolerance is witnessed by its centroid, which every point of it lies within
                // the tolerance of; a wider one by a grid of the tolerance over it, corners included.
                if (steps == 0) {
                    if (grid.Nearest(indices: toIndices, point: ((a + b + c) / 3f), positions: toPositions, reach: Tolerance) >= Tolerance) { return false; }
                } else {
                    while (m_row <= steps) {
                        while (m_column <= (steps - m_row)) {
                            var witness = ((a + ((b - a) * (m_row / (float)steps))) + ((c - a) * (m_column / (float)steps)));

                            if (grid.Nearest(indices: toIndices, point: witness, positions: toPositions, reach: Tolerance) >= Tolerance) { return false; }
                            m_column++;
                            if ((m_column <= (steps - m_row)) && Stops(budget: budget, done: ref done)) { return null; }
                        }
                        (m_row, m_column) = ((m_row + 1), 0);
                    }
                }
                (m_triangle, m_row, m_column) = ((m_triangle + 1), 0, 0);
                if (Stops(budget: budget, done: ref done)) { return ((m_triangle < (fromIndices.Length / 3)) ? null : true); }
            }
            return true;
        }
        // A mesh's joined planes: 0, the floor's; 1, the finer mesh's.
        private (ReadOnlyMemory<Vector3> Positions, ReadOnlyMemory<uint> Indices) Planes(int mesh) =>
            ((mesh == 0) ? (m_floor.Positions, m_floor.Indices) : (m_finer.Positions, m_finer.Indices));
        // Ends the check with its verdict, releasing what it holds.
        private void End(bool admitted) {
            Admitted = admitted;
            m_phase = Phase.Ended;
            Release();
        }
        private void Release() {
            m_grid?.Dispose();
            m_grid = null;
            m_floor.Dispose();
            m_finer.Dispose();
            (m_floor, m_finer) = (default, default);
            if (m_floorNeed) {
                m_floorNeed = false;
                floor.Unneed();
            }
            if (m_finerNeed) {
                m_finerNeed = false;
                finer.Unneed();
            }
        }
    }
    // Whether a step stops after an item: the budget is read once each WitnessesPerCheck items the step has measured, so
    // never before its first.
    private static bool Stops(WorkBudget budget, ref int done) {
        if (++done < WitnessesPerCheck) { return false; }
        done = 0;
        return budget.Spent;
    }
    // The grid steps a triangle's witnesses take along its edges so that no two neighbours lie farther than the tolerance
    // apart: zero for a triangle no edge of which is longer than it.
    private static int StepsOf(Vector3 a, Vector3 b, Vector3 c) {
        var longest = MathF.Max(x: Vector3.Distance(value1: a, value2: b), y: MathF.Max(x: Vector3.Distance(value1: b, value2: c), y: Vector3.Distance(value1: c, value2: a)));

        return ((longest <= Tolerance) ? 0 : (int)MathF.Ceiling(x: (longest / Tolerance)));
    }
    // The witnesses a mesh's triangles take.
    private static long Witnesses(ReadOnlySpan<Vector3> positions, ReadOnlySpan<uint> indices) {
        var total = 0L;

        for (var triangle = 0; (triangle < (indices.Length / 3)); triangle++) {
            var (a, b, c) = SdfMeshTriangle.Corners(indices: indices, positions: positions, triangle: triangle);
            var steps = (long)StepsOf(a: a, b: b, c: c);

            total += (((steps + 1) * (steps + 2)) / 2);
        }
        return total;
    }
    // A held mesh's pieces as one triangle list: a published chunked mesh keeps no joined indices. A one-piece mesh is
    // read where it lies, for as long as its hold stands; a chunked one is joined into native buffers the check frees
    // when it ends, since a pair of tiers runs to tens of megabytes and a bake checks one pair per admitted floor.
    private readonly struct Joined : IDisposable {
        private readonly OwnedBuffer<Vector3>? m_positions;
        private readonly OwnedBuffer<uint>? m_indices;

        public ReadOnlyMemory<Vector3> Positions { get; }
        public ReadOnlyMemory<uint> Indices { get; }

        public Joined(in SdfMesh.Held held) {
            var mesh = held.Mesh;

            if (mesh.PieceCount == 1) {
                Positions = held.Positions;
                Indices = held.Indices;
                return;
            }

            var vertices = 0;
            var corners = 0;

            for (var piece = 0; (piece < mesh.PieceCount); piece++) {
                vertices += mesh.Piece(index: piece).VertexCount;
                corners += mesh.Piece(index: piece).IndexCount;
            }

            m_positions = OwnedBuffer<Vector3>.OfLength(allocator: null, clear: false, length: vertices);
            m_indices = OwnedBuffer<uint>.OfLength(allocator: null, clear: false, length: corners);

            var vertexAt = 0;
            var cornerAt = 0;

            for (var piece = 0; (piece < mesh.PieceCount); piece++) {
                using var part = mesh.Piece(index: piece).Hold();
                var positions = part.Positions.Span;

                positions.CopyTo(destination: m_positions.AsSpan(start: vertexAt));
                foreach (var index in part.Indices.Span) { m_indices[cornerAt++] = (index + (uint)vertexAt); }
                vertexAt += positions.Length;
            }
            Positions = m_positions.Memory;
            Indices = m_indices.Memory;
        }

        public void Dispose() {
            m_positions?.Dispose();
            m_indices?.Dispose();
        }
    }
}
