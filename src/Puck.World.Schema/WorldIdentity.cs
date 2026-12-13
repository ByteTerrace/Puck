using System.Globalization;
using System.Numerics;
using Puck.Commands;
using Puck.Maths;

namespace Puck.World;

/// <summary>
/// Everything that travels with an identity across a seam, on every path a crossing takes and in every leaf it writes:
/// the appearance a destination renders it with, the motion-envelope rates it claims, its explicitly owned records and
/// its facts. Other owned state — chat allow-list grants, controller history, cross-game state rows, bindings, the
/// private HUD panel, the seat look — stays at home, so walking into a stranger's world discloses none of it. A field
/// a destination needs is disclosed by adding it here.
/// </summary>
/// <param name="Id">The stable identity id.</param>
/// <param name="Name">The display name.</param>
/// <param name="ColorHex">The authored body color.</param>
/// <param name="MoveSpeed">The claimed locomotion rate, or <see langword="null"/> when the identity claims none —
/// the seat then moves at the kit's own authored rate. A claimed rate is clamped against the destination's kit
/// envelope.</param>
/// <param name="TurnSpeed">The claimed turn rate, or <see langword="null"/>, clamped the same way.</param>
/// <param name="Records">Only the explicitly identity-owned typed record pools and their dependencies.</param>
/// <param name="Facts">The identity's facts row (<see cref="WorldIdentityFacts"/>), or <see langword="null"/> when it
/// carries no fact.</param>
/// <param name="Avatar">The content key of the avatar module the identity claims (<see cref="WorldIdentity.Avatar"/>),
/// or <see langword="null"/> when it claims none. A destination admits the claimed module through its own admit policy
/// (<see cref="WorldAvatarInstall"/>); a key it cannot resolve to content it verified leaves the body in the world's own
/// avatar.</param>
public readonly record struct WorldIdentityProjection(string Id, string Name, string ColorHex, FixedQ4816? MoveSpeed, FixedQ4816? TurnSpeed, WorldStateSection? Records = null, WorldStateRow? Facts = null, string? Avatar = null);
/// <summary>A live identity backed by one owned <see cref="WorldDefinition"/>.</summary>
public sealed partial class WorldIdentity {
    private readonly string m_neutralColor;
    private readonly float m_noseFactor;

    private int m_factsRevision;
    private WorldStateRow? m_emptyFacts;
    private WorldStateRow? m_travelFacts;
    private FixedQ4816? m_moveSpeed;
    private FixedQ4816? m_turnSpeed;

    /// <summary>Builds an identity from an owned world.</summary>
    /// <param name="document">The owned world.</param>
    /// <param name="defaults">The player defaults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> or <paramref name="defaults"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="document"/>'s <see cref="WorldDefinition.Identity"/> is <see langword="null"/>.</exception>
    public WorldIdentity(WorldDefinition document, WorldPlayerDefaults defaults) {
        ArgumentNullException.ThrowIfNull(argument: document);
        ArgumentNullException.ThrowIfNull(argument: defaults);
        var identity = (document.Identity ?? throw new InvalidOperationException(message: "an owned world requires identity"));

        Id = identity.Id;
        Name = identity.Name;
        ColorHex = identity.Color;
        m_noseFactor = defaults.NoseFactor;
        m_neutralColor = defaults.NeutralColor;
        Load(document: document);
    }

    private WorldIdentity(string name, FixedQ4816? moveSpeed, FixedQ4816? turnSpeed, WorldPlayerDefaults defaults, string? id = null, string? colorHex = null) {
        Id = (id ?? name);
        Name = name;
        ColorHex = (string.IsNullOrWhiteSpace(value: colorHex)
            ? defaults.NeutralColor
            : colorHex
        );
        Color = ParseColor(
            hex: ColorHex,
            fallbackHex: defaults.NeutralColor
        );
        m_moveSpeed = moveSpeed;
        m_turnSpeed = turnSpeed;
        m_noseFactor = defaults.NoseFactor;
        m_neutralColor = defaults.NeutralColor;
    }

    /// <summary>Gets the identity-owned binding layer.</summary>
    public BindingProfileDocument? Bindings { get; set; }
    /// <summary>Gets the parsed body color.</summary>
    public Vector3 Color { get; private set; }
    /// <summary>Gets the authored color.</summary>
    public string ColorHex { get; private set; }
    /// <summary>Gets the owned world, or <see langword="null"/> for a traveler rebuilt from its projection or a
    /// replay-pinned identity.</summary>
    public WorldDefinition? Document { get; private set; }
    /// <summary>Gets the facts row this identity carries — its owned document's row, or a traveler's travelling row —
    /// or <see langword="null"/> when no fact was ever written.</summary>
    public WorldStateRow? Facts => ((Document is { } document)
        ? WorldDefinitionRows.FindStateRow(
            rows: document.State,
            name: FactsDefinition.State
        )
        : m_travelFacts
    );
    /// <summary>Gets the facts row name and capacity this identity's document declares, a traveler's travelling row's
    /// own, or the default for an identity declaring none.</summary>
    public WorldIdentityFacts FactsDefinition => ((Document is { } document)
        ? (document.Identity?.FactsOrDefault ?? WorldIdentityFacts.Default)
        : ((m_travelFacts is { Capacity: { } capacity } row)
            ? new WorldIdentityFacts(
                Capacity: capacity,
                State: row.Name
            )
            : WorldIdentityFacts.Default)
    );
    /// <summary>Gets a counter that moves on every change to <see cref="Facts"/> — the one reference a server holds
    /// to know whether a body's lane still mirrors this identity's row.</summary>
    public int FactsRevision => m_factsRevision;
    /// <summary>Gets a counter that moves on every change to what <see cref="Project"/> reads: the facts and records
    /// (<see cref="FactsRevision"/>), and the name, color, avatar and claimed speeds. A reader that keeps a digest of
    /// the projection holds it while this, and the identity, stand.</summary>
    public long ProjectionRevision => ((((long)m_factsRevision) << 32) | ((uint)m_displayRevision));
    private int m_displayRevision;
    /// <summary>Gets the claimed deterministic locomotion speed, or <see langword="null"/> when this identity
    /// claims none — the seat then moves at the kit's own authored rate.</summary>
    public FixedQ4816? FixedMoveSpeed => m_moveSpeed;
    /// <summary>Gets the claimed deterministic turn speed, or <see langword="null"/> when this identity claims
    /// none.</summary>
    public FixedQ4816? FixedTurnSpeed => m_turnSpeed;
    /// <summary>Gets the content key of the avatar module this identity claims (<see cref="WorldIdentityDefinition.Avatar"/>),
    /// or <see langword="null"/> when it claims none. A world's avatar-guarded selectors read it
    /// (<see cref="WorldRowSelector.Avatar"/>), so a body wears an installed module's rows exactly while its identity
    /// claims that module.</summary>
    public string? Avatar { get; private set; }
    /// <summary>Gets the identity-owned private HUD panel.</summary>
    public WorldHudPanel? Hud { get; set; }
    /// <summary>Gets the stable identity/world id.</summary>
    public string Id { get; }
    /// <summary>Gets the display name.</summary>
    public string Name { get; private set; }
    /// <summary>Gets this identity's control feel — the orbit response its seat wakes with, carried on the identity so
    /// it follows the player rather than the world.</summary>
    /// <remarks>Null for an identity with no <see cref="Document"/> to carry one: a traveler rebuilt from its
    /// projection (<see cref="FromProjection"/>), since the seat look is owned state that never crosses a seam, and a
    /// replay-pinned identity (<see cref="Pinned"/>), which re-drives a recorded tape offline where there is no camera
    /// and nothing reads a feel. Null resolves to the world document's own
    /// <see cref="WorldPlayerDefaults.SeatLook"/> — the portable input preference selected by the occupied seat.
    /// That is also the answer BEFORE a profile has been delivered for a seat, which is the same
    /// answer whether the profile is about to arrive in-process or across a link: nothing here assumes an identity
    /// document can only be built locally.</remarks>
    public WorldSeatCameraFeel? SeatLook { get; set; }

    // An absent rate row is an identity that claims no rate — the kit's authored rate applies at the seat.
    private static FixedQ4816? ReadFixed(IReadOnlyList<WorldStateRow> rows, string name) =>
        ((WorldDefinitionRows.FindStateRow(
            name: name,
            rows: rows
        ) is { Kind: CellKind.Fixed, IsSlot: true } row)
            ? FixedQ4816.FromRawBits(value: row.Cells![0].Value.AsFixed)
            : null
        );
    // The type-level wall for a live locomotion rate: the verb door (identity.motion) refuses this range with a
    // named console error before any assignment, so reaching this throw means a NEW caller wrote the property
    // without walking a door — the invariant lives here so no door can be forgotten.
    private static FixedQ4816 RequirePositiveRate(float value, string name) {
        if (
            !float.IsFinite(f: value) ||
            (value <= 0f)
        ) {
            throw new ArgumentOutOfRangeException(
                actualValue: value,
                message: "a locomotion rate must be finite and positive",
                paramName: name
            );
        }

        return FixedQ4816.FromDouble(value: value);
    }
    // Mints the next monotonic sequence key for rowName's derived "<row>$seq" Int slot counter — reads its current
    // value (0 if the counter row does not exist yet), increments it, persists the increment, and returns the
    // incremented value's decimal string as a CellName. Deterministic: no wall clock, no RNG — the identical
    // command sequence always mints the identical keys, on every run and every replay.
    private bool TryNextSequenceKey(CellName rowName, out CellName key, out string reason) {
        var seqRowName = WorldIdentityRows.Sequence(row: rowName);
        var next = 1L;

        if (TryReadState(
            name: seqRowName,
            row: out var seqRow
        )) {
            if (seqRow is not { Kind: CellKind.Int, IsSlot: true }) {
                key = default;
                reason = $"state row '{seqRowName}' is not an int slot";

                return false;
            }

            next = checked((seqRow.Cells![0].Value.AsInt + 1));
        }

        WriteState(row: new WorldStateRow(
            Name: seqRowName,
            Kind: CellKind.Int,
            Min: 0L,
            Cells: [new StateCell(
                    Key: WorldStateRow.SlotKey,
                    Value: CellValue.Int(value: next)
                )]
        ));

        return CellName.TryParse(
            candidate: next.ToString(provider: CultureInfo.InvariantCulture),
            name: out key,
            reason: out reason
        );
    }
    private void WriteFixed(CellName? slot, FixedQ4816 value) {
        if (slot is { } name) {
            WriteState(row: FixedSlot(name: name, value: value));
        }
    }
    // The fixed slot row a rate is stored in, the shape ReadFixed reads back.
    private static WorldStateRow FixedSlot(CellName name, FixedQ4816 value) => new(
        Name: name,
        Kind: CellKind.Fixed,
        Cells: [new StateCell(
                Key: WorldStateRow.SlotKey,
                Value: CellValue.Fixed(rawBits: value.Value)
            )]
    );

    /// <summary>Rebuilds an arriving traveler's identity from its projection alone. <see cref="Document"/> is
    /// null; the explicitly transferred <see cref="RecordState"/> and <see cref="Facts"/> are its travelling durable
    /// state, which a destination writes in place and the next crossing carries on.</summary>
    /// <param name="projection">The projection the wire carried.</param>
    /// <param name="defaults">The destination's player defaults.</param>
    /// <returns>The arriving identity.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="defaults"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The projection's records or facts are not a shape a projection
    /// carries.</exception>
    public static WorldIdentity FromProjection(in WorldIdentityProjection projection, WorldPlayerDefaults defaults) {
        ArgumentNullException.ThrowIfNull(argument: defaults);

        var identity = new WorldIdentity(
            name: projection.Name,
            moveSpeed: projection.MoveSpeed,
            turnSpeed: projection.TurnSpeed,
            defaults: defaults,
            id: projection.Id,
            colorHex: projection.ColorHex
        );

        identity.CarryTravelling(projection: in projection);
        return identity;
    }
    /// <summary>Makes this identity carry exactly what <paramref name="projection"/> carries, so its
    /// <see cref="Project"/> answers that projection afterwards, while it stays the one object every seat holding it
    /// reads. An identity with no <see cref="Document"/> takes the projection as its travelling state. An owned identity
    /// rewrites what its document projects: its name, color and avatar, both rate slots, its facts row and that row's
    /// declaration, and each crossing pool and pair pool the projection carries by name; its home pools, home-scoped
    /// declarations, bindings, panel and seat look stay as they are.</summary>
    /// <param name="projection">The projection to carry, of this identity's id.</param>
    /// <param name="reason">Why the owned document cannot hold the projection's records, or empty on success.</param>
    /// <returns><see langword="true"/> when the identity took the projection. A document whose crossing pools or record
    /// declarations differ from the projection's can still project something else afterwards; the caller that needs
    /// equality compares the projections.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="projection"/> names another identity, or its records
    /// or facts are not a shape a projection carries.</exception>
    public bool TryCarryExactly(in WorldIdentityProjection projection, out string reason) {
        if (!string.Equals(a: projection.Id, b: Id, comparisonType: StringComparison.Ordinal)) {
            throw new InvalidOperationException(message: $"identity '{Id}' cannot carry what '{projection.Id}' projects");
        }
        if (Document is not { } document) {
            Name = projection.Name;
            ColorHex = (string.IsNullOrWhiteSpace(value: projection.ColorHex) ? m_neutralColor : projection.ColorHex);
            Color = ParseColor(hex: ColorHex, fallbackHex: m_neutralColor);
            m_moveSpeed = projection.MoveSpeed;
            m_turnSpeed = projection.TurnSpeed;
            CarryTravelling(projection: in projection);
            m_factsRevision++;
            reason = string.Empty;
            return true;
        }

        WorldIdentityRecords.Validate(section: projection.Records);
        WorldIdentityFacts.Validate(row: projection.Facts);

        var identity = document.Identity!;
        var facts = projection.Facts;
        var declared = identity with {
            Name = projection.Name,
            Color = projection.ColorHex,
            Avatar = projection.Avatar,
            Facts = ((facts is { Capacity: { } capacity })
                ? new WorldIdentityFacts(State: facts.Name, Capacity: capacity)
                : identity.Facts),
        };
        var rows = new List<WorldStateRow>(capacity: (document.AuthoredState.Count + 3));

        foreach (var row in document.AuthoredState) {
            if ((row.Name != identity.FactsOrDefault.State) && (row.Name != facts?.Name) && (row.Name != declared.MoveSpeedState) && (row.Name != declared.TurnSpeedState)) {
                rows.Add(item: row);
            }
        }
        if (facts is not null) {
            rows.Add(item: facts);
        }
        if (projection.MoveSpeed is { } move) {
            rows.Add(item: FixedSlot(name: declared.MoveSpeedState, value: move));
        }
        if (projection.TurnSpeed is { } turn) {
            rows.Add(item: FixedSlot(name: declared.TurnSpeedState, value: turn));
        }

        var carried = projection.Records;
        var pools = document.StateRaw?.Pools?.Select(selector: pool => (((declared.TravelOf(pool: pool.Name) == WorldIdentityTravel.Crossing) &&
            (carried?.Pools?.FirstOrDefault(predicate: incoming => (incoming.Name == pool.Name)) is { } incoming))
            ? incoming
            : pool)).ToArray();
        var pairPools = document.StateRaw?.PairPools?.Select(selector: pair =>
            (carried?.PairPools?.FirstOrDefault(predicate: incoming => (incoming.Name == pair.Name)) ?? pair)).ToArray();
        var candidate = (document.WithWorldState(rows: rows, pools: pools, pairPools: pairPools) with { Identity = declared });

        try {
            _ = WorldIdentityRecords.Select(document: candidate);
        } catch (InvalidOperationException exception) {
            reason = $"identity '{Id}' cannot hold the records the projection carries: {exception.Message}";
            return false;
        }

        Load(document: candidate);
        m_factsRevision++;
        reason = string.Empty;
        return true;
    }
    // Takes a projection's records, facts and avatar as this identity's travelling state, admitting each through the
    // check every reader of a projection passes.
    private void CarryTravelling(in WorldIdentityProjection projection) {
        WorldIdentityRecords.Validate(section: projection.Records);
        WorldIdentityFacts.Validate(row: projection.Facts);
        m_travelRecords = projection.Records;
        m_travelFacts = projection.Facts;
        Avatar = projection.Avatar;
        m_displayRevision++;
    }
    /// <summary>Parses a hex color with a fallback.</summary>
    /// <param name="hex">The <c>#RRGGBB</c> hex color to parse.</param>
    /// <param name="fallbackHex">The <c>#RRGGBB</c> hex color used when <paramref name="hex"/> does not parse.</param>
    /// <returns>The parsed sRGB-encoded RGB color, a display colour (<see cref="DisplayColor"/>) that a body decodes before
    /// it shades, or a neutral gray when neither <paramref name="hex"/> nor <paramref name="fallbackHex"/> parses.</returns>
    public static Vector3 ParseColor(string hex, string fallbackHex) =>
        HexColor.Parse(
            fallback: HexColor.Parse(
                fallback: new DisplayColor(rgb: new Vector3(value: 0.5f)),
                value: fallbackHex
            ),
            value: hex
        ).Rgb;
    /// <summary>Mints a detached replay identity with bit-exact rates.</summary>
    /// <param name="name">The display name.</param>
    /// <param name="moveSpeed">The deterministic locomotion speed, or <see langword="null"/> as recorded.</param>
    /// <param name="turnSpeed">The deterministic turn speed, or <see langword="null"/> as recorded.</param>
    /// <param name="defaults">The player defaults.</param>
    /// <returns>The detached identity.</returns>
    public static WorldIdentity Pinned(string name, FixedQ4816? moveSpeed, FixedQ4816? turnSpeed, WorldPlayerDefaults defaults) =>
        new(
            name: name,
            moveSpeed: moveSpeed,
            turnSpeed: turnSpeed,
            defaults: defaults
        );
    /// <summary>Returns this identity as the projection that crosses a federation seam.</summary>
    /// <returns>The projection.</returns>
    public WorldIdentityProjection Project() =>
        new(
            Id: Id,
            Name: Name,
            ColorHex: ColorHex,
            MoveSpeed: m_moveSpeed,
            TurnSpeed: m_turnSpeed,
            Records: RecordState,
            Facts: (Facts ?? EmptyFacts()),
            Avatar: Avatar
        );

    // The row an identity that has written no fact projects, so its first fact abroad meets its declared name and
    // capacity. It is kept while that declaration holds: a profiled body projects every tick its continuation is
    // hashed, and the same instance writes without building a row.
    private WorldStateRow EmptyFacts() {
        var definition = FactsDefinition;

        if (
            (m_emptyFacts is not { } row) ||
            (row.Name != definition.State) ||
            (row.Capacity != definition.Capacity)
        ) {
            row = new WorldStateRow(
                Name: definition.State,
                Kind: CellKind.Int,
                Capacity: definition.Capacity,
                Cells: []
            );
            m_emptyFacts = row;
        }

        return row;
    }

    /// <summary>Replaces the backing owned world after a composed edit.</summary>
    /// <param name="document">The replacement owned world.</param>
    public void ReplaceDocument(WorldDefinition document) {
        Document = document;
        m_factsRevision++;
    }
    /// <summary>Replaces this owned identity's document with another of the same id, and re-reads from it everything
    /// the document decides: the name, the color, both rates, the bindings, the HUD and the seat look. An id names one
    /// live object, so every seat bound to this identity follows the replacement.</summary>
    /// <param name="document">The replacing document.</param>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="document"/> declares no identity, or another id.</exception>
    public void ReplaceOwnedDocument(WorldDefinition document) {
        ArgumentNullException.ThrowIfNull(argument: document);
        if (
            (document.Identity is not { } identity) ||
            !string.Equals(a: identity.Id, b: Id, comparisonType: StringComparison.Ordinal)
        ) {
            throw new ArgumentException(message: $"a replacing document must declare identity '{Id}'", paramName: nameof(document));
        }

        Load(document: document);
        m_factsRevision++;
    }

    // Reads everything an owned document decides about its identity.
    private void Load(WorldDefinition document) {
        var identity = document.Identity!;

        m_displayRevision++;
        Document = document;
        Name = identity.Name;
        ColorHex = identity.Color;
        Color = ParseColor(
            hex: identity.Color,
            fallbackHex: m_neutralColor
        );
        m_moveSpeed = ReadFixed(
            document.State,
            identity.MoveSpeedState
        );
        m_turnSpeed = ReadFixed(
            document.State,
            identity.TurnSpeedState
        );
        Avatar = identity.Avatar;
        Bindings = document.BindingOverlays.FirstOrDefault()?.Document;
        Hud = document.Hud.Panels.FirstOrDefault();
        // Control feel travels with the profile exactly as the two layers above do: read off this identity's OWN
        // document, delivered on the same selection that delivers its bindings and HUD.
        SeatLook = document.PlayerDefaults.SeatLook;
    }

    /// <summary>Sets the avatar module this identity claims, in its owned world's identity section where it has one, so
    /// the claim is saved with the character and carried in its projection.</summary>
    /// <param name="key">The module's content key, or <see langword="null"/> to claim none.</param>
    /// <exception cref="ArgumentException"><paramref name="key"/> is not an avatar module's content key.</exception>
    public void SetAvatar(string? key) {
        if ((key is not null) && !WorldAvatarInstall.IsKey(key: key)) {
            throw new ArgumentException(message: $"'{key}' is not an avatar module's content key", paramName: nameof(key));
        }

        Avatar = key;
        m_displayRevision++;
        if (Document?.Identity is { } identity) {
            Document = Document with { Identity = identity with { Avatar = key } };
        }
    }
    /// <summary>Changes display identity in the owned world.</summary>
    /// <param name="name">The new display name.</param>
    /// <param name="colorHex">The new authored color, as <c>#RRGGBB</c>.</param>
    public void SetIdentity(string name, string colorHex) {
        m_displayRevision++;
        Name = name;
        ColorHex = colorHex;
        Color = ParseColor(
            fallbackHex: m_neutralColor,
            hex: colorHex
        );
        if (Document?.Identity is { } identity) {
            Document = Document with { Identity = identity with { Name = name, Color = colorHex } };
        }
    }
    /// <summary>Sets the claimed locomotion speed — the deliberate override door <c>identity.motion</c> walks;
    /// mints the identity document's rate row on first write.</summary>
    /// <param name="value">The rate to claim.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is not finite and positive.</exception>
    public void SetMoveSpeed(float value) {
        var rate = RequirePositiveRate(
            value: value,
            name: nameof(value)
        );

        m_moveSpeed = rate;
        m_displayRevision++;
        WriteFixed(
            slot: Document?.Identity?.MoveSpeedState,
            value: rate
        );
    }
    /// <summary>Sets the claimed turn speed — the same deliberate override door as <see cref="SetMoveSpeed"/>.</summary>
    /// <param name="value">The rate to claim.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is not finite and positive.</exception>
    public void SetTurnSpeed(float value) {
        var rate = RequirePositiveRate(
            value: value,
            name: nameof(value)
        );

        m_turnSpeed = rate;
        m_displayRevision++;
        WriteFixed(
            slot: Document?.Identity?.TurnSpeedState,
            value: rate
        );
    }
    /// <summary>Appends one text cell to a bounded, evicting keyed row already declared on this identity's document
    /// — the ONE append primitive a self-authored chat log and a cross-document delivery into a bounded inbox both
    /// use (see <c>Server.WorldOwnedWorlds.Decide</c>'s text arm), so the two can never disagree about eviction
    /// order, key uniqueness, or determinism. The cell's key comes from <paramref name="rowName"/>'s own derived
    /// <c>&lt;row&gt;$seq</c> monotonic counter (see the private sequence minter below), never a tick or wall-clock
    /// value — two fresh runs of the identical command sequence always mint identical keys.</summary>
    /// <param name="rowName">The already-declared bounded, evicting text row to append to.</param>
    /// <param name="text">The text to append.</param>
    /// <param name="evictedKey">The evicted key, or <see langword="null"/> when nothing was evicted.</param>
    /// <param name="reason">Why the append was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the append applied.</returns>
    public bool TryAppendEvictingText(CellName rowName, string text, out CellName? evictedKey, out string reason) {
        evictedKey = null;

        if (!TryReadState(
            name: rowName,
            row: out var row
        )) {
            reason = $"no state row named '{rowName}'";

            return false;
        }

        if (row is not { Kind: CellKind.Text, Evicts: true, Capacity: not null }) {
            reason = $"state row '{rowName}' is not a bounded, evicting text row";

            return false;
        }

        if (!TryNextSequenceKey(
            key: out var key,
            reason: out reason,
            rowName: rowName
        )) {
            return false;
        }

        // The append goes through an arena over this identity's own document: the row's capacity, its eviction and
        // its reserved-cell rule are the arena's, the same ones a running world's cell write is admitted by. An
        // identity document is a durable store with no server and no tick, so the arena is loaded at the origin.
        if (
            (Document is not { } document) ||
            !StateArena.TryCreate(
            arena: out var arena,
            catalog: document.StateCatalog,
            options: null,
            reason: out reason,
            section: document.StateRaw,
            time: ArenaTime.Origin
        ) ||
            !arena.Catalog.TryResolve(
            handle: out var handle,
            lane: StateLane.Document,
            name: rowName.Value
        )
        ) {
            reason = $"state row '{rowName}' does not load into the arena: {reason}";

            return false;
        }

        if (!arena.TryMintEvicting(
            evicted: out evictedKey,
            key: out _,
            name: key,
            reason: out reason,
            rowOrdinal: handle.Ordinal,
            value: CellValue.Text(value: text)
        )) {
            return false;
        }

        WriteState(row: ((WorldStateRow)StateRows.FindStateRow(
            rows: arena.ToRows(),
            name: rowName.Value
        )!));

        return true;
    }
    /// <summary>Returns whether this identity's owned document has credited an award.</summary>
    /// <param name="award">The award id.</param>
    /// <returns><see langword="true"/> when <see cref="WorldIdentityRows.Awards"/> holds it.</returns>
    public bool HoldsAward(CellName award) => (
        TryReadState(name: WorldIdentityRows.Awards, row: out var row) &&
        (StateRows.FindCell(cells: row.Cells, key: award) is not null)
    );
    /// <summary>Records an award id on this identity's owned document, in the row its next save writes with the credit
    /// itself, evicting the oldest id past <see cref="WorldIdentityRows.AwardCapacity"/>. An identity with no owned
    /// document (a traveller) records nothing: what it carries is credited when its owner adopts it.</summary>
    /// <param name="award">The award id.</param>
    /// <param name="reason">Why it was not recorded, or empty on success.</param>
    /// <returns><see langword="true"/> when the id is recorded.</returns>
    public bool TryRecordAward(CellName award, out string reason) {
        if (Document is null) {
            reason = $"identity '{Id}' carries no owned document to credit an award on";
            return false;
        }
        if (HoldsAward(award: award)) {
            reason = string.Empty;
            return true;
        }
        if (!TryReadState(name: WorldIdentityRows.Awards, row: out _)) {
            WriteState(row: new WorldStateRow(
                Name: WorldIdentityRows.Awards,
                Kind: CellKind.Int,
                Capacity: WorldIdentityRows.AwardCapacity,
                Evicts: true,
                Cells: []
            ));
        }
        if (
            !StateArena.TryCreate(arena: out var arena, catalog: Document!.StateCatalog, options: null, reason: out reason, section: Document.StateRaw, time: ArenaTime.Origin) ||
            !arena.Catalog.TryResolve(handle: out var handle, lane: StateLane.Document, name: WorldIdentityRows.Awards.Value) ||
            !arena.TryMintEvicting(evicted: out _, key: out _, name: award, reason: out reason, rowOrdinal: handle.Ordinal, value: CellValue.Int(value: 1L))
        ) {
            reason = $"identity '{Id}' cannot record award '{award}': {reason}";
            return false;
        }
        WriteState(row: ((WorldStateRow)StateRows.FindStateRow(rows: arena.ToRows(), name: WorldIdentityRows.Awards.Value)!));
        return true;
    }
    /// <summary>Reads a durable value from the owned world's state section.</summary>
    /// <remarks>The row FIND is the shared <see cref="WorldDefinitionRows.FindStateRow"/>. The VALUE read stays here
    /// rather than routing through <see cref="WorldStateReader"/>: an identity document is a durable store with no
    /// server and no tick, so it has nothing honest to pass as the tick the shared reader carries. Folding this side
    /// onto that seam is a design decision about what an identity's state means over time, not a consolidation.</remarks>
    /// <param name="name">The state row name.</param>
    /// <param name="row">The matching row; meaningful only when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the owned world has a state row named <paramref name="name"/>.</returns>
    public bool TryReadState(string name, out WorldStateRow row) {
        row = ((Document is { } document)
            ? WorldDefinitionRows.FindStateRow(
                rows: document.State,
                name: name
            )!
            : null!
        );
        return (row is not null);
    }
    /// <summary>Writes one fact on this identity's facts row — its owned document's row, or a traveler's travelling row
    /// — minting the row on the first write, and reports whether the row changed. A write of the value the row already
    /// holds changes nothing. The writer must be admitted for the key (<see cref="WorldIdentityWriter.Admits"/>): a
    /// package writes only its own namespace and never a home-scoped fact.</summary>
    /// <param name="key">The fact's full stored key.</param>
    /// <param name="value">The fact's integer value.</param>
    /// <param name="writer">Who writes it.</param>
    /// <param name="changed">Whether the row changed.</param>
    /// <param name="reason">Why the write was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the write applied or was already in place.</returns>
    public bool TrySetFact(CellName key, long value, WorldIdentityWriter writer, out bool changed, out string reason) {
        changed = false;

        if (!writer.Admits(fact: true, identity: Document?.Identity, name: key, reason: out reason)) {
            return false;
        }

        var definition = FactsDefinition;
        var row = Facts;

        if (row is { } declared) {
            if (declared is not { Kind: CellKind.Int, IsKeyed: true }) {
                reason = $"state row '{definition.State}' is not a keyed int row";

                return false;
            }

            var cells = (declared.Cells ?? []);

            for (var index = 0; (index < cells.Count); index++) {
                if (cells[index].Key != key) {
                    continue;
                }
                if (cells[index].Value.AsInt == value) {
                    reason = string.Empty;

                    return true;
                }

                var replaced = new StateCell[cells.Count];

                for (var copy = 0; (copy < cells.Count); copy++) {
                    replaced[copy] = cells[copy];
                }

                replaced[index] = new StateCell(
                    Key: key,
                    Value: CellValue.Int(value: value)
                );
                WriteFacts(row: declared with { Cells = replaced });
                changed = true;
                reason = string.Empty;

                return true;
            }

            if (cells.Count >= definition.Capacity) {
                reason = $"facts row '{definition.State}' holds {cells.Count} of {definition.Capacity} facts; '{key}' does not fit";

                return false;
            }

            WriteFacts(row: declared with {
                Cells = [.. cells, new StateCell(
                    Key: key,
                    Value: CellValue.Int(value: value)
                )],
            });
        } else {
            WriteFacts(row: new WorldStateRow(
                Name: definition.State,
                Kind: CellKind.Int,
                Capacity: definition.Capacity,
                Cells: [new StateCell(
                        Key: key,
                        Value: CellValue.Int(value: value)
                    )]
            ));
        }

        changed = true;
        reason = string.Empty;

        return true;
    }

    // The facts row lives on the owned document, or on the travelling row of an identity that arrived as a projection.
    private void WriteFacts(WorldStateRow row) {
        if (Document is null) {
            m_travelFacts = row;
            m_factsRevision++;

            return;
        }

        WriteState(row: row);
    }

    /// <summary>Replaces or adds one durable state row.</summary>
    /// <param name="row">The state row to write.</param>
    public void WriteState(WorldStateRow row) {
        if (Document is null) {
            return;
        }
        var state = Document.AuthoredState.Where(predicate: candidate => !string.Equals(
            a: candidate.Name,
            b: row.Name,
            comparisonType: StringComparison.Ordinal
        )).Append(element: row).ToArray();

        Document = Document.WithWorldState(rows: state);
        m_factsRevision++;
    }
    /// <summary>Validates that any space in an identity document sharing a name with a host space carries the same <see cref="StateSpace.Identity"/>.</summary>
    public static bool TryValidateSpacesAgainstHost(IReadOnlyList<StateSpace>? identitySpaces, IReadOnlyList<StateSpace>? hostSpaces, out string reason) {
        reason = string.Empty;
        if ((identitySpaces is null) || (hostSpaces is null) || (identitySpaces.Count == 0) || (hostSpaces.Count == 0)) {
            return true;
        }

        var hostByName = hostSpaces.Where(predicate: static s => (s is not null)).ToDictionary(keySelector: static s => s.Name.Value, elementSelector: static s => s, comparer: StringComparer.Ordinal);

        foreach (var space in identitySpaces) {
            if (space is null) {
                continue;
            }

            if (hostByName.TryGetValue(key: space.Name.Value, value: out var hostSpace) && (space.Identity != hostSpace.Identity)) {
                reason = $"identity space '{space.Name}' does not match host space identity (model: '{space.Identity.Model}' vs '{hostSpace.Identity.Model}', revision: '{space.Identity.Revision}' vs '{hostSpace.Identity.Revision}', dimensions: {space.Identity.Dimensions} vs {hostSpace.Identity.Dimensions})";

                return false;
            }
        }

        return true;
    }
}
