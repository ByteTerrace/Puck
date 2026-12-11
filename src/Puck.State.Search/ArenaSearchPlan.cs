using System.Diagnostics.CodeAnalysis;
using Puck.Maths;

namespace Puck.State;

/// <summary>One search job's baked chance node addressed against a <see cref="StateCatalog"/>: the ply whose move
/// choice the job averages over instead of choosing, and the outcome table a caller bakes once from the row's own
/// declared generator.</summary>
/// <param name="RowOrdinal">The row a chosen outcome writes.</param>
/// <param name="AtDepth">Negamax: the absolute ply (0 = root) whose move choice is replaced. Tree: the 1-based
/// playout ply at which the playout draws instead of choosing a candidate.</param>
/// <param name="CellCount">How many cells the row has, in its own cell order.</param>
/// <param name="Outcomes">Every outcome's per-cell values, flattened outcome-major
/// (<c>outcome * CellCount + cell</c>).</param>
/// <param name="Weights">Every outcome's relative weight, one per stride of <paramref name="Outcomes"/>.</param>
public sealed record ArenaSearchChancePlan(int RowOrdinal, int AtDepth, int CellCount, long[] Outcomes, ulong[] Weights) {
    private ulong m_totalWeight;
    private Int128[]? m_expectedCellNumerators;
    private long[]? m_minCellValues;
    private long[]? m_maxCellValues;

    /// <summary>Gets the exact sum of <see cref="Weights"/> across all outcomes.</summary>
    public ulong TotalWeight {
        get {
            EnsureMoments();
            return m_totalWeight;
        }
    }
    /// <summary>Gets the exact weighted cell-value sum <c>sum_i Outcomes[i * CellCount + c] * Weights[i]</c> per cell
    /// in <see cref="Int128"/>, for closed-form linear expectation folding.</summary>
    public ReadOnlySpan<Int128> ExpectedCellNumerators {
        get {
            EnsureMoments();
            return Volatile.Read(location: ref m_expectedCellNumerators)!;
        }
    }
    /// <summary>Gets the minimum value each cell takes across every outcome, a zero-weight one included, since a walk
    /// that enumerates the outcomes applies and scores each of them.</summary>
    public ReadOnlySpan<long> MinCellValues {
        get {
            EnsureMoments();
            return m_minCellValues!;
        }
    }
    /// <summary>Gets the maximum value each cell takes across every outcome, a zero-weight one included.</summary>
    public ReadOnlySpan<long> MaxCellValues {
        get {
            EnsureMoments();
            return m_maxCellValues!;
        }
    }

    private void EnsureMoments() {
        if (Volatile.Read(location: ref m_expectedCellNumerators) is not null) { return; }

        var cells = CellCount;
        var numerators = new Int128[cells];
        var mins = new long[cells];
        var maxs = new long[cells];
        var total = 0UL;

        mins.AsSpan().Fill(value: long.MaxValue);
        maxs.AsSpan().Fill(value: long.MinValue);

        for (var i = 0; (i < Weights.Length); ++i) {
            var w = Weights[i];
            var baseIndex = (i * cells);

            total += w;

            for (var c = 0; (c < cells); ++c) {
                var v = Outcomes[(baseIndex + c)];

                numerators[c] += (((Int128)v) * w);
                mins[c] = Math.Min(val1: mins[c], val2: v);
                maxs[c] = Math.Max(val1: maxs[c], val2: v);
            }
        }

        m_totalWeight = total;
        m_minCellValues = mins;
        m_maxCellValues = maxs;
        Volatile.Write(location: ref m_expectedCellNumerators, value: numerators);
    }
}
/// <summary>One search job's plan addressed against a <see cref="StateCatalog"/>: every row it reads or writes is a
/// catalog ordinal and every cell a <see cref="CellKey"/>, so the walk resolves no name while it runs. The candidate
/// shapes stay <see cref="SearchShapePlan"/>s, whose enumeration order and per-shape candidate count the walk reads
/// unchanged; <paramref name="CodeOrdinals"/> carries each shape's resolved codes row, one entry per shape, at
/// <c>-1</c> for a shape that promotes nothing.</summary>
/// <param name="Name">The stable job name, for its status and refusals.</param>
/// <param name="TokensOrdinal">The keyed row whose cells are the tokens and whose values are the cells they stand
/// on.</param>
/// <param name="Topology">The board's topology, or <see langword="null"/> for a job over
/// <paramref name="ZoneOrdinals"/>.</param>
/// <param name="ZoneOrdinals">The ordered zone rows, in authored order; empty for a board job.</param>
/// <param name="CellCount">How many cells the job has: the board's, or the zone count.</param>
/// <param name="TurnOrdinal">The slot row whose change marks an accepted relocation.</param>
/// <param name="VerdictOrdinal">The slot row the judge writes its verdict into.</param>
/// <param name="Off">The token value meaning off the board.</param>
/// <param name="Nodes">The most candidates judged per step, whatever the allowance leaves.</param>
/// <param name="Work">What a step may spend on the job and what each unit of its walk costs.</param>
/// <param name="Depth">How many plies the job searches ahead.</param>
/// <param name="Scored">Whether the job compares plies by a score; a scored job's judge reads one.</param>
/// <param name="Shapes">The candidate shapes, in declared order.</param>
/// <param name="CodeOrdinals">Each shape's codes row ordinal, or <c>-1</c>.</param>
/// <param name="BestOrdinal">The best-move output row, or <c>-1</c>.</param>
/// <param name="LegalOrdinal">The row keyed by <paramref name="TokensOrdinal"/> receiving each token's
/// accepted-cell bitmask, or <c>-1</c>.</param>
/// <param name="ReachOrdinal">The board row painted with the held token's accepted destinations, or
/// <c>-1</c>.</param>
/// <param name="HeldOrdinal">The slot row naming the token the reach output paints for, or <c>-1</c>.</param>
/// <param name="CountsOrdinal">The row keyed by <paramref name="TokensOrdinal"/> receiving each token's
/// accepted-candidate count, or <c>-1</c>.</param>
/// <param name="Accept">The verdict value that accepts a candidate.</param>
/// <param name="Method">How the job compares plies by its score.</param>
/// <param name="Iterations">The tree iterations a <see cref="SearchMethod.MonteCarlo"/> job runs.</param>
/// <param name="Chance">The job's baked chance node, or <see langword="null"/> for a job with none.</param>
/// <param name="ScoresOrdinal">The keyed row holding one score per seat, in the turn row's own ordinal order, or
/// <c>-1</c>; a level maximizes the mover seat's own entry rather than negating the reply.</param>
/// <param name="DrawSeed">The master seed a <see cref="SearchMethod.MonteCarlo"/> job's draw stream starts from; each job
/// draws on the <see cref="Puck.Maths.Pcg32XshRr"/> stream its ordinal among the installed jobs selects.</param>
/// <param name="EnabledOrdinal">The enabling slot, or -1 for always enabled.</param>
/// <param name="RevisionOrdinal">The position revision slot copied into the best output, or -1.</param>
public sealed record ArenaSearchPlan(
    string Name,
    int TokensOrdinal,
    CompiledTopology? Topology,
    int[] ZoneOrdinals,
    int CellCount,
    int TurnOrdinal,
    int VerdictOrdinal,
    long Off,
    int Nodes,
    SearchWork Work,
    int Depth,
    bool Scored,
    SearchShapePlan[] Shapes,
    int[] CodeOrdinals,
    int BestOrdinal = -1,
    int LegalOrdinal = -1,
    int ReachOrdinal = -1,
    int HeldOrdinal = -1,
    int CountsOrdinal = -1,
    long Accept = 1L,
    SearchMethod Method = SearchMethod.Negamax,
    int Iterations = 0,
    ArenaSearchChancePlan? Chance = null,
    int ScoresOrdinal = -1,
    ulong DrawSeed = 0UL,
    int EnabledOrdinal = -1,
    int RevisionOrdinal = -1
) {
    // A CellKey is an address word and its key table's reference.
    private const long KeyBytes = (sizeof(ulong) + sizeof(ulong));
    // A ply's record: seven 64-bit words (window, entry, base turn, best, beta, chance weight, key), the 128-bit chance
    // sum, six 32-bit cursors and best-move fields, and the reference to its seat vector (ArenaSearch.Level).
    internal const long LevelBytes = ((7 * sizeof(long)) + 16 + (6 * sizeof(int)) + sizeof(ulong));

    /// <summary>Gets the most cells the tokens row can hold, read from declarations, which the job's per-token state is
    /// sized within.</summary>
    public required int TokenCapacity { get; init; }
    /// <summary>Gets the most cells the per-seat scores row can hold, read from declarations, or zero.</summary>
    public required int SeatCapacity { get; init; }
    /// <summary>Gets how many transposition entries the job keeps (<see cref="SearchCapacity.TranspositionEntriesOf"/>).</summary>
    public int TranspositionEntries => SearchCapacity.TranspositionEntriesOf(
        chanceAtDepth: (Chance?.AtDepth ?? -1),
        depth: Depth,
        method: Method,
        perSeat: (ScoresOrdinal >= 0),
        scored: Scored
    );
    /// <summary>Gets how many nodes the job's tree pool holds (<see cref="SearchCapacity.TreeNodesOf"/>).</summary>
    public int TreeNodes => SearchCapacity.TreeNodesOf(method: Method, iterations: Iterations);
    /// <summary>Gets how many journal scopes the job may hold open at once: a move and a chance draw a ply, and the
    /// playout a tree job holds beneath its path.</summary>
    public int ScopeCapacity => ((2 * Depth) + 4);
    /// <summary>Gets the bytes the job holds resident, at the sizes this plan sets: its transposition table and tree
    /// pool, its per-token outputs and keys at <see cref="TokenCapacity"/>, its ply records and seat vectors at
    /// <see cref="SeatCapacity"/>, its scope cursors and move-reach bitsets, and its reach and chance keys. Object
    /// headers and the per-row input stamp (bounded by <see cref="SearchWork.Upkeep"/>, which folds every row it
    /// stamps) are not counted.</summary>
    /// <remarks>A function of the plan alone, so admitting a job set never reads the arena's state.</remarks>
    public long ResidentBytes {
        get {
            var cellWords = (long)BitWords.WordsFor(members: CellCount);
            var levels = Math.Max(val1: 0, val2: (Depth - 1));
            var reach = Shapes.Any(static shape => shape.Moves is not null);
            var perToken = ((2L * sizeof(long)) + KeyBytes + ((ReachOrdinal >= 0) ? (cellWords * sizeof(long)) : 0L));
            var nodes = TreeNodes;

            return (
                (TokenCapacity * perToken) +
                ((levels + 1L) * LevelBytes) + (((levels + 1L) * sizeof(long)) * SeatCapacity) + (KeyBytes * SeatCapacity) +
                ((4L * sizeof(int)) * ScopeCapacity) +
                (reach ? ((ScopeCapacity + 1L) * (sizeof(ulong) + (2L * cellWords * sizeof(ulong)))) : 0L) +
                (((ReachOrdinal >= 0) && (Topology is not null)) ? (KeyBytes * CellCount) : 0L) +
                (KeyBytes * (Chance?.CellCount ?? 0)) +
                (((long)TranspositionEntries) * SearchCapacity.TranspositionEntryBytes) +
                ((nodes > 0) ? ((((long)nodes) * SearchCapacity.TreeNodeBytes) + (sizeof(int) * (Depth + 2L))) : 0L)
            );
        }
    }

    /// <summary>Every row that can affect a candidate, its judgement, its score or its published metadata.</summary>
    public int[] Dependencies(IReadOnlyList<int> judgeRows) => new[] {
        TokensOrdinal, TurnOrdinal, VerdictOrdinal, ScoresOrdinal, Chance?.RowOrdinal ?? -1,
        HeldOrdinal, RevisionOrdinal, EnabledOrdinal
    }.Concat(ZoneOrdinals).Concat(CodeOrdinals).Concat(judgeRows).Where(row => row >= 0).Distinct().Order().ToArray();

    /// <summary>The rows that receive the search's derived results.</summary>
    public int[] Outputs() => new[] { BestOrdinal, LegalOrdinal, ReachOrdinal, CountsOrdinal }.Where(row => row >= 0).Distinct().ToArray();

    private static bool TryRow(StateCatalog catalog, string job, string? name, out int ordinal, out string reason) {
        ordinal = -1;
        reason = string.Empty;

        if (name is null) {
            return true;
        }

        if (!catalog.TryResolve(
            handle: out var handle,
            lane: StateLane.Document,
            name: name
        )) {
            reason = $"search '{job}' names row '{name}', which the catalog does not declare";

            return false;
        }
        if (catalog.Descriptors[handle.Ordinal].Generated) {
            reason = $"search '{job}' names generated row '{name}', which is engine-owned storage and cannot be authored as a search row";

            return false;
        }

        ordinal = handle.Ordinal;

        return true;
    }

    /// <summary>Resolves a name-addressed plan against a catalog's authored rows into an ordinal-addressed one.
    /// Generated storage rows are engine-owned and cannot be named by a plan.</summary>
    /// <param name="plan">The name-addressed plan.</param>
    /// <param name="catalog">The catalog whose ordinals address the arena.</param>
    /// <param name="resolved">The ordinal-addressed plan on success; otherwise <see langword="null"/>.</param>
    /// <param name="reason">Why the plan was refused, or empty on success.</param>
    /// <param name="drawSeed">The master seed a <see cref="SearchMethod.MonteCarlo"/> job's draw stream starts from.</param>
    /// <returns><see langword="true"/> when every named row resolved and the plan carries nothing the arena walk
    /// does not run.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="plan"/> or <paramref name="catalog"/> is
    /// <see langword="null"/>.</exception>
    public static bool TryResolve(SearchPlan plan, StateCatalog catalog, [NotNullWhen(true)] out ArenaSearchPlan? resolved, out string reason, ulong drawSeed = 0UL) {
        ArgumentNullException.ThrowIfNull(argument: catalog);
        ArgumentNullException.ThrowIfNull(argument: plan);
        resolved = null;

        if (
            (plan.Scores is not null) &&
            plan.Scored
        ) {
            reason = $"search '{plan.Name}' declares both a score and per-seat scores, and a level folds one of them";

            return false;
        }
        if (
            (plan.Scores is not null) &&
            (plan.Method == SearchMethod.MonteCarlo)
        ) {
            reason = $"search '{plan.Name}' declares per-seat scores, which a tree job's alternating-sign backpropagation does not fold";

            return false;
        }
        if (
            !TryRow(catalog: catalog, job: plan.Name, name: plan.Enabled, ordinal: out var enabled, reason: out reason) ||
            !TryRow(catalog: catalog, job: plan.Name, name: plan.Revision, ordinal: out var revision, reason: out reason) ||
            !TryRow(
            catalog: catalog,
            job: plan.Name,
            name: plan.Tokens,
            ordinal: out var tokens,
            reason: out reason
        ) ||
            !TryRow(
            catalog: catalog,
            job: plan.Name,
            name: plan.Turn,
            ordinal: out var turn,
            reason: out reason
        ) ||
            !TryRow(
            catalog: catalog,
            job: plan.Name,
            name: plan.Verdict,
            ordinal: out var verdict,
            reason: out reason
        ) ||
            !TryRow(
            catalog: catalog,
            job: plan.Name,
            name: plan.Best,
            ordinal: out var best,
            reason: out reason
        ) ||
            !TryRow(
            catalog: catalog,
            job: plan.Name,
            name: plan.Legal,
            ordinal: out var legal,
            reason: out reason
        ) ||
            !TryRow(
            catalog: catalog,
            job: plan.Name,
            name: plan.Reach,
            ordinal: out var reach,
            reason: out reason
        ) ||
            !TryRow(
            catalog: catalog,
            job: plan.Name,
            name: plan.Held,
            ordinal: out var held,
            reason: out reason
        ) ||
            !TryRow(
            catalog: catalog,
            job: plan.Name,
            name: plan.Counts,
            ordinal: out var counts,
            reason: out reason
        ) ||
            !TryRow(
            catalog: catalog,
            job: plan.Name,
            name: plan.Scores,
            ordinal: out var scores,
            reason: out reason
        ) ||
            !TryRow(
            catalog: catalog,
            job: plan.Name,
            name: plan.Chance?.Row,
            ordinal: out var chance,
            reason: out reason
        )
        ) {
            return false;
        }

        var zones = new int[plan.Zones.Length];

        for (var index = 0; (index < zones.Length); index++) {
            if (!TryRow(
                catalog: catalog,
                job: plan.Name,
                name: plan.Zones[index],
                ordinal: out zones[index],
                reason: out reason
            )) {
                return false;
            }
        }

        if (plan.Topology is null) {
            foreach (var shape in plan.Shapes) {
                if (shape.Kind is (SearchShapeKind.Jump or SearchShapeKind.Tandem)) {
                    reason = $"search '{plan.Name}' declares a {shape.Kind} shape, which walks a board's topology, over a job that names no board";

                    return false;
                }
            }
        }

        var codes = new int[plan.Shapes.Length];

        for (var index = 0; (index < codes.Length); index++) {
            if (!TryRow(
                catalog: catalog,
                job: plan.Name,
                name: plan.Shapes[index].Codes,
                ordinal: out codes[index],
                reason: out reason
            )) {
                return false;
            }
        }

        resolved = new ArenaSearchPlan(
            Name: plan.Name,
            TokensOrdinal: tokens,
            Topology: plan.Topology,
            ZoneOrdinals: zones,
            CellCount: plan.CellCount,
            TurnOrdinal: turn,
            VerdictOrdinal: verdict,
            Off: plan.Off,
            Nodes: plan.Nodes,
            Work: plan.Work,
            Depth: plan.Depth,
            Scored: plan.Scored,
            Shapes: plan.Shapes,
            CodeOrdinals: codes,
            Accept: plan.Accept,
            BestOrdinal: best,
            Chance: ((plan.Chance is { } declared)
                ? new ArenaSearchChancePlan(
                    AtDepth: declared.AtDepth,
                    CellCount: declared.CellCount,
                    Outcomes: declared.Outcomes,
                    RowOrdinal: chance,
                    Weights: declared.Weights
                )
                : null),
            CountsOrdinal: counts,
            DrawSeed: drawSeed,
            HeldOrdinal: held,
            Iterations: plan.Iterations,
            LegalOrdinal: legal,
            Method: plan.Method,
            ReachOrdinal: reach,
            EnabledOrdinal: enabled,
            RevisionOrdinal: revision,
            ScoresOrdinal: scores
        ) {
            SeatCapacity = plan.SeatCapacity,
            TokenCapacity = plan.TokenCapacity,
        };
        reason = string.Empty;

        return true;
    }
}
