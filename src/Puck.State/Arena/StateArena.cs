using Puck.Abstractions.Memory;
using Puck.Maths;
using System.Diagnostics.CodeAnalysis;

namespace Puck.State;

/// <summary>
/// The columnar runtime store for every cell of every lane: one contiguous column per cell kind per shape per
/// lane, a column for every runtime-state field a row or cell carries, nested journal scopes, and the two per-row
/// counters a scheduler and a cache each read for a different question.
/// </summary>
/// <remarks>
/// <para>Two counters answer two questions and are never interchangeable. <see cref="RowVersion"/> moves only
/// when a commit leaves the row's bytes different from what they were when the outermost scope opened, so an
/// unchanged version proves the row's content unchanged — change detection. <see cref="RowGeneration"/> moves on
/// every mutation, including a no-op write and a rewind, so anything caching a derived answer over the row's
/// storage invalidates on it.</para>
/// <para>A host-owned row has a descriptor and no columns: every read answers <see langword="false"/> and every
/// write refuses by name, because its facet owns it.</para>
/// <para>Every value entering a row decides through <see cref="StateRowShape.TryAdmitWrite"/>, the one admission door:
/// a write, a ring push, a mint, the landing of a transfer, an imported row, and the authored section a
/// construction seeds from all carry their operand through it, against the same envelope, overflow policy, and
/// symbolic domain. Construction is a load of the section's own rows, so a value the document could not write is
/// refused by row and cell name rather than stored where nothing can reach or re-import it. Stored values then
/// reach the derived boards a row feeds through one internal recompute, so no path can skip either.</para>
/// <para>Reference-free storage is native and charged to the arena account (<see cref="ArenaMemory.Account"/>): the
/// numeric columns, the journal's record (<see cref="ArenaJournal"/>) and the scratch's unmanaged leases
/// (<see cref="Scratch"/>). Text, audience and observation columns and the journal's overwritten references stay
/// managed. <see cref="Dispose"/> frees the native storage at once; an arena its holder drops without disposing frees it
/// once the collector finds the arena unreachable (<see cref="NativeStorage"/>), so a holder whose arena outlives any
/// call it can name need not dispose it.</para>
/// </remarks>
[Replaceable]
public sealed partial class StateArena : IDisposable {
    private StateCatalog m_catalog;
    private CellKeyTable m_keys;

    private int[] m_keyMarks = new int[16];
    private readonly HashSet<string> m_seedNames = new(comparer: StringComparer.Ordinal);
    private readonly List<StateRow> m_seedRows = [];
    private long m_importVisibilityBytes = -1L;

    private readonly ArenaJournal m_journal;

    private ArenaLayout m_layout;

    private sbyte[] m_carried = [];

    private ArenaNumberColumn<int> m_nextSlots;
    private ArenaNumberColumn<int> m_previousSlots;
    private ArenaNumberColumn<int> m_headSlots;
    private ArenaNumberColumn<int> m_tailSlots;
    private PositionTable?[] m_positions;
    // Position views describe links and physical slots, not the values stored in them.
    private ulong[] m_positionGenerations;

    private int[] m_reorderAt = [];
    private int[] m_reorderWhich = [];

    private IReadOnlyList<StateRow> m_rows;
    private int[][] m_restrictingZones;
    private ulong[] m_rowGenerations;
    private ArenaSlotMap[] m_slotOfKey;
    private int[] m_poolOfDomainRow;
    private ulong[][] m_poolOccupancy;
    private ArenaPoolAddress[] m_poolAddresses;
    // The numeric columns' native storage: every flat column below that is an OwnedBuffer is registered here, and freed
    // here when the arena replaces it, disposes or is collected. Not readonly: a relayout adopts the rebuilt arena's
    // storage whole (Adopt), handing this arena's replaced columns to the rebuilt arena to free.
    private NativeStorage m_storage;
    private OwnedBuffer<long> m_numbers;
    private OwnedBuffer<ulong> m_presence;
    private ArenaNumberColumn<bool> m_clockSet;
    private OwnedBuffer<int> m_memberKeys;
    private OwnedBuffer<long> m_memberCounts;
    private OwnedBuffer<long> m_historyCursors;
    private OwnedBuffer<long> m_laneNumbers;
    private OwnedBuffer<ulong> m_laneRoster;
    // Managed although numeric: a vector read lends this storage as memory (CellValue.Vector, TryReadVectorMemory), and a
    // lent span's holder outlives what the arena can name.
    private sbyte[] m_vectors;
    private ArenaNumberColumn<long>? m_clockEpochEngineTicks;
    private ArenaNumberColumn<long>? m_clockEpochTicks;
    private ArenaNumberColumn<long>? m_clockSubstepTicks;
    private ArenaNumberColumn<long>? m_clockV0;
    private ArenaNumberColumn<long>? m_clockY0;
    private ArenaNumberColumn<long>? m_drawCursors;
    private OwnedBuffer<long>? m_maskWords;
    private ArenaNumberColumn<long>? m_phaseSequences;
    private ArenaNumberColumn<byte>? m_behaviors;
    private ArenaColumnBuffer<StateObservation?>? m_observations;
    private ArenaColumnBuffer<StateVisibility?>? m_visibilities;
    private long m_declarationVisibilityBytes;
    private long m_visibilityBytes;
    private ArenaColumnBuffer<string?>? m_texts;

    private long m_changeEpoch;
    private readonly bool m_constructing;

    private long[] m_rowChangeStamp;
    private int[] m_reindexRow;
    private long[] m_reindexStamp;
    private int m_reindexCount;
    private long m_reindexEpoch;

    private byte[] m_touchedColumn = new byte[64];

    private int m_touchedCount;

    private int[] m_touchedIndex = new int[64];
    private int[] m_touchedSlot = new int[64];
    private bool[] m_touchedDiffers = new bool[64];
    // What each MemberKey position held when the closing scope opened, for the move that names the key that left
    // (MembershipMove); written by SettleVersions' walk, read only for positions it just wrote.
    private long[] m_touchedMemberKeyBefore = new long[64];
    private readonly Dictionary<ulong, int> m_touchedPositions = [];

    /// <summary>Initializes an arena over one compiled catalog, seeded with the section's authored values.</summary>
    /// <param name="catalog">The compiled catalog the arena stores.</param>
    /// <param name="section">The authored section the catalog was compiled from.</param>
    /// <param name="options">The lane widths to build, or <see langword="null"/> for the defaults.</param>
    /// <param name="time">The clocks a cell born under a value-over-time trait settles to.</param>
    /// <exception cref="ArgumentNullException"><paramref name="catalog"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The section carries a value the arena refuses, named by row and
    /// cell.</exception>
    /// <exception cref="InvalidOperationException">A row names a topology, space, or capacity the arena cannot lay
    /// out.</exception>
    public StateArena(StateCatalog catalog, IStateSection? section, ArenaTime time, ArenaOptions? options = null)
        : this(
        catalog: catalog,
        layout: ArenaLayout.Build(
            catalog: catalog,
            options: options,
            section: section
        ),
        section: section,
        time: time
    ) { }
    /// <summary>Initializes an arena over one compiled catalog and an already-built layout.</summary>
    /// <param name="catalog">The compiled catalog the arena stores.</param>
    /// <param name="layout">The column plan to store into.</param>
    /// <param name="section">The authored section the catalog was compiled from.</param>
    /// <param name="time">The clocks a cell born under a value-over-time trait settles to.</param>
    /// <exception cref="ArgumentNullException"><paramref name="catalog"/> or <paramref name="layout"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The section carries a value the arena refuses, named by row and
    /// cell.</exception>
    public StateArena(StateCatalog catalog, ArenaLayout layout, IStateSection? section, ArenaTime time)
        : this(
        catalog: catalog,
        layout: layout,
        reason: out var refusal,
        section: section,
        time: time
    ) {
        if (refusal.Length != 0) {
            throw new ArgumentException(
                message: refusal,
                paramName: nameof(section)
            );
        }
    }

    private StateArena(StateCatalog catalog, ArenaLayout layout, IStateSection? section, in ArenaTime time, out string reason, IReadOnlySet<string>? seeded = null, IReadOnlyList<StateRow>? declared = null) {
        ArgumentNullException.ThrowIfNull(argument: catalog);
        ArgumentNullException.ThrowIfNull(argument: layout);

        // A layout another arena stores changes with that arena's growth, so this one takes its own copy.
        if (!layout.TryClaim(owner: this)) {
            layout = layout.Detach();
            _ = layout.TryClaim(owner: this);
        }
        m_catalog = catalog;
        m_keys = catalog.Keys.Fork();
        m_storage = ArenaMemory.Storage();
        m_historyCursors = m_storage.Buffer<long>(length: layout.RowCount);
        m_journal = new ArenaJournal();
        m_laneNumbers = m_storage.Buffer<long>(length: layout.LaneSlotCount);
        m_laneRoster = m_storage.Buffer<ulong>(length: layout.LaneRosterCount.CeilingDivide(divisor: 64));
        m_layout = layout;
        m_nextSlots = ArenaNumberColumn<int>.Of(column: ArenaColumn.NextSlot, layout: layout, storage: m_storage);
        m_previousSlots = ArenaNumberColumn<int>.Of(column: ArenaColumn.PreviousSlot, layout: layout, storage: m_storage);
        m_headSlots = ArenaNumberColumn<int>.Of(column: ArenaColumn.HeadSlot, layout: layout, storage: m_storage);
        m_tailSlots = ArenaNumberColumn<int>.Of(column: ArenaColumn.TailSlot, layout: layout, storage: m_storage);
        m_positions = new PositionTable?[layout.RowCount];
        m_positionGenerations = new ulong[layout.RowCount];
        m_memberCounts = m_storage.Buffer<long>(length: layout.RowCount);
        m_numbers = m_storage.Buffer<long>(length: BackingLength(grows: layout.Grows, used: layout.CellSlotCount));
        m_memberKeys = m_storage.Buffer<int>(length: m_numbers.Length);
        m_presence = m_storage.Buffer<ulong>(length: m_numbers.Length.CeilingDivide(divisor: 64));
        m_clockSet = ArenaNumberColumn<bool>.Of(column: ArenaColumn.ClockSet, layout: layout, storage: m_storage);
        m_reindexRow = new int[layout.RowCount];
        m_reindexStamp = new long[layout.RowCount];
        m_rowChangeStamp = new long[layout.RowCount];
        m_rowGenerations = new ulong[layout.RowCount];
        m_rowVersions = new IndexVersions(count: layout.RowCount);
        m_deliveryRows = new bool[layout.RowCount];
        m_cellMoveWatched = new bool[layout.RowCount];
        m_rows = NormalizeRows(
            bytes: out m_declarationVisibilityBytes,
            reason: out reason,
            rows: (declared ?? StateCatalog.ExpandRows(section: section))
        );
        m_restrictingZones = RestrictingZones();
        m_slotOfKey = new ArenaSlotMap[layout.RowCount];
        if (catalog.Pools.Count == 0) {
            m_poolOfDomainRow = [];
            m_poolOccupancy = [];
            m_poolAddresses = [];
        } else {
            m_poolOfDomainRow = new int[layout.RowCount];
            Array.Fill(array: m_poolOfDomainRow, value: -1);
            m_poolOccupancy = new ulong[catalog.Pools.Count][];
            foreach (var pool in catalog.Pools) {
                m_poolOfDomainRow[pool.DomainRowOrdinal] = pool.Ordinal;
                m_poolOccupancy[pool.Ordinal] = new ulong[pool.Capacity.CeilingDivide(divisor: 64)];
            }
            m_poolAddresses = BuildPoolAddresses(catalog: catalog, layout: layout, occupancy: m_poolOccupancy);
        }
        m_vectors = new sbyte[BackingLength(grows: layout.Grows, used: layout.VectorByteCount)];
        m_vectorSectionBytes = VectorSectionBytes(layout: layout);
        m_keys.SetAdmission(admit: AdmitKeys);

        if (reason.Length != 0) {
            return;
        }

        if (!TryValidateDerivedDomains(
            catalog: m_catalog,
            layout: m_layout,
            reason: out reason,
            rows: m_rows
        )) {
            return;
        }

        m_memberKeys.GetSpan().Fill(value: -1);

        for (var ordinal = 0; (ordinal < layout.RowCount); ordinal++) {
            m_slotOfKey[ordinal] = new ArenaSlotMap();
            InitializeMemberLinks(rowOrdinal: ordinal, count: 0);
        }

        m_poolMutationDepth++;
        m_constructing = true;
        bool loaded;
        try {
            loaded = TryLoad(
                reason: out reason,
                rows: ((seeded is null)
                    ? m_rows
                    : SeededRows(seeded: seeded)
                ),
                time: in time
            );
        } finally {
            m_constructing = false;
        }

        m_poolMutationDepth--;
        // A fully seeded arena stands only where a checkpoint of it would restore: the relations a restore admits
        // (ordered membership, token-domain keys, topology positions) are admitted here through the same check.
        // A partial seeding holds only the named rows, so its domains are not whole to judge.
        if (loaded && (seeded is null)) { loaded = TryValidateRelations(reason: out reason); }
        if (loaded) {
            // Construction is not a mutation, so nothing may look changed to a scheduler reading the arena for
            // the first time.
            Array.Clear(array: m_rowChangeStamp);
            Array.Clear(array: m_rowGenerations);
            m_rowVersions.ResetAll(count: m_rowVersions.Count, version: 0UL);
            InstallBoardPlanes();
            ForgetLiveDigests();
        }
    }

    // The declared rows a seeding arena loads: the named rows, and the tokens and codes rows of every derived board
    // one of them is, feeds or is fed by, so a board recomputes from what the section holds.
    private List<StateRow> SeededRows(IReadOnlySet<string>? seeded, IReadOnlyList<StateRow>? source = null, string? single = null) {
        var names = m_seedNames;

        names.Clear();
        if (seeded is not null) { names.UnionWith(other: seeded); }
        if (single is not null) { names.Add(item: single); }

        for (var ordinal = 0; (ordinal < m_layout.RowCount); ordinal++) {
            ref readonly var board = ref m_layout[ordinal];

            if (!board.IsDerivedBoard) {
                continue;
            }

            var tokens = m_catalog.Descriptors[board.InverseTokensOrdinal].Name;
            var codes = m_catalog.Descriptors[board.InverseCodesOrdinal].Name;

            if (names.Contains(item: m_catalog.Descriptors[ordinal].Name) || names.Contains(item: tokens) || names.Contains(item: codes)) {
                names.Add(item: tokens);
                names.Add(item: codes);
            }
        }

        var rows = m_seedRows;

        rows.Clear();

        var from = (source ?? m_rows);

        for (var index = 0; (index < from.Count); index++) {
            var row = from[index];

            if (names.Contains(item: row.Name.Value)) {
                rows.Add(item: row);
            }
        }

        return rows;
    }

    /// <summary>Loads only the named document rows and their derived-board inputs into an existing arena.</summary>
    /// <param name="rows">The current document rows.</param>
    /// <param name="seeded">The row names to load.</param>
    /// <param name="time">The clocks the load settles to.</param>
    /// <param name="reason">Why a row was refused.</param>
    /// <returns>Whether the load succeeded. An enclosing scope can rewind the entire load.</returns>
    public bool TryLoadSeeding(IReadOnlyList<StateRow> rows, IReadOnlySet<string> seeded, in ArenaTime time, out string reason) =>
        TryLoadCore(rows: SeededRows(seeded: seeded, source: rows), time: in time, reason: out reason, onlyLoadedBoards: true);
    /// <summary>Loads one named document row and its derived-board inputs into this scratch arena.</summary>
    /// <param name="rows">The current document rows.</param>
    /// <param name="row">The row name.</param>
    /// <param name="time">The clocks the load settles to.</param>
    /// <param name="reason">Why the load was refused.</param>
    /// <returns>Whether the load succeeded.</returns>
    public bool TryLoadSeeding(IReadOnlyList<StateRow> rows, string row, in ArenaTime time, out string reason) =>
        TryLoadCore(rows: SeededRows(seeded: null, single: row, source: rows), time: in time, reason: out reason, onlyLoadedBoards: true);

    private static bool TryValidateDerivedDomains(StateCatalog catalog, ArenaLayout layout, IReadOnlyList<StateRow> rows, out string reason) {
        for (var boardOrdinal = 0; (boardOrdinal < layout.RowCount); boardOrdinal++) {
            ref readonly var boardLayout = ref layout[boardOrdinal];

            if (
                !boardLayout.IsDerivedBoard ||
                (catalog.Descriptors[boardOrdinal].Lane != StateLane.Document)
            ) {
                continue;
            }

            var board = rows[catalog.Descriptors[boardOrdinal].LaneOrdinal];
            var codesOrdinal = boardLayout.InverseCodesOrdinal;

            if (
                (codesOrdinal < 0) ||
                (codesOrdinal >= catalog.Descriptors.Count) ||
                (catalog.Descriptors[codesOrdinal].Lane != StateLane.Document)
            ) {
                reason = $"derived board '{board.Name.Value}' names an inverse codes row outside the document lane";

                return false;
            }

            var codes = rows[catalog.Descriptors[codesOrdinal].LaneOrdinal];

            _ = catalog.TryGetEnum(
                handle: catalog.Descriptors[boardOrdinal].Handle,
                symbols: out var boardSymbols
            );
            _ = catalog.TryGetEnum(
                handle: catalog.Descriptors[codesOrdinal].Handle,
                symbols: out var codeSymbols
            );

            if (!StateRow.TryProveDerivedDomain(
                board: board,
                boardSymbols: boardSymbols,
                codeSymbols: codeSymbols,
                codes: codes,
                reason: out reason
            )) {
                return false;
            }
        }

        reason = string.Empty;

        return true;
    }

    /// <summary>Creates an arena over one compiled catalog, refusing an inadmissible section by row and cell name
    /// rather than throwing.</summary>
    /// <param name="catalog">The compiled catalog the arena stores.</param>
    /// <param name="section">The authored section the catalog was compiled from.</param>
    /// <param name="options">The lane widths to build, or <see langword="null"/> for the defaults.</param>
    /// <param name="time">The clocks a cell born under a value-over-time trait settles to.</param>
    /// <param name="arena">The seeded arena on success; otherwise <see langword="null"/>.</param>
    /// <param name="reason">Why the section was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the arena was built and seeded.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="catalog"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A row names a topology, space, or capacity the arena cannot lay
    /// out.</exception>
    public static bool TryCreate(StateCatalog catalog, IStateSection? section, ArenaOptions? options, in ArenaTime time, [NotNullWhen(true)] out StateArena? arena, out string reason) {
        var built = new StateArena(
            catalog: catalog,
            layout: ArenaLayout.Build(
                catalog: catalog,
                options: options,
                section: section
            ),
            reason: out reason,
            section: section,
            time: in time
        );

        arena = Built(built: built, reason: reason);

        return (arena is not null);
    }
    /// <summary>Creates an arena over one compiled catalog that seeds only the named rows from the section, with every
    /// other row declared and empty: a scratch store a write to those rows composes through at the cost of what it
    /// names.</summary>
    /// <remarks>The rows of a derived board one of <paramref name="seeded"/> is, feeds or is fed by are seeded too,
    /// so the board recomputes from what the section holds. A write composed here reads only its own row, so its
    /// export of that row is what a fully seeded arena would export; the empty rows are never a replica of the
    /// section, and a capacity measured against the whole arena (retained keys, visibility payload) is the live
    /// arena's to judge.</remarks>
    /// <param name="catalog">The compiled catalog the arena stores.</param>
    /// <param name="section">The authored section the catalog was compiled from.</param>
    /// <param name="options">The lane widths to build, or <see langword="null"/> for the defaults.</param>
    /// <param name="time">The clocks a cell born under a value-over-time trait settles to.</param>
    /// <param name="seeded">The names of the document rows to seed.</param>
    /// <param name="arena">The arena on success; otherwise <see langword="null"/>.</param>
    /// <param name="reason">Why a seeded row was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the arena was built and its named rows seeded.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="catalog"/> or <paramref name="seeded"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A row names a topology, space, or capacity the arena cannot lay
    /// out.</exception>
    public static bool TryCreateSeeding(StateCatalog catalog, IStateSection? section, ArenaOptions? options, in ArenaTime time, IReadOnlySet<string> seeded, [NotNullWhen(true)] out StateArena? arena, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: seeded);

        var built = new StateArena(
            catalog: catalog,
            layout: ArenaLayout.Build(
                catalog: catalog,
                options: options,
                section: section
            ),
            reason: out reason,
            section: section,
            seeded: seeded,
            time: in time
        );

        arena = Built(built: built, reason: reason);

        return (arena is not null);
    }
    // A build the section refused is dropped here, so its native storage is freed here too.
    private static StateArena? Built(StateArena built, string reason) {
        if (reason.Length == 0) { return built; }
        built.Dispose();
        return null;
    }
    /// <summary>Measures the bounded visibility payload an arena seeded from a section retains in its immutable
    /// declaration snapshot and live cell columns, without constructing the arena.</summary>
    /// <param name="section">The section to measure.</param>
    /// <param name="bytes">The retained visibility bytes on success.</param>
    /// <param name="reason">Why a row or cell visibility exceeds its count or length limit, or empty on success.</param>
    /// <returns><see langword="true"/> when every visibility is bounded.</returns>
    /// <remarks>A cell visibility is charged twice because the declaration snapshot and live column each retain it.
    /// A row visibility is declaration metadata and is charged once.</remarks>
    public static bool TryMeasureVisibility(IStateSection? section, out long bytes, out string reason) {
        bytes = 0L;

        foreach (var row in StateCatalog.ExpandRows(section: section)) {
            if (row is null) {
                continue;
            }
            if (!StateVisibilityStorage.TryMeasure(
                bytes: out var rowBytes,
                reason: out reason,
                value: row.Visibility
            )) {
                reason = $"row '{row.Name.Value}' {reason}";
                return false;
            }

            bytes += rowBytes;

            foreach (var cell in (row.Cells ?? [])) {
                if (cell is null) {
                    continue;
                }
                if (!StateVisibilityStorage.TryMeasure(
                    bytes: out var cellBytes,
                    reason: out reason,
                    value: cell.Visibility
                )) {
                    reason = $"row '{row.Name.Value}' cell '{cell.Key.Value}' {reason}";
                    return false;
                }

                bytes += (2L * cellBytes);
            }
        }

        reason = string.Empty;
        return true;
    }

    /// <summary>Gets the catalog whose descriptors this arena stores.</summary>
    public StateCatalog Catalog => m_catalog;
    /// <summary>Gets this arena's key table. Compiled catalog symbols remain readable; runtime additions belong
    /// only to this arena and speculative additions are released on rewind.</summary>
    public CellKeyTable Keys => m_keys;

    /// <summary>Gets the working storage an evaluation over this arena borrows instead of sizing a buffer from the
    /// document on the stack: native for every element type that holds no reference, freed with the arena.</summary>
    public ArenaScratch Scratch { get; } = new(observer: ArenaMemory.Account);

    /// <summary>Gets the undo journal this arena's scopes record through.</summary>
    public ArenaJournal Journal => m_journal;
    /// <summary>Gets the column plan this arena stores into.</summary>
    public ArenaLayout Layout => m_layout;
    /// <summary>Gets the bytes reserved by the layout plus the bounded visibility and key storage the arena
    /// currently retains.</summary>
    public long Bytes => (((m_layout.Bytes + m_declarationVisibilityBytes) + m_visibilityBytes) + m_keys.Bytes);

    /// <summary>Frees the arena's native storage now: its numeric columns, its journal's record and its scratch's
    /// unmanaged leases. The arena is unusable afterwards, and a read or write that reaches the freed storage throws;
    /// repeated calls do nothing. An arena never disposed frees the same storage once the collector finds it
    /// unreachable.</summary>
    public void Dispose() {
        m_storage.Dispose();
        m_journal.Dispose();
        Scratch.Dispose();
    }

    private long KeyByteBudget() => (((ArenaCapacity.MaxBytes - m_layout.Bytes) - m_declarationVisibilityBytes) - ((m_importVisibilityBytes >= 0L) ? m_importVisibilityBytes : m_visibilityBytes));

    /// <summary>Gets the authored rows the document lane was seeded from, with detached cell collections and
    /// normalized visibility policies.</summary>
    public IReadOnlyList<StateRow> Rows => m_rows;

    private static IReadOnlyList<StateRow> NormalizeRows(IReadOnlyList<StateRow>? rows, out long bytes, out string reason) {
        var source = (rows ?? []);
        var normalized = new StateRow[source.Count];

        bytes = 0L;

        for (var rowIndex = 0; (rowIndex < source.Count); rowIndex++) {
            var row = source[rowIndex];

            if (row is null) {
                normalized[rowIndex] = null!;
                continue;
            }
            if (!StateVisibilityStorage.TryNormalize(
                bytes: out var rowBytes,
                normalized: out var rowVisibility,
                reason: out reason,
                value: row.Visibility
            )) {
                reason = $"row '{row.Name.Value}' {reason}";
                return [];
            }

            bytes += rowBytes;

            var cells = row.Cells;
            var copiedCells = ((cells is null) ? null : new StateCell[cells.Count]);
            // A caller may hand the record any IReadOnlyList implementation. Detach every non-null cell collection
            // even when its current visibility values need no normalization, so later list mutation cannot change
            // what the arena's declaration snapshot retains.
            var changed = ((cells is not null) || !ReferenceEquals(objA: row.Visibility, objB: rowVisibility));

            for (var cellIndex = 0; (cellIndex < (cells?.Count ?? 0)); cellIndex++) {
                var cell = cells![cellIndex];

                if (cell is null) {
                    copiedCells![cellIndex] = null!;
                    continue;
                }
                if (!StateVisibilityStorage.TryNormalize(
                    bytes: out var cellBytes,
                    normalized: out var cellVisibility,
                    reason: out reason,
                    value: cell.Visibility
                )) {
                    reason = $"row '{row.Name.Value}' cell '{cell.Key.Value}' {reason}";
                    return [];
                }

                bytes += cellBytes;
                changed |= !ReferenceEquals(objA: cell.Visibility, objB: cellVisibility);
                copiedCells![cellIndex] = (ReferenceEquals(objA: cell.Visibility, objB: cellVisibility)
                    ? cell
                    : (cell with { Visibility = cellVisibility })
                );
            }

            normalized[rowIndex] = (changed
                ? (row with {
                    Cells = ((copiedCells is null) ? null : Array.AsReadOnly(array: copiedCells)),
                    Visibility = rowVisibility,
                })
                : row
            );
        }

        reason = string.Empty;
        return Array.AsReadOnly(array: normalized);
    }

    /// <summary>Opens a journal scope: every write until the matching <see cref="Commit"/> or <see cref="Rewind"/>
    /// records the column position it overwrote. Scopes nest; close the innermost first.</summary>
    /// <returns>The mark the scope closes with.</returns>
    public int BeginScope() {
        var depth = m_journal.Scopes;

        ArrayCapacity.EnsureLength(array: ref m_keyMarks, required: (depth + 1));
        m_keyMarks[depth] = m_keys.Count;
        return m_journal.BeginScope();
    }
    /// <summary>Closes the innermost open scope, keeping its writes. Closing the outermost one settles
    /// <see cref="RowVersion"/>: a row whose bytes differ from what they held when that scope opened moves its
    /// version, and a row written back to what it held does not.</summary>
    /// <param name="mark">The mark <see cref="BeginScope"/> returned.</param>
    /// <exception cref="InvalidOperationException">No scope is open, or <paramref name="mark"/> does not close the
    /// innermost one.</exception>
    public void Commit(int mark) {
        m_journal.EnsureCloses(mark: mark);

        // Closing a scope names no row and answers nothing, and settling reaches every row the scope wrote and every
        // row derived from one, so it runs with the fence lifted.
        var admitted = m_admitted;

        m_admitted = null;
        try {
            if (m_journal.Scopes == 1) {
                try {
                    SettleVersions(mark: mark);
                    RetainCommittedEntries(mark: mark);
                    WindowCommitted(mark: mark);
                } finally {
                    ClearTouched();
                }
            }

            m_journal.CommitScope(mark: mark);
        } finally {
            m_admitted = admitted;
        }
    }
    /// <summary>Returns a row's generation: a counter that moves on every mutation of the row, including a no-op
    /// write and a rewind, and on every mutation of a row its clock nests on (<see cref="StateCatalog.NestedClocks"/>),
    /// whose line its live numbers read. Anything caching a derived answer over the row's storage, or over its live
    /// numbers at fixed clocks, invalidates on it.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <returns>The generation.</returns>
    public ulong RowGeneration(int rowOrdinal) {
        Admit(rowOrdinal: rowOrdinal);

        return m_rowGenerations[rowOrdinal];
    }
    /// <summary>Returns a row's version: a counter that moves only when a commit leaves the row's bytes different
    /// from what they held when the outermost scope opened, so two reads taken at the same version prove the row's
    /// content unchanged.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <returns>The version.</returns>
    public ulong RowVersion(int rowOrdinal) {
        Admit(rowOrdinal: rowOrdinal);

        return m_rowVersions[rowOrdinal];
    }
    /// <summary>Flags every row the open scopes have written. <see cref="RowVersion"/> settles when the outermost
    /// scope commits, so until then this is what says which rows may differ from what it last proved.</summary>
    /// <param name="rows">One flag per catalog ordinal; a written row's flag is set and no flag is cleared.</param>
    /// <exception cref="ArgumentException"><paramref name="rows"/> is shorter than the layout's row count.</exception>
    public void FlagOpenRows(Span<bool> rows) => FlagOpenRows(rows: rows, written: null);
    /// <summary>Flags every row the open scopes have written, and appends each ordinal whose flag this call sets to
    /// <paramref name="written"/>, so a caller can visit and clear only the written rows.</summary>
    /// <param name="rows">One flag per catalog ordinal; a written row's flag is set and no flag is cleared.</param>
    /// <param name="written">The list each newly flagged ordinal is appended to, once, in journal order; <see langword="null"/>
    /// appends nothing.</param>
    /// <exception cref="ArgumentException"><paramref name="rows"/> is shorter than the layout's row count.</exception>
    public void FlagOpenRows(Span<bool> rows, List<int>? written) {
        if (rows.Length < m_layout.RowCount) {
            throw new ArgumentException(
                message: $"the flags cover {rows.Length} rows and the layout declares {m_layout.RowCount}.",
                paramName: nameof(rows)
            );
        }

        for (var index = 0; (index < m_journal.Length); index++) {
            var entry = m_journal[index];

            if (entry.Column == ArenaColumn.LaneRoster) {
                var lane = LaneOfRoster(rosterIndex: entry.Index);

                for (var ordinal = lane.FirstOrdinal; (ordinal < (lane.FirstOrdinal + lane.Count)); ordinal++) {
                    if (!rows[ordinal]) { rows[ordinal] = true; written?.Add(item: ordinal); }
                }

                continue;
            }

            var row = m_layout.RowOf(
                column: entry.Column,
                index: entry.Index
            );

            // A fenced arena flags the rows its fence admits alone, as every feed of it does.
            if ((row >= 0) && !rows[row] && ((m_admitted is not { } admitted) || BitWords.Contains(index: row, words: admitted))) {
                rows[row] = true;
                written?.Add(item: row);
            }
        }
    }
    /// <summary>Closes the innermost open scope, restoring every column position it wrote to what it overwrote,
    /// most recent write first, and releasing keys first interned within the scope.</summary>
    /// <param name="mark">The mark <see cref="BeginScope"/> returned.</param>
    /// <exception cref="InvalidOperationException">No scope is open, or <paramref name="mark"/> does not close the
    /// innermost one.</exception>
    public void Rewind(int mark) {
        m_journal.EnsureCloses(mark: mark);

        // As Commit: a rewind names no row and answers nothing, and restores every row the scope wrote.
        var admitted = m_admitted;

        m_admitted = null;
        try {
            RewindScope(mark: mark);
        } finally {
            m_admitted = admitted;
        }
    }
    private void RewindScope(int mark) {
        m_journal.UndoParticipants();

        var epoch = ++m_reindexEpoch;

        m_reindexCount = 0;

        for (var index = (m_journal.Length - 1); (index >= mark); index--) {
            var entry = m_journal[index];

            m_restoreJournalLimit = index;
            Restore(entry: entry, components: ((entry.Column == ArenaColumn.Vector) ? m_journal.Components(entry: entry) : default));
            m_restoreJournalLimit = -1;
            if (!IsHeldCellColumn(column: entry.Column)) { MovePolicyGeneration(row: m_layout.RowOf(column: entry.Column, index: entry.Index)); }
            BumpGeneration(
                column: entry.Column,
                index: entry.Index
            );
            MarkReindex(
                column: entry.Column,
                epoch: epoch,
                index: entry.Index
            );
        }

        // The key-to-slot index is derived from the membership columns rather than journalled, so every row whose
        // membership the rewind restored rebuilds it from the restored keys.
        for (var index = 0; (index < m_reindexCount); index++) {
            var rowOrdinal = m_reindexRow[index];

            Reindex(
                layout: m_layout[rowOrdinal],
                rowOrdinal: rowOrdinal
            );
        }

        m_reindexCount = 0;
        m_keys.Rewind(count: m_keyMarks[(m_journal.Scopes - 1)]);
        m_journal.RewindScope(mark: mark);
    }

    private static ulong TouchKey(ArenaColumn column, int index) => ((((ulong)(byte)column) << 32) | ((uint)index));

    private int FindTouched(ArenaColumn column, int index, bool useMap) {
        if (useMap) {
            return (m_touchedPositions.TryGetValue(key: TouchKey(column: column, index: index), value: out var pos) ? pos : -1);
        }

        var col = ((byte)column);

        for (var i = 0; (i < m_touchedCount); i++) {
            if ((m_touchedColumn[i] == col) && (m_touchedIndex[i] == index)) {
                return i;
            }
        }
        return -1;
    }

    internal bool TouchedDiffers(ArenaColumn column, int index) {
        var pos = FindTouched(column: column, index: index, useMap: (m_touchedPositions.Count > 0));

        return ((pos >= 0) && m_touchedDiffers[pos]);
    }

    internal void ClearTouched() {
        m_touchedCount = 0;
        if (m_touchedPositions.Count > 0) {
            m_touchedPositions.Clear();
        }
    }

    private void AddTouched(int slot, ArenaColumn column, int index) {
        if (m_touchedCount == m_touchedSlot.Length) {
            var size = (m_touchedSlot.Length * 2);

            Array.Resize(
                array: ref m_touchedColumn,
                newSize: size
            );
            Array.Resize(
                array: ref m_touchedIndex,
                newSize: size
            );
            Array.Resize(
                array: ref m_touchedSlot,
                newSize: size
            );
            Array.Resize(
                array: ref m_touchedDiffers,
                newSize: size
            );
            Array.Resize(
                array: ref m_touchedMemberKeyBefore,
                newSize: size
            );
        }

        m_touchedColumn[m_touchedCount] = ((byte)column);
        m_touchedIndex[m_touchedCount] = index;
        m_touchedSlot[m_touchedCount] = slot;
        m_touchedCount++;
    }
    private void MarkReindex(ArenaColumn column, long epoch, int index) {
        if (column is not (ArenaColumn.MemberKey or ArenaColumn.MemberCount)) {
            return;
        }

        var row = m_layout.RowOf(
            column: column,
            index: index
        );

        if (
            (row < 0) ||
            m_catalog.IsPoolRow(rowOrdinal: row) ||
            (m_reindexStamp[row] == epoch)
        ) {
            return;
        }

        m_reindexStamp[row] = epoch;
        m_reindexRow[m_reindexCount] = row;
        m_reindexCount++;
    }
    // The rows one column position belongs to, as a run of catalog ordinals: the row that owns the position, none for
    // a position no row owns, or every descriptor of a lane for a roster bit, which belongs to the whole lane (joining
    // or leaving changes what every slot of that lane answers).
    private (int First, int Count) RowsOf(ArenaColumn column, int index) {
        if (column == ArenaColumn.LaneRoster) {
            var lane = LaneOfRoster(rosterIndex: index);

            return (lane.FirstOrdinal, lane.Count);
        }

        var row = m_layout.RowOf(
            column: column,
            index: index
        );

        return ((row < 0) ? (0, 0) : (row, 1));
    }
    // Whether a column holds what one held cell carries (its value, clock, behaviour or observation stamp): a write to
    // it leaves the row's members, their order, its cursors and every cell's audience as they were.
    private static bool IsHeldCellColumn(ArenaColumn column) => (column is ArenaColumn.Number or ArenaColumn.Text or ArenaColumn.Vector or
        ArenaColumn.ClockEpochTick or ArenaColumn.ClockEpochEngineTick or ArenaColumn.ClockY0 or
        ArenaColumn.ClockV0 or ArenaColumn.ClockSubstepTicks or ArenaColumn.ClockSet or
        ArenaColumn.Behavior or ArenaColumn.Observation);
    private void BumpGeneration(ArenaColumn column, int index) {
        var (first, count) = RowsOf(column: column, index: index);
        var changesPositions = IsLinkColumn(column) || (column == ArenaColumn.MemberCount);

        for (var row = first; (row < (first + count)); row++) {
            if (changesPositions) { m_positionGenerations[row]++; }
            var before = m_rowGenerations[row]++;

            if (m_laneTouches.Length != 0) { NoteLaneTouch(row: row, column: column, index: index); }
            if (m_boardPlanes.Length != 0) { NoteBoardPlanes(row: row, column: column, index: index, before: before); }
            BumpNestedGenerations(row: row);
        }
    }
    // A row whose clock nests on another reads that row's line at every live read, so whatever moves the parent's
    // storage moves what the nested row answers at the same clocks: its generation moves too, through every depth. A
    // write that moves the line settles the nested rows itself (SettleNested); a load, a restore or a projection import
    // of the parent alone reaches them only here.
    private void BumpNestedGenerations(int row, int depth = 0) {
        if (depth >= StateAdvance.MaxNestingDepth) { return; }
        foreach (var child in m_catalog.NestedClocks(rowOrdinal: row)) {
            m_rowGenerations[child]++;
            BumpNestedGenerations(depth: (depth + 1), row: child);
        }
    }
    // previousMemberKey is what a MemberKey position held before the change (-1 for a free slot), which names the key
    // that left; it is read for no other column.
    private void MarkVersion(ArenaColumn column, int index, long previousMemberKey) {
        if (column == ArenaColumn.LaneRoster) {
            var lane = LaneOfRoster(rosterIndex: index);

            for (var ordinal = lane.FirstOrdinal; (ordinal < (lane.FirstOrdinal + lane.Count)); ordinal++) {
                MarkRowVersion(rowOrdinal: ordinal);
            }

            return;
        }

        var row = m_layout.RowOf(
            column: column,
            index: index
        );

        if (row >= 0) {
            MarkRowVersion(changesRecorded: true, rowOrdinal: row);
            // A value/clock write retains its key. Membership, order and policy writes may remove an old readable
            // key, so their carrier names the whole row rather than trying to classify the key after deletion.
            if (IsHeldCellColumn(column: column)) {
                // A write to a slot no member holds once the commit lands (a removal clearing its cell) names no cell;
                // the member that left is named by its own MemberKey move.
                var key = KeyAtSlot(layout: m_layout[row], slot: index);

                NoteChange(kind: (key.IsValid ? ArenaCellMoveKind.Cell : ArenaCellMoveKind.Slots), key: key, row: row);
            } else if (column == ArenaColumn.MemberKey) {
                // The slot's key before and after: the one that left, the one that joined, or both when a freed slot
                // was taken again in the same commit. The row takes its one disclosure mark either way; the second key
                // reaches the move readers on a move of its own.
                var left = ((previousMemberKey >= 0L) ? m_keys.KeyAt(ordinal: ((int)previousMemberKey)) : default);
                var joined = ((m_memberKeys[index] >= 0) ? m_keys.KeyAt(ordinal: m_memberKeys[index]) : default);

                MarkDisclosureRow(kind: ArenaCellMoveKind.Member, member: (left.IsValid ? left : joined), row: row);
                if (left.IsValid && joined.IsValid) { NoteChange(kind: ArenaCellMoveKind.Member, key: joined, row: row); }
            } else {
                var (kind, member) = MembershipMove(column: column, index: index, row: row);

                MarkDisclosureRow(kind: kind, member: member, row: row);
            }
        }
    }
    // What a change beyond a held cell's value and its slot's key tells a move reader. Every way a key joins or leaves
    // a member row writes its slot's MemberKey (an insert stores the key, a removal and a row clear write -1, a pool
    // claim or release writes it too), and a value appearing or going away on a held member writes its Presence; so
    // with the MemberKey moves, the keys named here cover every member whose number the commit gave or took, and the
    // links, ends and count that move with them, or with a reorder, change no key's number.
    private (ArenaCellMoveKind Kind, CellKey Member) MembershipMove(ArenaColumn column, int index, int row) {
        switch (column) {
            case ArenaColumn.Presence:
                // A slot no member holds now held none before either, or its MemberKey move names the key that left.
                return ((KeyAtSlot(layout: m_layout[row], slot: index) is { IsValid: true } held)
                    ? (ArenaCellMoveKind.Member, held)
                    : (ArenaCellMoveKind.Slots, default));
            case ArenaColumn.NextSlot or ArenaColumn.PreviousSlot or ArenaColumn.HeadSlot or ArenaColumn.TailSlot or ArenaColumn.MemberCount:
                return (ArenaCellMoveKind.Slots, default);
            default:
                return (ArenaCellMoveKind.Row, default);
        }
    }
    private void MarkRowVersion(int rowOrdinal, bool changesRecorded = false) {
        m_deliveryRows[rowOrdinal] = true;
        if (!changesRecorded) { MarkDisclosureRow(row: rowOrdinal); }
        if (m_rowChangeStamp[rowOrdinal] != m_changeEpoch) {
            m_rowChangeStamp[rowOrdinal] = m_changeEpoch;
            BumpRowVersion(changesRecorded: true, rowOrdinal: rowOrdinal);
        }
    }
    // The one door for a commit that changes a row beyond a held cell's value, clock, behaviour or observation stamp:
    // the window's carrier names the whole row, the disclosure index is owed a rebuild, and the row's structure
    // version takes a value no row has held.
    private void MarkDisclosureRow(int row, ArenaCellMoveKind kind = ArenaCellMoveKind.Row, CellKey member = default) {
        NoteChange(kind: kind, key: member, row: row);
        DisclosureRevision++;
        MovePolicyGeneration(row: row);
        if (row >= m_rowStructures.Length) { Array.Resize(array: ref m_rowStructures, newSize: Math.Max(val1: (row + 1), val2: m_layout.RowCount)); }
        m_rowStructures[row] = ++m_structureClock;
    }

    private ulong[] m_rowStructures = [];
    private ulong m_structureClock;

    /// <summary>Returns a row's structure version: a value that changes on every commit that leaves the row different
    /// in anything but a held cell's value, clock, behaviour or observation stamp (its members, their order, a cursor,
    /// a drawn mask, a cell's audience), and whenever every version restarts at once. While it stands the row holds
    /// the same cells in the same order. No two moves, of any row, give the same value.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <returns>The structure version; zero for a row no such commit has reached.</returns>
    public ulong RowStructureVersion(int rowOrdinal) {
        Admit(rowOrdinal: rowOrdinal);

        return ((((uint)rowOrdinal) < ((uint)m_rowStructures.Length)) ? m_rowStructures[rowOrdinal] : 0UL);
    }

    private bool[] m_deliveryRows = [];

    /// <summary>The committed key changes carried with <see cref="CopyChangedRows"/>. Cleared by that method when
    /// it consumes a publication; a caller needing the keys copies them before consuming the rows.</summary>
    public ArenaChangedKeys ChangedKeys {
        get {
            // The carrier names every row's changed keys, so a fenced arena hands it to no one.
            AdmitStore();

            return m_changedKeys;
        }
    }
    private readonly ArenaChangedKeys m_changedKeys = new();

    /// <summary>Gets a counter that moves on every committed change to a row beyond a held cell's value, clock,
    /// behaviour or observation stamp: its members, their order, a cursor, a cell's audience.</summary>
    public long DisclosureRevision { get; private set; }

    /// <summary>Gets a counter that moves whenever what the arena's audience policies are can change: a write to a
    /// cell's own audience, or to the members, order or cursors of a row whose cells can carry one, whether committed,
    /// inside an open scope or put back by a rewind; and whenever the arena adopts other rows. It never takes a value
    /// it held before, so a reading of the declared and cell policies, the zones that contain each row and the rows a
    /// policy reads its readers from, taken at one value, stands exactly while the value does, inside a scope as
    /// outside one. A write to a held cell's value, or to a row whose cells carry no audience, never moves it.</summary>
    public long PolicyGeneration { get; private set; }

    // The one place PolicyGeneration moves for a row: a row whose storage carries no cell audience holds no policy
    // beyond its declaration's, which only an adoption (ResetRowVersions) changes.
    private void MovePolicyGeneration(int row) {
        if (m_layout.HasColumn(row: row, column: ArenaColumn.Visibility)) { PolicyGeneration++; }
    }

    /// <summary>Copies rows reached by committed journal positions, and optionally clears the delivery marks.</summary>
    public void CopyChangedRows(Span<bool> rows, bool clear = false) {
        AdmitStore();
        for (var i = 0; (i < Math.Min(val1: rows.Length, val2: m_deliveryRows.Length)); i++) {
            rows[i] |= m_deliveryRows[i];
            if (clear) { m_deliveryRows[i] = false; }
        }
        if (clear) { m_changedKeys.Clear(); }
    }

    // Reverse-walks the closing scope so the last entry seen for a position is the first write to it, whose
    // recorded value is therefore what the position held when the scope opened.
    private void SettleVersions(int mark) {
        if (m_journal.Length == mark) {
            return;
        }


        var epoch = ++m_changeEpoch;

        m_touchedCount = 0;
        if (m_touchedPositions.Count > 0) {
            m_touchedPositions.Clear();
        }

        var useMap = ((m_journal.Length - mark) > 16);

        for (var index = (m_journal.Length - 1); (index >= mark); index--) {
            var entry = m_journal[index];
            var slot = entry.Index;
            var pos = FindTouched(column: entry.Column, index: slot, useMap: useMap);

            if (pos < 0) {
                pos = m_touchedCount;
                AddTouched(
                    column: entry.Column,
                    index: slot,
                    slot: slot
                );
                if (useMap) {
                    m_touchedPositions[TouchKey(column: entry.Column, index: slot)] = pos;
                }
            }

            m_touchedDiffers[pos] = Differs(entry: entry);
            if (entry.Column == ArenaColumn.MemberKey) {
                // The last entry seen is the scope's first write, whose recorded key the slot held when it opened.
                m_touchedMemberKeyBefore[pos] = entry.Number;
            }
        }

        // Every row that took a change to anything but a number cell is marked before any version moves, so the
        // door the versions move through knows which rows changed in their numbers alone (SettleContent).
        EnsureContentRoom();
        for (var index = 0; (index < m_touchedCount); index++) {
            if (m_touchedDiffers[index]) {
                MarkContentOpaque(
                    column: ((ArenaColumn)m_touchedColumn[index]),
                    index: m_touchedIndex[index]
                );
            }
        }
        m_valueSettleEpoch = epoch;
        try {
            for (var index = 0; (index < m_touchedCount); index++) {
                if (m_touchedDiffers[index]) {
                    var column = ((ArenaColumn)m_touchedColumn[index]);

                    MarkVersion(
                        column: column,
                        index: m_touchedIndex[index],
                        previousMemberKey: ((column == ArenaColumn.MemberKey) ? m_touchedMemberKeyBefore[index] : -1L)
                    );
                }
            }
        } finally {
            m_valueSettleEpoch = -1L;
        }
    }
}
