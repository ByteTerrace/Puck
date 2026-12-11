using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;
using Puck.Maths;

namespace Puck.State;

/// <summary>Hard bounds for a search runtime: what one job may declare (shapes, depth, candidates), what one job set
/// may hold resident and spend each tick, and the fixed magnitudes its search math never overflows.</summary>
/// <remarks>A job set is not bounded by how many jobs it holds but by what they cost: each job is priced from its
/// plan (<c>ArenaSearchPlan.ResidentBytes</c> and <see cref="SearchWork.Upkeep"/>), and the set is admitted only while
/// the sums stay inside <see cref="MaxResidentBytes"/> and <see cref="MaxUpkeepUnitsPerTick"/>.</remarks>
public static class SearchCapacity {
    /// <summary>The magnitude a terminal position (no accepted relocation) scores for the side to move, and the
    /// negamax search window's width — shifted down from <see cref="long.MaxValue"/> so a value repeatedly negated
    /// and compared across the deepest authored search never overflows.</summary>
    public const long TerminalScoreBound = (long.MaxValue >> 2);
    /// <summary>The most outcomes one <see cref="SearchChancePlan"/> may bake — the cross product of its row's own
    /// generator's domain across every one of the row's cells (two six-sided dice bakes 36).</summary>
    public const int MaxChanceOutcomes = 256;
    /// <summary>The most plies one job searches ahead. A ply is one level record and two open scopes; the walk
    /// holds them in arrays, so depth costs no machine stack.</summary>
    public const int MaxDepth = 64;
    /// <summary>The most tree iterations one job runs before it lands.</summary>
    public const int MaxIterations = 65_536;
    /// <summary>The most bytes one job set holds resident: every job's tables and working state at the sizes its plan
    /// sets, summed (<c>ArenaSearchPlan.ResidentBytes</c>). A quarter of one arena's own ceiling
    /// (<see cref="ArenaCapacity.MaxBytes"/>): a search is the arena's speculation, never a second world.</summary>
    public const long MaxResidentBytes = (ArenaCapacity.MaxBytes / 4L);
    /// <summary>The most work units every job's per-tick upkeep (its audience checks and input-stamp fold,
    /// <see cref="SearchWork.Upkeep"/>) may spend together in one tick. A tick also steps one job, within
    /// <see cref="MaxWorkUnitsPerStep"/> less that job's own upkeep, so the search lane of a tick is at most this plus
    /// <see cref="MaxWorkUnitsPerStep"/>, however many jobs a world declares.</summary>
    public const long MaxUpkeepUnitsPerTick = (1L << 18);
    /// <summary>The most move patterns one <c>relocate</c> shape declares; resolving a candidate tests each.</summary>
    public const int MaxMovePatterns = 64;
    /// <summary>The most offsets one move pattern steps along; resolving a candidate may walk each ray.</summary>
    public const int MaxMoveOffsets = 32;
    /// <summary>The work units one search step may spend: the search lane of a tick, apart from the rules' sheet and
    /// its calibrated time budget. A tick steps one job with work to do, so this is the most a tick
    /// spends walking, and every job is priced against it alone, less its own per-tick upkeep: no rule and no other
    /// job changes what one job may spend, so adding either never refuses an unrelated search.</summary>
    public const long MaxWorkUnitsPerStep = 1L << 20;
    /// <summary>The most relocations one job judges per tick, whatever its allowance leaves. A jump chain may
    /// enumerate no more candidates per token than this, which is what bounds how long a chain may be.</summary>
    public const int MaxNodesPerTick = 4_096;
    /// <summary>The most codes one <c>promote</c> shape offers; each multiplies the shape's candidates, which the
    /// node ceiling counts.</summary>
    public const int MaxPromotions = 16;
    /// <summary>The most candidate shapes one job declares; each adds its candidates to the walk, which the node
    /// ceiling counts.</summary>
    public const int MaxShapesPerJob = 16;
    /// <summary>The transposition table's entries for a job that keeps one (<see cref="TranspositionEntriesOf"/>): a
    /// power of two, indexed by the low bits of a position's frame hash. An entry is three eight-byte words
    /// (<see cref="TranspositionEntryBytes"/>), so a table is 192 KiB. A restart discards it by moving the job to its
    /// next generation (<see cref="TranspositionGenerations"/>).</summary>
    public const int TranspositionEntries = 8_192;
    /// <summary>The bytes one transposition entry holds: its key, its value and its meta word.</summary>
    public const int TranspositionEntryBytes = (3 * sizeof(long));
    /// <summary>The bytes one tree node holds across the pool's parallel arrays: nine 32-bit links, cursors and
    /// candidate fields, and the 64-bit visit count and value total.</summary>
    public const int TreeNodeBytes = ((9 * sizeof(int)) + (2 * sizeof(long)));
    /// <summary>The generations a job's transposition table cycles through before wrapping, each an entry's stamp: an
    /// entry is live only while its stamp is the job's current generation, so a restart discards the whole table by
    /// moving to the next one.</summary>
    public const int TranspositionGenerations = ushort.MaxValue;
    /// <summary>The entries a restart clears as it moves to the next generation: enough that the blocks of every
    /// generation together cover the table, so each entry is cleared before the generation that stored it comes round
    /// again.</summary>
    public const int TranspositionSweep = ((TranspositionEntries + (TranspositionGenerations - 1)) / TranspositionGenerations);
    /// <summary>The most tree nodes one MonteCarlo job's pool holds (<see cref="TreeNodesOf"/>), at
    /// <see cref="TreeNodeBytes"/> a node.</summary>
    public const int TreeNodes = 8_192;

    /// <summary>Returns how many transposition entries a job keeps: <see cref="TranspositionEntries"/> when its walk
    /// can store a value, otherwise none. A value is stored only for a ply below the root that a deeper ply was
    /// searched beneath, without a draw beneath it: that needs a two-sided score (one <c>score</c> under negamax, not
    /// per-seat scores), a depth of at least two, and no chance ply at the root or the first ply. A job without one
    /// never probes or stores, so holding no table changes nothing it lands.</summary>
    /// <param name="scored">Whether the job compares plies by one score its judge reads.</param>
    /// <param name="method">How the job compares plies.</param>
    /// <param name="perSeat">Whether the job folds per-seat scores (max-n).</param>
    /// <param name="depth">The plies the job searches ahead.</param>
    /// <param name="chanceAtDepth">The ply its chance node replaces, or a negative value for a job with none.</param>
    /// <returns>The entries, zero or <see cref="TranspositionEntries"/>.</returns>
    public static int TranspositionEntriesOf(bool scored, SearchMethod method, bool perSeat, int depth, int chanceAtDepth) => (
        scored && !perSeat && (method == SearchMethod.Negamax) && (depth >= 2) && ((chanceAtDepth < 0) || (chanceAtDepth >= 2))
            ? TranspositionEntries
            : 0
    );
    /// <summary>Returns how many nodes a job's tree pool holds: none for a negamax job, and for a MonteCarlo job one
    /// more than the iterations it runs (at least one), at most <see cref="TreeNodes"/>. The root is made when the tree
    /// starts and an iteration grows at most one node, so a tree never holds more and a pool of that size never fills
    /// before the last iteration ends, exactly as a pool of <see cref="TreeNodes"/> would not.</summary>
    /// <param name="method">How the job compares plies.</param>
    /// <param name="iterations">The tree iterations the job runs; a job runs at least one.</param>
    /// <returns>The nodes.</returns>
    public static int TreeNodesOf(SearchMethod method, int iterations) => ((method == SearchMethod.MonteCarlo)
        ? ((int)Math.Min(val1: TreeNodes, val2: (Math.Max(val1: 1L, val2: iterations) + 1L)))
        : 0
    );
}
/// <summary>How a job with a score compares plies.</summary>
[JsonConverter(typeof(StrictEnumConverter<SearchMethod>))]
public enum SearchMethod : byte {
    /// <summary>Iterative-deepening negamax with alpha-beta and a transposition table, the score read at the depth cap.</summary>
    Negamax,
    /// <summary>UCB1 Monte Carlo tree search over a bounded node pool with seeded playouts, the score read where no candidate is
    /// accepted or at the depth cap, the most-visited root move landed.</summary>
    MonteCarlo,
}
/// <summary>Which board-state change one candidate shape makes.</summary>
public enum SearchShapeKind : byte {
    /// <summary>One own token moves onto any other cell.</summary>
    Relocate,
    /// <summary>A token off the board enters an empty cell.</summary>
    Drop,
    /// <summary>The walked token steps two cells along a direction, over a token that leaves the board.</summary>
    Jump,
    /// <summary>One token relocates and its code changes to one of an authored list.</summary>
    Promote,
    /// <summary>The walked token and a second, fixed token relocate together.</summary>
    Tandem,
    /// <summary>The walked token, at one end of its ordered zone, moves onto another of the job's zones.</summary>
    Transfer,
}
/// <summary>One compiled move pattern a <see cref="SearchShapeKind.Relocate"/> shape's token may take: lattice offsets
/// it steps along, up to <see cref="Steps"/> times each, stopping at the first occupied cell (which it still reaches).
/// A relocation whose target no applicable pattern reaches is no candidate, so the judge never runs for it. The
/// pattern only narrows what is tried; the judge still decides what is legal.</summary>
/// <param name="Codes">The token codes the pattern applies to, read from the shape's codes row; empty applies it to
/// every token.</param>
/// <param name="AnyTurn">Whether the pattern applies on every turn; otherwise only while the job's turn slot reads
/// <paramref name="Turn"/>.</param>
/// <param name="Turn">The turn value the pattern applies on when <paramref name="AnyTurn"/> is false.</param>
/// <param name="Offsets">The lattice offsets, three per offset in <c>CompiledTopology.TryOffset</c>'s (dx, dz, dy)
/// order.</param>
/// <param name="Steps">How many times one offset repeats along its ray, at least 1: a leaper's 1, or a slider's longest
/// ray on the board.</param>
public sealed record SearchMovePlan(long[] Codes, bool AnyTurn, long Turn, int[] Offsets, int Steps) {
    /// <summary>Gets how many offsets the pattern steps along.</summary>
    public int OffsetCount => (Offsets.Length / 3);

    /// <summary>Returns whether the pattern applies to a token's code on a turn.</summary>
    /// <param name="code">The token's code.</param>
    /// <param name="turn">The job's turn slot's value.</param>
    /// <returns><see langword="true"/> when the turn matches and the codes are empty or name <paramref name="code"/>.</returns>
    public bool AppliesTo(long code, long turn) => (
        (AnyTurn || (turn == Turn)) &&
        ((Codes.Length == 0) || (Array.IndexOf(array: Codes, value: code) >= 0))
    );
}
/// <summary>One compiled candidate shape a search job enumerates, ahead of token and target/direction in the walk's
/// fixed order. <see cref="Directions"/> is populated for <see cref="SearchShapeKind.Jump"/> alone — the resolved
/// direction ordinals its authored shape names. <see cref="CompanionIndex"/> is populated for
/// <see cref="SearchShapeKind.Tandem"/> alone — the fixed companion's ordinal in the job's tokens row.</summary>
/// <param name="Kind">The shape.</param>
/// <param name="Displace">Whether a relocation or promotion evicts tokens at its destination, or a jump evicts
/// tokens it hops over.</param>
/// <param name="Directions">The resolved direction ordinals a <see cref="SearchShapeKind.Jump"/> tries.</param>
/// <param name="CompanionIndex">The companion token's ordinal for a <see cref="SearchShapeKind.Tandem"/>, or -1.</param>
/// <param name="Codes">The codes row a <see cref="SearchShapeKind.Promote"/> writes, or <see langword="null"/>.</param>
/// <param name="PromoteTo">The codes a <see cref="SearchShapeKind.Promote"/> offers, or <see langword="null"/>.</param>
/// <param name="Selector">The zone end a <see cref="SearchShapeKind.Transfer"/> moves from.</param>
/// <param name="InsertFirst">Whether a <see cref="SearchShapeKind.Transfer"/> lands first rather than last.</param>
/// <param name="MaxHops">The maximum number of hops in a jump candidate.</param>
/// <param name="Moves">The move patterns a <see cref="SearchShapeKind.Relocate"/> narrows its targets to, or
/// <see langword="null"/> to try every other cell. A pattern naming codes reads them from <paramref name="Codes"/>.</param>
public sealed record SearchShapePlan(SearchShapeKind Kind, bool Displace, int[] Directions, int CompanionIndex, string? Codes = null, long[]? PromoteTo = null, ZoneSelector Selector = ZoneSelector.Last, bool InsertFirst = false, int MaxHops = 1, SearchMovePlan[]? Moves = null) {
    /// <summary>Returns the work to prepare move reach for one token, including an occupancy rebuild and every
    /// applicable step for the costliest code. Zero for a shape with no move patterns.</summary>
    /// <param name="tokens">The most tokens the job walks.</param>
    /// <param name="cellCount">The number of cells in each bitset.</param>
    /// <returns>The work units.</returns>
    public long MovePreparation(int tokens, int cellCount) {
        if (Moves is not { Length: > 0 } moves) {
            return 0L;
        }

        long Walk(SearchMovePlan move) => 3L * move.OffsetCount * move.Steps;

        // A code no pattern names walks the code-free patterns alone; a named code walks those and its own.
        var unnamed = 0L;
        var setup = 2L + tokens + (2L * cellCount.CeilingDivide(divisor: 32));

        foreach (var move in moves) {
            setup += 1L + move.Codes.Length;
            if (move.Codes.Length == 0) {
                unnamed = BinaryIntegerFunctions.AddSaturating(left: unnamed, right: Walk(move: move));
            }
        }

        var costliest = unnamed;

        foreach (var named in moves) {
            foreach (var code in named.Codes) {
                var cost = unnamed;

                foreach (var move in moves) {
                    if (
                        (move.Codes.Length != 0) &&
                        (Array.IndexOf(array: move.Codes, value: code) >= 0)
                    ) {
                        cost = BinaryIntegerFunctions.AddSaturating(left: cost, right: Walk(move: move));
                    }
                }

                costliest = Math.Max(val1: costliest, val2: cost);
            }
        }

        return BinaryIntegerFunctions.AddSaturating(
            left: setup,
            right: costliest
        );
    }
    // A base-(directions + 1) count, saturating at int.MaxValue rather than throwing — validation keeps a real
    // document's product far under this ceiling; the saturated value only ever reaches a caller as an early refusal.
    private static int ChainCandidateCount(int directions, int maxHops) {
        var radix = (((long)directions) + 1);
        var total = 1L;

        for (var hop = 0; (hop < maxHops); hop++) {
            total *= radix;

            if (total > int.MaxValue) {
                return int.MaxValue;
            }
        }

        return ((int)total);
    }

    /// <summary>Gets how many candidates this shape enumerates per token: every cell (a board's cells, or a zone
    /// job's zones) for every kind but <see cref="SearchShapeKind.Jump"/>, which enumerates its resolved directions
    /// alone at <see cref="MaxHops"/> 1, or every base-(directions + 1) digit string of length
    /// <see cref="MaxHops"/> past it (digit 0 stops the chain; every digit past the first 0 must also be 0, so
    /// exactly one index names each hop sequence of length 1..<see cref="MaxHops"/> — most are refused as not a
    /// candidate at resolve time, the same way an occupied landing or an off-board companion is), and
    /// <see cref="SearchShapeKind.Promote"/>, which offers every code on every cell.</summary>
    /// <param name="cellCount">The job's cell count.</param>
    public int CandidateCount(int cellCount) => Kind switch {
        SearchShapeKind.Jump => ((MaxHops <= 1)
        ? Directions.Length
        : ChainCandidateCount(
            directions: Directions.Length,
            maxHops: MaxHops
        )),
        SearchShapeKind.Promote => (cellCount * (PromoteTo?.Length ?? 0)),
        _ => cellCount,
    };
}
/// <summary>One search job's baked chance node: the ply whose move choice the job's search averages over instead of
/// choosing, and the outcome table a document project bakes once from the row's own declared generator (its cells'
/// cross product — two dice of <c>uniformRange 1..6</c> bake 36 outcomes) so a search runtime reads pure
/// data. Negamax computes the exact weighted average over every outcome at <see cref="AtDepth"/>; a
/// <see cref="SearchMethod.MonteCarlo"/> job instead samples one outcome per playout at the ply its own playout numbering
/// reaches <see cref="AtDepth"/>, from the job's own stream.</summary>
/// <param name="Row">The row a chosen outcome writes.</param>
/// <param name="AtDepth">Negamax: the absolute ply (0 = root) whose move choice is replaced. Tree: the 1-based
/// playout ply at which the playout draws instead of choosing a candidate.</param>
/// <param name="CellCount">How many cells <paramref name="Row"/> has, in its own cell order.</param>
/// <param name="Outcomes">Every outcome's per-cell values, flattened outcome-major (<c>outcome * CellCount + cell</c>).</param>
/// <param name="Weights">Every outcome's relative weight, one per stride of <paramref name="Outcomes"/>.</param>
public sealed record SearchChancePlan(string Row, int AtDepth, int CellCount, long[] Outcomes, ulong[] Weights) {
    /// <summary>Builds a single-cell chance plan directly from an exact <see cref="GeneratingFunction"/> sum
    /// distribution, collapsing a multi-draw sum (such as <c>4d6</c> or a bag draw without replacement) into its
    /// exact non-zero support and weights.</summary>
    /// <param name="row">The single-cell integer row receiving the collapsed sum.</param>
    /// <param name="atDepth">The chance ply depth.</param>
    /// <param name="distribution">The non-zero generating function whose support becomes the chance table.</param>
    /// <returns>The collapsed single-cell chance plan.</returns>
    public static SearchChancePlan FromSum(string row, int atDepth, GeneratingFunction distribution) {
        ArgumentException.ThrowIfNullOrEmpty(argument: row);
        ArgumentNullException.ThrowIfNull(argument: distribution);

        if (distribution.IsZero) {
            throw new ArgumentException(message: "a chance distribution must have at least one non-zero outcome", paramName: nameof(distribution));
        }

        var coefficients = distribution.Coefficients;
        var nonZero = 0;

        for (var i = 0; (i < coefficients.Length); ++i) {
            if (coefficients[i] != 0UL) { ++nonZero; }
        }

        var outcomes = new long[nonZero];
        var weights = new ulong[nonZero];
        var offset = distribution.Offset;
        var write = 0;

        for (var i = 0; (i < coefficients.Length); ++i) {
            var weight = coefficients[i];

            if (weight != 0UL) {
                outcomes[write] = (offset + i);
                weights[write] = weight;
                ++write;
            }
        }

        return new SearchChancePlan(
            AtDepth: atDepth,
            CellCount: 1,
            Outcomes: outcomes,
            Row: row,
            Weights: weights
        );
    }
}
/// <summary>One search job's fully resolved plan — every row it reads or writes, by name, plus the compiled shapes
/// and the per-tick node quota. A document project derives this from its own authored row (validating it against
/// the document, resolving row and topology references) and resolves it against a catalog
/// (<c>ArenaSearchPlan</c>), which reads nothing else about where the job came from.</summary>
/// <param name="Name">The stable job name, for its status and error reporting.</param>
/// <param name="Tokens">The keyed integer row whose cells are the tokens and whose values are the board cells they
/// stand on; a value that is no cell is a token off the board, which the job leaves alone.</param>
/// <param name="Topology">The board's topology, or <see langword="null"/> for a job over <paramref name="Zones"/>.</param>
/// <param name="Zones">For a job over piles: the ordered zone row names, in authored order; empty for a board job.</param>
/// <param name="CellCount">How many cells the job has: the board's, or the zone count.</param>
/// <param name="Turn">The slot row whose change marks an accepted relocation.</param>
/// <param name="Verdict">The slot row the rules judge a relocation into.</param>
/// <param name="Off">The token value meaning off the board.</param>
/// <param name="Nodes">The most relocations judged per tick, whatever the allowance leaves.</param>
/// <param name="Work">What a tick may spend on the job and what each unit of its walk costs.</param>
/// <param name="Depth">How many plies the job searches ahead.</param>
/// <param name="Best">The best-move output row, or <see langword="null"/>.</param>
/// <param name="Shapes">The compiled candidate shapes, in declared order.</param>
/// <param name="Legal">The row keyed by <paramref name="Tokens"/> receiving each token's accepted-cell bitmask, or
/// <see langword="null"/>; requires a board of at most <c>BoardMask.MaxCells</c> cells.</param>
/// <param name="Reach">The board row over <paramref name="Topology"/> painted with <paramref name="Held"/>'s
/// token's accepted destinations, or <see langword="null"/>.</param>
/// <param name="Held">The slot row naming the token <paramref name="Reach"/> paints for, or <see langword="null"/>.</param>
/// <param name="Counts">The row keyed by <paramref name="Tokens"/> receiving each token's accepted-candidate count,
/// or <see langword="null"/>.</param>
/// <param name="Accept">The verdict value that accepts a candidate.</param>
/// <param name="Method">How the job compares plies by its score.</param>
/// <param name="Iterations">The tree iterations a <see cref="SearchMethod.MonteCarlo"/> job runs.</param>
/// <param name="Chance">The job's baked chance node, or <see langword="null"/> for a job with none.</param>
/// <param name="Scores">A keyed integer row, one cell per seat in <paramref name="Turn"/>'s own ordinal order,
/// holding each seat's own current score; <see langword="null"/> when the job's judge carries its scoring instead.
/// A level maximizes the mover seat's own entry rather than negating the reply, so an n-seat job never assumes one
/// seat's gain is another's loss (max-n); mutually exclusive with <see cref="SearchPlan.Scored"/>, and, since the
/// outcome the MonteCarlo method backpropagates alternates sign along the path, not authored with
/// <see cref="SearchMethod.MonteCarlo"/>.</param>
/// <param name="Enabled">Optional integer slot; zero suspends candidate work.</param>
/// <param name="Revision">Optional integer slot copied to best.revision with the completed answer.</param>
public sealed record SearchPlan(
    string Name,
    string Tokens,
    CompiledTopology? Topology,
    string[] Zones,
    int CellCount,
    string Turn,
    string Verdict,
    long Off,
    int Nodes,
    SearchWork Work,
    int Depth,
    string? Best,
    SearchShapePlan[] Shapes,
    string? Legal = null,
    string? Reach = null,
    string? Held = null,
    string? Counts = null,
    long Accept = 1L,
    SearchMethod Method = SearchMethod.Negamax,
    int Iterations = 0,
    SearchChancePlan? Chance = null,
    string? Scores = null,
    string? Enabled = null,
    string? Revision = null
) {
    /// <summary>Gets a value indicating whether the job compares plies by a score its judge reads.</summary>
    public bool Scored { get; init; }
    /// <summary>Gets the most cells the tokens row can hold, read from declarations: what the job's per-token state is
    /// priced at. A search refuses to install the job over an arena whose tokens row holds more.</summary>
    public required int TokenCapacity { get; init; }
    /// <summary>Gets the most cells the per-seat scores row can hold, read from declarations, or zero for a job with
    /// none: what the job's per-seat state is priced at. A search refuses to install the job over an arena whose scores
    /// row holds more.</summary>
    public required int SeatCapacity { get; init; }
}
