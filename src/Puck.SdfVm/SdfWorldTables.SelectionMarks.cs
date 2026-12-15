using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Puck.Hosting.Jobs;

namespace Puck.SdfVm;

/// <summary>What the raster selections have proved of a mesh across all its pieces and placements.</summary>
public enum SdfSelectionUse : byte {
    /// <summary>At least one placement lacks a complete window of current view evidence.</summary>
    Unknown,
    /// <summary>At least one consumer selected a placement within the window.</summary>
    Used,
    /// <summary>Every placement was considered for a full window without a selection.</summary>
    Unused,
}

/// <summary>The raster consumer behind a batch of selection marks.</summary>
public enum SdfSelectionConsumer : byte {
    /// <summary>An opaque view, including both its early and late selection.</summary>
    Opaque,
    /// <summary>A view's glass pass.</summary>
    Glass,
    /// <summary>A shadow or cover pass, possibly drawing only one slice or motion class.</summary>
    Shadow,
}

/// <summary>A raster selection's identity at recording. The slot carries this through submission and completion
/// beside the GPU's generation pairs. A change of owner, epoch or observation window ends its authority.</summary>
public readonly struct SdfSelectionBatch {
    /// <summary>Captures a consumer's staged draw list before selection.</summary>
    /// <param name="tables">The owner of the staged rows.</param>
    /// <param name="consumer">The consumer that will select from them.</param>
    /// <param name="draws">The number of rows in the selection.</param>
    /// <param name="farOverlay">Whether only the settled product rows can be selected.</param>
    public SdfSelectionBatch(SdfWorldTables tables, SdfSelectionConsumer consumer, uint draws, bool farOverlay = false) {
        ArgumentNullException.ThrowIfNull(tables);
        Tables = tables;
        Epoch = tables.MeshRowEpoch;
        Window = tables.SelectionWindow;
        Upload = tables.Uploads;
        Consumer = consumer;
        Draws = draws;
        FarOverlay = farOverlay;
        Summarized = tables.MarksSelections;
    }

    internal SdfWorldTables Tables { get; }
    internal long Window { get; }
    internal ulong Upload { get; }
    internal long Epoch { get; }
    internal uint Draws { get; }
    internal bool FarOverlay { get; }
    internal SdfSelectionConsumer Consumer { get; }
    internal bool Summarized { get; }
    internal bool Surveyed => Summarized && Consumer == SdfSelectionConsumer.Opaque;
    internal int SurveyWords => Summarized && Consumer != SdfSelectionConsumer.Shadow ? checked(3 * (int)Draws) : 0;
    internal int Words => checked(3 * (int)Draws + SurveyWords);
}

// Marks land once the node proves the slot complete. The bake reads their serial after staging on the pack lane.
// A view proves consideration of its own class. Even an infrequent or sliced shadow can prove use, but its blanks
// cannot prove disuse. A diagnostic reader additionally gets the triangles by level and tier and opaque pixel survey.
public sealed partial class SdfWorldTables {
    /// <summary>The stages of a raster pass between two that mark the draws they select: one in this many.</summary>
    public const int SelectionMarkFrames = 8;
    /// <summary>The uploads a mesh stays selected for after a pass last marked a draw naming it: a pass held at a lower
    /// rate marks less often, and a mesh a slow cascade still draws is not counted unselected between its marks.</summary>
    public const int SelectionWindowUploads = (16 * SelectionMarkFrames);

    // One more each time a staging changes which mesh or occupant a row holds, or how many rows the list has.
    private long m_meshRowEpoch;
    // Upload stamps are one-based. Since and Seen bound an uninterrupted run of matching view observations.
    // Used is independent: even a pass that runs more slowly than the view can protect a placement.
    private struct RowSelectionHistory {
        public long Window, Serial;
        public uint Record, Entry;
        public ulong Since, Seen, Used;
    }
    private RowSelectionHistory[] m_rowSelections = [];
    private const int MaxSelectionGap = 2 * SelectionMarkFrames;
    private long m_selectionSerial;
    private ulong m_selectionExpires = ulong.MaxValue;
    internal long SelectionWindow { get; private set; } = 1;
    private long m_marksRead;
    private long m_marksStale;
    private long m_marksDropped;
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
        public readonly long[] Levels = new long[SdfKernelInterfaces.MeshLevelTriangleWords];
        public readonly long[] Tiers = new long[SdfMeshTier.Last + 2];
        public readonly long[] TierDraws = new long[SdfMeshTier.Last + 2];
        public readonly long[] Phases = new long[SdfKernelInterfaces.MeshShadowPhases];
        public long Draws, Pixels, SubpixelHits, UnseenDraws, UnseenTriangles;
        public bool Surveyed;
    }

    /// <summary>Gets whether the next marks should include a diagnostic summary. Selection feedback for the bake runs
    /// independently of readings. Safe to read from any thread.</summary>
    internal bool MarksSelections => (Volatile.Read(location: ref m_selectionAsked) &&
        ((m_uploads - Volatile.Read(location: ref m_selectionAskedAt)) <= SelectionWindowUploads));
    /// <summary>Gets the epoch of the staged list's rows: it moves whenever a staging changes the mesh or occupant a row
    /// holds or how many rows the list has, never for a moved matrix. Read on the frame thread.</summary>
    public long MeshRowEpoch => m_meshRowEpoch;

    // A row's mesh or occupant changed: marks staged before name another surface there.
    private void RowChanged(int row) {
        m_meshRowEpoch++;
        ForgetRowSelection(row);
    }
    private void ForgetRowSelection(int row) {
        if (row < m_rowSelections.Length && m_rowSelections[row].Window != 0) {
            m_rowSelections[row] = default;
            m_selectionSerial++;
        }
    }

    // Read before visiting groups in ObserveResidency. Wake the reader once when a quiet view's evidence expires,
    // even if no new readback comes. Reading the surviving evidence rearms its next expiry.
    internal long SelectionSerial {
        get {
            if (m_uploads >= m_selectionExpires) {
                m_selectionExpires = ulong.MaxValue;
                m_selectionSerial++;
            }
            return m_selectionSerial;
        }
    }

    // One selected placement protects the whole mesh. Only a known, considered placement can contribute a negative.
    internal SdfSelectionUse SelectionUseOf(SdfMesh mesh, out long serial) {
        serial = 0;
        var unknown = false;
        var selected = false;
        for (var piece = 0; piece < mesh.PieceCount; piece++) {
            var present = false;
            for (var entry = m_entriesByMesh.First(mesh.Piece(piece)); entry >= 0; entry = m_entriesByMesh.Next(entry)) {
                for (var row = m_rowsByEntry.First(entry); row >= 0; row = m_rowsByEntry.Next(row)) {
                    present = true;
                    if (row >= m_rowSelections.Length) { unknown = true; continue; }
                    ref readonly var item = ref m_rowSelections[row];
                    if (item.Window != SelectionWindow || !CurrentSurface(row, item.Record, item.Entry)) { unknown = true; continue; }
                    if (item.Used != 0 && m_uploads < item.Used + SelectionWindowUploads) {
                        m_selectionExpires = Math.Min(m_selectionExpires, item.Used + SelectionWindowUploads);
                        selected = true;
                    } else if (item.Seen == 0 || m_uploads >= item.Seen + MaxSelectionGap ||
                        item.Seen - item.Since < SelectionWindowUploads || item.Seen < item.Used + SelectionWindowUploads) {
                        unknown = true;
                    } else {
                        m_selectionExpires = Math.Min(m_selectionExpires, item.Seen + MaxSelectionGap);
                    }
                    serial = Math.Max(serial, item.Serial);
                }
            }
            if (!present) { unknown = true; }
        }
        return selected ? SdfSelectionUse.Used : unknown ? SdfSelectionUse.Unknown : SdfSelectionUse.Unused;
    }

    private bool CurrentSurface(int row, uint recordGeneration, uint entryGeneration) {
        if (recordGeneration == 0 || entryGeneration == 0) { return false; }
        var record = RecordWordsOf(row);
        var entry = EntryWordsOf(SdfMeshRegion.EntryOf(record));
        return record[SdfMeshRecord.GenerationWord] == recordGeneration &&
            !entry.IsEmpty && entry[SdfMeshRecord.EntryGenerationWord] == entryGeneration;
    }

    // A missing result breaks the proof of disuse. Invalidate in O(1), including captures still in flight.
    private void EndSelectionWindow() {
        SelectionWindow++;
        m_selectionSerial++;
        m_selectionExpires = ulong.MaxValue;
    }

    internal void DropSelectionMarks(SdfSelectionBatch batch) {
        if (m_disposed || !ReferenceEquals(this, batch.Tables)) { return; }
        m_marksDropped++;
        if (batch.Window == SelectionWindow) { EndSelectionWindow(); }
    }

    // The first three words of every mark are its GPU record generation, entry generation and phase mask.
    // The low seven bits name compacted phases and the next byte holds a cascade's level. Diagnostic views
    // append triples of triangle, pixel and subpixel counts. Read only on proof of slot completion.
    internal void ObserveSelectionMarks(object source, string part, SdfSelectionBatch batch,
        ReadOnlySpan<uint> marks, ReadOnlySpan<uint> levelTriangles) {
        if (m_disposed || !ReferenceEquals(this, batch.Tables)) { return; }
        if (batch.Window != SelectionWindow || batch.Epoch != m_meshRowEpoch || batch.Draws != (uint)m_stagedCount ||
            batch.Upload > m_uploads || m_uploads - batch.Upload > MaxSelectionGap || marks.Length != batch.Words) {
            m_marksStale++;
            if (batch.Window == SelectionWindow) { EndSelectionWindow(); }
            return;
        }
        m_marksRead++;
        var serial = ++m_selectionSerial;
        if (m_rowSelections.Length < m_stagedDraws.Length) { Array.Resize(ref m_rowSelections, m_stagedDraws.Length); }

        var shadow = batch.Consumer == SdfSelectionConsumer.Shadow;
        var summary = batch.Summarized ? new SelectionSummary(part) { Surveyed = batch.Surveyed } : null;
        var survey = marks[(3 * m_stagedCount)..];
        var at = batch.Upload + 1UL;
        var stale = false;
        for (var draw = 0; draw < m_stagedCount; draw++) {
            var record = marks[3 * draw];
            var entry = marks[3 * draw + 1];
            var mark = marks[3 * draw + 2];
            var phases = mark & 0xFFu;
            if (!CurrentSurface(draw, record, entry)) {
                if (record != 0 && entry != 0 || RowShows(draw)) { stale = true; }
                ForgetRowSelection(draw);
                continue;
            }
            var considers = !shadow && batch.FarOverlay == m_stagedDraws[draw].FarOverlay &&
                (batch.Consumer == SdfSelectionConsumer.Glass) == m_glassIndices.Contains(draw);
            if (!considers && phases == 0) { continue; }
            ref var item = ref m_rowSelections[draw];
            if (item.Window != SelectionWindow || item.Record != record || item.Entry != entry) {
                item = new RowSelectionHistory { Window = SelectionWindow, Record = record, Entry = entry };
            }
            if (considers && at > item.Seen) {
                if (item.Seen == 0 || at - item.Seen > MaxSelectionGap) { item.Since = at; }
                item.Seen = at;
                item.Serial = serial;
            }
            if (phases == 0) { continue; }
            item.Used = Math.Max(item.Used, at);
            item.Serial = serial;

            if (summary is null) { continue; }
            var staged = StagedDraw(draw);
            if (staged.Mesh is not { } mesh) { continue; }
            var tier = Math.Clamp(staged.Tier + 1, 0, summary.Tiers.Length - 1);
            summary.Draws++;
            summary.TierDraws[tier]++;
            for (var phase = 0; phase < summary.Phases.Length; phase++) {
                if ((phases & (1u << phase)) != 0) { summary.Phases[phase]++; }
            }
            if (shadow) {
                var level = (int)((mark >> 8) & ((1u << SdfKernelInterfaces.MeshMarkBits) - 1u));
                var triangles = mesh.LevelOf(level).TriangleCount;
                summary.Levels[level] += triangles;
                summary.Tiers[tier] += triangles;
                continue;
            }
            var submitted = survey[3 * draw];
            summary.Tiers[tier] += submitted;
            if (summary.Surveyed) {
                var hits = survey[3 * draw + 1];
                summary.Pixels += hits;
                summary.SubpixelHits += survey[3 * draw + 2];
                if (hits == 0u) {
                    summary.UnseenDraws++;
                    summary.UnseenTriangles += submitted;
                }
            }
        }
        if (stale) { m_marksStale++; }
        if (summary is not null) {
            if (!shadow) {
                for (var i = 0; i < Math.Min(summary.Levels.Length, levelTriangles.Length); i++) { summary.Levels[i] = levelTriangles[i]; }
            }
            m_selections[source] = summary;
            CountUnselected();
        }
    }

    internal void ForgetSelectionMarks(SdfMeshOcclusion source) {
        m_selections.TryRemove(source, out _);
        EndSelectionWindow();
    }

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
                    used = row < m_rowSelections.Length && m_rowSelections[row].Window == SelectionWindow &&
                        m_rowSelections[row].Used > since;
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
    /// <see cref="SelectionWindowUploads"/> uploads, and the mark rounds read, stale or dropped. The diagnostic sums
    /// are counted only for a window of uploads after a reading asks (<see cref="MarksSelections"/>), so the first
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
            for (var level = 0; (level < sum.Levels.Length); level++) { sum.Levels[level] += summary.Levels[level]; }
            for (var phase = 0; phase < sum.Phases.Length; phase++) { sum.Phases[phase] += summary.Phases[phase]; }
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
        _ = line.Append(CultureInfo.InvariantCulture, $" unselected-native-host-bytes={Volatile.Read(ref m_unselectedHostBytes)}B marks-dropped={Volatile.Read(ref m_marksDropped)}");
        foreach (var (part, sum) in parts) {
            var levels = sum.Levels;
            _ = line.Append(CultureInfo.InvariantCulture, $" drawn.{part}.draws={sum.Draws} drawn.{part}.triangles={levels.Sum()}tri drawn.{part}.level0={levels[0]}tri");
            for (var phase = 0; phase < sum.Phases.Length; phase++) {
                if (sum.Phases[phase] > 0) { _ = line.Append(CultureInfo.InvariantCulture, $" drawn.{part}.phase{phase}={sum.Phases[phase]}"); }
            }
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
