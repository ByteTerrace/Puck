using Puck.Maths;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Puck.State;

public sealed partial class StateArena {
    // The rows the installed fence admits, a bit a catalog ordinal, or null while no fence is installed: the one field
    // every row-taking member reads first (Admit).
    private ulong[]? m_admitted;
    private ArenaFence? m_fence;
    private bool m_fenceFaulted;
    // Each fence's rows over the declarations this arena holds now; an adoption of other declarations forgets them and
    // takes a new epoch, which a fence's own newest resolution is checked against.
    private readonly Dictionary<ArenaFence, ulong[]> m_fenceMasks = new(comparer: ReferenceEqualityComparer.Instance);
    private object m_fenceEpoch = new();
    private Func<int, FenceRow?>? m_fenceDeclared;

    /// <summary>Gets the fence the arena serves rows under, or <see langword="null"/> when it serves every row.</summary>
    public ArenaFence? Fence => m_fence;
    /// <summary>Gets a value indicating whether the arena has refused a row since the latch was last taken
    /// (<see cref="TakeFenceFault"/>). A door reads it before it lets anything decided under its fence be committed,
    /// so a refusal counts even when a handler between the arena and the door swallowed its exception.</summary>
    public bool FenceFaulted => m_fenceFaulted;

    /// <summary>Installs a fence, or lifts the one installed, and answers what it replaced. While a fence is installed,
    /// every member of the arena that names a row (by ordinal, in a set, through a pool, an instance handle or an undo
    /// group) serves it, for reading or for writing, only when the fence admits every row named
    /// (<see cref="ArenaFence"/>); a member that reads or replaces the whole store serves nothing; and a refusal throws
    /// <see cref="StateFenceException"/> before anything is read or written and latches <see cref="FenceFaulted"/>.
    /// Members that name no row (the journal's scopes, the move sequence and feeds, the key table, the catalog and the
    /// layout) are not judged: they are what a scheduler and a host keep their books by, never a row's content.</summary>
    /// <param name="fence">The fence to install, or <see langword="null"/> to serve every row.</param>
    /// <returns>The fence replaced, which the caller installs again when its own work ends.</returns>
    /// <remarks>One evaluation holds the arena at a time (a host serves no other reader while its tick runs), so
    /// installations nest as a stack: each door puts back what it found. The latch outlives an exchange.</remarks>
    public ArenaFence? ExchangeFence(ArenaFence? fence) {
        var previous = m_fence;

        m_fence = fence;
        m_admitted = fence?.Resolve(
            catalog: m_catalog,
            declared: (m_fenceDeclared ??= FenceDeclaration),
            epoch: m_fenceEpoch,
            held: m_fenceMasks
        );

        return previous;
    }
    /// <summary>Reads <see cref="FenceFaulted"/> and clears it: what a door does as its work under a fence ends.</summary>
    /// <returns><see langword="true"/> when the arena refused a row since the latch was last taken.</returns>
    public bool TakeFenceFault() {
        var faulted = m_fenceFaulted;

        m_fenceFaulted = false;

        return faulted;
    }
    /// <summary>Returns whether a fence admits a row over this arena's declarations, without installing it.</summary>
    /// <param name="fence">The fence.</param>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <returns><see langword="true"/> when the arena would serve the row under the fence; <see langword="false"/> for
    /// an ordinal that names no row.</returns>
    public bool FenceAdmits(ArenaFence fence, int rowOrdinal) {
        ArgumentNullException.ThrowIfNull(argument: fence);

        return BitWords.Contains(
            index: rowOrdinal,
            words: fence.Resolve(catalog: m_catalog, declared: (m_fenceDeclared ??= FenceDeclaration), epoch: m_fenceEpoch, held: m_fenceMasks)
        );
    }

    // The declarations a fence is judged over: this arena's own rows and layout, which a redeclared policy reaches
    // without a new catalog (RestrictingZones holds the same reason).
    private FenceRow? FenceDeclaration(int rowOrdinal) {
        if ((((uint)rowOrdinal) >= ((uint)m_catalog.Count)) || (m_catalog.Descriptors[rowOrdinal] is not { Lane: StateLane.Document } descriptor) ||
            (((uint)descriptor.LaneOrdinal) >= ((uint)m_rows.Count))) {
            return null;
        }

        return new FenceRow(CellPolicies: DeclaresCellVisibility(rowOrdinal: rowOrdinal), Shape: m_rows[descriptor.LaneOrdinal]);
    }
    // Forgets every fence's rows when the arena adopts other declarations.
    private void ForgetFenceMasks() {
        m_fenceMasks.Clear();
        m_fenceEpoch = new object();
        if (m_fence is { } fence) {
            m_admitted = fence.Resolve(catalog: m_catalog, declared: (m_fenceDeclared ??= FenceDeclaration), epoch: m_fenceEpoch, held: m_fenceMasks);
        }
    }

    // The fence's door for one named row: the first statement of every member that serves a row. An ordinal that names
    // no row passes, and the member answers as it does for one.
    [MethodImpl(methodImplOptions: MethodImplOptions.AggressiveInlining)]
    private void Admit(int rowOrdinal) {
        if (m_admitted is { } admitted) {
            AdmitFenced(admitted: admitted, rowOrdinal: rowOrdinal);
        }
    }
    [MethodImpl(methodImplOptions: MethodImplOptions.AggressiveInlining)]
    private void Admit(int first, int second) {
        if (m_admitted is { } admitted) {
            AdmitFenced(admitted: admitted, rowOrdinal: first);
            AdmitFenced(admitted: admitted, rowOrdinal: second);
        }
    }
    private void Admit(ReadOnlySpan<int> rows) {
        if (m_admitted is { } admitted) {
            foreach (var row in rows) {
                AdmitFenced(admitted: admitted, rowOrdinal: row);
            }
        }
    }
    private void Admit(CellSet rows) {
        if (m_admitted is not { } admitted) {
            return;
        }
        for (var row = 0; (row < rows.Length); row++) {
            if (rows.Contains(index: row)) {
                AdmitFenced(admitted: admitted, rowOrdinal: row);
            }
        }
    }
    // A pool is served whole: a handle resolves against its domain and generation rows, and a claim or a release
    // writes every field.
    private void AdmitPool(int poolOrdinal) {
        if ((m_admitted is not { } admitted) || (((uint)poolOrdinal) >= ((uint)m_catalog.Pools.Count))) {
            return;
        }

        var pool = m_catalog.Pools[poolOrdinal];

        AdmitFenced(admitted: admitted, rowOrdinal: pool.DomainRowOrdinal);
        AdmitFenced(admitted: admitted, rowOrdinal: pool.GenerationRowOrdinal);
        AdmitFenced(admitted: admitted, rowOrdinal: pool.LeftRowOrdinal);
        AdmitFenced(admitted: admitted, rowOrdinal: pool.RightRowOrdinal);
        foreach (var field in pool.Fields) {
            AdmitFenced(admitted: admitted, rowOrdinal: field.RowOrdinal);
        }
    }
    // A member that reads or replaces the whole store names every row, so a fenced arena serves it nothing.
    private void AdmitStore() {
        if (m_admitted is not null) {
            RefuseFence(rowOrdinal: -1);
        }
    }
    private void AdmitFenced(ulong[] admitted, int rowOrdinal) {
        if (BitWords.Contains(index: rowOrdinal, words: admitted) || (((uint)rowOrdinal) >= ((uint)m_catalog.Count))) {
            return;
        }
        RefuseFence(rowOrdinal: rowOrdinal);
    }
    [DoesNotReturn]
    private void RefuseFence(int rowOrdinal) {
        m_fenceFaulted = true;
        throw new StateFenceException(message: ((rowOrdinal < 0)
            ? $"the whole store is asked for while the arena serves only what the readers of '{m_fence?.Name}' may read"
            : $"state row '{m_catalog.Descriptors[rowOrdinal].Name}' is withheld from the readers of '{m_fence?.Name}', whom the evaluation in flight plays for"));
    }
}
