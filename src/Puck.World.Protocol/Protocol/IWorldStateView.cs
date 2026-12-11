namespace Puck.World.Protocol;

/// <summary>
/// The state half of the presentation view: the narrow reader every presentation binding reads a row through,
/// addressed by state catalog ordinal. It exposes one cell at a time as a <see cref="WorldStateSample"/> and nothing
/// else of the document, so a binding reader holds no document and cannot reach members its recipient may not
/// observe. The colocated client implements it over its delivered definition today; the presentation view the
/// runtime and delivery programme builds implements the same contract over its own transport.
/// </summary>
public interface IWorldStateView {
    /// <summary>Gets the presentation manifest of the installed document: every state read its presentation sections
    /// bind, compiled once per document.</summary>
    Puck.World.Client.WorldPresentationManifest Manifest { get; }

    /// <summary>Finds a delivered field row by its named lattice and row.</summary>
    /// <param name="region">The lattice's region.</param>
    /// <param name="row">The field row's name.</param>
    /// <returns>The live cells, or null if the view carries no such row.</returns>
    Puck.World.Client.WorldFieldCells? FieldCells(string region, string row);
    /// <summary>Gets a count that moves whenever <see cref="FieldCells"/> may answer another row object for a name than
    /// it answered before, so a reader that keeps the rows it found looks them up again.</summary>
    ulong FieldRowsGeneration { get; }
    /// <summary>Resolves a document-lane row name to its state catalog ordinal in the installed layout.</summary>
    /// <param name="rowName">The row's name.</param>
    /// <param name="ordinal">The row's ordinal, or -1 when the installed layout declares no such row.</param>
    /// <returns><see langword="true"/> when the row resolves.</returns>
    bool TryResolveRow(string rowName, out int ordinal);
    /// <summary>Reads one cell of a resolved row.</summary>
    /// <param name="ordinal">The row's state catalog ordinal, from <see cref="TryResolveRow"/> against the installed
    /// layout.</param>
    /// <param name="key">The cell key's characters, resolved among the keys the view already holds and read during the
    /// call only; empty (a <see langword="null"/> string included) for the row's slot cell.</param>
    /// <param name="target">Whether to read the stored truth rather than the eased follower of a cell carrying an
    /// easing trait.</param>
    /// <param name="tick">The simulation tick the read answers as of.</param>
    /// <param name="engineTick">The engine tick the read answers as of, which an advancing cell's value is computed
    /// at.</param>
    /// <param name="sample">The cell's value, its row's envelope, and whether its value is still moving over time.</param>
    /// <returns><see langword="true"/> when the row resolves; the sample's value holds no case when the row declares
    /// no cell under <paramref name="key"/>.</returns>
    bool TryRead(int ordinal, ReadOnlySpan<char> key, bool target, ulong tick, ulong engineTick, out WorldStateSample sample);
    /// <summary>Reads one cell of a resolved row under an integer key: the same answer as <see cref="TryRead"/> under the
    /// index's invariant decimal spelling, resolved without spelling it where the view keys cells by index.</summary>
    /// <param name="ordinal">The row's state catalog ordinal, from <see cref="TryResolveRow"/> against the installed
    /// layout.</param>
    /// <param name="index">The cell key's integer.</param>
    /// <param name="target">Whether to read the stored truth rather than the eased follower of a cell carrying an
    /// easing trait.</param>
    /// <param name="tick">The simulation tick the read answers as of.</param>
    /// <param name="engineTick">The engine tick the read answers as of.</param>
    /// <param name="sample">The cell's value, its row's envelope, and whether its value is still moving over time.</param>
    /// <returns><see langword="true"/> when the row resolves; the sample's value holds no case when the row declares
    /// no cell under the index.</returns>
    bool TryReadIndex(int ordinal, ulong index, bool target, ulong tick, ulong engineTick, out WorldStateSample sample);
    /// <summary>Returns how many elements a resolved keyed row presents when it is read whole
    /// (<c>Puck.World.WorldBoundRow</c>): cell <c>i</c> is read under the decimal key <c>i</c>.</summary>
    /// <param name="ordinal">The row's state catalog ordinal.</param>
    /// <returns>The element count, or zero for a slot row or an ordinal the installed layout does not hold.</returns>
    int RowLength(int ordinal);
    /// <summary>Reads a resolved keyed row whole, as <see cref="RowLength"/> presents it: element <c>i</c> takes cell
    /// <c>i</c> read as a number (Bool as 0 or 1), and an absent or non-numeric cell reads zero. An element is written
    /// only when its value differs, and a field row's elements are read from its cells by index, so the read builds no
    /// key and allocates nothing.</summary>
    /// <param name="ordinal">The row's state catalog ordinal.</param>
    /// <param name="target">Whether to read the stored truth rather than the eased follower of a cell carrying an easing
    /// trait.</param>
    /// <param name="tick">The simulation tick the read answers as of.</param>
    /// <param name="engineTick">The engine tick the read answers as of.</param>
    /// <param name="elements">The elements, holding the previous read; at most <see cref="RowLength"/> of them are
    /// read, and any past the row read zero.</param>
    /// <param name="motion">How the row's cells move between ticks: <see cref="WorldStateMotion.Still"/> unless a cell
    /// still moves, in which case the last moving cell's motion.</param>
    /// <returns><see langword="true"/> when any element changed.</returns>
    bool ReadRow(int ordinal, bool target, ulong tick, ulong engineTick, Span<double> elements, out WorldStateMotion motion);
    /// <summary>Returns a resolved row's version: a value that moves whenever the row's stored content may have changed,
    /// so a reader that derived something from the row derives it again only when the version moved. A row's eased or
    /// advancing reads move without it.</summary>
    /// <param name="ordinal">The row's state catalog ordinal.</param>
    /// <returns>The version; zero for an ordinal the installed layout does not hold.</returns>
    ulong RowVersion(int ordinal);
}
/// <summary>Reads through any <see cref="IWorldStateView"/> by row name.</summary>
public static class WorldStateViewReads {
    /// <summary>Reads the body a numeric cell names by row name, as its stored truth reads at a tick: the reading a
    /// presentation takes of an attached row's carrier cell (<see cref="WorldPlacementAttach.State"/>), converted as
    /// the authority converts it (<see cref="WorldStateReader.TryWhole"/>, then
    /// <see cref="WorldBodiesLimits.BodyOfCell"/> against <see cref="WorldBodiesLimits.IndexLimit"/>).</summary>
    /// <param name="view">The state view read.</param>
    /// <param name="rowName">The document-lane row.</param>
    /// <param name="key">The cell, or <see langword="null"/> for the row's slot cell.</param>
    /// <param name="tick">The simulation tick the read answers as of.</param>
    /// <param name="engineTick">The engine tick the read answers as of.</param>
    /// <param name="index">The 0-based body index the cell names, or <c>-1</c>.</param>
    /// <returns><see langword="true"/> when the row resolves and its cell names a body index.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="view"/> or <paramref name="rowName"/> is
    /// <see langword="null"/>.</exception>
    public static bool TryReadBody(this IWorldStateView view, string rowName, string? key, ulong tick, ulong engineTick, out int index) {
        ArgumentNullException.ThrowIfNull(argument: view);
        ArgumentNullException.ThrowIfNull(argument: rowName);

        index = ((view.TryResolveRow(ordinal: out var ordinal, rowName: rowName) &&
            view.TryRead(engineTick: engineTick, key: key, ordinal: ordinal, sample: out var sample, target: true, tick: tick) &&
            WorldStateReader.TryWhole(value: sample.Value, whole: out var whole))
            ? WorldBodiesLimits.BodyOfCell(capacity: WorldBodiesLimits.IndexLimit, whole: whole)
            : -1);

        return (index >= 0);
    }
}
/// <summary>How a cell's read value moves between ticks with no write to its stored value.</summary>
public enum WorldStateMotion : byte {
    /// <summary>The value changes only when the stored value is written: no trait, or an easing follower at rest.</summary>
    Still,

    /// <summary>An easing follower that has not reached its stored target; it moves every tick until it rests.</summary>
    Easing,

    /// <summary>A value advancing at a rate over engine ticks; it moves every tick.</summary>
    Advancing,

    /// <summary>A cycle stepping its output over ticks; it moves in whole steps and never rests.</summary>
    Stepping,
}
/// <summary>One cell as the state view reads it.</summary>
/// <param name="Value">The cell's value, holding no case when the row declares no cell under the key.</param>
/// <param name="Min">The row's declared lower bound, or <see langword="null"/> when it declares none.</param>
/// <param name="Max">The row's declared upper bound, or <see langword="null"/> when it declares none.</param>
/// <param name="Motion">How the read value moves between ticks with no write.</param>
/// <param name="PerSecond">The rate, per second, an <see cref="WorldStateMotion.Advancing"/> value moved at over the
/// step to this read, when that rate is exact (a running body timer counts down one second a second), else zero. A
/// presentation places such a value at a frame's moment by running it back from this read at the rate, so a value
/// written mid-step (a timer started) presents from the write rather than sweeping from the value before it.</param>
public readonly record struct WorldStateSample(CellValue Value, long? Min, long? Max, WorldStateMotion Motion, double PerSecond = 0d);
