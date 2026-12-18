using System.Runtime.InteropServices;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;

namespace Puck.SdfVm;

/// <summary>What moved posed rows since the latest posing, which <c>world.cadence status</c> names as
/// <c>pose.&lt;cause&gt;</c> when a dispatch runs.</summary>
[Flags]
public enum SdfPoseCauses {
    /// <summary>Nothing moved.</summary>
    None = 0,
    /// <summary>A posed row's record words changed.</summary>
    Records = 1,
    /// <summary>A transform row a posed row reads changed (its slots, or a view's overlay row replacing one).</summary>
    Slots = 2,
    /// <summary>The values, header or entry of a displacement a posed row reads changed.</summary>
    Displacements = 4,
    /// <summary>A posed row began to be posed, took a new place, or every place moved (a compaction, a new set count or
    /// stride).</summary>
    Layout = 8,
    /// <summary>The flow a bent row's lean is posed under changed (its clock and lanes, or the program words its material
    /// reads).</summary>
    Flow = 16,
    /// <summary>A buffer the kernel reads was replaced: the mesh store's, or the pose kernel's pipeline.</summary>
    Buffers = 32,
}
/// <summary>Which posed rows a move reaches (<see cref="SdfMeshPosedRows.TouchAll"/>).</summary>
public enum SdfPosedRowKind {
    /// <summary>Every posed row.</summary>
    Every = 0,
    /// <summary>The rows that read a transform slot: a skin, or a draw riding its frame slot.</summary>
    Slotted = 1,
    /// <summary>The bent rows, whose lean reads the flow.</summary>
    Bent = 2,
}
/// <summary>
/// The rows the pose kernel poses (<see cref="SdfMeshPosed"/>), each with a lasting place in a pose set, a revision of
/// its own inputs, and the revision each posed-vertices buffer holds of it, so an upload poses into its buffer only the
/// rows whose inputs moved since that buffer last held them.
/// <para>
/// A row's place is a run of a pose set taken from a <see cref="GpuRangeAllocator"/> when it begins to be posed and kept
/// until it stops or its vertex count changes, so a row that comes, goes or changes moves no other row; the places are
/// laid again in row order (<see cref="Fit"/>) only once the runs' span passes twice the posed vertices.
/// </para>
/// <para>
/// Invariant: a buffer holds a row's posed vertices for the inputs it reads now exactly when the buffer's held revision of
/// the row equals the row's revision and the buffer's content is valid as a whole (the owner's
/// <see cref="GpuStandingRing{TInputs}"/>). A row's revision is a fresh value of one counter (<see cref="Serial"/>)
/// whenever any input the kernel reads for it moves (<see cref="Touch"/>, which the owner calls from the one place each
/// input changes), so it never returns to a value a buffer holds; a posing records the revisions it posed
/// (<see cref="PlanJobs"/>), or zero, which no revision takes, for a posing whose inputs may still be in transit.
/// </para>
/// <para>Not thread-safe: the tables' one thread at a time.</para>
/// </summary>
public sealed class SdfMeshPosedRows {
    /// <summary>The places a pose set holds at most: every place stays below <see cref="SdfMeshPosed.BendFlag"/>.</summary>
    public const long MostPlaces = SdfMeshPosed.BendFlag;

    // The span past twice the posed vertices the runs may reach before their places are laid again.
    private const long CompactionSlack = (1L << 16);

    private readonly ulong[][] m_held;

    private readonly List<int> m_live = [];
    private readonly MarkedIndexSet m_owed = new();
    private readonly List<int> m_stale = [];
    private GpuRangeAllocator m_places = new(size: ((ulong)MostPlaces));
    // Each row's live index plus one (zero for a row not posed), its place, the places its run takes (one for a bent row),
    // whether it bends, the slots it reads and its revision; and the rows whose pose table word is owed.
    private int[] m_liveIndex = [];
    private uint[] m_place = [];
    private int[] m_count = [];
    private bool[] m_bent = [];
    private int[] m_firstSlot = [];
    private int[] m_slotCount = [];
    private ulong[] m_revision = [];

    private ulong m_serial;
    private long m_vertices;
    private long m_jobs;
    private long m_stride;
    private SdfPoseCauses m_causes;

    /// <summary>Initializes a new instance of the <see cref="SdfMeshPosedRows"/> class with no row.</summary>
    /// <param name="buffers">The posed-vertices buffers whose held revisions it keeps; at least one.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="buffers"/> is less than one.</exception>
    public SdfMeshPosedRows(int buffers) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: buffers, other: 1);
        m_held = [.. Enumerable.Range(count: buffers, start: 0).Select(selector: static _ => Array.Empty<ulong>())];
    }

    /// <summary>Gets the rows posed.</summary>
    public int Count => m_live.Count;
    /// <summary>Gets the posed rows, in no order.</summary>
    public ReadOnlySpan<int> Rows => CollectionsMarshal.AsSpan(list: m_live);
    /// <summary>Gets the places the posed rows take together.</summary>
    public long Vertices => m_vertices;

    /// <summary>Returns a posed row's place, its places and whether it is bent, as the pose audit reads them.</summary>
    /// <param name="row">A posed row.</param>
    /// <returns>The place, the count and the bend.</returns>
    public (uint Place, int Count, bool Bent) LayoutOf(int row) => (m_place[row], m_count[row], m_bent[row]);

    /// <summary>Gets the rows the latest <see cref="PlanJobs"/> posed, as the pose audit reads them.</summary>
    public ReadOnlySpan<int> LatestPosed => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: m_stale);
    /// <summary>Gets the most jobs one posing of every row takes: a group of <see cref="SdfMeshPosed.GroupSize"/> vertices
    /// of a posed row, or a bent row's lean, each.</summary>
    public long JobCapacity => m_jobs;
    /// <summary>Gets the places one pose set holds (<see cref="Fit"/>): at least the runs' span.</summary>
    public uint Stride => ((uint)m_stride);
    /// <summary>Gets the latest revision given to any row.</summary>
    public ulong Serial => m_serial;
    /// <summary>Gets the rows whose pose table word changed since <see cref="ClearOwed"/>.</summary>
    public ReadOnlySpan<int> OwedWords => m_owed.Members;
    /// <summary>Gets the rows the latest <see cref="PlanJobs"/> posed.</summary>
    public int LatestRows { get; private set; }
    /// <summary>Gets the jobs the latest <see cref="PlanJobs"/> wrote.</summary>
    public int LatestJobs { get; private set; }
    /// <summary>Gets whether the latest <see cref="PlanJobs"/> posed every row.</summary>
    public bool LatestWhole { get; private set; }

    /// <summary>Returns whether a row is posed.</summary>
    /// <param name="row">The staged row.</param>
    /// <returns>Whether it is posed.</returns>
    public bool IsPosed(int row) => ((((uint)row) < ((uint)m_liveIndex.Length)) && (m_liveIndex[row] != 0));
    /// <summary>Returns a posed row's pose table word: its place, with <see cref="SdfMeshPosed.BendFlag"/> for a bent
    /// row's lean, or <see cref="SdfMeshPosed.Unposed"/> for a row not posed.</summary>
    /// <param name="row">The staged row.</param>
    /// <returns>The word.</returns>
    public uint WordOf(int row) => (!IsPosed(row: row) ? SdfMeshPosed.Unposed : m_place[row] | (m_bent[row] ? SdfMeshPosed.BendFlag : 0u));
    /// <summary>Returns the transform slots a posed row reads: a zero count names none.</summary>
    /// <param name="row">The staged row.</param>
    /// <returns>The first slot and the count.</returns>
    public (int First, int Count) SlotsOf(int row) => (m_firstSlot[row], m_slotCount[row]);
    /// <summary>Returns whether a posed row is a bent row, whose one place holds its lean.</summary>
    /// <param name="row">The staged row.</param>
    /// <returns>Whether it bends.</returns>
    public bool IsBent(int row) => m_bent[row];
    /// <summary>Returns the places a posed row takes: its vertices, or one for a bent row.</summary>
    /// <param name="row">The staged row.</param>
    /// <returns>The places.</returns>
    public int PlacesOf(int row) => m_count[row];
    /// <summary>Poses a row: one that begins to be posed, or whose vertex count or bending changed, takes a new place and
    /// a new revision; one that stands keeps both, and takes the slots it reads now.</summary>
    /// <param name="row">The staged row.</param>
    /// <param name="vertices">Its mesh's vertices, ignored for a bent row.</param>
    /// <param name="bent">Whether the row bends, posing one lean in place of its vertices.</param>
    /// <param name="firstSlot">The first transform slot the kernel reads for it.</param>
    /// <param name="slotCount">The slots it reads; zero for none.</param>
    /// <returns>Whether the row took a new place (and so a new revision).</returns>
    public bool Place(int row, int vertices, bool bent, int firstSlot, int slotCount) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: row);
        var count = (bent ? 1 : Math.Max(val1: 1, val2: vertices));

        Reserve(row: row);
        m_firstSlot[row] = firstSlot;
        m_slotCount[row] = slotCount;
        if (m_liveIndex[row] != 0) {
            if ((m_count[row] == count) && (m_bent[row] == bent)) { return false; }
            Vacate(row: row);
        } else {
            m_live.Add(item: row);
            m_liveIndex[row] = m_live.Count;
        }
        m_place[row] = ((uint)m_places.Allocate(count: ((ulong)count)));
        m_count[row] = count;
        m_bent[row] = bent;
        m_vertices += count;
        m_jobs += JobsOf(bent: bent, count: count);
        Owe(row: row);
        Touch(cause: SdfPoseCauses.Layout, row: row);
        return true;
    }
    /// <summary>Stops posing a row, freeing its place; a row not posed is left alone.</summary>
    /// <param name="row">The staged row.</param>
    /// <returns>Whether the row was posed.</returns>
    public bool Remove(int row) {
        if (!IsPosed(row: row)) { return false; }
        Vacate(row: row);

        var index = (m_liveIndex[row] - 1);
        var last = m_live[^1];

        m_live[index] = last;
        m_liveIndex[last] = (index + 1);
        m_live.RemoveAt(index: (m_live.Count - 1));
        m_liveIndex[row] = 0;
        Owe(row: row);
        return true;
    }
    /// <summary>Gives a posed row a new revision, because an input the kernel reads for it moved.</summary>
    /// <param name="row">The staged row; one not posed is left alone.</param>
    /// <param name="cause">What moved.</param>
    public void Touch(int row, SdfPoseCauses cause) {
        if (!IsPosed(row: row)) { return; }
        m_revision[row] = ++m_serial;
        m_causes |= cause;
    }
    /// <summary>Gives a new revision to every posed row of a kind: every row, the rows that read a transform slot, or the
    /// bent rows.</summary>
    /// <param name="cause">What moved.</param>
    /// <param name="rows">The rows the move reaches.</param>
    public void TouchAll(SdfPoseCauses cause, SdfPosedRowKind rows = SdfPosedRowKind.Every) {
        foreach (var row in m_live) {
            var reached = rows switch {
                SdfPosedRowKind.Slotted => (m_slotCount[row] > 0),
                SdfPosedRowKind.Bent => m_bent[row],
                _ => true,
            };

            if (reached) { Touch(cause: cause, row: row); }
        }
    }
    /// <summary>Returns what moved rows since the previous call, and forgets it.</summary>
    /// <returns>The causes.</returns>
    public SdfPoseCauses TakeCauses() {
        var causes = m_causes;

        m_causes = SdfPoseCauses.None;
        return causes;
    }
    /// <summary>Notes that an upload posed no row, so <see cref="LatestRows"/> and <see cref="LatestJobs"/> read zero until
    /// the next <see cref="PlanJobs"/>.</summary>
    public void Stood() {
        LatestRows = 0;
        LatestJobs = 0;
        LatestWhole = false;
    }
    /// <summary>Forgets which pose table words are owed, once the owner wrote them.</summary>
    public void ClearOwed() => m_owed.Clear();
    /// <summary>Lays every place again in row order once the runs' span passes twice the posed vertices (giving every row a
    /// new revision and owing its word), and grows the stride to hold the span by an eighth.</summary>
    /// <returns>Whether the stride changed.</returns>
    public bool Fit() {
        var end = ((long)m_places.LiveEnd);
        var compacted = (end > ((2L * m_vertices) + CompactionSlack));

        if (compacted) {
            m_places = new GpuRangeAllocator(size: ((ulong)MostPlaces));
            m_live.Sort();
            for (var index = 0; (index < m_live.Count); index++) {
                var row = m_live[index];

                m_liveIndex[row] = (index + 1);
                m_place[row] = ((uint)m_places.Allocate(count: ((ulong)m_count[row])));
                Owe(row: row);
            }
            TouchAll(cause: SdfPoseCauses.Layout);
            end = ((long)m_places.LiveEnd);
        }

        var stride = (compacted
            ? GpuCapacity.Headroom(required: end, ceiling: MostPlaces, divisor: 8)
            : GpuCapacity.Grown(current: m_stride, required: end, ceiling: MostPlaces, divisor: 8));

        if (stride == m_stride) { return false; }
        m_stride = stride;
        return true;
    }
    /// <summary>Writes the jobs that bring one buffer current, and records that the buffer holds them: every posed row's
    /// when <paramref name="whole"/>, else each row whose revision the buffer does not hold. A job is
    /// <see cref="SdfMeshPosed.JobWords"/> words: the row, its first vertex the job poses, how many, and that vertex's place
    /// (a job of consecutive bent rows at consecutive places holds <see cref="SdfMeshPosed.BendJob"/> for its first vertex).
    /// The jobs come in row order.</summary>
    /// <param name="buffer">The buffer the jobs pose into.</param>
    /// <param name="whole">Whether the buffer holds nothing to keep (new, replaced, or posed from other buffers' inputs).</param>
    /// <param name="tentative">Whether the inputs may still be in transit, so the buffer is recorded as holding none of
    /// the rows posed and poses them again.</param>
    /// <param name="jobs">Receives the jobs: at least <see cref="JobCapacity"/> times <see cref="SdfMeshPosed.JobWords"/>
    /// words.</param>
    /// <returns>The jobs written.</returns>
    public int PlanJobs(int buffer, bool whole, bool tentative, Span<uint> jobs) {
        ArrayCapacity.EnsureLength(array: ref m_held[buffer], required: m_liveIndex.Length);

        var held = m_held[buffer];

        m_stale.Clear();
        foreach (var row in m_live) {
            if (!whole && (held[row] == m_revision[row])) { continue; }
            m_stale.Add(item: row);
            held[row] = (tentative ? 0UL : m_revision[row]);
        }
        m_stale.Sort();

        var job = 0;
        var bentJob = -1;
        var lastBent = -2;
        var lastPlace = 0u;

        foreach (var row in m_stale) {
            var place = m_place[row];

            if (m_bent[row]) {
                if ((row == (lastBent + 1)) && (place == (lastPlace + 1u)) && (bentJob >= 0) && (jobs[(bentJob + 2)] < SdfMeshPosed.GroupSize)) {
                    jobs[(bentJob + 2)]++;
                } else {
                    bentJob = job;
                    jobs[job] = ((uint)row);
                    jobs[(job + 1)] = SdfMeshPosed.BendJob;
                    jobs[(job + 2)] = 1u;
                    jobs[(job + 3)] = place;
                    job += SdfMeshPosed.JobWords;
                }
                lastBent = row;
                lastPlace = place;
                continue;
            }
            lastBent = -2;

            var count = ((uint)m_count[row]);

            for (var vertex = 0u; (vertex < count); vertex += SdfMeshPosed.GroupSize) {
                jobs[job] = ((uint)row);
                jobs[(job + 1)] = vertex;
                jobs[(job + 2)] = Math.Min(val1: SdfMeshPosed.GroupSize, val2: (count - vertex));
                jobs[(job + 3)] = (place + vertex);
                job += SdfMeshPosed.JobWords;
            }
        }
        LatestRows = m_stale.Count;
        LatestJobs = (job / SdfMeshPosed.JobWords);
        LatestWhole = whole;
        return LatestJobs;
    }

    private static long JobsOf(int count, bool bent) => (bent ? 1L : ((count + (SdfMeshPosed.GroupSize - 1L)) / SdfMeshPosed.GroupSize));
    private void Vacate(int row) {
        _ = m_places.Free(start: m_place[row]);
        m_vertices -= m_count[row];
        m_jobs -= JobsOf(count: m_count[row], bent: m_bent[row]);
    }
    private void Owe(int row) => _ = m_owed.Add(index: row);
    private void Reserve(int row) {
        if (row < m_liveIndex.Length) { return; }
        var length = Math.Max(val1: (row + 1), val2: (2 * m_liveIndex.Length));

        Array.Resize(array: ref m_liveIndex, newSize: length);
        Array.Resize(array: ref m_place, newSize: length);
        Array.Resize(array: ref m_count, newSize: length);
        Array.Resize(array: ref m_bent, newSize: length);
        Array.Resize(array: ref m_firstSlot, newSize: length);
        Array.Resize(array: ref m_slotCount, newSize: length);
        Array.Resize(array: ref m_revision, newSize: length);
    }
}
