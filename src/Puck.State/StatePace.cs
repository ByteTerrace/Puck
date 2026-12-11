namespace Puck.State;

/// <summary>The state a paced arg fold keeps between ticks, beside the paced row its answers land in
/// (<see cref="StateRowShape.Paced"/>): one generated row a field, each keyed as the paced row is, so the walk toward
/// one answer cell lives at that cell's own key in every field row. Being arena rows, the fields rewind with the firing
/// that wrote them, hash with the tick and travel in every checkpoint, and no host keeps a table of its own.</summary>
/// <remarks>
/// <para>A walk stands in one of two states. At rest (<see cref="Cursor"/> reads <see cref="Rest"/>, or the cell is
/// unheld) the answer cell holds the answer the fold landed over the inputs whose stamp <see cref="Inputs"/> holds.
/// In flight (<see cref="Cursor"/> at a member position) the answer cell is unheld, the walk has weighed every member
/// before that position over the inputs <see cref="Inputs"/> stamps, and <see cref="Chosen"/>, <see cref="Score"/>
/// and <see cref="Member"/> hold the best candidate it has met.</para>
/// <para>The rows are private (no reader is admitted) and generated, so no author declares, names or writes them;
/// only the paced write's door (<c>RuleEvaluator</c>'s paced firing) writes them, inside the firing's scope.</para>
/// </remarks>
public static class StatePace {
    /// <summary>The field whose cell holds the walk's next member position, or <see cref="Rest"/> at rest.</summary>
    public const string Cursor = "cursor";
    /// <summary>The field whose cell holds 1 once the walk has met a member with a score, else 0.</summary>
    public const string Chosen = "chosen";
    /// <summary>The field whose cell holds the best score the walk has met, as the score's raw encoding.</summary>
    public const string Score = "score";
    /// <summary>The field whose cell holds the member that scored best, first in the row's order on a tie.</summary>
    public const string Member = "member";
    /// <summary>The field whose cell holds the stamp of the inputs the walk (or, at rest, the landed answer) was
    /// weighed over: a digest that is never zero, so a fresh cell's zero names no inputs.</summary>
    public const string Inputs = "inputs";
    /// <summary>The cursor a walk at rest holds.</summary>
    public const long Rest = -1L;
    /// <summary>The fields in generation order, the order their rows follow the paced row in the catalog.</summary>
    public static IReadOnlyList<string> Fields { get; } = [Cursor, Chosen, Score, Member, Inputs];

    // Every generated field row's head: `$pace$<row>$<field>`, under the reserved prefix no author spells.
    private const string RowHead = "$pace";

    /// <summary>Returns the name of the generated row holding one field of a paced row's walks.</summary>
    /// <param name="row">The paced row's name.</param>
    /// <param name="field">One of <see cref="Fields"/>.</param>
    /// <returns>The generated row's name.</returns>
    /// <exception cref="InvalidOperationException">The paced row's name cannot qualify a generated name.</exception>
    public static CellName FieldRow(CellName row, string field) {
        try {
            return CellName.Parse(candidate: GeneratedName.Append(name: GeneratedName.Qualify(head: RowHead, name: row.Value), part: field));
        } catch (Exception exception) when (exception is ArgumentException or FormatException) {
            throw new InvalidOperationException(message: $"Paced row '{row.Value}' cannot generate its '{field}' row: {exception.Message}", innerException: exception);
        }
    }
    /// <summary>Returns the paced row a generated walk row serves (<see cref="FieldRow"/> read backwards).</summary>
    /// <param name="row">The candidate walk row's name.</param>
    /// <param name="paced">The paced row's name, on success.</param>
    /// <returns><see langword="true"/> when <paramref name="row"/> is one field's walk row of a paced row.</returns>
    public static bool TryPacedRow(CellName row, out CellName paced) {
        paced = default;
        if (!GeneratedName.TryStripHead(head: RowHead, name: row.Value, rest: out var rest)) {
            return false;
        }

        var joint = rest.LastIndexOf(value: GeneratedName.Joiner);

        if ((joint <= 0) || !Fields.Contains(value: rest[(joint + 1)..]) || !CellName.TryParse(candidate: rest[..joint], name: out paced, reason: out _)) {
            return false;
        }

        return true;
    }
    /// <summary>Decides whether a row may be paced: a numeric keyed row whose values hold still between writes, since a
    /// walk's answer is one cell's value, unheld while the walk is in flight, and the walk's state is keyed as the row
    /// is.</summary>
    /// <param name="row">The row.</param>
    /// <param name="reason">Why the row cannot be paced, or empty.</param>
    /// <returns><see langword="true"/> when the row can be paced.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="row"/> is <see langword="null"/>.</exception>
    public static bool TryValidate(StateRowShape row, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: row);

        reason = ((row.Kind is not (CellKind.Int or CellKind.Fixed))
            ? $"a paced row holds a fold's chosen member, an Int or Fixed value, not kind={row.Kind}"
            : ((row.Shape != RowShape.Keyed) || (row.EffectiveDomain is StateDomain.Tally or StateDomain.Window)
                ? "a paced row is a keyed table, since a cell whose walk is in flight is unheld, which a slot's one cell never is"
                : ((row.IsAdvancing || row.IsEasing || row.IsCycling || row.IsDraw || row.HostOwned || (row.Inverse is not null))
                    ? "a paced row's cells hold landed answers, so no trait moves them with time or serves them from a host"
                    : string.Empty)));

        return (reason.Length == 0);
    }
    /// <summary>Returns the generated rows that hold a paced row's walks, one a field in <see cref="Fields"/> order, each
    /// keyed as the paced row is and seeded at rest.</summary>
    /// <param name="row">The paced row.</param>
    /// <returns>The generated rows.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="row"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The row cannot be paced (<see cref="TryValidate"/>).</exception>
    public static StateRow[] Generate(StateRow row) {
        ArgumentNullException.ThrowIfNull(argument: row);

        if (!TryValidate(row: row, reason: out var reason)) {
            throw new InvalidOperationException(message: $"State row '{row.Name.Value}': {reason}.");
        }

        var hidden = new StateVisibility(Readers: []);
        var generated = new StateRow[Fields.Count];

        for (var index = 0; (index < generated.Length); index++) {
            var field = Fields[index];
            var seed = CellValue.Int(value: ((field == Cursor) ? Rest : 0L));

            generated[index] = new StateRow(
                Name: FieldRow(row: row.Name, field: field),
                Kind: CellKind.Int,
                Capacity: row.CellCeiling,
                Cells: [.. (row.Cells ?? []).Where(predicate: static cell => (cell is not null)).Select(selector: cell => new StateCell(Key: cell.Key, Value: seed))],
                Visibility: hidden
            ) { Generated = true };
        }

        return generated;
    }
}
