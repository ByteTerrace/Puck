using Puck.Maths;
using Puck.Physics.Motion;

namespace Puck.World.Server;

/// <summary>The arena slot lanes every body's named action state is stored in: a slot declared in <c>state.body</c>
/// rides the participant lane, one declared in <c>state.identity</c> rides the identity lane, and both are addressed
/// by the body's own entity index.</summary>
/// <remarks>The register file is a world-wide product of the two declaration lists, so the slot-to-row map is
/// resolved once per installed catalog rather than per body or per kit. Both lanes are sized to the population's
/// capacity, so every entity index addresses both.</remarks>
public sealed class WorldActionStateLane {
    internal int LocalTimeRateSlot { get; set; } = -1;
    private StateArena? m_arena;
    private CompiledActionStateSlot[] m_definitions = [];
    private int[] m_rows = [];

    // The authority which validates prospective kit writes before a firing has any outward effects.
    internal WorldInputRuntime? Input { get; set; }

    /// <summary>Gets the compiled register file the lanes answer, in slot order.</summary>
    public IReadOnlyList<CompiledActionStateSlot> Definitions => m_definitions;

    /// <summary>Registers a watch over the entity indices whose value in some registers is touched, including open
    /// writes and rewinds (<see cref="StateArena.WatchLaneTouches"/>). The registration stands until the next
    /// <see cref="Bind"/>, which moves <see cref="Binding"/>.</summary>
    /// <param name="watch">The reader's watch.</param>
    /// <param name="slots">The register-file slots; a slot out of range, or one the bound catalog declares no row
    /// for, is ignored.</param>
    /// <returns><see langword="true"/> when an arena is bound and holds the watch; <see langword="false"/> when no
    /// arena is bound, so nothing can be written and the watch reports nothing.</returns>
    public bool WatchTouches(ArenaLaneTouches watch, ReadOnlySpan<int> slots) {
        if (m_arena is not { } arena) { return false; }

        Span<int> rows = stackalloc int[slots.Length];

        for (var index = 0; (index < slots.Length); index++) { rows[index] = RowOrdinal(slot: slots[index]); }
        arena.WatchLaneTouches(rows: rows, watch: watch);

        return true;
    }
    /// <summary>Gets a count that moves on every <see cref="Bind"/>, so a cache over <see cref="RowOrdinal"/> knows
    /// when to resolve again.</summary>
    public int Binding { get; private set; }
    /// <summary>Returns the arena row one register slot is stored in.</summary>
    /// <param name="slot">The register-file slot.</param>
    /// <returns>The row's catalog ordinal, or <c>-1</c> when the slot is out of range or the bound catalog declares no
    /// such row.</returns>
    public int RowOrdinal(int slot) => Puck.Abstractions.Memory.ArrayCapacity.ElementOr(array: m_rows, index: slot, fallback: -1);
    /// <summary>Binds the arena the lanes are stored in and resolves every register slot's row.</summary>
    /// <param name="arena">The server's columnar store.</param>
    /// <param name="definitions">The world's compiled register file.</param>
    /// <exception cref="ArgumentNullException"><paramref name="arena"/> or <paramref name="definitions"/> is
    /// <see langword="null"/>.</exception>
    public void Bind(StateArena arena, CompiledActionStateSlot[] definitions) {
        ArgumentNullException.ThrowIfNull(argument: arena);
        ArgumentNullException.ThrowIfNull(argument: definitions);

        var catalog = arena.Catalog;
        var rows = new int[definitions.Length];

        for (var slot = 0; (slot < definitions.Length); slot++) {
            rows[slot] = (catalog.TryResolve(
                handle: out var handle,
                lane: LaneOf(lifetime: definitions[slot].Lifetime),
                name: definitions[slot].Name
            )
                ? handle.Ordinal
                : -1
            );
        }

        m_arena = arena;
        m_definitions = definitions;
        m_rows = rows;
        Binding++;
    }
    /// <summary>Returns whether one entity index has joined both lanes.</summary>
    /// <param name="ordinal">The entity index.</param>
    /// <returns><see langword="true"/> when the index is joined.</returns>
    public bool IsJoined(int ordinal) => ((m_arena is { } arena) && arena.IsJoined(
        lane: StateLane.Participant,
        ordinal: ordinal
    ));
    /// <summary>Admits one entity index to both lanes and births every register slot at its authored initial value.
    /// A already-joined index keeps what it holds.</summary>
    /// <param name="ordinal">The entity index.</param>
    public void Join(int ordinal) {
        if (
            (m_arena is not { } arena) ||
            IsJoined(ordinal: ordinal)
        ) {
            return;
        }

        _ = arena.TryJoin(
            lane: StateLane.Participant,
            ordinal: ordinal,
            reason: out _
        );
        _ = arena.TryJoin(
            lane: StateLane.Identity,
            ordinal: ordinal,
            reason: out _
        );
        Birth(ordinal: ordinal);
    }
    /// <summary>Releases one entity index from both lanes, clearing every slot it answered.</summary>
    /// <param name="ordinal">The entity index.</param>
    public void Leave(int ordinal) {
        if (m_arena is not { } arena) {
            return;
        }

        _ = arena.TryLeave(
            lane: StateLane.Participant,
            ordinal: ordinal,
            reason: out _
        );
        _ = arena.TryLeave(
            lane: StateLane.Identity,
            ordinal: ordinal,
            reason: out _
        );
    }
    /// <summary>Writes every register slot's authored initial value for one entity index.</summary>
    /// <param name="ordinal">The entity index.</param>
    public void Birth(int ordinal) {
        for (var slot = 0; (slot < m_definitions.Length); slot++) {
            Write(
                ordinal: ordinal,
                raw: InitialRaw(definition: in m_definitions[slot]),
                slot: slot
            );
        }
    }
    /// <summary>Writes the authored initial value of every register slot one entity index answers, except an identity
    /// slot whose identity carries its value across: one <paramref name="previous"/> declared under the same name and
    /// kind, on a body that has an identity.</summary>
    /// <param name="ordinal">The entity index.</param>
    /// <param name="previous">The register file installed before the document that installed this one.</param>
    /// <param name="keepsIdentity"><see langword="true"/> when the body at <paramref name="ordinal"/> has an identity
    /// that owns its identity slots.</param>
    /// <param name="keepsParticipant">A live reload retains same-meaning participant registers too.</param>
    public void Rebirth(int ordinal, IReadOnlyList<CompiledActionStateSlot> previous, bool keepsIdentity, bool keepsParticipant = false) {
        for (var slot = 0; (slot < m_definitions.Length); slot++) {
            if (
                !((m_definitions[slot].Lifetime == ActionStateLifetime.Durable) ? keepsIdentity : keepsParticipant) ||
                !Declares(
                    definition: in m_definitions[slot],
                    file: previous
                )
            ) {
                Write(
                    ordinal: ordinal,
                    raw: InitialRaw(definition: in m_definitions[slot]),
                    slot: slot
                );
            }
        }
    }

    // Whether a register file declares a durable slot of the same name and kind.
    private static bool Declares(in CompiledActionStateSlot definition, IReadOnlyList<CompiledActionStateSlot> file) {
        for (var index = 0; (index < file.Count); index++) {
            if (
                (file[index].Lifetime == definition.Lifetime) &&
                (file[index].Kind == definition.Kind) &&
                string.Equals(
                    a: file[index].Name,
                    b: definition.Name,
                    comparisonType: StringComparison.Ordinal
                )
            ) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Reads one register slot's stored raw value.</summary>
    /// <param name="slot">The register-file slot.</param>
    /// <param name="ordinal">The entity index.</param>
    /// <returns>The raw counter bits or timer ticks, zero when the slot or the index answers nothing.</returns>
    public long Read(int slot, int ordinal) {
        if (
            (m_arena is not { } arena) ||
            (((uint)slot) >= ((uint)m_rows.Length)) ||
            (m_rows[slot] < 0) ||
            !arena.TryReadSlot(
            ordinal: ordinal,
            rowOrdinal: m_rows[slot],
            value: out var value
        )
        ) {
            return 0L;
        }

        return ((value.Kind == CellKind.Fixed)
            ? value.AsFixed
            : value.AsInt
        );
    }
    /// <summary>Reads one counter slot.</summary>
    /// <param name="slot">The register-file slot.</param>
    /// <param name="ordinal">The entity index.</param>
    /// <returns>The counter value.</returns>
    public FixedQ4816 Counter(int slot, int ordinal) => FixedQ4816.FromRawBits(value: Read(
        ordinal: ordinal,
        slot: slot
    ));
    /// <summary>Reads one timer slot.</summary>
    /// <param name="slot">The register-file slot.</param>
    /// <param name="ordinal">The entity index.</param>
    /// <returns>The remaining engine ticks.</returns>
    public ulong Timer(int slot, int ordinal) => unchecked((ulong)Math.Max(
        val1: 0L,
        val2: Read(
            ordinal: ordinal,
            slot: slot
        )
    ));
    /// <summary>Stores one register slot's raw value.</summary>
    /// <param name="slot">The register-file slot.</param>
    /// <param name="ordinal">The entity index.</param>
    /// <param name="raw">The raw counter bits or timer ticks.</param>
    public void Write(int slot, int ordinal, long raw) {
        if (
            (m_arena is not { } arena) ||
            (((uint)slot) >= ((uint)m_rows.Length)) ||
            (m_rows[slot] < 0)
        ) {
            return;
        }

        _ = arena.TryWriteSlot(
            operand: raw,
            ordinal: ordinal,
            reason: out _,
            rowOrdinal: m_rows[slot],
            write: StateWriteKind.Set
        );
    }
    /// <summary>Returns the raw value a register slot is born at.</summary>
    /// <param name="definition">The compiled slot.</param>
    /// <returns>The raw counter bits or timer ticks.</returns>
    public static long InitialRaw(in CompiledActionStateSlot definition) => ((definition.Kind == ActionStateKind.Counter)
        ? definition.InitialValue.Value
        : checked((long)definition.InitialTicks)
    );
    /// <summary>Returns the lane a declared lifetime is stored in.</summary>
    /// <param name="lifetime">The slot's declared lifetime.</param>
    /// <returns>The lane.</returns>
    public static StateLane LaneOf(ActionStateLifetime lifetime) => ((lifetime == ActionStateLifetime.Durable)
        ? StateLane.Identity
        : StateLane.Participant
    );
}
