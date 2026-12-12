using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Puck.Hosting.Jobs;

namespace Puck.SdfVm;

// What the raster passes selected of the staged draws, read back from their GPU selection (SdfMeshOcclusion): every
// SelectionMarkFrames stages of a pass its kernel marks each draw a phase emitted a command for with the level it draws,
// and the marks land here once the node proves the slot complete. They give the triangles each pass draws by level and
// by the tier its mesh was baked at, and the placed mesh bytes no pass selected within a window. A mark names a row of
// the list it was staged under: one whose list's rows have changed since (MeshRowEpoch) names nothing and is counted
// stale, never read as unselected.
public sealed partial class SdfWorldTables {
    /// <summary>The stages of a raster pass between two that mark the draws they select: one in this many.</summary>
    public const int SelectionMarkFrames = 8;
    /// <summary>The uploads a mesh stays selected for after a pass last marked a draw naming it: a pass held at a lower
    /// rate marks less often, and a mesh a slow cascade still draws is not counted unselected between its marks.</summary>
    public const int SelectionWindowUploads = (16 * SelectionMarkFrames);

    // One more each time a staging changes which mesh or occupant a row holds, or how many rows the list has.
    private long m_meshRowEpoch;
    // The upload at which a pass last marked each row selected; zero for none since the row last changed occupant.
    private ulong[] m_rowSelectedAt = [];
    private long m_marksRead;
    private long m_marksStale;
    private ulong m_unselectedCountedAt;
    private long m_unselectedBytes;
    private int m_unselectedMeshes;
    private long m_selectedBytes;
    private long m_unselectedHostBytes;
    private readonly Dictionary<MemoryAccount.Owner, bool> m_selectionOwners = new(ReferenceEqualityComparer.Instance);
    // Material variants share the geometry source's placement. A use through any of its variants selects that storage.
    private readonly Dictionary<SdfMesh, bool> m_selectedPlacements = new(comparer: ReferenceEqualityComparer.Instance);
    // The upload a report last asked for the sums at, which keeps them counted for a window after it, and whether one
    // ever asked.
    private ulong m_selectionAskedAt;
    private bool m_selectionAsked;
    // Each raster selection's latest read marks, by the occlusion that read them.
    private readonly ConcurrentDictionary<object, SelectionSummary> m_selections = new(comparer: ReferenceEqualityComparer.Instance);

    // An observation is filled before publication. Only the reporting thread adds them into its own totals.
    private sealed class SelectionSummary(string part) {
        public readonly string Part = part;
        public readonly long[] Levels = new long[MarkedLevels];
        public readonly long[] Tiers = new long[SdfMeshTier.Last + 2];
        public readonly long[] TierDraws = new long[SdfMeshTier.Last + 2];
        public long Draws, Pixels, SubpixelHits, UnseenDraws, UnseenTriangles;
        public bool Surveyed;
    }

    // The levels a mark names apart: its value less one, the field's largest value naming every level past it.
    private const int MarkedLevels = ((1 << SdfKernelInterfaces.MeshMarkBits) - 1);
    private const uint MarkMask = ((1u << SdfKernelInterfaces.MeshMarkBits) - 1u);
    private const int DrawsPerMarkWord = (32 / SdfKernelInterfaces.MeshMarkBits);

    /// <summary>Gets whether the raster passes mark what they select (<see cref="SelectionMarkFrames"/>): only while a
    /// reading asked for the selection (<see cref="DescribeSelection"/>) within <see cref="SelectionWindowUploads"/>
    /// uploads, so a frame nobody reads the selection for marks nothing, reads no marks back and walks none on the frame
    /// thread. Safe to read from any thread.</summary>
    internal bool MarksSelections => (Volatile.Read(location: ref m_selectionAsked) &&
        ((m_uploads - Volatile.Read(location: ref m_selectionAskedAt)) <= SelectionWindowUploads));
    /// <summary>Gets the epoch of the staged list's rows: it moves whenever a staging changes the mesh or occupant a row
    /// holds or how many rows the list has, never for a moved matrix. Read on the frame thread.</summary>
    public long MeshRowEpoch => m_meshRowEpoch;

    // A row's mesh or occupant changed: marks staged before name another surface there.
    private void RowChanged(int row) {
        m_meshRowEpoch++;
        if (row < m_rowSelectedAt.Length) { m_rowSelectedAt[row] = 0UL; }
    }

    /// <summary>Reads one raster pass's selection marks on the frame thread once its submission completed.
    /// Marks staged under another row epoch are counted stale and read nothing.</summary>
    /// <param name="source">The selection that read the marks, which <see cref="ForgetSelectionMarks"/> forgets.</param>
    /// <param name="epoch">The row epoch the marks were staged under (<see cref="MeshRowEpoch"/>).</param>
    /// <param name="draws">The draws the pass selected among.</param>
    /// <param name="marks">A cascade packs levels plus one, the lowest draw in the lowest bits. A view has three
    /// words per draw, the triangles submitted, the pixels won, and those won by subpixel triangles.</param>
    /// <param name="levelTriangles">The triangles a view's compaction counted it drew at each level, a cluster's at its
    /// own (<see cref="SdfKernelInterfaces.MeshLevelTriangleBase"/>), which the triangles by level are read from; empty
    /// for a cascade, whose marks name each draw's level.</param>
    /// <param name="surveyed">Whether the marked frame surveyed the opaque target after its last raster.</param>
    internal void ObserveSelectionMarks(SdfMeshOcclusion source, long epoch, uint draws, ReadOnlySpan<uint> marks, ReadOnlySpan<uint> levelTriangles, bool surveyed) {
        if (m_disposed) { return; }
        if ((epoch != m_meshRowEpoch) || (draws != ((uint)m_stagedCount))) {
            m_marksStale++;
            return;
        }
        m_marksRead++;
        if (m_rowSelectedAt.Length < m_stagedDraws.Length) { Array.Resize(array: ref m_rowSelectedAt, newSize: m_stagedDraws.Length); }

        // The triangle sums are the report's alone: kept only while a reading asked within the window, as the byte sums
        // are (CountUnselected). The selection stamps always are, so the window is whole when a reading asks.
        var summarized = ((m_uploads - Volatile.Read(location: ref m_selectionAskedAt)) <= SelectionWindowUploads);
        var summary = summarized ? new SelectionSummary(source.Part) { Surveyed = surveyed } : null;
        var stamp = (m_uploads + 1UL);

        for (var draw = 0; draw < draws; draw++) {
            var mark = levelTriangles.IsEmpty
                ? (marks[draw / DrawsPerMarkWord] >> ((draw % DrawsPerMarkWord) * SdfKernelInterfaces.MeshMarkBits)) & MarkMask
                : marks[3 * draw];
            if (mark == 0u) { continue; }
            m_rowSelectedAt[draw] = stamp;
            if (summary is null) { continue; }
            var staged = StagedDraw(row: draw);
            if (staged.Mesh is not { } mesh) { continue; }
            var tier = Math.Clamp(staged.Tier + 1, 0, summary.Tiers.Length - 1);
            summary.Draws++;
            summary.TierDraws[tier]++;
            if (levelTriangles.IsEmpty) {
                var level = (int)mark - 1;
                var triangles = mesh.LevelOf(level: level).TriangleCount;
                summary.Levels[level] += triangles;
                summary.Tiers[tier] += triangles;
                continue;
            }
            summary.Tiers[tier] += mark;
            if (summary.Surveyed) {
                var hits = marks[3 * draw + 1];
                summary.Pixels += hits;
                summary.SubpixelHits += marks[3 * draw + 2];
                if (hits == 0u) {
                    summary.UnseenDraws++;
                    summary.UnseenTriangles += mark;
                }
            }
        }
        if (summary is not null) {
            for (var level = 0; level < Math.Min(summary.Levels.Length, levelTriangles.Length); level++) { summary.Levels[level] = levelTriangles[level]; }
            m_selections[source] = summary;
        }
        CountUnselected();
    }
    /// <summary>Forgets a raster selection's marks, for one that is disposed or now selects another residency's
    /// draws.</summary>
    /// <param name="source">The selection.</param>
    internal void ForgetSelectionMarks(SdfMeshOcclusion source) => m_selections.TryRemove(key: source, value: out _);

    // Sums the meshes this residency's draws name that no row naming them was marked selected within the window, once a
    // mark round while a reading asked for it within the window (DescribeSelection). Only the report reads the sums, so
    // a frame nobody reads them in walks no mesh.
    private void CountUnselected() {
        if (((m_uploads - m_unselectedCountedAt) < SelectionMarkFrames) || ((m_uploads - Volatile.Read(location: ref m_selectionAskedAt)) > SelectionWindowUploads)) { return; }
        m_unselectedCountedAt = m_uploads;

        var since = ((m_uploads > SelectionWindowUploads) ? (m_uploads - SelectionWindowUploads) : 0UL);
        if (m_meshClaims is not { } claims) { return; }
        SdfResidencyWork.ProcessWork.Add(kind: SdfResidencyWork.MarkMeshes, amount: claims.Count);
        foreach (var mesh in claims.Meshes) {
            var used = false;

            for (var entry = m_entriesByMesh.First(key: mesh); ((entry >= 0) && !used); entry = m_entriesByMesh.Next(row: entry)) {
                for (var row = m_rowsByEntry.First(key: entry); ((row >= 0) && !used); row = m_rowsByEntry.Next(row: row)) {
                    used = ((row < m_rowSelectedAt.Length) && (m_rowSelectedAt[row] > since));
                }
            }
            Mark(mesh, used);
            if (mesh.GeometrySource is { } source) {
                Mark(source, used);
            }
        }
        var (selected, unselected, meshes) = m_meshStore.SelectionBytes(m_selectedPlacements);
        foreach (var (mesh, used) in m_selectedPlacements) { mesh.MarkHostStorage(m_selectionOwners, used); }
        var hostBytes = 0L;
        foreach (var (owner, used) in m_selectionOwners) { if (!used) { hostBytes += owner.Bytes; } }
        m_selectionOwners.Clear();
        Volatile.Write(ref m_unselectedHostBytes, hostBytes);
        m_selectedPlacements.Clear();
        Volatile.Write(location: ref m_unselectedBytes, value: unselected);
        Volatile.Write(location: ref m_unselectedMeshes, value: meshes);
        Volatile.Write(location: ref m_selectedBytes, value: selected);

        void Mark(SdfMesh mesh, bool used) =>
            System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(m_selectedPlacements, mesh, out _) |= used;
    }

    /// <summary>Describes what the raster passes selected, from their latest marks: per pass part, the triangles drawn at
    /// each level and at each tier the meshes were baked at (<c>none</c> for a mesh no bake tiered), the mesh bytes
    /// placed in the region that some pass selected and those none selected within
    /// <see cref="SelectionWindowUploads"/> uploads, and the mark rounds read and those stale. The passes mark, and the
    /// sums are counted, only for a window of uploads after a reading asks (<see cref="MarksSelections"/>), so the first
    /// reading after a quiet spell shows the sums as last counted, a reading a mark round later shows them current, and
    /// the unselected bytes cover a whole window once a window of readings has passed. Safe to read from any thread.</summary>
    /// <returns>One line of <c>key=value</c> pairs.</returns>
    public string DescribeSelection() {
        var line = new StringBuilder();

        Volatile.Write(location: ref m_selectionAskedAt, value: m_uploads);
        Volatile.Write(location: ref m_selectionAsked, value: true);
        var parts = new SortedDictionary<string, SelectionSummary>(comparer: StringComparer.Ordinal);

        foreach (var summary in m_selections.Values) {
            if (!parts.TryGetValue(key: summary.Part, value: out var sum)) { parts[summary.Part] = sum = new SelectionSummary(summary.Part); }
            for (var level = 0; (level < MarkedLevels); level++) { sum.Levels[level] += summary.Levels[level]; }
            for (var tier = 0; tier < summary.Tiers.Length; tier++) {
                sum.Tiers[tier] += summary.Tiers[tier];
                sum.TierDraws[tier] += summary.TierDraws[tier];
            }
            sum.Draws += summary.Draws;
            sum.Surveyed |= summary.Surveyed;
            sum.Pixels += summary.Pixels;
            sum.SubpixelHits += summary.SubpixelHits;
            sum.UnseenDraws += summary.UnseenDraws;
            sum.UnseenTriangles += summary.UnseenTriangles;
        }
        _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $"selection-marks={Volatile.Read(location: ref m_marksRead)} marks-stale={Volatile.Read(location: ref m_marksStale)} selected-bytes={Volatile.Read(location: ref m_selectedBytes)}B unselected-bytes={Volatile.Read(location: ref m_unselectedBytes)}B unselected-meshes={Volatile.Read(location: ref m_unselectedMeshes)}");
        _ = line.Append(CultureInfo.InvariantCulture, $" unselected-native-host-bytes={Volatile.Read(ref m_unselectedHostBytes)}B");
        foreach (var (part, sum) in parts) {
            var levels = sum.Levels;
            _ = line.Append(CultureInfo.InvariantCulture, $" drawn.{part}.draws={sum.Draws} drawn.{part}.triangles={levels.Sum()}tri drawn.{part}.level0={levels[0]}tri");
            if (sum.Surveyed) {
                _ = line.Append(CultureInfo.InvariantCulture, $" drawn.{part}.pixels={sum.Pixels} drawn.{part}.subpixel-hits={sum.SubpixelHits} drawn.{part}.unseen-draws={sum.UnseenDraws} drawn.{part}.unseen-triangles={sum.UnseenTriangles}tri");
            }
            for (var level = 1; (level < levels.Length); level++) {
                if (levels[level] == 0) { continue; }
                _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" drawn.{part}.level{level}={levels[level]}tri");
            }
            for (var tier = 0; tier < sum.Tiers.Length; tier++) {
                if (sum.TierDraws[tier] == 0) { continue; }
                var name = tier == 0 ? "-none" : (tier - 1).ToString(CultureInfo.InvariantCulture);
                _ = line.Append(CultureInfo.InvariantCulture, $" drawn.{part}.tier{name}={sum.Tiers[tier]}tri drawn.{part}.tier{name}-draws={sum.TierDraws[tier]}");
            }
        }

        return line.ToString();
    }
}
