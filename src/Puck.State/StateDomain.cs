using Puck.Abstractions.Documents;
using System.Text.Json.Serialization;

namespace Puck.State;

/// <summary>
/// A <see cref="StateRow"/>'s declared cell domain — the closed answer to "which keys does this row's storage
/// admit" that <see cref="StateRowShape.IsKeyed"/>/<see cref="StateRowShape.IsSlot"/>/<see cref="StateRowShape.CellCeiling"/>
/// switch over, replacing the five hand-kept discriminators (a null <c>Board</c>, <c>Tokens</c>, <c>Zone</c>,
/// <c>KeysFrom</c>, or <c>History</c> facet) inference used to read the same shape off of. Orthogonal traits — a
/// row's <see cref="StateRowShape.Advance"/>/<see cref="StateRowShape.Dynamics"/>/<see cref="StateRowShape.Cycle"/>/
/// <see cref="StateRow.Draw"/>/<see cref="StateRowShape.Visibility"/>/<see cref="StateRowShape.Knowledge"/>/
/// <see cref="StateRow.Phase"/>/<see cref="StateRowShape.PhaseOf"/>/
/// <see cref="StateRowShape.Evicts"/>/<see cref="StateRowShape.Min"/>/<see cref="StateRowShape.Max"/>/
/// <see cref="StateRowShape.Overflow"/> — are unaffected by which case a row declares; every combination the
/// validator already refused (a lattice row carrying <c>advance</c>, a phase row carrying <c>capacity</c>) is refused
/// the identical way with the case substituted for the old field.
/// </summary>
/// <remarks>
/// A row that omits <c>domain</c> entirely infers one from its authored <c>cells</c>/<c>value</c>/<c>capacity</c>
/// exactly as an unauthored row always has (<see cref="StateRow.InferDomain"/>) — a plain row authors nothing
/// new. An explicit <c>domain</c> always wins.
/// </remarks>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type", UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(Slot), "slot")]
[JsonDerivedType(typeof(Keys), "keys")]
[JsonDerivedType(typeof(KeysOf), "keysOf")]
[JsonDerivedType(typeof(CellsOf), "cellsOf")]
[JsonDerivedType(typeof(Ring), "ring")]
[JsonDerivedType(typeof(Tally), "tally")]
[JsonDerivedType(typeof(Window), "window")]
[Union]
public abstract record StateDomain {
    private StateDomain() { }

    /// <summary>One cell, keyed <see cref="StateRowShape.SlotKey"/> — a scalar row. An omitted key addresses it.
    /// Carries no data, so <see cref="StateRow.InferDomain"/> answers with the single <see cref="Instance"/>
    /// rather than allocating one per unauthored row.</summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record Slot : StateDomain {
        /// <summary>The shared instance every inferred slot row answers with.</summary>
        public static readonly Slot Instance = new();
    }
    /// <summary>Explicit author-keyed cells (<c>StateRow.Capacity</c> and <c>Cells</c> carry the shape); no
    /// omitted-key address exists. The token-domain declaration row (the old dedicated <c>tokens</c> facet) is simply
    /// a row of this case whose <see cref="StateRowShape.Capacity"/> is the domain's token-count ceiling — other rows
    /// address its keys through <see cref="KeysOf"/> rather than through a second facet of their own. Carries no
    /// data, so <see cref="StateRow.InferDomain"/> answers with the single <see cref="Instance"/> rather than
    /// allocating one per unauthored keyed row.</summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record Keys : StateDomain {
        /// <summary>The shared instance every inferred keyed row answers with.</summary>
        public static readonly Keys Instance = new();
    }
    /// <summary>The row's key domain is another row's keys (see <see cref="Keys"/>). <see cref="Ordered"/> true gives
    /// the old <c>zone</c> semantics — cell order is pile order, first/last selection has gameplay meaning — while
    /// false gives the old plain <c>keysFrom</c> attribute-row semantics (a numeric fact per token, no pile order).
    /// The one shape two different authored roles used to spell as two different facets.</summary>
    /// <param name="Row">The row whose keys this row's own keys are drawn from.</param>
    /// <param name="Ordered">Whether cell order carries gameplay meaning (a pile) rather than being incidental.</param>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record KeysOf([property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] CellName Row, bool Ordered = false) : StateDomain;
    /// <summary>One value per cell of a named <c>state.lattices</c> topology — the old <c>board</c> and <c>lattice</c>
    /// facets' shared shape. Which of the two storage strategies a row actually gets (sparse cells overlaying
    /// <see cref="Empty"/>, or the dense physical-field composite) is an implementation choice keyed on the row's own
    /// <see cref="StateRowShape.Kind"/> — a <see cref="CellKind.Fixed"/> row over a <c>Field</c>-kind topology
    /// compiles into the host's dense field storage, every other combination is the sparse board —
    /// never two authored traits.</summary>
    /// <param name="Topology">The <c>state.lattices</c> topology this row lies over.</param>
    /// <param name="Empty">The value a sparse (board) cell reads before it is ever written; meaningless for the dense
    /// physical-field case, whose unwritten value is the field trait's own initial instead.</param>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record CellsOf(
        [property: DocumentName(WorldNameKind.Topology, WorldNameRole.Names)] string Topology,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long Empty = 0
    ) : StateDomain;
    /// <summary>The history ring: the row keeps the last <see cref="Capacity"/> pushed values in slots keyed
    /// <c>0..Capacity-1</c>, oldest overwritten first — the old <c>history</c> facet.</summary>
    /// <param name="Capacity">How many pushes the ring keeps, from 1 to <see cref="StateCapacity.MaxCellsPerRow"/>.</param>
    /// <param name="Empty">The value read for an age older than the ring holds.</param>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record Ring(int Capacity, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long Empty = 0) : StateDomain;
    /// <summary>A keyed count: any 64-bit integer is a key, and the row counts each key it has met since its last
    /// reset, holding at most <see cref="Capacity"/> distinct keys. A rule increments a count with <c>row[key] += n</c>,
    /// reads it with <c>row[key]</c> (zero for a key the row has not met), and empties the row with <c>row = 0</c>. The
    /// engine owns the storage, the probing and the reset (<see cref="StateTally"/>); a key past the capacity is
    /// refused by name, never dropped.</summary>
    /// <param name="Capacity">The most distinct keys the row holds between resets, from 1 to
    /// <see cref="StateTally.MaxCapacity"/>.</param>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record Tally(int Capacity) : StateDomain;
    /// <summary>A sliding-window aggregate over <see cref="Puck.Maths.SlidingAggregate"/>: rules push values with
    /// <c>push row = value</c>, empty the window with <c>row = 0</c>, and read its aggregate as a cell in constant
    /// amortised time per push. When <see cref="Ticks"/> is positive, entries older than <see cref="Ticks"/> simulation
    /// ticks expire automatically on both reads and pushes. All working state lives in indexed arena cells
    /// (<see cref="StateWindow"/>), so undo, hashing, checkpoints and replay cover it identically to ordinary state.</summary>
    /// <param name="Capacity">The most entries the window holds at once, from 1 to
    /// <see cref="StateWindow.MaxCapacity(WindowMonoid, bool)"/>.</param>
    /// <param name="Monoid">Which associative summary (<see cref="WindowMonoid"/>) the window maintains.</param>
    /// <param name="Ticks">Optional tick-span length: when positive, only entries pushed within the last
    /// <see cref="Ticks"/> simulation ticks contribute to the aggregate; zero for an entry-count window.</param>
    /// <param name="Empty">The value read for <c>min</c>/<c>max</c>/primary aggregate while the window holds no live
    /// entries (default zero; <c>count</c>, <c>sum</c> and <c>mean</c> always read zero when empty).</param>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed record Window(
        int Capacity,
        WindowMonoid Monoid,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long Ticks = 0,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long Empty = 0
    ) : StateDomain;
}

/// <summary>The associative monoid a <see cref="StateDomain.Window"/> row aggregates over
/// (<see cref="Puck.Maths.SlidingAggregate"/>).</summary>
[JsonConverter(typeof(StrictEnumConverter<WindowMonoid>))]
public enum WindowMonoid : byte {
    /// <summary>Running sum (<see cref="Puck.Maths.SumMonoid{T}"/>).</summary>
    Sum = 0,
    /// <summary>Running minimum (<see cref="Puck.Maths.MinMonoid{T}"/>).</summary>
    Min,
    /// <summary>Running maximum (<see cref="Puck.Maths.MaxMonoid{T}"/>).</summary>
    Max,
    /// <summary>Running minimum and maximum together (<see cref="Puck.Maths.MinMaxMonoid{T}"/>).</summary>
    MinMax,
    /// <summary>Running count, sum, minimum, maximum and mean (<see cref="Puck.Maths.SampleSummaryMonoid{T}"/>).</summary>
    Summary,
}
