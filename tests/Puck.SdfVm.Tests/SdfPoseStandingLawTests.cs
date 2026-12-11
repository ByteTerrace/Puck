using Puck.SignedDistance.Illumination;
using Xunit;

namespace Puck.SdfVm.Tests;

// A posed row's vertices stand in a buffer while every input the pose kernel reads for it stands as it was when that
// buffer last posed it; an upload poses only the rows that moved, into the buffer its ring slot reads.
public sealed class SdfPoseStandingLawTests {
    // Two buffers, as the frame ring holds while anything moves.
    private const int Buffers = 2;

    // Three displaced rows of 130 vertices (three jobs each) and one skinned row of 64 (one job).
    private static SdfMeshPosedRows Laid() {
        var rows = new SdfMeshPosedRows(buffers: Buffers);

        _ = rows.Place(bent: false, firstSlot: 0, row: 3, slotCount: 0, vertices: 130);
        _ = rows.Place(bent: false, firstSlot: 0, row: 7, slotCount: 0, vertices: 130);
        _ = rows.Place(bent: false, firstSlot: 0, row: 9, slotCount: 0, vertices: 130);
        _ = rows.Place(bent: false, firstSlot: 20, row: 12, slotCount: 4, vertices: 64);
        _ = rows.Fit();
        return rows;
    }
    private static uint[] JobsOf(SdfMeshPosedRows rows) => new uint[SdfMeshPosed.JobWords * rows.JobCapacity];
    // The rows the jobs pose, each once.
    private static int[] RowsOf(uint[] jobs, int count) => [.. Enumerable.Range(start: 0, count: count).Select(selector: job => (int)jobs[job * SdfMeshPosed.JobWords]).Distinct()];

    // A posed vertex's normal is one 16-bit signed octahedral word, the code the mesh's own vertex normals carry
    // (SdfMeshVertexGrid.NormalCode), so the pose kernel's word and a mesh's agree and the error below is the same one a
    // normal already met once.
    [Fact]
    public void APosedNormalSurvivesItsCodeWithinSeventyMicroradians() {
        const int Points = 40000;
        var worst = 0d;

        for (var index = 0; (index < Points); index++) {
            // A Fibonacci lattice covers the sphere evenly; the poles, the axes and the octahedron's fold are added below.
            var z = (1d - ((2d * (index + 0.5d)) / Points));
            var radius = Math.Sqrt(d: (1d - (z * z)));
            var angle = (index * 2.399963229728653d);

            worst = Math.Max(val1: worst, val2: ErrorOf(direction: new Double3(X: (radius * Math.Cos(d: angle)), Y: (radius * Math.Sin(a: angle)), Z: z)));
        }
        foreach (var axis in new[] { new Double3(1, 0, 0), new Double3(-1, 0, 0), new Double3(0, 1, 0), new Double3(0, -1, 0), new Double3(0, 0, 1), new Double3(0, 0, -1) }) {
            worst = Math.Max(val1: worst, val2: ErrorOf(direction: axis));
        }

        Assert.True(condition: (worst < 7e-5), userMessage: $"worst angular error {worst:E3} rad");

        static double ErrorOf(Double3 direction) {
            var back = SdfOctahedral.UnpackSigned(bits: 16, word: SdfOctahedral.PackSigned(bits: 16, direction: direction));

            return Math.Acos(d: Math.Clamp(value: Double3.Dot(a: direction, b: back), min: -1d, max: 1d));
        }
    }

    // A direction has one word, so a normal coded, decoded and coded again (a published mesh conformed to its codes, then
    // stored) keeps its word: the square's edges, where the lower hemisphere's seams fold, name each direction once, and a
    // direction below the horizon whose x or y is a zero of either sign, or noise about zero, codes alike.
    [Fact]
    public void EveryDirectionHasOneWordAndAWordsDirectionPacksBackToIt() {
        const int Bits = 16;
        const int Largest = 32767;

        for (var along = -Largest; (along <= Largest); along++) {
            foreach (var (x, y) in new (int X, int Y)[] { (along, Largest), (along, -Largest), (Largest, along), (-Largest, along) }) {
                var word = SdfOctahedral.PackSigned(bits: Bits, direction: SdfOctahedral.UnpackSigned(bits: Bits, word: (((uint)x & 0xFFFFu) | (((uint)y & 0xFFFFu) << Bits))));

                Assert.Equal(expected: word, actual: SdfOctahedral.PackSigned(bits: Bits, direction: SdfOctahedral.UnpackSigned(bits: Bits, word: word)));
            }
        }

        var down = SdfOctahedral.PackSigned(bits: Bits, direction: new Double3(X: 0d, Y: 0d, Z: -1d));

        Assert.Equal(expected: down, actual: SdfOctahedral.PackSigned(bits: Bits, direction: new Double3(X: -0d, Y: -0d, Z: -1d)));
        Assert.Equal(expected: down, actual: SdfOctahedral.PackSigned(bits: Bits, direction: new Double3(X: -1e-12, Y: 1e-12, Z: -1d)));
        Assert.Equal(
            expected: SdfOctahedral.PackSigned(bits: Bits, direction: new Double3(X: 1e-12, Y: 0.6d, Z: -0.8d).Normalize()),
            actual: SdfOctahedral.PackSigned(bits: Bits, direction: new Double3(X: -1e-12, Y: 0.6d, Z: -0.8d).Normalize())
        );
    }

    // A buffer brought current poses nothing while no row's inputs move, however many uploads pass.
    [Fact]
    public void NothingMovedPosesNothing() {
        var rows = Laid();
        var jobs = JobsOf(rows: rows);

        Assert.Equal(expected: 10, actual: rows.PlanJobs(buffer: 0, jobs: jobs, tentative: false, whole: true));
        Assert.Equal(expected: 10, actual: rows.PlanJobs(buffer: 1, jobs: jobs, tentative: false, whole: true));
        for (var upload = 0; (upload < 6); upload++) {
            Assert.Equal(expected: 0, actual: rows.PlanJobs(buffer: (upload % Buffers), jobs: jobs, tentative: false, whole: false));
            Assert.Equal(expected: 0, actual: rows.LatestRows);
        }
    }

    // One row whose displacement moved poses its own jobs, at its own places, and no other row's.
    [Fact]
    public void OneMovedRowPosesItsJobsAlone() {
        var rows = Laid();
        var jobs = JobsOf(rows: rows);

        _ = rows.PlanJobs(buffer: 0, jobs: jobs, tentative: false, whole: true);
        rows.Touch(cause: SdfPoseCauses.Displacements, row: 7);

        var count = rows.PlanJobs(buffer: 0, jobs: jobs, tentative: false, whole: false);
        var first = rows.WordOf(row: 7);

        Assert.Equal(expected: 3, actual: count);
        Assert.Equal(expected: [7], actual: RowsOf(jobs: jobs, count: count));
        Assert.Equal(expected: [first, (first + 64u), (first + 128u)], actual: [jobs[3], jobs[7], jobs[11]]);
        Assert.Equal(expected: [64u, 64u, 2u], actual: [jobs[2], jobs[6], jobs[10]]);
        Assert.Equal(expected: SdfPoseCauses.Layout | SdfPoseCauses.Displacements, actual: rows.TakeCauses());
    }

    // A row that moved in frame N (buffer 0) and stood in N+1 is posed into buffer 1 at N+1, from that slot's inputs, which
    // equal N's; from N+2 both buffers hold it and neither poses it again.
    [Fact]
    public void ARowThatMovedThenStoodIsPosedOnceIntoEachBuffer() {
        var rows = Laid();
        var jobs = JobsOf(rows: rows);

        _ = rows.PlanJobs(buffer: 0, jobs: jobs, tentative: false, whole: true);
        _ = rows.PlanJobs(buffer: 1, jobs: jobs, tentative: false, whole: true);
        rows.Touch(cause: SdfPoseCauses.Slots, row: 12);

        Assert.Equal(expected: 1, actual: rows.PlanJobs(buffer: 0, jobs: jobs, tentative: false, whole: false));
        Assert.Equal(expected: [12], actual: RowsOf(jobs: jobs, count: 1));
        Assert.Equal(expected: 1, actual: rows.PlanJobs(buffer: 1, jobs: jobs, tentative: false, whole: false));
        Assert.Equal(expected: [12], actual: RowsOf(jobs: jobs, count: 1));
        Assert.Equal(expected: 0, actual: rows.PlanJobs(buffer: 0, jobs: jobs, tentative: false, whole: false));
        Assert.Equal(expected: 0, actual: rows.PlanJobs(buffer: 1, jobs: jobs, tentative: false, whole: false));
    }

    // A row posed while its words may be in transit is held by no buffer, so it poses again until a posing that is not
    // tentative records it.
    [Fact]
    public void ARowPosedInTransitPosesAgainOnceTheTransitEnds() {
        var rows = Laid();
        var jobs = JobsOf(rows: rows);

        _ = rows.PlanJobs(buffer: 0, jobs: jobs, tentative: false, whole: true);
        rows.Touch(cause: SdfPoseCauses.Records, row: 3);

        Assert.Equal(expected: 3, actual: rows.PlanJobs(buffer: 0, jobs: jobs, tentative: true, whole: false));
        Assert.Equal(expected: 3, actual: rows.PlanJobs(buffer: 0, jobs: jobs, tentative: true, whole: false));
        Assert.Equal(expected: 3, actual: rows.PlanJobs(buffer: 0, jobs: jobs, tentative: false, whole: false));
        Assert.Equal(expected: 0, actual: rows.PlanJobs(buffer: 0, jobs: jobs, tentative: false, whole: false));
    }

    // A row that comes, goes or changes its vertex count moves no other row's place, so only it poses.
    [Fact]
    public void ARowThatComesOrGoesMovesNoOtherRow() {
        var rows = Laid();
        var jobs = JobsOf(rows: rows);
        var places = new[] { rows.WordOf(row: 3), rows.WordOf(row: 9), rows.WordOf(row: 12) };

        _ = rows.PlanJobs(buffer: 0, jobs: jobs, tentative: false, whole: true);
        Assert.True(condition: rows.Remove(row: 7));
        Assert.True(condition: rows.Place(bent: false, firstSlot: 0, row: 5, slotCount: 0, vertices: 100));
        Assert.True(condition: rows.Place(bent: false, firstSlot: 0, row: 9, slotCount: 0, vertices: 140));
        Assert.False(condition: rows.Place(bent: false, firstSlot: 20, row: 12, slotCount: 4, vertices: 64));
        _ = rows.Fit();
        jobs = JobsOf(rows: rows);

        var count = rows.PlanJobs(buffer: 0, jobs: jobs, tentative: false, whole: false);

        Assert.Equal(expected: SdfMeshPosed.Unposed, actual: rows.WordOf(row: 7));
        Assert.Equal(expected: places[0], actual: rows.WordOf(row: 3));
        Assert.Equal(expected: places[2], actual: rows.WordOf(row: 12));
        Assert.Equal(expected: [5, 9], actual: RowsOf(jobs: jobs, count: count));
        Assert.Contains(expected: 7, collection: rows.OwedWords.ToArray());
        Assert.Contains(expected: 5, collection: rows.OwedWords.ToArray());
    }

    // Consecutive bent rows at consecutive places share one job, a lane a lean.
    [Fact]
    public void ConsecutiveBentRowsShareAJob() {
        var rows = new SdfMeshPosedRows(buffers: 1);

        for (var row = 40; (row < 44); row++) { _ = rows.Place(bent: true, firstSlot: 0, row: row, slotCount: 0, vertices: 500); }
        _ = rows.Fit();

        var jobs = JobsOf(rows: rows);

        Assert.Equal(expected: 1, actual: rows.PlanJobs(buffer: 0, jobs: jobs, tentative: false, whole: true));
        Assert.Equal(expected: [40u, SdfMeshPosed.BendJob, 4u, (rows.WordOf(row: 40) & ~SdfMeshPosed.BendFlag)], actual: jobs[..4]);
        Assert.Equal(expected: 4L, actual: rows.Vertices);
    }

    // Once the runs' span passes twice the posed vertices, every place is laid again in row order and every row poses.
    [Fact]
    public void AFragmentedLayoutIsLaidAgainInRowOrder() {
        var rows = new SdfMeshPosedRows(buffers: 1);

        for (var row = 0; (row < 8); row++) { _ = rows.Place(bent: false, firstSlot: 0, row: row, slotCount: 0, vertices: 40000); }
        for (var row = 0; (row < 7); row++) { _ = rows.Remove(row: row); }
        rows.ClearOwed();
        _ = rows.TakeCauses();
        Assert.True(condition: rows.Fit());

        Assert.Equal(expected: 0u, actual: rows.WordOf(row: 7));
        Assert.Equal(expected: [7], actual: rows.OwedWords.ToArray());
        Assert.Equal(expected: SdfPoseCauses.Layout, actual: rows.TakeCauses());
        Assert.True(condition: (rows.Stride >= 40000u) && (rows.Stride < 50000u));
    }
}
