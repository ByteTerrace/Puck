using Puck.Abstractions.Documents;
using CompiledProgram = Puck.State.Rules.CompiledProgram;
using RuleCompiler = Puck.State.Rules.RuleCompiler;
using CompiledRule = Puck.State.Rules.CompiledRule;
using RuleDataflow = Puck.State.Rules.RuleDataflow;
using RuleWorkBudget = Puck.State.Rules.RuleWorkBudget;
using System.Text.Json.Serialization;

namespace Puck.World;

/// <summary>The <c>search</c> section: jobs that ask what the board would be. A job relocates each token of a keyed
/// row to every other cell of a board in turn, evaluates the document's own rules over a value frame holding that
/// hypothetical position, and records which relocations the rules accepted — the verdict row at its accept value and
/// the turn row changed. The job spends a node quota per tick and lands its answer as ordinary state writes when it
/// finishes; it restarts whenever a row it reads changes, its own outputs excepted.</summary>
/// <param name="Jobs">The declared jobs.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldSearchSection(IReadOnlyList<WorldSearchRow>? Jobs = null) {
    /// <summary>Gets a section declaring no job.</summary>
    public static WorldSearchSection Absent { get; } = new();
    /// <summary>Gets the declared jobs.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldSearchRow> Rows => (Jobs ?? []);
}
/// <summary>One authored candidate shape a search job enumerates, ahead of token and target/direction in the walk's
/// fixed order. Every shape but <see cref="Drop"/> requires the walked token on the board; <see cref="Drop"/>
/// requires it off.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(WorldSearchShape.Relocate), "relocate")]
[JsonDerivedType(typeof(WorldSearchShape.Drop), "drop")]
[JsonDerivedType(typeof(WorldSearchShape.Jump), "jump")]
[JsonDerivedType(typeof(WorldSearchShape.Tandem), "tandem")]
[JsonDerivedType(typeof(WorldSearchShape.Promote), "promote")]
[JsonDerivedType(typeof(WorldSearchShape.Transferred), "transfer")]
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public abstract record WorldSearchShape {
    /// <summary>One own token moves onto any other cell of the board, or, with <see cref="Moves"/>, onto a cell one of
    /// the patterns that apply to it reaches. <see cref="Displace"/> evicts tokens already on the target. By default
    /// both tokens stand on the destination and the judge decides whether the move is legal.</summary>
    /// <param name="Displace">Whether the token standing on the target leaves the board.</param>
    /// <param name="Codes">An integer row keyed by the tokens holding each token's code, which a pattern naming
    /// codes reads; required when one does.</param>
    /// <param name="Moves">The move patterns that narrow the targets tried; absent, every other cell is tried.</param>
    public sealed record Relocate(
        bool Displace = false,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string? Codes = null,
        IReadOnlyList<WorldSearchMove>? Moves = null
    ) : WorldSearchShape;
    /// <summary>A token whose current value is off the board (see <see cref="WorldSearchRow.Tokens"/>'s remarks)
    /// enters any cell no other token stands on.</summary>
    public sealed record Drop : WorldSearchShape;
    /// <summary>The walked token steps two cells along one topology direction, over a token standing on the
    /// intermediate cell onto an empty destination; a direction with no such occupied intermediate, or whose
    /// destination is not empty, is not a candidate. With <see cref="MaxHops"/> greater than 1, one candidate
    /// chains up to that many hops without revisiting a landing or the starting cell.</summary>
    /// <param name="Over">The directions tried, in the topology's own vocabulary (<c>CompiledTopology.Direction</c>).
    /// The single-element list <c>["any"]</c> tries every direction the topology declares.</param>
    /// <param name="MaxHops">How many hops one candidate may chain.</param>
    /// <param name="Displace">Whether each hop evicts the tokens it passes over.</param>
    public sealed record Jump([property: DocumentText("direction names are local to the board's topology")] IReadOnlyList<string> Over, int MaxHops = 1, bool Displace = false) : WorldSearchShape;
    /// <summary>The walked token relocates to the target cell and a second, fixed token — named by <see cref="With"/>,
    /// a cell key of <see cref="WorldSearchRow.Tokens"/> — relocates by the same lattice translation
    /// (<c>CompiledTopology.TryTranslation</c>: the axial step on a grid, ring, hex, or box), provided its own
    /// destination is empty. A graph or tiling has no translations and refuses the shape. The minimal two-token
    /// primitive a castle's rook needs, not a general rule for every companion's own reach (see the schema README's
    /// search section for the reasoning).</summary>
    /// <param name="With">The companion token's cell key in <see cref="WorldSearchRow.Tokens"/>.</param>
    public sealed record Tandem([property: DocumentText("a cell key of the job's token row")] string With) : WorldSearchShape;
    /// <summary>The walked token relocates onto any other cell and its own code in
    /// <see cref="Codes"/> becomes one of <see cref="To"/> — one candidate per (cell, code). The judge decides where
    /// a code may change; the shape only offers the change.</summary>
    /// <param name="Codes">An integer row keyed by the tokens holding each token's code.</param>
    /// <param name="To">The codes a token may take, at most <see cref="SearchCapacity.MaxPromotions"/>.</param>
    /// <param name="Displace">Whether the tokens standing on the target leave the board.</param>
    public sealed record Promote([property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string Codes, IReadOnlyList<long> To, bool Displace = false) : WorldSearchShape;
    /// <summary>The walked token — standing at the <see cref="Selector"/> end of one of the job's
    /// <see cref="WorldSearchRow.Zones"/> — moves onto any other of them, landing last (the top of the pile) or, with
    /// <see cref="InsertFirst"/>, first: the <c>transfer</c> transform as a candidate, so pile order is what the
    /// zones already hold. A token anywhere but the selected end, or a full destination, is not a candidate. The only
    /// shape a zone job enumerates, and refused by a board job.</summary>
    /// <param name="Selector">Which end of its zone a token must stand at to move: <see cref="ZoneSelector.Last"/>
    /// (default, the top of the pile) or <see cref="ZoneSelector.First"/>.</param>
    /// <param name="InsertFirst">Whether the token lands first in the destination rather than last.</param>
    public sealed record Transferred(ZoneSelector Selector = ZoneSelector.Last, bool InsertFirst = false) : WorldSearchShape;
}
/// <summary>One move pattern of a <see cref="WorldSearchShape.Relocate"/>: the lattice offsets a token whose code is
/// one of <see cref="Codes"/> may step along on <see cref="Turn"/>, each up to <see cref="Range"/> times, a ray ending
/// on the first cell a token stands on, which it still reaches. A pattern only narrows the candidates a job tries;
/// the judge still decides what is legal, so a pattern reaching more than the rules allow is safe and one reaching
/// less hides legal moves.</summary>
/// <param name="Offsets">The offsets along the topology's own axes (<c>CompiledTopology.TryOffset</c>): <c>[dx,
/// dz]</c> on a grid or ring, <c>[dq, dr]</c> on a hex, plus a third layer step on a box. At least one, none all
/// zero.</param>
/// <param name="Codes">The token codes the pattern applies to; absent or empty, every token.</param>
/// <param name="Turn">The turn slot value the pattern applies on; absent, every turn.</param>
/// <param name="Range">How many times each offset repeats: 1 (the default) for a leaper's one step, more for a short
/// slide, and 0 to slide to the board's edge.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldSearchMove(IReadOnlyList<IReadOnlyList<int>> Offsets, IReadOnlyList<long>? Codes = null, long? Turn = null, int Range = 1);
/// <summary>A job's chance node: the ply whose move choice the search averages over instead of choosing, weighted
/// by <see cref="Row"/>'s own draw — every one of its cells must carry a <c>draw</c> facet naming a
/// <c>uniformRange</c> or <c>weightedNumeric</c> generator, enumerated as their cross product rather than sampled
/// (two dice of <c>uniformRange 1..6</c> bakes 36 outcomes). Negamax computes the exact weighted average at
/// <see cref="AtDepth"/>; a <see cref="SearchMethod.MonteCarlo"/> job instead draws one outcome per playout, from its own
/// stream, at the playout ply its own 1-based numbering reaches <see cref="AtDepth"/>.</summary>
/// <param name="Row">The keyed integer row a chosen outcome writes.</param>
/// <param name="AtDepth">Negamax: the absolute ply (0 = root) whose move choice is replaced, <c>0..depth-1</c>.
/// Tree: the 1-based playout ply the chance draw replaces.</param>
/// <param name="Draws">How many draws from <paramref name="Row"/>'s generator are summed into a single-cell chance row
/// through <see cref="Puck.Maths.GeneratingFunction"/> (default 1: bake each cell's cross product as-is; greater than
/// 1: collapse the sum distribution of <paramref name="Draws"/> draws into one cell's exact weighted outcomes).</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldSearchChance([property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string Row, int AtDepth, int Draws = 1);
/// <summary>One search job.</summary>
/// <param name="Name">The stable job name.</param>
/// <param name="Tokens">The keyed integer row whose cells are the tokens and whose values are the board cells they
/// stand on; a value that is no cell is a token off the board, which the job leaves alone.</param>
/// <param name="Board">The board row over the topology the token values index; absent for a job over
/// <paramref name="Zones"/>.</param>
/// <param name="Zones">For a job over piles: the ordered zones (<c>keysOf</c> rows with <c>ordered</c>, all over the
/// token domain <paramref name="Tokens"/> names) whose ordinals are the job's cells — a token's cell is the zone it
/// stands in, <c>legal</c> masks and <c>best.to</c> name zones, and the one shape is <c>transfer</c>. Exactly one of
/// <paramref name="Board"/> and <paramref name="Zones"/> is authored.</param>
/// <param name="Turn">The slot row whose change marks an accepted relocation; absent, the tabletop board binding
/// anchoring <paramref name="Board"/> supplies it.</param>
/// <param name="Verdict">The slot row the rules judge a relocation into; absent, the same board binding supplies it.</param>
/// <param name="Shapes">The candidate shapes the walk enumerates, in declared order, ahead of token and
/// target or direction. Omission or an empty list yields no candidates.</param>
/// <param name="Legal">An integer row keyed by the tokens receiving, per token, the mask of cells it may relocate to;
/// requires a board of at most 64 cells.</param>
/// <param name="Reach">An integer board row over the same topology as <paramref name="Board"/> receiving, at 1, the
/// cells <paramref name="Held"/>'s named token may reach and, at its own empty value, every other cell; unlike
/// <paramref name="Legal"/>, works for a board of any size. Authored together with <paramref name="Held"/>.</param>
/// <param name="Held">An integer slot row naming the token whose accepted destinations are painted into
/// <paramref name="Reach"/> — its own ordinal in <paramref name="Tokens"/>'s cell order. A value out of range paints
/// nothing.</param>
/// <param name="Counts">An integer row keyed by the tokens receiving, per token, how many candidates it accepted;
/// unlike <paramref name="Legal"/>, works for a board of any size.</param>
/// <param name="Nodes">The relocations judged per tick, at most what the job's step allowance admits; absent derives that.</param>
/// <param name="Depth">How many plies the job searches ahead; the depth-one walk this section always ran. A depth
/// past one asks what the position is worth after the ply, not merely whether it is legal, and requires
/// <paramref name="Score"/>.</param>
/// <param name="Score">A value expression, stored as its program like every other expression a world document holds,
/// evaluated over the frame after a ply from the perspective of the side that made it; iterative-deepening negamax with alpha-beta compares it across plies —
/// the two-sided, zero-sum reading of what a ply is worth. Exactly one of this and <paramref name="Scores"/> is
/// authored when a score is needed; required when <paramref name="Depth"/> exceeds one, or <paramref name="Best"/>
/// is authored, and refused with <see cref="SearchMethod.MonteCarlo"/> unauthored alongside it.</param>
/// <param name="Best">A keyed integer row receiving the deepest completed depth's answer: <c>token</c> (the mover's
/// ordinal in <paramref name="Tokens"/>), <c>to</c> (its destination cell), and <c>score</c> (the negamax value, or,
/// with <paramref name="Scores"/> authored, the root mover's own seat's value).</param>
/// <param name="Method">How plies are compared by the score: <see cref="SearchMethod.Negamax"/> to the depth cap,
/// or <see cref="SearchMethod.MonteCarlo"/>, which reads the score where no candidate is accepted or at the cap.</param>
/// <param name="Iterations">How many tree iterations a <see cref="SearchMethod.MonteCarlo"/> job runs before it lands.</param>
/// <param name="Chance">The job's chance node, or <see langword="null"/> for a job with none.</param>
/// <param name="Scores">A keyed integer row, one cell per seat in <paramref name="Turn"/>'s own ordinal order,
/// holding each seat's own current score — the n-seat reading of what a ply is worth: a level maximizes the mover
/// seat's own entry rather than negating the reply, so no seat's gain is assumed to be another's loss (max-n).
/// Exactly one of this and <paramref name="Score"/> is authored when a score is needed; refused with
/// <see cref="SearchMethod.MonteCarlo"/>, whose outcome backprop alternates sign along the path.</param>
/// <param name="Enabled">Optional integer slot; zero suspends candidate work.</param>
/// <param name="Revision">Optional integer slot copied to best.revision with the completed answer.</param>
/// <param name="Member">The one family index the job's judge binds every sweep over a row family to, for a job over one
/// member of a set of rules (a game station's own game among a room of stations), or <see langword="null"/> for every
/// member: its candidates judge that member's bindings alone, and a row only another member's bindings reach is no input
/// of the job, so a move at another member never restarts it.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldSearchRow(
    [property: DocumentText("a search job name is the search section's own namespace")] string Name,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string Tokens,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string? Board = null,
    [property: DocumentName(WorldNameKind.Zone, WorldNameRole.Names)] IReadOnlyList<string>? Zones = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string? Turn = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string? Verdict = null,
    IReadOnlyList<WorldSearchShape>? Shapes = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string? Legal = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string? Reach = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string? Held = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string? Counts = null,
    int? Nodes = null,
    int Depth = 1,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)] ExpressionProgram? Score = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] string? Best = null,
    SearchMethod Method = SearchMethod.Negamax,
    int Iterations = 256,
    WorldSearchChance? Chance = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string? Scores = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string? Enabled = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string? Revision = null,
    int? Member = null
);
/// <summary>Derives what a search job needs from the document: the rules a frame can evaluate, their cost, and each
/// job's plan.</summary>
public static class WorldSearchCompilation {
    private static string WeightOverflow(string jobName, WorldSearchChance chanceRow) => $"search '{jobName}' chance row '{chanceRow.Row}' bakes weights whose total passes one 64-bit word; divide the generator's weights by a common factor";
    // Bakes a chance row's own generator into every one of its outcomes, in the row's own cell order, as their
    // cross product: two cells of uniformRange 1..6 bake the 36 ordered dice pairs. The one place the runtime's
    // pure-data SearchChancePlan is built from a document's generator vocabulary.
    private static bool TryBuildChance(WorldDefinition definition, string jobName, WorldSearchChance chanceRow, out SearchChancePlan? chance, out string reason) {
        chance = null;

        if (
            (WorldDefinitionRows.FindStateRow(
            rows: definition.State,
            name: chanceRow.Row
        ) is not { IsKeyed: true, Kind: CellKind.Int } row) ||
            (row.Cells is not { Count: > 0 } cells)
        ) {
            reason = $"search '{jobName}' chance row '{chanceRow.Row}' must be a keyed integer row with at least one cell";

            return false;
        }
        if (row.Draw is not { } draw) {
            reason = $"search '{jobName}' chance row '{chanceRow.Row}' declares no draw facet — a chance node bakes the row's own generator";

            return false;
        }
        if (chanceRow.Draws < 1) {
            reason = $"search '{jobName}' chance row '{chanceRow.Row}' draws must be at least 1 (was {chanceRow.Draws})";

            return false;
        }
        if (!GeneratorEngine.TryResolveSource(
            generators: definition.Generators,
            draw: draw,
            generator: out var generator,
            reason: out var sourceReason
        )) {
            reason = $"search '{jobName}' chance row '{chanceRow.Row}': {sourceReason}";

            return false;
        }

        if (chanceRow.Draws > 1) {
            if (cells.Count != 1) {
                reason = $"search '{jobName}' chance row '{chanceRow.Row}' with draws={chanceRow.Draws} must declare exactly one cell to hold the collapsed sum (declared {cells.Count})";

                return false;
            }
            if (!StateGeneratorDistribution.TryBuild(
                distribution: out var distribution,
                drawCount: chanceRow.Draws,
                error: out var buildError,
                generator: generator
            )) {
                reason = $"search '{jobName}' chance row '{chanceRow.Row}' draws={chanceRow.Draws}: {buildError}";

                return false;
            }

            var collapsed = SearchChancePlan.FromSum(
                atDepth: chanceRow.AtDepth,
                distribution: distribution,
                row: chanceRow.Row
            );

            if (collapsed.Weights.Length > SearchCapacity.MaxChanceOutcomes) {
                reason = $"search '{jobName}' chance row '{chanceRow.Row}' draws={chanceRow.Draws} collapses to {collapsed.Weights.Length} distinct sums; the maximum is {SearchCapacity.MaxChanceOutcomes}";

                return false;
            }

            chance = collapsed;
            reason = string.Empty;

            return true;
        }

        (long Value, ulong Weight)[] perCell;

        switch (generator.Source) {
            case GeneratorSource.UniformRange: {
                    var span = ((generator.RangeMax!.Value - generator.RangeMin!.Value) + 1);

                    if (
                        (span <= 0) ||
                        (span > SearchCapacity.MaxChanceOutcomes)
                    ) {
                        reason = $"search '{jobName}' chance row '{chanceRow.Row}' generator spans {span} values; one cell's own span must lie in 1..{SearchCapacity.MaxChanceOutcomes}";

                        return false;
                    }

                    perCell = new (long, ulong)[span];

                    for (var index = 0; (index < span); index++) {
                        perCell[index] = ((generator.RangeMin.Value + index), 1UL);
                    }

                    break;
                }
            case GeneratorSource.WeightedNumeric: {
                    var outcomes = (generator.Weighted ?? []);

                    if (outcomes.Count == 0) {
                        reason = $"search '{jobName}' chance row '{chanceRow.Row}' generator declares no weighted outcome";

                        return false;
                    }

                    perCell = new (long, ulong)[outcomes.Count];

                    for (var index = 0; (index < outcomes.Count); index++) {
                        var units = (((UInt128)outcomes[index].Weight) * ((ulong)Math.Max(
                            val1: 1,
                            val2: (outcomes[index].Multiplicity ?? 1)
                        )));

                        if (units > ulong.MaxValue) {
                            reason = WeightOverflow(
                                chanceRow: chanceRow,
                                jobName: jobName
                            );

                            return false;
                        }

                        perCell[index] = (outcomes[index].Value, ((ulong)units));
                    }

                    break;
                }
            default:
                reason = $"search '{jobName}' chance row '{chanceRow.Row}' generator must be uniformRange or weightedNumeric, not {generator.Source}";

                return false;
        }

        var cellCount = cells.Count;
        var outcomeCount = 1L;

        for (var index = 0; (index < cellCount); index++) {
            outcomeCount *= perCell.Length;

            if (outcomeCount > SearchCapacity.MaxChanceOutcomes) {
                reason = $"search '{jobName}' chance row '{chanceRow.Row}' bakes {outcomeCount} outcomes across its {cellCount} cells; the maximum is {SearchCapacity.MaxChanceOutcomes}";

                return false;
            }
        }

        var total = ((int)outcomeCount);
        var values = new long[(total * cellCount)];
        var weights = new ulong[total];
        var totalWeight = UInt128.Zero;

        // A chance ply folds each outcome's value times its weight into a 128-bit sum and divides by the weight it
        // carried. The sum is exact while the whole table's weight fits one word, so that is what is checked here;
        // how many outcomes share it does not matter.
        for (var outcome = 0; (outcome < total); outcome++) {
            var residue = outcome;
            var weight = UInt128.One;

            for (var cell = 0; (cell < cellCount); cell++) {
                var index = (residue % perCell.Length);

                residue /= perCell.Length;
                values[((outcome * cellCount) + cell)] = perCell[index].Value;
                weight *= perCell[index].Weight;

                if (weight > ulong.MaxValue) {
                    reason = WeightOverflow(
                        chanceRow: chanceRow,
                        jobName: jobName
                    );

                    return false;
                }
            }

            totalWeight += weight;

            if (totalWeight > ulong.MaxValue) {
                reason = WeightOverflow(
                    chanceRow: chanceRow,
                    jobName: jobName
                );

                return false;
            }

            weights[outcome] = ((ulong)weight);
        }

        chance = new SearchChancePlan(
            Row: chanceRow.Row,
            AtDepth: chanceRow.AtDepth,
            CellCount: cellCount,
            Outcomes: values,
            Weights: weights
        );
        reason = string.Empty;

        return true;
    }
    // The most cells a ray along one lattice offset holds, from any cell: it stops off the board or on returning to its
    // origin, which a wrapping axis can.
    private static int LongestRay(CompiledTopology topology, int dx, int dz, int dy) {
        var longest = 0;

        for (var origin = 0; (origin < topology.CellCount); origin++) {
            var length = 0;
            var cell = origin;

            while (
                (length < (topology.CellCount - 1)) &&
                topology.TryOffset(
                    cell: cell,
                    dx: dx,
                    dy: dy,
                    dz: dz,
                    result: out cell
                ) &&
                (cell != origin)
            ) {
                length++;
            }

            longest = Math.Max(val1: longest, val2: length);
        }

        return longest;
    }
    // Compiles a relocate's move patterns: offsets along the board's lattice axes, each pattern's steps resolved to its
    // range or, for a slide, to the longest ray its offsets hold on this board.
    private static bool TryCompileMoves(WorldDefinition definition, WorldSearchRow row, int shapeIndex, WorldSearchShape.Relocate relocate, CompiledTopology topology, WorldStateRow tokens, out SearchMovePlan[]? moves, out string reason) {
        var authored = relocate.Moves!;

        moves = null;

        if (!topology.HasTranslations) {
            reason = $"search '{row.Name}' shape[{shapeIndex}] relocate moves step lattice offsets, and a {topology.Kind} board has no translations";

            return false;
        }
        if (authored.Count is (< 1 or > SearchCapacity.MaxMovePatterns)) {
            reason = $"search '{row.Name}' shape[{shapeIndex}] relocate declares {authored.Count} moves; the count must lie in 1..{SearchCapacity.MaxMovePatterns}";

            return false;
        }

        var namesCodes = false;

        foreach (var move in authored) {
            namesCodes |= (move.Codes is { Count: > 0 });
        }

        if (namesCodes) {
            if (
                (relocate.Codes is null) ||
                (WorldDefinitionRows.FindStateRow(
                    rows: definition.State,
                    name: relocate.Codes
                ) is not { IsKeyed: true, Kind: CellKind.Int } codesRow) ||
                ((codesRow.Cells?.Count ?? 0) != (tokens.Cells?.Count ?? 0))
            ) {
                reason = $"search '{row.Name}' shape[{shapeIndex}] relocate moves name codes, so 'codes' must be an integer row keyed like '{row.Tokens}'";

                return false;
            }
        }

        var layered = (topology.Kind == TopologyKind.Box);
        var compiled = new SearchMovePlan[authored.Count];

        for (var index = 0; (index < authored.Count); index++) {
            var move = authored[index];

            if (move.Offsets is not { Count: > 0 and <= SearchCapacity.MaxMoveOffsets }) {
                reason = $"search '{row.Name}' shape[{shapeIndex}] moves[{index}] declares {(move.Offsets?.Count ?? 0)} offsets; the count must lie in 1..{SearchCapacity.MaxMoveOffsets}";

                return false;
            }
            if (move.Range < 0) {
                reason = $"search '{row.Name}' shape[{shapeIndex}] moves[{index}] range {move.Range} must be 0 (to the edge) or at least 1";

                return false;
            }

            var offsets = new int[(move.Offsets.Count * 3)];
            var longest = 0;

            for (var offset = 0; (offset < move.Offsets.Count); offset++) {
                var step = move.Offsets[offset];

                if (
                    (step is null) ||
                    (step.Count != (layered ? 3 : 2)) ||
                    step.All(predicate: static axis => (axis == 0))
                ) {
                    reason = $"search '{row.Name}' shape[{shapeIndex}] moves[{index}] offset[{offset}] must be {(layered ? "[dx, dz, dy]" : "[dx, dz]")} along the board's axes and not all zero";

                    return false;
                }

                offsets[(offset * 3)] = step[0];
                offsets[((offset * 3) + 1)] = step[1];
                offsets[((offset * 3) + 2)] = (layered ? step[2] : 0);
                longest = Math.Max(
                    val1: longest,
                    val2: LongestRay(
                        dx: step[0],
                        dy: offsets[((offset * 3) + 2)],
                        dz: step[1],
                        topology: topology
                    )
                );
            }

            compiled[index] = new SearchMovePlan(
                AnyTurn: (move.Turn is null),
                Codes: [.. (move.Codes ?? [])],
                Offsets: offsets,
                Steps: Math.Max(
                    val1: 1,
                    val2: ((move.Range == 0)
                        ? longest
                        : Math.Min(val1: move.Range, val2: Math.Max(val1: 1, val2: longest)))
                ),
                Turn: (move.Turn ?? 0L)
            );
        }

        moves = compiled;
        reason = string.Empty;

        return true;
    }
    /// <summary>Compiles a job's authored shapes against its board topology and tokens row.</summary>
    /// <param name="definition">The world the shapes' rows resolve against.</param>
    /// <param name="row">The job.</param>
    /// <param name="topology">The board's topology.</param>
    /// <param name="tokens">The tokens row.</param>
    /// <param name="shapes">The compiled shapes, in declared order.</param>
    /// <param name="reason">Why a shape does not compile, or empty.</param>
    private static bool TryCompileShapes(WorldDefinition definition, WorldSearchRow row, CompiledTopology? topology, WorldStateRow tokens, out SearchShapePlan[] shapes, out string reason) {
        var authored = row.Shapes ?? [];

        shapes = [];

        if (authored.Count > SearchCapacity.MaxShapesPerJob) {
            reason = $"search '{row.Name}' declares {authored.Count} shapes; the maximum is {SearchCapacity.MaxShapesPerJob}";

            return false;
        }

        var compiled = new SearchShapePlan[authored.Count];

        for (var index = 0; (index < authored.Count); index++) {
            if ((topology is null) != (authored[index] is WorldSearchShape.Transferred)) {
                reason = ((topology is null)
                    ? $"search '{row.Name}' shape[{index}] moves on a board, and a job over zones has none; its one shape is transfer"
                    : $"search '{row.Name}' shape[{index}] transfer moves between zones, and a job over a board has none"
                );

                return false;
            }

            switch (authored[index]) {
                case WorldSearchShape.Transferred transfer:
                    if (transfer.Selector is not (ZoneSelector.First or ZoneSelector.Last)) {
                        reason = $"search '{row.Name}' shape[{index}] transfer moves a token from the first or last end of its zone";

                        return false;
                    }

                    compiled[index] = new SearchShapePlan(
                        Kind: SearchShapeKind.Transfer,
                        Displace: false,
                        Directions: [],
                        CompanionIndex: -1,
                        Selector: transfer.Selector,
                        InsertFirst: transfer.InsertFirst
                    );

                    break;
                case WorldSearchShape.Relocate relocate: {
                        SearchMovePlan[]? moves = null;

                        if (
                            (relocate.Moves is not null) &&
                            !TryCompileMoves(
                                definition: definition,
                                moves: out moves,
                                reason: out reason,
                                relocate: relocate,
                                row: row,
                                shapeIndex: index,
                                tokens: tokens,
                                topology: topology!
                            )
                        ) {
                            return false;
                        }
                        if (
                            (relocate.Codes is not null) &&
                            (relocate.Moves is null)
                        ) {
                            reason = $"search '{row.Name}' shape[{index}] relocate names codes '{relocate.Codes}' and no moves to read them";

                            return false;
                        }

                        compiled[index] = new SearchShapePlan(
                            Kind: SearchShapeKind.Relocate,
                            Displace: relocate.Displace,
                            Directions: [],
                            CompanionIndex: -1,
                            Codes: relocate.Codes,
                            Moves: moves
                        );

                        break;
                    }
                case WorldSearchShape.Drop:
                    compiled[index] = new SearchShapePlan(
                        Kind: SearchShapeKind.Drop,
                        Displace: false,
                        Directions: [],
                        CompanionIndex: -1
                    );

                    break;
                case WorldSearchShape.Jump jump: {
                        if (jump.Over is not { Count: > 0 }) {
                            reason = $"search '{row.Name}' shape[{index}] jump names no 'over' direction";

                            return false;
                        }

                        int[] directions;

                        if (
                            (jump.Over.Count == 1) &&
                            string.Equals(
                            a: jump.Over[0],
                            b: "any",
                            comparisonType: StringComparison.Ordinal
                        )
                        ) {
                            directions = new int[topology!.DirectionCount];

                            for (var direction = 0; (direction < directions.Length); direction++) {
                                directions[direction] = direction;
                            }
                        } else {
                            directions = new int[jump.Over.Count];

                            for (var index2 = 0; (index2 < jump.Over.Count); index2++) {
                                var resolved = topology!.Direction(token: jump.Over[index2]);

                                if (resolved < 0) {
                                    reason = $"search '{row.Name}' shape[{index}] jump names direction '{jump.Over[index2]}' the board's topology does not declare";

                                    return false;
                                }

                                directions[index2] = resolved;
                            }
                        }
                        if (jump.MaxHops < 1) {
                            reason = $"search '{row.Name}' shape[{index}] jump maxHops {jump.MaxHops} must be at least 1";

                            return false;
                        }
                        if (
                            (jump.MaxHops > 1) &&
                            (row.Method == SearchMethod.MonteCarlo)
                        ) {
                            reason = $"search '{row.Name}' shape[{index}] jump chains (maxHops > 1) are not resolved by the MonteCarlo method's own root-move decoder; use negamax";

                            return false;
                        }

                        var jumpShape = new SearchShapePlan(
                            Kind: SearchShapeKind.Jump,
                            Displace: jump.Displace,
                            Directions: directions,
                            CompanionIndex: -1,
                            MaxHops: jump.MaxHops
                        );
                        var chainCount = jumpShape.CandidateCount(cellCount: topology!.CellCount);

                        if (chainCount > SearchCapacity.MaxNodesPerTick) {
                            reason = $"search '{row.Name}' shape[{index}] jump chains to {jump.MaxHops} hops over {directions.Length} directions enumerates {((chainCount == int.MaxValue) ? "more than 2147483647" : chainCount.ToString(provider: System.Globalization.CultureInfo.InvariantCulture))} candidates per token, more than the {SearchCapacity.MaxNodesPerTick} a job judges in one tick; shorten the chain or hop in fewer directions";

                            return false;
                        }

                        compiled[index] = jumpShape;

                        break;
                    }
                case WorldSearchShape.Tandem tandem: {
                        if (!topology!.HasTranslations) {
                            reason = $"search '{row.Name}' shape[{index}] tandem carries one translation to two tokens, and a {topology.Kind} board has no translations";

                            return false;
                        }

                        var companion = -1;

                        if (tokens.Cells is { } tokenCells) {
                            for (var t = 0; (t < tokenCells.Count); t++) {
                                if (string.Equals(
                                    a: tokenCells[t].Key.Value,
                                    b: tandem.With,
                                    comparisonType: StringComparison.Ordinal
                                )) {
                                    companion = t;

                                    break;
                                }
                            }
                        }
                        if (companion < 0) {
                            reason = $"search '{row.Name}' shape[{index}] tandem 'with' names no cell '{tandem.With}' of '{row.Tokens}'";

                            return false;
                        }

                        compiled[index] = new SearchShapePlan(
                            Kind: SearchShapeKind.Tandem,
                            Displace: false,
                            Directions: [],
                            CompanionIndex: companion
                        );

                        break;
                    }
                case WorldSearchShape.Promote promote: {
                        if (promote.To is not { Count: > 0 and <= SearchCapacity.MaxPromotions }) {
                            reason = $"search '{row.Name}' shape[{index}] promote offers {(promote.To?.Count ?? 0)} codes; the count must lie in 1..{SearchCapacity.MaxPromotions}";

                            return false;
                        }

                        var codesRow = WorldDefinitionRows.FindStateRow(
                            rows: definition.State,
                            name: promote.Codes
                        );

                        if (
                            (codesRow is not { IsKeyed: true, Kind: CellKind.Int }) ||
                            ((codesRow.Cells?.Count ?? 0) != (tokens.Cells?.Count ?? 0))
                        ) {
                            reason = $"search '{row.Name}' shape[{index}] promote 'codes' must be an integer row keyed like '{row.Tokens}'";

                            return false;
                        }

                        compiled[index] = new SearchShapePlan(
                            Kind: SearchShapeKind.Promote,
                            Displace: promote.Displace,
                            Directions: [],
                            CompanionIndex: -1,
                            Codes: promote.Codes,
                            PromoteTo: [.. promote.To]
                        );

                        break;
                    }
                default:
                    reason = $"search '{row.Name}' shape[{index}] is an unrecognized shape";

                    return false;
            }
        }

        shapes = compiled;
        reason = string.Empty;

        return true;
    }

    /// <summary>Returns the work units one judge run costs, tallied through the same sheet the tick budget uses so
    /// judge rules whose gates pin the same cell to disjoint ranges cost the costliest of them rather than their
    /// sum.</summary>
    /// <param name="judge">The judge rules.</param>
    /// <param name="context">The compile context.</param>
    /// <param name="member">The one family index the judge binds a sweep over a row family to
    /// (<see cref="WorldSearchRow.Member"/>), whose bindings alone a run evaluates; <see langword="null"/> for every
    /// member.</param>
    public static RuleWork JudgeCost(CompiledRule[] judge, WorldFactsCompileContext context, int? member = null) {
        ArgumentNullException.ThrowIfNull(argument: judge);
        ArgumentNullException.ThrowIfNull(argument: context);

        var contributors = new List<Puck.State.Rules.RuleWorkContributor>(capacity: judge.Length);
        var multiplied = new List<(CompiledRule Rule, long Multiplier, long Order)>(capacity: judge.Length);

        // A judge run evaluates its rules in one pass in array order (RuleArenaSearchJudge), so each runs at its index.
        for (var index = 0; (index < judge.Length); index++) {
            var rule = judge[index];
            var multiplier = (((member is { } scope) && (rule.ForEachFamily is { } family))
                ? (family.TryGetOrdinal(index: scope, ordinal: out var ordinal) ? context.RowCapacity(rowOrdinal: ordinal) : 0L)
                : RuleWorkBudget.ForEachCount(
                    context: context,
                    rule: rule
                ));

            contributors.Add(item: RuleWorkBudget.Contributor(
                context: context,
                isInteraction: false,
                multiplier: multiplier,
                order: index,
                rule: rule
            ));
            multiplied.Add(item: (rule, multiplier, index));
        }

        var (_, work) = RuleWorkBudget.Tally(
            contributors: contributors,
            writers: RuleWorkBudget.CountWriters(rules: multiplied)
        );

        return RuleWork.Max(
            left: RuleWork.Known(units: 1L),
            right: work
        );
    }
    /// <summary>Returns the rules a frame evaluates: every rule that is neither an interaction nor a decision and
    /// reads no fact only the world host answers.</summary>
    /// <param name="rules">The compiled rules.</param>
    public static CompiledRule[] JudgeRules(CompiledRule[] rules) {
        ArgumentNullException.ThrowIfNull(argument: rules);

        var judge = new List<CompiledRule>(capacity: rules.Length);

        foreach (var rule in rules) {
            // A rule naming a facet is exactly a rule the search host cannot serve; admission would refuse the
            // whole plan by name if one slipped through.
            if (
                (rule is not CompiledWorldFactsRule { Decision: null, Interaction: null }) ||
                (rule.Needs.Facets.Count != 0) ||
                !MayRunInSearch(rule.Gate)
            ) {
                continue;
            }

            judge.Add(item: rule);
        }

        return judge.ToArray();
    }
    // A candidate's judge runs at a positive search ply. Live-only rules (including explicit reveals into a
    // player's memory) never execute there and must not drag their authority inputs into the judge's closure.
    // Unknown comparisons retain both possibilities; ignoring short-circuit hints preserves the Boolean tree.
    private static bool MayRunInSearch(Puck.State.Rules.GateToken[] gate) {
        if (gate.Length == 0) { return true; }
        var stack = new bool?[gate.Length];
        var count = 0;
        foreach (var token in gate) {
            switch (token.Op) {
                case Puck.State.Rules.GateOp.ShortCircuit:
                    continue;
                case Puck.State.Rules.GateOp.Compare:
                    bool? known = null;
                    if (IsPly(token.LeftSource) && token.RightSource.IsLiteral && token.RightSource.RawValue == 0) {
                        known = token.Comparison switch {
                            ExpressionOp.Equal or ExpressionOp.Less or ExpressionOp.LessOrEqual => false,
                            ExpressionOp.NotEqual or ExpressionOp.Greater or ExpressionOp.GreaterOrEqual => true,
                            _ => null,
                        };
                    }
                    stack[count++] = known;
                    break;
                case Puck.State.Rules.GateOp.Not:
                    stack[count - 1] = !stack[count - 1];
                    break;
                default:
                    var all = token.Op == Puck.State.Rules.GateOp.All;
                    bool? combined = all;
                    for (var index = 0; index < token.Arity; index++) {
                        var value = stack[--count];
                        combined = all ? combined & value : combined | value;
                    }
                    stack[count++] = combined;
                    break;
            }
        }
        return stack[0] != false;

        // A lone read compiles to the operand itself (CompiledValueSource.FromExpression), whichever spelling it had.
        static bool IsPly(Puck.State.Rules.CompiledValueSource source) => (source.Operand is Puck.State.Rules.SearchPlyOperand);
    }
    /// <summary>Returns the rules one job's judge evaluates: of the rules a frame could evaluate, those that can
    /// reach a row the job reads, in their authored order.</summary>
    /// <remarks>A judge run moves the job's tokens and reads its verdict and score. A rule matters to that exactly
    /// when something it writes reaches a row the job names or its score reads, directly or through the reads of a
    /// rule that does. The set is that closure, taken by row: a rule writing a row in it joins, and the rows it reads
    /// and iterates join with it. A rule outside it writes nothing the job can observe, so dropping it changes no
    /// answer. In a world composed of several games this is one game's rules, where the whole sheet would price
    /// every other game's rules into each candidate.</remarks>
    /// <param name="judge">The rules a frame could evaluate (<see cref="JudgeRules(CompiledRule[])"/>).</param>
    /// <param name="row">The job.</param>
    /// <param name="catalog">The catalog the rules were compiled against.</param>
    /// <param name="context">The rule compile context, for reading what <see cref="WorldSearchRow.Score"/>
    /// reads.</param>
    /// <returns>The job's judge. A job whose score does not compile keeps every rule; its plan refuses it by
    /// name.</returns>
    public static CompiledRule[] JudgeRules(CompiledRule[] judge, WorldSearchRow row, StateCatalog catalog, WorldFactsCompileContext context) =>
        JudgeRules(accesses: JudgeAccesses.Of(judge: judge), catalog: catalog, context: context, judge: judge, row: row);
    /// <summary>What each rule a frame could evaluate reads and writes, by row and by the family member whose bindings
    /// alone make the access (<see cref="CellAccess.Member"/>), each pair once: all a job's judge closure reads of a
    /// rule (<see cref="JudgeRules(CompiledRule[], JudgeAccesses, WorldSearchRow, StateCatalog, WorldFactsCompileContext)"/>).
    /// Every job of a world takes its judge from the same frame, so its rules' accesses are gathered once for all of
    /// them rather than walked again for each.</summary>
    public sealed class JudgeAccesses {
        private readonly (int Row, int Member)[][] m_reads;
        private readonly (int Row, int Member)[][] m_writes;

        private JudgeAccesses((int Row, int Member)[][] reads, (int Row, int Member)[][] writes) {
            m_reads = reads;
            m_writes = writes;
        }

        /// <summary>Gets how many rules the accesses describe.</summary>
        public int Count => m_reads.Length;

        /// <summary>Gathers what each rule of a frame reads and writes.</summary>
        /// <param name="judge">The rules a frame could evaluate (<see cref="JudgeRules(CompiledRule[])"/>).</param>
        /// <returns>The accesses, aligned with <paramref name="judge"/>.</returns>
        public static JudgeAccesses Of(CompiledRule[] judge) {
            ArgumentNullException.ThrowIfNull(argument: judge);

            var reads = new (int Row, int Member)[judge.Length][];
            var writes = new (int Row, int Member)[judge.Length][];
            var gathered = new List<CellAccess>();
            var seen = new HashSet<(int Row, int Member)>();

            for (var index = 0; (index < judge.Length); index++) {
                judge[index].CollectReads(into: gathered);
                reads[index] = Distinct(gathered: gathered, seen: seen);
                judge[index].CollectWrites(into: gathered);
                writes[index] = Distinct(gathered: gathered, seen: seen);
            }

            return new JudgeAccesses(reads: reads, writes: writes);

            static (int Row, int Member)[] Distinct(List<CellAccess> gathered, HashSet<(int Row, int Member)> seen) {
                var distinct = new List<(int Row, int Member)>();

                foreach (var access in gathered) {
                    if (seen.Add(item: (access.RowOrdinal, access.Member))) {
                        distinct.Add(item: (access.RowOrdinal, access.Member));
                    }
                }
                gathered.Clear();
                seen.Clear();
                return [.. distinct];
            }
        }

        // The rows one rule reads or writes in a frame that binds `member` (RuleDataflow.InScope): every access but one
        // only another member's bindings make.
        internal ReadOnlySpan<(int Row, int Member)> Reads(int rule) => m_reads[rule];
        internal ReadOnlySpan<(int Row, int Member)> Writes(int rule) => m_writes[rule];
        internal static bool InScope((int Row, int Member) access, int? member) =>
            RuleDataflow.InScope(access: new CellAccess(Key: default, Member: access.Member, RowOrdinal: access.Row), member: member);
    }
    /// <summary>Returns the rules one job's judge evaluates, from the accesses of the frame's rules gathered once
    /// (<see cref="JudgeAccesses.Of"/>); see <see cref="JudgeRules(CompiledRule[], WorldSearchRow, StateCatalog, WorldFactsCompileContext)"/>.</summary>
    /// <param name="judge">The rules a frame could evaluate (<see cref="JudgeRules(CompiledRule[])"/>).</param>
    /// <param name="accesses">What each of them reads and writes, aligned with <paramref name="judge"/>.</param>
    /// <param name="row">The job.</param>
    /// <param name="catalog">The catalog the rules were compiled against.</param>
    /// <param name="context">The rule compile context, for reading what <see cref="WorldSearchRow.Score"/>
    /// reads.</param>
    /// <returns>The job's judge.</returns>
    public static CompiledRule[] JudgeRules(CompiledRule[] judge, JudgeAccesses accesses, WorldSearchRow row, StateCatalog catalog, WorldFactsCompileContext context) {
        ArgumentNullException.ThrowIfNull(argument: judge);
        ArgumentNullException.ThrowIfNull(argument: accesses);
        ArgumentNullException.ThrowIfNull(argument: row);
        ArgumentNullException.ThrowIfNull(argument: catalog);
        ArgumentOutOfRangeException.ThrowIfNotEqual(value: accesses.Count, other: judge.Length);

        var reached = new HashSet<int>();
        var scoreReads = new List<CellAccess>();

        void ReachOrdinal(int ordinal) {
            if (!reached.Add(item: ordinal)) {
                return;
            }

            if (
                (ordinal < 0) ||
                (ordinal >= catalog.Descriptors.Count)
            ) {
                return;
            }

            var descriptor = catalog.Descriptors[ordinal];

            if (
                (descriptor.Lane != StateLane.Document) ||
                (WorldDefinitionRows.FindStateRow(
                    rows: context.Definition.State,
                    name: descriptor.Name
                )?.Inverse is not { } inverse)
            ) {
                return;
            }

            Reach(name: inverse.Tokens.Value);
            Reach(name: inverse.Codes.Value);
        }

        void Reach(string? name) {
            if (
                (name is not null) &&
                catalog.TryResolve(
                    handle: out var handle,
                    lane: StateLane.Document,
                    name: name
                )
            ) {
                ReachOrdinal(ordinal: handle.Ordinal);
            }
        }

        Reach(name: row.Tokens);
        Reach(name: row.Board);
        Reach(name: row.Turn);
        Reach(name: row.Verdict);
        Reach(name: row.Legal);
        Reach(name: row.Reach);
        Reach(name: row.Held);
        Reach(name: row.Counts);
        Reach(name: row.Scores);
        Reach(name: row.Chance?.Row);

        foreach (var zone in (row.Zones ?? [])) {
            Reach(name: zone);
        }

        if (row.Score is { } scoreProgram) {
            try {
                RuleDataflow.CollectExpression(
                    into: scoreReads,
                    tokens: RuleCompiler.CompileExpression(
                        context: context,
                        expression: scoreProgram,
                        kind: CellKind.Int,
                        ruleName: row.Name,
                        verb: "search score"
                    )
                );
            } catch (RuleException) {
                return judge;
            }

            foreach (var access in scoreReads) {
                ReachOrdinal(ordinal: access.RowOrdinal);
            }
        }

        var kept = new bool[judge.Length];

        for (var grew = true; grew;) {
            grew = false;

            for (var index = 0; (index < judge.Length); index++) {
                if (kept[index]) {
                    continue;
                }

                var reaches = false;

                // A write with no resolved row could land anywhere, so its rule stays.
                foreach (var write in accesses.Writes(rule: index)) {
                    reaches |= (JudgeAccesses.InScope(access: write, member: row.Member) && ((write.Row < 0) || reached.Contains(item: write.Row)));
                }
                if (!reaches) {
                    continue;
                }

                grew = true;
                kept[index] = true;

                if (judge[index].ForEachOrdinal >= 0) {
                    ReachOrdinal(ordinal: judge[index].ForEachOrdinal);
                }
                foreach (var read in accesses.Reads(rule: index)) {
                    if (JudgeAccesses.InScope(access: read, member: row.Member)) {
                        ReachOrdinal(ordinal: read.Row);
                    }
                }
            }
        }

        var scoped = new List<CompiledRule>(capacity: judge.Length);

        for (var index = 0; (index < judge.Length); index++) {
            if (kept[index]) {
                scoped.Add(item: judge[index]);
            }
        }

        return [.. scoped];
    }
    /// <summary>Derives one job's plan, or names why the job cannot run.</summary>
    /// <param name="definition">The world.</param>
    /// <param name="row">The job.</param>
    /// <param name="judgeCost">The work units one judge run costs.</param>
    /// <param name="allowance">The work units a tick may spend on the job: the job's share of what the sheet and
    /// the search's own per-tick upkeep leave.</param>
    /// <param name="position">The work units folding one position key costs.</param>
    /// <param name="context">The rule compile context, for compiling <see cref="WorldSearchRow.Score"/>.</param>
    /// <param name="plan">The plan.</param>
    /// <param name="score">The compiled score program the job's judge reads, or <see langword="null"/>.</param>
    /// <param name="reason">Why the job cannot run, or empty.</param>
    public static bool TryPlan(WorldDefinition definition, WorldSearchRow row, long judgeCost, long allowance, long position, WorldFactsCompileContext context, out SearchPlan? plan, out CompiledProgram? score, out string reason) {
        score = null;
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: row);
        ArgumentNullException.ThrowIfNull(argument: context);
        plan = null;

        var tokens = WorldDefinitionRows.FindStateRow(
            rows: definition.State,
            name: row.Tokens
        );
        CompiledTopology? topology = null;
        StateDomain.CellsOf? cells = null;
        string[] zones = [];

        if ((row.Board is null) == (row.Zones is null)) {
            reason = $"search '{row.Name}' names exactly one of board and zones";

            return false;
        }
        if (row.Zones is { } zoneNames) {
            // A zone job's tokens row is the zones' shared domain: its keys are the tokens, its values are its own.
            if (
                (tokens is not { IsKeyed: true }) ||
                (tokens.Kind is CellKind.Text or CellKind.Vector) ||
                (tokens.EffectiveDomain is StateDomain.CellsOf or StateDomain.Ring or StateDomain.Tally or StateDomain.Window or StateDomain.KeysOf { Ordered: true })
            ) {
                reason = $"search '{row.Name}' tokens '{row.Tokens}' must be the keyed row the zones draw their tokens from";

                return false;
            }
            if (zoneNames.Count < 2) {
                reason = $"search '{row.Name}' zones names {zoneNames.Count}; a transfer needs at least two";

                return false;
            }

            zones = new string[zoneNames.Count];

            for (var index = 0; (index < zoneNames.Count); index++) {
                var zoneName = zoneNames[index];

                if (
                    (WorldDefinitionRows.FindStateRow(
                    rows: definition.State,
                    name: zoneName
                ) is not { } zone) ||
                    (zone.EffectiveDomain is not StateDomain.KeysOf { Ordered: true } keysOf) ||
                    !string.Equals(
                    a: keysOf.Row.Value,
                    b: row.Tokens,
                    comparisonType: StringComparison.Ordinal
                )
                ) {
                    reason = $"search '{row.Name}' zones[{index}] '{zoneName}' must be an ordered zone over '{row.Tokens}'";

                    return false;
                }
                if (Array.IndexOf(
                    array: zones,
                    count: index,
                    startIndex: 0,
                    value: zoneName
                ) >= 0) {
                    reason = $"search '{row.Name}' zones names '{zoneName}' more than once";

                    return false;
                }

                zones[index] = zoneName;
            }
        } else {
            var board = WorldDefinitionRows.FindStateRow(
                rows: definition.State,
                name: row.Board!
            );

            if (
                (tokens is not { IsKeyed: true, Kind: CellKind.Int }) ||
                (tokens.EffectiveDomain is StateDomain.CellsOf or StateDomain.Ring or StateDomain.Tally or StateDomain.Window)
            ) {
                reason = $"search '{row.Name}' tokens '{row.Tokens}' must be a keyed integer row";

                return false;
            }
            if (
                (board?.EffectiveDomain is not StateDomain.CellsOf boardCells) ||
                (board.Kind != CellKind.Int) ||
                (WorldTopologyCompilation.Find(
                definition: definition,
                name: boardCells.Topology
            ) is not { } boardTopology) ||
                (boardTopology.Kind == TopologyKind.Field)
            ) {
                reason = $"search '{row.Name}' board '{row.Board}' must be an integer board over a discrete topology";

                return false;
            }

            cells = boardCells;
            topology = boardTopology;
        }

        var cellCount = (topology?.CellCount ?? zones.Length);

        if (!TryCompileShapes(
            definition: definition,
            reason: out reason,
            row: row,
            shapes: out var shapes,
            tokens: tokens,
            topology: topology
        )) {
            return false;
        }

        WorldPlacementBoard? binding = null;

        foreach (var placement in definition.Placements) {
            if (
                (row.Board is not null) &&
                (placement.Board is { } facet) &&
                string.Equals(
                a: facet.Occupancy,
                b: row.Board,
                comparisonType: StringComparison.Ordinal
            )
            ) {
                binding = facet;

                break;
            }
        }

        var turnName = (row.Turn ?? binding?.Turn);
        var verdictName = (row.Verdict ?? binding?.Verdict);

        if (
            (turnName is null) ||
            (verdictName is null)
        ) {
            reason = $"search '{row.Name}' names no turn or verdict row and no tabletop board binding over '{row.Board}' supplies them";

            return false;
        }
        if (WorldDefinitionRows.FindStateRow(
            rows: definition.State,
            name: turnName
        ) is not { IsSlot: true, Kind: CellKind.Int }) {
            reason = $"search '{row.Name}' turn '{turnName}' must be an integer slot row";

            return false;
        }
        if (WorldDefinitionRows.FindStateRow(
            rows: definition.State,
            name: verdictName
        ) is not { IsSlot: true, Kind: CellKind.Int }) {
            reason = $"search '{row.Name}' verdict '{verdictName}' must be an integer slot row";

            return false;
        }
        if (row.Legal is { } legalName) {
            if (
                (WorldDefinitionRows.FindStateRow(
                rows: definition.State,
                name: legalName
            ) is not { Kind: CellKind.Int, EffectiveDomain: StateDomain.KeysOf keysOf }) ||
                !string.Equals(
                a: keysOf.Row.Value,
                b: row.Tokens,
                comparisonType: StringComparison.Ordinal
            )
            ) {
                reason = $"search '{row.Name}' legal '{legalName}' must be an integer row keyed by '{row.Tokens}'";

                return false;
            }
            if (cellCount > BoardMask.MaxCells) {
                reason = $"search '{row.Name}' legal masks need at most {BoardMask.MaxCells} cells; the job has {cellCount}";

                return false;
            }
        }
        if (
            (row.Reach is not null) ||
            (row.Held is not null)
        ) {
            if (
                (row.Reach is null) ||
                (row.Held is null)
            ) {
                reason = $"search '{row.Name}' reach and held must be authored together";

                return false;
            }
            if (cells is null) {
                reason = $"search '{row.Name}' reach paints a board, and a job over zones has none; read legal or counts instead";

                return false;
            }
            if (
                (WorldDefinitionRows.FindStateRow(
                rows: definition.State,
                name: row.Reach
            ) is not { Kind: CellKind.Int, EffectiveDomain: StateDomain.CellsOf reachDomain }) ||
                !string.Equals(
                a: reachDomain.Topology,
                b: cells.Topology,
                comparisonType: StringComparison.Ordinal
            )
            ) {
                reason = $"search '{row.Name}' reach '{row.Reach}' must be an integer board over the same topology as '{row.Board}'";

                return false;
            }
            if (reachDomain.Empty == 1L) {
                reason = $"search '{row.Name}' reach '{row.Reach}' declares empty 1, the value the job paints a reachable cell with";

                return false;
            }
            if (WorldDefinitionRows.FindStateRow(
                rows: definition.State,
                name: row.Held
            ) is not { IsSlot: true, Kind: CellKind.Int }) {
                reason = $"search '{row.Name}' held '{row.Held}' must be an integer slot row";

                return false;
            }
        }
        if (row.Counts is { } countsName) {
            if (
                (WorldDefinitionRows.FindStateRow(
                rows: definition.State,
                name: countsName
            ) is not { Kind: CellKind.Int, EffectiveDomain: StateDomain.KeysOf countsKeysOf }) ||
                !string.Equals(
                a: countsKeysOf.Row.Value,
                b: row.Tokens,
                comparisonType: StringComparison.Ordinal
            )
            ) {
                reason = $"search '{row.Name}' counts '{countsName}' must be an integer row keyed by '{row.Tokens}'";

                return false;
            }
        }

        var off = ((topology is null)
            ? -1L
            : (tokens.Min ?? -1L)
        );

        if (
            (off >= 0L) &&
            (off < cellCount)
        ) {
            reason = $"search '{row.Name}' tokens '{row.Tokens}' declares min {off}, a cell of the board; a token off the board needs a value that is no cell";

            return false;
        }
        if (
            (row.Depth < 1) ||
            (row.Depth > SearchCapacity.MaxDepth)
        ) {
            reason = $"search '{row.Name}' depth {row.Depth} must lie in 1..{SearchCapacity.MaxDepth}";

            return false;
        }
        if (
            ((row.Depth > 1) || (row.Best is not null) || (row.Method == SearchMethod.MonteCarlo)) &&
            (row.Score is null) &&
            (row.Scores is null)
        ) {
            reason = $"search '{row.Name}' names no score or scores — a depth past one, a best row, or the MonteCarlo method needs one to compare plies by";

            return false;
        }
        if (
            (row.Score is not null) &&
            (row.Scores is not null)
        ) {
            reason = $"search '{row.Name}' names both score and scores; author exactly one";

            return false;
        }
        if (
            (row.Scores is not null) &&
            (row.Method == SearchMethod.MonteCarlo)
        ) {
            reason = $"search '{row.Name}' scores is a per-seat row the MonteCarlo method's outcome backprop does not read; author score instead, or use negamax";

            return false;
        }
        if (!Enum.IsDefined(value: row.Method)) {
            reason = $"search '{row.Name}' names an unknown method";

            return false;
        }
        if (
            (row.Iterations < 1) ||
            (row.Iterations > SearchCapacity.MaxIterations)
        ) {
            reason = $"search '{row.Name}' iterations {row.Iterations} must lie in 1..{SearchCapacity.MaxIterations}";

            return false;
        }

        if (row.Score is { } scoreProgram) {
            try {
                score = (CompiledProgram)RuleCompiler.CompileExpression(
                    expression: scoreProgram,
                    kind: CellKind.Int,
                    ruleName: row.Name,
                    verb: "search score",
                    context: context
                );
            } catch (RuleException exception) {
                reason = exception.Message;

                return false;
            }
            var scoreNeeds = new RuleNeedsBuilder();

            RuleDataflow.CollectExpressionFacts(
                into: scoreNeeds,
                tokens: score
            );
            if (scoreNeeds.Build().Facets.Count != 0) {
                reason = $"search '{row.Name}' score reads a fact only the world host answers; a search host cannot evaluate it";

                return false;
            }
        }
        foreach (var input in new[] { row.Enabled, row.Revision }) {
            if ((input is not null) && (WorldDefinitionRows.FindStateRow(rows: definition.State, name: input) is not { IsKeyed: false, Kind: CellKind.Int })) {
                reason = $"search '{row.Name}' input '{input}' must be an integer slot";
                return false;
            }
        }
        if ((row.Revision is not null) && (row.Best is null)) {
            reason = $"search '{row.Name}' revision requires a best output";
            return false;
        }
        if (row.Best is { } bestName) {
            if (WorldDefinitionRows.FindStateRow(
                rows: definition.State,
                name: bestName
            ) is not { IsKeyed: true, Kind: CellKind.Int } bestRow) {
                reason = $"search '{row.Name}' best '{bestName}' must be a keyed integer row";

                return false;
            }

            foreach (var cell in ((row.Revision is null) ? new[] { "token", "to", "score" } : new[] { "token", "to", "score", "revision" })) {
                if (!bestRow.HasCell(key: cell)) {
                    reason = $"search '{row.Name}' best '{bestName}' must declare cell '{cell}'";

                    return false;
                }
            }
        }
        if (row.Scores is { } scoresName) {
            if (
                (WorldDefinitionRows.FindStateRow(
                rows: definition.State,
                name: scoresName
            ) is not { IsKeyed: true, Kind: CellKind.Int } scoresRow) ||
                (scoresRow.CellCeiling < 2)
            ) {
                reason = $"search '{row.Name}' scores '{scoresName}' must be a keyed integer row with room for at least two cells, one per seat";

                return false;
            }
        }

        if (
            (row.Nodes is { } authored) &&
            ((authored < 1) || (authored > SearchCapacity.MaxNodesPerTick))
        ) {
            reason = $"search '{row.Name}' nodes {authored} must lie in 1..{SearchCapacity.MaxNodesPerTick}";

            return false;
        }

        SearchChancePlan? chance = null;

        if (row.Chance is { } chanceRow) {
            if (
                (chanceRow.AtDepth < 0) ||
                (chanceRow.AtDepth >= row.Depth)
            ) {
                reason = $"search '{row.Name}' chance atDepth {chanceRow.AtDepth} must lie in 0..{(row.Depth - 1)}";

                return false;
            }
            if (row.Score is null) {
                reason = $"search '{row.Name}' chance needs a score to average over — declare one, as a depth past one already requires";

                return false;
            }
            if (!TryBuildChance(
                definition: definition,
                jobName: row.Name,
                chanceRow: chanceRow,
                chance: out chance,
                reason: out reason
            )) {
                return false;
            }
        }

        if (!TryPrice(definition, row, judgeCost, allowance, position, 0L, context, shapes, cellCount, chance, score, out var work, out reason)) {
            return false;
        }

        plan = new SearchPlan(
            Name: row.Name,
            Tokens: row.Tokens,
            Topology: topology,
            Zones: zones,
            CellCount: cellCount,
            Turn: turnName,
            Verdict: verdictName,
            Off: off,
            Nodes: (row.Nodes ?? SearchCapacity.MaxNodesPerTick),
            Work: work,
            Depth: row.Depth,
            Best: row.Best,
            Shapes: shapes,
            Legal: row.Legal,
            Reach: row.Reach,
            Held: row.Held,
            Counts: row.Counts,
            Accept: (binding?.Accept ?? 1L),
            Method: row.Method,
            Iterations: row.Iterations,
            Chance: chance,
            Enabled: row.Enabled,
            Revision: row.Revision,
            Scores: row.Scores
        ) {
            Scored = (score is not null),
            SeatCapacity = CapacityOf(context: context, row: row.Scores),
            TokenCapacity = CapacityOf(context: context, row: row.Tokens),
        };
        reason = string.Empty;

        return true;
    }

    // The most cells a row the plan names can hold, read from declarations: what the job's per-token and per-seat state
    // and its work are priced at. Zero for a row the plan does not name.
    private static int CapacityOf(WorldFactsCompileContext context, string? row) => ((row is null)
        ? 0
        : ((int)Math.Min(
            val1: int.MaxValue,
            val2: context.RowCapacity(name: row)
        ))
    );
    // Price only after the plan's authored inputs are validated. Keeping this separate lets admission reserve every
    // job's stamp rows before giving any job the remainder, without compiling its score a second time.
    private static bool TryPrice(WorldDefinition definition, WorldSearchRow row, long judgeCost, long allowance, long position, long upkeep,
        WorldFactsCompileContext context, SearchShapePlan[] shapes, int cellCount, SearchChancePlan? chance, CompiledProgram? score,
        out SearchWork work, out string reason) {
        work = default;
        var scoreCost = ((score is null)
            ? RuleWork.Zero
            : RuleWorkBudget.ExpressionCost(
                context: context,
                kind: CellKind.Int,
                tokens: score
            )
        );

        if (!scoreCost.IsKnown) {
            reason = $"search '{row.Name}' has no work allowance: one score read is {scoreCost}";

            return false;
        }

        work = SearchWork.Price(
            allowance: allowance,
            cellCount: cellCount,
            chanceCells: (chance?.CellCount ?? 0),
            depth: row.Depth,
            judge: judgeCost,
            keyed: (SearchCapacity.TranspositionEntriesOf(
                chanceAtDepth: (chance?.AtDepth ?? -1),
                depth: row.Depth,
                method: row.Method,
                perSeat: (row.Scores is not null),
                scored: (score is not null)
            ) > 0),
            method: row.Method,
            position: position,
            score: scoreCost.Units,
            seats: CapacityOf(context: context, row: row.Scores),
            shapes: shapes,
            tokens: CapacityOf(context: context, row: row.Tokens),
            upkeep: upkeep
        );

        if (
            (work.Minimum == long.MaxValue) ||
            (work.Allowance < work.Minimum)
        ) {
            reason = $"search '{row.Name}' has too little work left: a tick may spend {work.Allowance} work units on it, and it needs {((work.Minimum == long.MaxValue)
                ? "more than any tick holds"
                : work.Minimum.ToString(provider: System.Globalization.CultureInfo.InvariantCulture))} to make progress — a restart at {work.Restart}, a replay of {work.Scopes} plies at {work.Candidate} each (one judge run is {judgeCost}), and one unit at {work.Unit}";

            return false;
        }

        reason = string.Empty;
        return true;
    }

    /// <summary>Plans search from an existing compilation and its shared work sheet, without compiling rules or
    /// interactions again. The returned plans, judges, and scores follow the definition's search row order.</summary>
    /// <param name="compilation">The unchanged definition's compilation receipt.</param>
    /// <param name="plans">The search plans.</param>
    /// <param name="judges">Each plan's compiled judge rules.</param>
    /// <param name="scores">Each plan's score, or null when absent.</param>
    /// <param name="reason">Why planning refused, or empty on success.</param>
    public static bool TryPlanAll(WorldRuleCompilation compilation, out SearchPlan[] plans, out CompiledRule[][] judges, out CompiledProgram?[] scores, out string reason) {
        ArgumentNullException.ThrowIfNull(compilation);
        return TryPlanAll(compilation.Definition, compilation.Rules, out plans, out judges, out scores, out reason);
    }

    // Every job's plan against the compiled rules. Each job's allowance is the step lane
    // (SearchCapacity.MaxWorkUnitsPerStep) less its own per-tick upkeep, never what the rules' sheet or another job
    // leaves, so no other rule or job changes what one job may spend; the set as a whole is admitted by its price
    // (ArenaSearch.TryAdmit), its jobs' resident bytes and upkeep summed.
    internal static bool TryPlanAll(WorldDefinition definition, CompiledRule[] rules, out SearchPlan[] plans, out CompiledRule[][] judges, out CompiledProgram?[] scores, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: rules);

        var rows = definition.Search.Rows;

        judges = new CompiledRule[rows.Count][];
        plans = new SearchPlan[rows.Count];
        scores = new CompiledProgram?[rows.Count];

        if (rows.Count == 0) {
            reason = string.Empty;

            return true;
        }

        var context = WorldFactsCompiler.Context(definition: definition);
        var frame = JudgeRules(rules: rules);
        // Every job's judge is a closure over the same frame's accesses, gathered once.
        var frameAccesses = JudgeAccesses.Of(judge: frame);

        var resolvedPlans = new ArenaSearchPlan[rows.Count];

        // Validate and compile each job before resolving its dependency rows. Upkeep is shared by every job,
        // whereas position keys are priced from the rows that particular job actually folds.
        for (var index = 0; (index < rows.Count); index++) {
            judges[index] = JudgeRules(
                accesses: frameAccesses,
                catalog: definition.StateCatalog,
                context: context,
                judge: frame,
                row: rows[index]
            );

            var judgeCost = JudgeCost(
                context: context,
                judge: judges[index],
                member: rows[index].Member
            );

            if (!judgeCost.IsKnown) {
                reason = $"search '{rows[index].Name}' has no work allowance: one judge run is {judgeCost}";

                return false;
            }
            if (!TryPlan(
                definition: definition,
                row: rows[index],
                allowance: long.MaxValue,
                judgeCost: judgeCost.Units,
                position: 0L,
                context: context,
                plan: out var plan,
                score: out var compiledScore,
                reason: out reason
            )) {
                return false;
            }

            plans[index] = plan!;
            scores[index] = compiledScore;
            if (!ArenaSearchPlan.TryResolve(plan!, definition.StateCatalog, out var resolved, out reason)) { return false; }
            resolvedPlans[index] = resolved!;
            try {
                RuleCompiler.RequireEnclosedAudience(
                    resolved.Dependencies(RuleDataflow.KeyRows(judges[index], compiledScore, rows[index].Member)), resolved.Outputs(),
                    rows[index].Name, context, RuleRefusal.SearchWidensAudience);
            } catch (RuleException exception) {
                reason = exception.Message;
                return false;
            }
        }

        for (var index = 0; (index < plans.Length); index++) {
            var plan = plans[index];
            var resolved = resolvedPlans[index];
            var keyRows = resolved.Dependencies(RuleDataflow.KeyRows(judges[index], scores[index], rows[index].Member));
            var outputs = resolved.Outputs();
            // Every tick checks the job's audience, and a completed job checks again immediately before landing; every
            // tick also stamps the rows its key folds that it does not write itself.
            var disclosure = RuleCompiler.DisclosureCost(keyRows, outputs, context) * 2L;
            if (!disclosure.IsKnown) { reason = $"search '{plan.Name}' has unbounded audience checks"; return false; }
            var upkeep = disclosure.Units;
            var position = 0L;
            foreach (var ordinal in keyRows) {
                position = Puck.Maths.BinaryIntegerFunctions.AddSaturating(position, context.RowCapacity(ordinal));
                if (!outputs.Contains(ordinal)) {
                    upkeep = Puck.Maths.BinaryIntegerFunctions.AddSaturating(upkeep, context.RowCapacity(ordinal));
                }
            }
            var allowance = Math.Max(val1: 0L, val2: (SearchCapacity.MaxWorkUnitsPerStep - upkeep));

            if (!TryPrice(definition, rows[index], plan.Work.Judge, allowance, position, upkeep, context,
                plan.Shapes, plan.CellCount, plan.Chance, scores[index], out var work, out reason)) {
                var priced = resolvedPlans[index].Dependencies(RuleDataflow.KeyRows(judges[index], scores[index], rows[index].Member))
                    .Append(resolvedPlans[index].TokensOrdinal).Append(resolvedPlans[index].ScoresOrdinal);
                var uncapped = judges[index].Aggregate(
                    seed: WorldRuleWorkBudget.RowsAtCeiling(context: context, ordinals: priced),
                    func: (names, judge) => [.. names.Union(second: WorldRuleWorkBudget.RowsAtCeiling(context: context, rule: judge), comparer: StringComparer.Ordinal)]);
                if (uncapped.Count > 0) {
                    reason += $"; {string.Join(separator: ", ", values: uncapped.Select(selector: static name => $"'{name}'"))} declare no capacity and are priced at the {StateCapacity.MaxCellsPerRow}-cell ceiling they may grow to: author each one's capacity, or key it over a capped token domain";
                }
                return false;
            }
            plans[index] = plan with { Work = work };
            resolvedPlans[index] = resolved with { Work = work };
        }

        // The job set is admitted by its price, the question the installing search asks again of the same plans.
        return ArenaSearch.TryAdmit(plans: resolvedPlans, price: out _, reason: out reason);
    }
}
