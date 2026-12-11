using Puck.Abstractions.Documents;
using Puck.Abstractions.Collections;
using System.Text.Json.Serialization;

namespace Puck.World;

/// <summary>The root <c>state</c> declaration. It is the document's abstract state inventory; compilation through
/// <see cref="StateCatalog"/> describes each lane's typed ownership and storage contract before runtime lowers
/// values into the storage appropriate to their access pattern. The engine reads it as an <see cref="IStateSection"/>:
/// <see cref="World"/> is the document lane, <see cref="Body"/>/<see cref="Identity"/> the per-participant slot lanes.
/// The section owns an immutable snapshot of every list it carries, taken at construction and again on every
/// <c>with</c>: a caller's array or list is copied once and never aliased, so an edit the caller makes to its own
/// collection afterward — in place, by index — can never reach an already-built section. A writer that means to
/// change a row composes a new list and hands it to <c>with</c> (or <see cref="WorldDefinition.WithWorldState"/>);
/// it may never keep the old list and mutate it through the section's own reference.</summary>
/// <param name="World">Document-owned cell rows. These remain mutation-addressable through <c>state:&lt;name&gt;</c>.</param>
/// <param name="Body">Per-body ephemeral counters and timers, compiled into each body's bounded ordinal arrays.</param>
/// <param name="Identity">Per-body counters and timers synchronized through the durable identity-document seam.</param>
/// <param name="Lattices">The lattice topologies the section's lattice-shaped rows lie over (see
/// <see cref="LatticeTopology"/>; the document adds the physical <see cref="WorldFieldTopology"/> case).</param>
/// <param name="Spaces">The declared vector embedding spaces, or <see langword="null"/> for none.</param>
/// <param name="Enums">The declared symbolic value domains a row may name, or <see langword="null"/> for none.</param>
/// <param name="Families">The declared row families, or <see langword="null"/> for none.</param>
/// <param name="Records">The immutable record shapes used by pools.</param>
/// <param name="Pools">The bounded instance pools and their initial or captured state.</param>
/// <param name="PairPools">The bounded pools of endpoint pairs and their complete continuation.</param>
public sealed record WorldStateSection(
    IReadOnlyList<WorldStateRow>? World = null,
    IReadOnlyList<ActionStateSlot>? Body = null,
    IReadOnlyList<ActionStateSlot>? Identity = null,
    IReadOnlyList<LatticeTopology>? Lattices = null,
    IReadOnlyList<StateSpace>? Spaces = null,
    IReadOnlyList<StateEnum>? Enums = null,
    IReadOnlyList<StateFamily>? Families = null,
    IReadOnlyList<StateRecord>? Records = null,
    IReadOnlyList<StatePool>? Pools = null,
    IReadOnlyList<StatePairPool>? PairPools = null
) : IStateSection {
    /// <summary>Last allocated private site ordinal. Copied with speculative state and committed with the edit.</summary>
    [JsonIgnore]
    public long DrawInstallCount { get; init; }

    /// <inheritdoc cref="World"/>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldStateRow>? World { get => field; init => field = OwnedLists.Freeze(items: MarkHostOwned(rows: value)); } = OwnedLists.Freeze(items: MarkHostOwned(rows: World));
    /// <inheritdoc cref="Body"/>
    [DocumentText("per-body slots, the body-state lane's own namespace")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ActionStateSlot>? Body { get => field; init => field = OwnedLists.Freeze(items: value); } = OwnedLists.Freeze(items: Body);
    /// <inheritdoc cref="Identity"/>
    [DocumentText("per-body slots, the identity lane's own namespace")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ActionStateSlot>? Identity { get => field; init => field = OwnedLists.Freeze(items: value); } = OwnedLists.Freeze(items: Identity);
    /// <inheritdoc cref="Lattices"/>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<LatticeTopology>? Lattices { get => field; init => field = OwnedLists.Freeze(items: value); } = OwnedLists.Freeze(items: Lattices);
    /// <inheritdoc cref="Spaces"/>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<StateSpace>? Spaces { get => field; init => field = OwnedLists.Freeze(items: value); } = OwnedLists.Freeze(items: Spaces);
    /// <inheritdoc cref="Enums"/>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<StateEnum>? Enums { get => field; init => field = OwnedLists.Freeze(items: value); } = OwnedLists.Freeze(items: Enums);
    /// <inheritdoc cref="Families"/>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<StateFamily>? Families { get => field; init => field = OwnedLists.Freeze(items: value); } = OwnedLists.Freeze(items: Families);
    /// <inheritdoc cref="Records"/>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<StateRecord>? Records { get => field; init => field = OwnedLists.Freeze(items: value); } = OwnedLists.Freeze(items: Records);
    /// <inheritdoc cref="Pools"/>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<StatePool>? Pools { get => field; init => field = OwnedLists.Freeze(items: value); } = OwnedLists.Freeze(items: Pools);
    /// <summary>Gets the bounded pools of endpoint pairs.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<StatePairPool>? PairPools { get => field; init => field = OwnedLists.Freeze(items: value); } = OwnedLists.Freeze(items: PairPools);

    /// <summary>Returns whether another section holds every declaration list this one holds, by instance: the body and
    /// identity slots, lattices, spaces, enums, families and records, so the two differ at most in their world rows and
    /// pools. A store laid out for one is laid out for the other wherever their rows agree in shape.</summary>
    /// <param name="other">The other section.</param>
    /// <returns><see langword="true"/> when every declaration list is the same instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <see langword="null"/>.</exception>
    public bool SharesDeclarations(WorldStateSection other) {
        ArgumentNullException.ThrowIfNull(argument: other);

        return (
            ReferenceEquals(objA: Body, objB: other.Body) && ReferenceEquals(objA: Identity, objB: other.Identity) &&
            ReferenceEquals(objA: Lattices, objB: other.Lattices) && ReferenceEquals(objA: Spaces, objB: other.Spaces) &&
            ReferenceEquals(objA: Enums, objB: other.Enums) && ReferenceEquals(objA: Families, objB: other.Families) &&
            ReferenceEquals(objA: Records, objB: other.Records)
        );
    }

    IReadOnlyList<StateEnum>? IStateSection.Enums => Enums;
    IReadOnlyList<StateFamily>? IStateSection.Families => Families;
    IReadOnlyList<StateSpace>? IStateSection.Spaces => Spaces;

    IReadOnlyList<IStateSlot>? IStateSection.IdentitySlots => Identity;
    IReadOnlyList<IStateSlot>? IStateSection.ParticipantSlots => Body;
    IReadOnlyList<StateRow>? IStateSection.Rows => World;

    // A row carrying the physical-field trait is served by the physics host, not by the store: the arena holds its
    // descriptor and no columns, no rule writes it, and its owner hashes it. The mark has no wire form, so it is
    // derived here rather than read back off the document.
    private static IReadOnlyList<WorldStateRow>? MarkHostOwned(IReadOnlyList<WorldStateRow>? rows) {
        if (rows is null) {
            return null;
        }

        WorldStateRow[]? marked = null;

        for (var index = 0; (index < rows.Count); index++) {
            var row = rows[index];

            if (
                (row is null) ||
                (row.Field is null) ||
                row.HostOwned ||
                (row.Shape is not (RowShape.Slot or RowShape.Lattice))
            ) {
                continue;
            }
            if (marked is null) {
                marked = new WorldStateRow[rows.Count];
                for (var copied = 0; (copied < rows.Count); copied++) {
                    marked[copied] = rows[copied];
                }
            }

            marked[index] = (row with {
                HostOwned = true,
            });
        }

        return ((marked is null)
            ? rows
            : marked
        );
    }
}
/// <summary>
/// One row of the document's <c>state</c> section: a <see cref="StateRow"/> plus the three traits only a world
/// reads — the drive-admission gate, the physical-field storage, and the test verdict. <see cref="StateRowShape.Name"/> is the
/// <c>UpsertStateRow</c>/<c>RemoveStateRow</c> key, the <c>state:&lt;name&gt;</c> grant subject, and — for a
/// slot-shaped row — the <c>state.&lt;name&gt;</c> HUD binding token.
/// </summary>
/// <param name="Name">The row's stable string name (unique within the section).</param>
/// <param name="Kind">Which cell kind every cell in this row carries.</param>
/// <param name="Min">See <see cref="StateRowShape.Min"/>.</param>
/// <param name="Max">See <see cref="StateRowShape.Max"/>.</param>
/// <param name="Capacity">See <see cref="StateRowShape.Capacity"/>.</param>
/// <param name="Overflow">See <see cref="StateRowShape.Overflow"/>.</param>
/// <param name="GatesDrive">Whether this row is a drive-admission gate. When set, this must be a keyed row
/// (<see cref="StateRowShape.IsKeyed"/>) whose per-body cell — keyed by the body's 0-based entity index — is consulted
/// before admitting a drive or action intent for that body: a nonzero cell refuses the body's intents until the cell
/// reads zero again, checked fresh every tick. The engine does not interpret the row's name; several independently
/// named gate rows may exist at once, any one of which can refuse. Legitimate only on a row declaring
/// <see cref="StateRowShape.Capacity"/>, and only for <see cref="CellKind.Int"/>/<see cref="CellKind.Fixed"/>/
/// <see cref="CellKind.Bool"/>. Default <see langword="false"/>.</param>
/// <param name="Evicts">See <see cref="StateRowShape.Evicts"/>.</param>
/// <param name="Cells">See <see cref="StateRow.Cells"/>.</param>
/// <param name="Advance">See <see cref="StateRowShape.Advance"/>.</param>
/// <param name="Draw">See <see cref="StateRow.Draw"/>.</param>
/// <param name="DrawCursor">See <see cref="StateRow.DrawCursor"/>.</param>
/// <param name="DrawnMasks">See <see cref="StateRow.DrawnMasks"/>.</param>
/// <param name="Dynamics">See <see cref="StateRowShape.Dynamics"/>.</param>
/// <param name="Field">The physical-field trait — carried only by a <see cref="StateDomain.CellsOf"/> row over a
/// <c>Field</c>-kind topology (see <see cref="WorldStateFieldTrait"/>); <see langword="null"/> for every other row,
/// including a discrete (board) <see cref="StateDomain.CellsOf"/> row. Never together with
/// <see cref="StateRowShape.Cycle"/>.</param>
/// <param name="Cycle">See <see cref="StateRowShape.Cycle"/>.</param>
/// <param name="Domain">See <see cref="StateRowShape.Domain"/>.</param>
/// <param name="ValuesFrom">See <see cref="StateRowShape.ValuesFrom"/>.</param>
/// <param name="Inverse">See <see cref="StateRowShape.Inverse"/>.</param>
/// <param name="Phase">See <see cref="StateRow.Phase"/>.</param>
/// <param name="CellVisibility">See <see cref="StateRowShape.CellVisibility"/>.</param>
/// <param name="Visibility">See <see cref="StateRowShape.Visibility"/>.</param>
/// <param name="Knowledge">See <see cref="StateRowShape.Knowledge"/>.</param>
/// <param name="PhaseOf">See <see cref="StateRowShape.PhaseOf"/>.</param>
/// <param name="HistoryCursor">See <see cref="StateRow.HistoryCursor"/>.</param>
/// <param name="Space">See <see cref="StateRowShape.Space"/>.</param>
/// <param name="Enum">See <see cref="StateRowShape.Enum"/>.</param>
/// <param name="HostOwned">See <see cref="StateRowShape.HostOwned"/>.</param>
/// <param name="Verdict">The test-verdict trait (see <see cref="WorldVerdictTrait"/>) — this row is a test
/// expectation's answer; <see langword="null"/> for every other row.</param>
/// <param name="RuleOwned">Whether writes are reserved for rules rather than external mutations.</param>
/// <param name="Witness">The verdict row whose gate this row records (see <see cref="WorldVerdict"/>): the row holds
/// the values that gate saw of rows of this row's own kind; <see langword="null"/> for every other row.</param>
/// <param name="Follows">The federated import this row holds (see <see cref="WorldStateFollow"/>): another world's row
/// that only that world writes; <see langword="null"/> for a row this world owns.</param>
[method: JsonConstructor]
public sealed record WorldStateRow(
    CellName Name,
    CellKind Kind,
    long? Min = null,
    long? Max = null,
    int? Capacity = null,
    StateOverflow Overflow = StateOverflow.Refuse,
    bool GatesDrive = false,
    bool Evicts = false,
    IReadOnlyList<StateCell>? Cells = null,
    StateAdvance? Advance = null,
    Draw? Draw = null,
    long DrawCursor = 0,
    IReadOnlyList<ClosedBitset256>? DrawnMasks = null,
    StateDynamics? Dynamics = null,
    WorldStateFieldTrait? Field = null,
    StateCycle? Cycle = null,
    StateDomain? Domain = null,
    string? ValuesFrom = null,
    StateInverse? Inverse = null,
    StatePhase? Phase = null,
    StateVisibility? Visibility = null,
    StateKnowledge? Knowledge = null,
    string? PhaseOf = null,
    long HistoryCursor = 0,
    string? Space = null,
    CellName? Enum = null,
    bool HostOwned = false,
    WorldVerdictTrait? Verdict = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] CellName? Witness = null,
    bool CellVisibility = false,
    WorldStateFollow? Follows = null,
    bool RuleOwned = false
) : StateRow(
    Name,
    Kind,
    Min,
    Max,
    Capacity,
    Overflow,
    Evicts,
    Cells,
    Advance,
    Draw,
    DrawCursor,
    DrawnMasks,
    Dynamics,
    Cycle,
    Domain,
    ValuesFrom,
    Inverse,
    Phase,
    Visibility,
    Knowledge,
    PhaseOf,
    HistoryCursor,
    Space,
    Enum,
    HostOwned,
    CellVisibility
) {
    // The submitted cells before admission preview first filled this site. Never part of a saved row.
    [JsonIgnore] internal WorldStateRow? BeforePrivatePreview { get; init; }
    internal WorldStateRow InstallationInput => BeforePrivatePreview is { } input && ReferenceEquals(Draw?.Secret, input.Draw?.Secret) ? input : this;

    /// <summary>Initializes a document row over an engine row, adding the world-only traits.</summary>
    /// <param name="row">The engine row.</param>
    /// <param name="gatesDrive">Whether the row is a drive-admission gate.</param>
    /// <param name="field">The physical-field trait, or <see langword="null"/>.</param>
    /// <param name="verdict">The test-verdict trait, or <see langword="null"/>.</param>
    /// <param name="witness">The verdict row this row is a witness of, or <see langword="null"/>.</param>
    /// <param name="follows">The federated import the row holds, or <see langword="null"/>.</param>
    /// <param name="ruleOwned">Whether external mutations are forbidden.</param>
    public WorldStateRow(StateRow row, bool gatesDrive, WorldStateFieldTrait? field, WorldVerdictTrait? verdict = null, CellName? witness = null, WorldStateFollow? follows = null, bool ruleOwned = false) : this(
        Name: row.Name,
        Kind: row.Kind,
        Min: row.Min,
        Max: row.Max,
        Capacity: row.Capacity,
        Overflow: row.Overflow,
        GatesDrive: gatesDrive,
        Evicts: row.Evicts,
        Cells: row.Cells,
        Advance: row.Advance,
        Draw: row.Draw,
        DrawCursor: row.DrawCursor,
        DrawnMasks: row.DrawnMasks,
        Dynamics: row.Dynamics,
        Field: field,
        Cycle: row.Cycle,
        Domain: row.Domain,
        ValuesFrom: row.ValuesFrom,
        Inverse: row.Inverse,
        Phase: row.Phase,
        Visibility: row.Visibility,
        CellVisibility: row.CellVisibility,
        Knowledge: row.Knowledge,
        PhaseOf: row.PhaseOf,
        HistoryCursor: row.HistoryCursor,
        Space: row.Space,
        Enum: row.Enum,
        HostOwned: row.HostOwned,
        Verdict: verdict,
        Witness: witness,
        Follows: follows,
        RuleOwned: ruleOwned
    ) {
        this.Generated = row.Generated;
        Paced = row.Paced;
        ReservedCapacity = row.ReservedCapacity;
        CellSlots = row.CellSlots;
    }

    /// <summary>Gets whether external mutations are forbidden for a rule-owned row, verdict or witness.</summary>
    [JsonIgnore]
    public bool IsRuleWritten => (RuleOwned || (Verdict is not null) || (Witness is not null));
    /// <inheritdoc/>
    /// <remarks>The engine knows a verdict needs its firing stamp before the first rule runs. Reserve its slot
    /// at load without minting the cell: an unevaluated verdict still has no stamp, and firing any number of
    /// verdicts never spends the tick's growth budget copying the composed world's arena.</remarks>
    [JsonIgnore]
    public override int InitialCellCapacity => (((Verdict is not null) && (StateRows.FindCell(cells: Cells, key: WorldVerdict.FiredTickKey) is null))
        ? Math.Min(val1: CellCeiling, val2: Math.Max(val1: base.InitialCellCapacity, val2: ((Cells?.Count ?? 0) + 1)))
        : base.InitialCellCapacity);

    /// <inheritdoc/>
    /// <remarks>A verdict row mints <see cref="WorldVerdict.FiredTickKey"/> beside the slot key: the effect door
    /// stamps it, so the arena's export, the state hash and a checkpoint all carry it as an ordinary cell. It also
    /// mints the status cell its trait names, so a status key may take the reserved prefix — the one a
    /// <c>.puck</c> <c>expect</c> line lowers to, <c>$status</c>, which no value the gate saw can be recorded
    /// under.</remarks>
    public override bool MintsReservedCell(CellName key) => (
        (key == SlotKey) ||
        ((Verdict is { } verdict) && ((key == WorldVerdict.FiredTickKey) || (key == verdict.Status)))
    );
}
