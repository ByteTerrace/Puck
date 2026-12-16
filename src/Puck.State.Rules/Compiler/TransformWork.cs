using Puck.Maths;

namespace Puck.State.Rules;

/// <summary>Prices one firing of an arena transform from the operands it can touch, all known at compile time: a
/// fixed door, the scratch each kernel leases, the cells it visits, and the journal entries its writes record. A
/// firing reaches the live arena alone, so nothing here scales with the rest of the document.</summary>
/// <remarks>The unit is one element operation, the currency of every other kernel price on the work sheet. A journal
/// entry, a leased scratch element, and a vector component copied are each one; an arena cell door — its layout,
/// admission and presence reads — is <see cref="Door"/> beyond the entries it records.</remarks>
public static class TransformWork {
    /// <summary>The fixed door every arena effect arm charges once per firing: dispatch, binding resolution, the row
    /// shape checks, and the refusal path.</summary>
    public const long Call = RuleWorkBudget.DoorUnits;
    /// <summary>One arena cell door beyond the journal entries it records: the row layout, the admission of the
    /// value, the enum lookup, and the presence read.</summary>
    public const long Door = 4L;
    /// <summary>The flat price a Markov source's one emission carries: a walk of up to its bound's tokens, each a
    /// weighted draw, joined into text.</summary>
    public const long MarkovEmission = 4_096L;
    /// <summary>The register operations a kernel's inner loop performs (a mask test, a compare, an add, a queue step)
    /// that one element operation's price covers. A constraint solver's loop, or a distance search's
    /// (<see cref="BoardQueries.DistancesWork"/>), touches no arena cell or journal, only its own scratch, so it is
    /// counted in these operations and converted, rounding up, while the scratch it leases is priced in elements;
    /// <c>ConstraintSolvers</c> in <c>puck bench kernels</c> measures what they cost against the element figure
    /// <c>puck bench calibrate rules</c> calibrates.</summary>
    public const long SolverOperationsPerUnit = 32L;

    /// <summary>Returns the element operations a constraint solver's register operations are priced at.</summary>
    /// <param name="operations">The register operations, at most.</param>
    /// <returns>The units, rounded up.</returns>
    public static long SolverOperations(long operations) => ((operations + (SolverOperationsPerUnit - 1L)) / SolverOperationsPerUnit);

    // A board cell store records its number and presence lanes; a lattice carries no trait and feeds no derived board.
    private const long BoardEntries = 2L;
    // Pcg32XshRr.Advance composes the affine step with itself once per bit of a 64-bit count, two multiply-adds a bit.
    private const long SeekSteps = 64L;
    private const long Seek = (2L * SeekSteps);
    // One base-generator step and its output permutation.
    private const long Sample = 2L;
    // PrivateDraw's keyed sample: four SHA-256 compressions (two for the inner hash, two for the outer), each 64 rounds
    // over a 48-word message schedule, with the key and message packed around them.
    private const long PrivateSample = 512L;
    // Pcg32Extended ticks its table once every 2^16 base draws, a mixed-radix increment over all k words.
    private const long TableTickPeriod = 65_536L;
    // A cell can override the row's behavior. Price the six clock lanes a live write may rebase
    // without inspecting current members, including on an authored row with no row-level trait.
    private const long ClockEntries = 6L;

    /// <summary>Returns the work one board cell store costs.</summary>
    public static long BoardWrite => (Door + BoardEntries);

    /// <summary>Returns the most work one set write of a board's cells costs (<see cref="StateArena.TryWriteBoardCells"/>):
    /// one door that admits the value, the presence and plane words it reads to find the cells that change, and, for
    /// every cell it can change, a read and the two lanes its store records. Two set writes over disjoint cells (a
    /// combine's members and the rest) are priced as one door each and the cells once.</summary>
    /// <param name="cells">The most cells the write can change.</param>
    /// <param name="words">The words of the board's cell sets.</param>
    /// <returns>The work units.</returns>
    public static long BoardCellsWrite(long cells, long words) => (BoardCellsDoor(words: words) + BoardCellStores(cells: cells));
    /// <summary>Returns the fixed work of one set write of a board's cells: its door and the presence and plane words it
    /// reads, whatever the cells it changes.</summary>
    /// <param name="words">The words of the board's cell sets.</param>
    /// <returns>The work units.</returns>
    public static long BoardCellsDoor(long words) => (Door + (4L * words));
    /// <summary>Returns the work the set writes of a board store into at most <paramref name="cells"/> cells: a read and
    /// the two lanes each store records.</summary>
    /// <param name="cells">The most cells the writes can change together.</param>
    /// <returns>The work units.</returns>
    public static long BoardCellStores(long cells) => (cells * (1L + BoardEntries));
    /// <summary>Returns the work reading the cells of a board whose value lies in a range costs
    /// (<see cref="StateArena.TryReadBoardRange"/>): the plane words the range covers when the row's declarations give it
    /// a plane window (<see cref="BoardMask.TryPlaneWindow"/>), else a read of every cell.</summary>
    /// <param name="context">The compile context the row resolves against.</param>
    /// <param name="rowOrdinal">The board row's catalog ordinal.</param>
    /// <param name="lower">The range's inclusive lower bound.</param>
    /// <param name="upper">The range's inclusive upper bound.</param>
    /// <param name="cells">The board's cell count.</param>
    /// <returns>The work units.</returns>
    public static long BoardRangeRead(RuleCompileContext context, int rowOrdinal, long lower, long upper, int cells) => (TryPlaneWindow(
        context: context,
        lower: out var windowLower,
        rowOrdinal: rowOrdinal,
        width: out var width
    )
        ? BitmapIndex.RangeReads(lanes: cells, lower: lower, upper: upper, width: width, windowLower: windowLower)
        : cells);
    /// <summary>Returns the most a board range read can cost for any range: the costliest range over the row's planes
    /// (<see cref="BitmapIndex.MostRangeReads"/>), or a read of every cell when the row keeps no planes. A range the rule
    /// computes while it runs is priced at this.</summary>
    /// <param name="context">The compile context the row resolves against.</param>
    /// <param name="rowOrdinal">The board row's catalog ordinal.</param>
    /// <param name="cells">The board's cell count.</param>
    /// <returns>The words read.</returns>
    public static long MostBoardRangeRead(RuleCompileContext context, int rowOrdinal, int cells) => (TryPlaneWindow(
        context: context,
        lower: out _,
        rowOrdinal: rowOrdinal,
        width: out var width
    )
        ? BitmapIndex.MostRangeReads(lanes: cells, width: width)
        : cells);
    /// <summary>Reads a board row's plane window from its declarations, as the arena keeps its planes.</summary>
    /// <param name="context">The compile context the row resolves against.</param>
    /// <param name="rowOrdinal">The board row's catalog ordinal.</param>
    /// <param name="lower">The window's least value, or zero.</param>
    /// <param name="width">How many values the window holds, or zero.</param>
    /// <returns><see langword="true"/> when the row keeps planes.</returns>
    public static bool TryPlaneWindow(RuleCompileContext context, int rowOrdinal, out long lower, out int width) {
        ArgumentNullException.ThrowIfNull(argument: context);

        lower = 0L;
        width = 0;

        return ((context.FindRowAt(rowOrdinal: rowOrdinal) is { } row) && BoardMask.TryPlaneWindow(
            catalog: context.Catalog,
            lower: out lower,
            row: row,
            rowOrdinal: rowOrdinal,
            width: out width
        ));
    }

    /// <summary>Returns the work one live numeric store into a keyed or pool row costs: its number and presence lanes,
    /// the clock lanes a traited row rebases, and the derived boards the stored cell feeds.</summary>
    /// <param name="context">The compile context the row resolves against.</param>
    /// <param name="rowOrdinal">The written row's catalog ordinal.</param>
    /// <returns>The work units.</returns>
    public static long LiveWrite(RuleCompileContext context, int rowOrdinal) => (((Door + BoardEntries) + ((context.FindRowAt(rowOrdinal: rowOrdinal) is not { Generated: true, Advance: null })
        ? ClockEntries
        : 0L
    )) + Dependents(
        context: context,
        rowOrdinal: rowOrdinal
    ));
    /// <summary>Returns the work reading and writing every lane of one member cell costs, vector components
    /// included.</summary>
    /// <param name="context">The compile context the row resolves against.</param>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <returns>The work units.</returns>
    public static long Cell(RuleCompileContext context, int rowOrdinal) {
        var dimensions = Dimensions(
            context: context,
            rowOrdinal: rowOrdinal
        );

        var row = context.FindRowAt(rowOrdinal: rowOrdinal);
        var lanes = 3L + MetadataWidth(row); // number, presence, member key and optional metadata
        if (row is null or { Kind: CellKind.Text }) { lanes++; }
        return (2L * (lanes + ((dimensions > 0L) ? (1L + dimensions) : 0L)));
    }
    // An authored cell may supply its own clock, behavior, visibility or observation. Generated pool
    // cells can carry a seed clock, and only a field with declared advance adds the behavior column.
    internal static long MetadataWidth(StateRowDeclaration? row) => row is { Generated: true }
        ? ClockEntries + (row.Advance is null ? 0L : 1L)
        : ClockEntries + 3L;

    /// <summary>Prices permutation checks, the positional view, two links per member and the row endpoints.</summary>
    /// <param name="context">The compile context.</param>
    /// <param name="rowOrdinal">The row ordinal.</param>
    /// <param name="members">The admitted member room.</param>
    public static long Reorder(RuleCompileContext context, int rowOrdinal, long members) =>
        (((8L * members) + 2L) + Membership(context: context, members: members, rowOrdinal: rowOrdinal));
    /// <summary>Prices one stable-slot removal and insertion, including link edits, payloads and derived boards.</summary>
    /// <param name="context">The compile context.</param>
    /// <param name="fromOrdinal">The source row.</param>
    /// <param name="fromMembers">The admitted source room.</param>
    /// <param name="toOrdinal">The destination row.</param>
    /// <param name="toMembers">The admitted destination room.</param>
    public static long Move(RuleCompileContext context, int fromOrdinal, long fromMembers, int toOrdinal, long toMembers) =>
        ((((((((3L * Door) + Dimensions(context: context, rowOrdinal: fromOrdinal)) + Cell(context: context, rowOrdinal: fromOrdinal)) +
        Cell(context: context, rowOrdinal: toOrdinal)) + 10L) + toMembers.CeilingDivide(divisor: 64L)) +
        Membership(context: context, members: fromMembers, rowOrdinal: fromOrdinal)) + Membership(context: context, members: toMembers, rowOrdinal: toOrdinal));
    /// <summary>Returns the work drawing up to <paramref name="samples"/> bounded selections from one site's stream costs, charging the full
    /// raw-word attempt budget for each selection: the
    /// open's cursor and mask reads and its one seek, each sample, and the close's cursor and mask stores and the
    /// recorded sample. The site's seed was folded when the host was built, so no term here reads the instance's
    /// identity or the site's descriptor.</summary>
    /// <param name="context">The compile context the site's row resolves against.</param>
    /// <param name="rowOrdinal">The draw site row's catalog ordinal.</param>
    /// <param name="samples">The most bounded selections one firing makes.</param>
    /// <returns>The work units.</returns>
    /// <remarks>A secret site takes one keyed sample per draw and seeks nothing. An extended source rebuilds its
    /// table when its cached generator is not already at the site's cursor, seeks the whole extended generator, and
    /// ticks its table at most once per <c>2^16</c> draws.</remarks>
    public static long Draws(RuleCompileContext context, int rowOrdinal, long samples) {
        samples *= GeneratorCapacity.MaxBoundedAttempts;
        var draw = context.FindRowAt(rowOrdinal: rowOrdinal)?.Draw;
        var generator = (((draw is not null) && GeneratorEngine.TryResolveSource(
            draw: draw,
            generator: out var resolved,
            generators: context.Generators,
            reason: out _
        ))
            ? resolved
            : null
        );
        var masks = ((generator is null)
            ? 0L
            : (4L * StateGenerator.MaskCount(generator: generator))
        );
        var edges = (((2L * Door) + (2L * masks)) + BoardWrite);

        if (draw?.PrivateStream == true) { return edges + samples * PrivateSample; }
        if (generator?.Extended is { } extended) {
            var k = ((long)extended.K);
            var rebuild = ((2L * k) + (extended.Script?.Count ?? 0));
            var extendedSeek = ((Seek + SeekSteps) + (k * Seek));

            // A refused bounded sample can rebuild once more to restore the open stream.
            return ((((edges + (2L * rebuild)) + (4L * extendedSeek)) + (samples * (Sample + 1L))) + ((1L + (samples / TableTickPeriod)) * (2L * k)));
        }

        return (edges + Seek) + (samples * Sample);
    }
    /// <summary>Returns the work one emission of a draw site's source costs, beyond the generate effect's door: a Markov
    /// walk's flat <see cref="MarkovEmission"/>, and for a numeric source the draws of its one sample (<see cref="Draws"/>),
    /// two words for a weighted outcome, an orbit node or a plane point and one for any other.</summary>
    /// <param name="context">The compile context the site's row resolves against.</param>
    /// <param name="rowOrdinal">The draw site row's catalog ordinal.</param>
    /// <param name="source">The site's resolved source.</param>
    /// <returns>The work units.</returns>
    public static long Emission(RuleCompileContext context, int rowOrdinal, GeneratorSource source) => source switch {
        GeneratorSource.Markov => MarkovEmission,
        GeneratorSource.WeightedNumeric or GeneratorSource.SymmetryOrbit or GeneratorSource.UniformPlane => Draws(context: context, rowOrdinal: rowOrdinal, samples: 2L),
        _ => Draws(context: context, rowOrdinal: rowOrdinal, samples: 1L),
    };
    /// <summary>Returns the work one step of a compiled pattern costs: a binary search of its letter cuts and one
    /// transition.</summary>
    /// <param name="pattern">The compiled pattern.</param>
    /// <returns>The work units.</returns>
    public static long PatternStep(CompiledPattern pattern) => (1L + RuleWorkBudget.SearchSteps(count: pattern.LetterCount));

    // A keyed store moves at most the cell its token left and the cell it entered on every board it is the token row
    // of, and the one cell its token stands on for every board it is the code row of; each recomputed cell scans the
    // board's token row and stores two lanes.
    private static long Dependents(RuleCompileContext context, int rowOrdinal) =>
        context.DerivedBoards.Dependents(name: Name(context: context, rowOrdinal: rowOrdinal));
    // A membership change may rebuild a positional view and every board derived from it, each cell of which scans
    // the board's token row and stores two lanes.
    private static long Membership(RuleCompileContext context, int rowOrdinal, long members) =>
        ((members + 1L) + context.DerivedBoards.Membership(name: Name(context: context, rowOrdinal: rowOrdinal)));

    /// <summary>The boards derived from each row, priced by the row's name: what a keyed store into the row and a change
    /// of its membership may recompute. A function of the context's declarations, derived in one walk of its rows when
    /// first priced, so a price reads it in constant time rather than walking every row.</summary>
    internal sealed class Boards {
        private readonly Dictionary<string, long> m_dependents = new(comparer: StringComparer.Ordinal);
        private readonly Dictionary<string, long> m_membership = new(comparer: StringComparer.Ordinal);

        internal Boards(RuleCompileContext context) {
            foreach (var board in context.Rows) {
                if (board.Inverse is not { } inverse) {
                    continue;
                }

                var tokens = inverse.Tokens.Value;
                var codes = inverse.Codes.Value;
                var scan = (context.RowCapacity(name: tokens) + BoardEntries);
                var rebuild = (((long)board.CellCeiling) * scan);

                Add(into: m_dependents, name: tokens, units: (2L * scan));
                Add(into: m_dependents, name: codes, units: scan);
                Add(into: m_membership, name: tokens, units: rebuild);
                // A board whose token row is its code row rebuilds once when that row's membership changes.
                if (!string.Equals(a: codes, b: tokens, comparisonType: StringComparison.Ordinal)) {
                    Add(into: m_membership, name: codes, units: rebuild);
                }
            }
        }

        internal long Dependents(string name) => m_dependents.GetValueOrDefault(key: name);
        internal long Membership(string name) => m_membership.GetValueOrDefault(key: name);

        private static void Add(Dictionary<string, long> into, string name, long units) {
            ref var held = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(dictionary: into, key: name, exists: out _);

            held += units;
        }
    }
    private static long Dimensions(RuleCompileContext context, int rowOrdinal) => ((context.FindRowAt(rowOrdinal: rowOrdinal) is { Kind: CellKind.Vector } row)
        ? (context.FindSpace(name: row.Space)?.Identity.Dimensions ?? StateCapacity.MaxVectorDimensions)
        : 0L
    );
    private static string Name(RuleCompileContext context, int rowOrdinal) => ((((uint)rowOrdinal) < ((uint)context.Catalog.Count))
        ? context.Catalog.Descriptors[rowOrdinal].Name
        : string.Empty
    );
}
