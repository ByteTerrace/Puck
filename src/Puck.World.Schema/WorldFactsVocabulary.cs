using System.Globalization;
using CompiledCellRef = Puck.State.Rules.CompiledCellRef;
using EffectFamily = Puck.State.Rules.EffectFamily;
using GateToken = Puck.State.Rules.GateToken;
using IRuleEffect = Puck.State.Rules.IRuleEffect;
using KeyFamily = Puck.State.Rules.KeyFamily;
using PredicateFamily = Puck.State.Rules.PredicateFamily;
using RuleCompileContext = Puck.State.Rules.RuleCompileContext;
using RuleCompiler = Puck.State.Rules.RuleCompiler;
using RuleVocabulary = Puck.State.Rules.RuleVocabulary;
using TableSource = Puck.State.Rules.TableSource;

namespace Puck.World;

/// <summary>The world's compile context for the arena-addressed rule compiler: the library's context over the
/// document's state section, anchored topologies, lattice-fill draws, and the placement and body-reference
/// resolution only a world can answer.</summary>
public sealed class WorldFactsCompileContext : RuleCompileContext {
    private const string PlacementOrdinalsScope = "placements";
    // The reserved channel WorldRuleFacts.BodyIndexPrefix spells, as a call names it.
    private const string BodyIndexChannel = "bodyIndex";

    /// <summary>The spelling a refusal quotes for one body reference.</summary>
    public static readonly string BodyRefVocabulary =
        (("a 'body:<n>', 'argmax:<row>'/'argmin:<row>', 'cell:<row>:<key>', 'chair:<boardRow>:<side>', 'placement:<id>'/'placement:$each', 'strike:striker'/'strike:struck' inside 'forEach: strikes()', or a bound " +
        string.Join(
        separator: '/',
        values: RuleBindingTokens.Bindings.Select(selector: static entry => $"'{RuleBindingTokens.ReferenceTokenOf(keyToken: entry.KeyToken)}'")
    )) +
        " reference");

    /// <summary>Initializes the context over a document.</summary>
    /// <param name="definition">The world.</param>
    public WorldFactsCompileContext(WorldDefinition definition) : base(
        catalog: definition!.StateCatalog,
        generators: definition.Generators,
        patterns: definition.Patterns,
        section: definition.StateRaw,
        simulationRateHz: definition.SimulationRateHz,
        tables: TableSources(definition: definition),
        vocabulary: WorldFactsVocabulary.Instance
    ) {
        Definition = definition;
        Sets = definition.Sets;
    }

    /// <summary>Gets the document every name resolves against.</summary>
    public WorldDefinition Definition { get; }
    /// <summary>Gets the namespace this world's rules write an identity's facts under
    /// (<see cref="WorldPackageManifest.IdentityNamespaceOf"/>), or <see langword="null"/> when it has none.</summary>
    public string? IdentityNamespace => (m_identityNamespace ??= (WorldPackageManifest.IdentityNamespaceOf(definition: Definition) ?? string.Empty)) switch {
        "" => null,
        var resolved => resolved,
    };

    private string? m_identityNamespace;
    // The catalog ordinals of the rows the world's rules write, once the price sheet has told the context which rules
    // run (LearnRuleWrites); null until then, when every row may change.
    private HashSet<int>? m_ruleWritten;
    // The rows a search job writes its answer into.
    private HashSet<string>? m_searchWritten;
    // RowChangesInPlay's answer for each catalog ordinal once the rules are known (0 unasked, 1 rests, 2 changes). The
    // price sheet asks it for every read of every rule line, and finding the authored row is a scan of the state rows.
    private byte[]? m_changesInPlay;

    /// <summary>Learns which rows the world's rules write, so a rule-owned row that no rule writes, no search answers
    /// into and no other world's row feeds is one play cannot change (<see cref="RowChangesInPlay"/>).</summary>
    /// <param name="rules">Every rule and interaction the world runs.</param>
    public void LearnRuleWrites(IEnumerable<Puck.State.Rules.CompiledRule> rules) {
        ArgumentNullException.ThrowIfNull(argument: rules);

        var written = new HashSet<int>();
        var writes = new List<Puck.State.CellAccess>();

        foreach (var rule in rules) {
            writes.Clear();
            rule.CollectWrites(into: writes);
            foreach (var write in writes) {
                _ = written.Add(item: write.RowOrdinal);
            }
        }
        m_ruleWritten = written;
        m_changesInPlay = null;
    }
    /// <inheritdoc/>
    /// <remarks>A rule-owned row refuses every write from outside the rules (a player's, the console's, a door's
    /// mutation), so once the rules are known, such a row no rule writes, no search answers into and no follow feeds
    /// cannot change in play.</remarks>
    public override bool RowChangesInPlay(int rowOrdinal) {
        if ((m_ruleWritten is not { } written) || written.Contains(item: rowOrdinal)) {
            return true;
        }
        if ((FindRowAt(rowOrdinal: rowOrdinal) is not { } declaration)) {
            return true;
        }

        var answers = (m_changesInPlay ??= new byte[Catalog.Count]);

        if (answers[rowOrdinal] == 0) {
            answers[rowOrdinal] = (byte)(ChangesInPlay(name: declaration.Name.Value) ? 2 : 1);
        }
        return (answers[rowOrdinal] == 2);
    }
    // Whether the authored row by that name can change once the rules are known: any row but a rule-owned one no
    // follow feeds and the host does not own, and such a row when a search job answers into it.
    private bool ChangesInPlay(string name) {
        if (WorldDefinitionRows.FindStateRow(rows: Definition.State, name: name) is not { RuleOwned: true, Follows: null, HostOwned: false } row) {
            return true;
        }

        m_searchWritten ??= [.. (Definition.SearchRaw?.Jobs ?? []).Select(selector: static job => job.Best).OfType<string>()];

        return m_searchWritten.Contains(item: row.Name.Value);
    }

    /// <inheritdoc/>
    public override bool AdmitsPublication(string name) =>
        (WorldDefinitionRows.FindStateRow(rows: Definition.State, name: name) is { RuleOwned: true, Verdict: null, Witness: null, Follows: null });
    /// <inheritdoc/>
    /// <remarks>The pin of every rule whose <c>forEach</c> sweeps the row, in document order, as the document spells
    /// it.</remarks>
    public override string RevisionOfSweeps(string name) {
        var sweeps = (Definition.Rules ?? []).Where(predicate: rule => string.Equals(a: rule.ForEach?.Spelling, b: name, comparisonType: StringComparison.Ordinal));

        return WorldDefinitionFingerprint.Of(canonical: System.Text.Encoding.UTF8.GetBytes(s: string.Join(separator: '\n',
            values: sweeps.Select(selector: static rule => System.Text.Json.JsonSerializer.Serialize(value: rule, jsonTypeInfo: WorldJsonContext.Default.WorldRule)))));
    }
    /// <inheritdoc/>
    public override Puck.State.Rules.RuleIteration? CompileIteration(StateChannelRef reference, string ruleName) {
        if (reference.Call is { Channel: "region" } region) {
            var placementId = string.Join(':', region.Texts());

            if (string.IsNullOrEmpty(value: placementId) || !HasRegion(placementId: placementId)) {
                throw new RuleException(WorldRuleRefusal.RegionUnknown, ruleName, $"'forEach' sweeps '{reference.Spelling}', which names no placement carrying a region facet");
            }
            Needs.Add(facet: FacetRef.Of<IWorldRegionOccupants>());
            return new WorldRegionIteration(
                BodyCapacity: Definition.Population.Capacity,
                Occupants: checked((int)WorldRuleWorkBudget.RegionSweepCapacity(definition: Definition, placementId: placementId).Bound),
                PlacementId: placementId
            );
        }
        if (reference.Call is { Channel: WorldPlayerIteration.Channel, Count: 0 }) {
            Needs.Add(facet: FacetRef.Of<IWorldPlayers>());
            return WorldPlayerIteration.For(definition: Definition);
        }
        if (reference.Call is { Channel: WorldContactIteration.Channel } contacts) {
            var surface = string.Join(':', contacts.Texts());

            if (string.IsNullOrEmpty(value: surface)) {
                throw new RuleException(WorldRuleRefusal.PointerMalformed, ruleName, $"'forEach' sweeps '{reference.Spelling}', which does not spell 'contacts(<screenIndex>|<placement>)'");
            }

            var participants = Math.Max(val1: 1, val2: (Definition.Population.LocalSeats + Definition.Population.NetworkPlayers));

            Needs.Add(facet: FacetRef.Of<IWorldSurfaceContacts>());

            // A placement carrying a board and no pointer surface is a tabletop: its contacts land on the board's cells.
            if (Definition.Placements.FirstOrDefault(predicate: candidate => string.Equals(a: candidate?.Id, b: surface, comparisonType: StringComparison.Ordinal)) is { Pointer: null, Board: not null } tabletop) {
                if (!WorldTabletopFrame.TryFindBoard(definition: Definition, placementId: tabletop.Id, surface: out _, topology: out _)) {
                    throw new RuleException(WorldRuleRefusal.PointerMalformed, ruleName, $"'forEach' sweeps '{reference.Spelling}', whose board anchors no topology a contact could land on");
                }

                return new WorldContactIteration(
                    Board: tabletop.Id,
                    Mapping: null,
                    Participants: participants,
                    Regions: null,
                    Subject: Puck.World.Protocol.GrantSubject.Placement(id: tabletop.Id),
                    Surface: surface
                );
            }

            var (mapping, subject, regions) = WorldFactsVocabulary.PointerSurfaceOf(definition: Definition, name: reference.Spelling, ruleName: ruleName, surface: surface);

            return new WorldContactIteration(
                Mapping: mapping,
                Participants: participants,
                Regions: regions,
                Subject: subject,
                Surface: surface
            );
        }
        if (reference.Call is { Channel: WorldStrikeIteration.Channel } strikes) {
            if (strikes.Count != 0) {
                throw new RuleException(WorldRuleRefusal.StrikeMalformed, ruleName, $"'forEach' sweeps '{reference.Spelling}', which does not spell 'strikes()'");
            }
            Needs.Add(facet: FacetRef.Of<IWorldStrikes>());
            return new WorldStrikeIteration(Bodies: Definition.Population.Capacity);
        }
        if (reference.Call is not { Channel: "inputEvents" } call) { return null; }
        if (call.Count < 1) { throw new RuleException(WorldRuleRefusal.ChannelMalformed, ruleName, "inputEvents expects one input owner"); }
        var owner = WorldFactsVocabulary.CompileInputOwner(string.Join(':', call.Texts()), this, ruleName);

        Needs.Add(facet: FacetRef.Of<IWorldInputEvents>());
        return WorldInputIteration.For(definition: Definition, owner: owner);
    }

    /// <inheritdoc/>
    /// <remarks>The document's entity-table capacity.</remarks>
    public override long BodyCapacity => Definition.Population.Capacity;
    /// <inheritdoc/>
    /// <remarks>The world host never judges a hypothetical position.</remarks>
    public override bool SearchPlyIsFixed => true;
    /// <inheritdoc/>
    public override bool LiveBodiesVersioned => true;

    /// <inheritdoc/>
    public override bool FactRests(ICompiledFact fact, out bool each) => Rests(each: out each, fact: fact);
    /// <inheritdoc/>
    /// <remarks>A pose read for the body bound to <c>$each</c> (its position or forward axis, the board cell it stands
    /// on, whether it is upright): the host versions each body's pose and delivers a move only for a body whose pose
    /// changed (<c>WorldRuleHost.TrySchedulePose</c>).</remarks>
    public override bool FactMovesPerBinding(ICompiledFact fact) => (fact switch {
        WorldBodyFactOperand { Payload: BodyPositionOperand position } => IsEach(body: position.Body),
        WorldBodyFactOperand { Payload: BoardCellOfOperand cellOf } => IsEach(body: cellOf.BodyA),
        WorldBodyFactOperand { Payload: UprightOperand upright } => IsEach(body: upright.BodyA),
        _ => false,
    });

    /// <inheritdoc/>
    /// <remarks>The population's <see cref="WorldBodiesDefaults.MovingBodies"/>.</remarks>
    public override long MovingBodies => Definition.Population.MovingBodies;

    private static bool IsEach(in CompiledBodyRef body) => ((body.Kind == CompiledBodyRefKind.Binding) && (((BoundKey)body.Index) == BoundKey.Each));

    /// <inheritdoc/>
    /// <remarks>A body's counter register answers its declared envelope (<see cref="WorldBodyStateReads.TryCounterBounds"/>),
    /// and two reads of one register for one body reference are one variable.</remarks>
    public override Puck.State.Rules.ValueBounds ReadBounds(Puck.State.Rules.IRuleOperand operand, out object? variable) {
        if ((operand is WorldBodyFactOperand { Payload: BodyStateOperand state }) &&
            WorldBodyStateReads.TryCounterBounds(definition: Definition, keeps: out _, reads: out var reads, slot: state.Slot)) {
            variable = (state.Slot, state.Body);

            return reads;
        }

        return base.ReadBounds(operand: operand, variable: out variable);
    }
    /// <summary>Returns whether a world fact rests (<see cref="Puck.State.Rules.RuleCompileContext.FactRests"/>): the
    /// facts the world host versions that answer a count, a flag or an event, so that they move when something
    /// happens rather than with time or motion. A region's occupants, the population and quiescence censuses, a
    /// musical beat, an input event read for a literal owner, and a body's channels, fact bits, counter registers,
    /// producer stand-down, identity record reads and group membership for a literal body or the one bound to
    /// <c>$each</c> rest, as does the principal a literal body or a chair's holder stands for, and so do a body's fact
    /// bits read through a literal placement or <c>placement:$each</c> (a
    /// piece's <c>fact(placement, $each, Resting)</c>); a pose, a distance, a pointer and every fact the host versions no
    /// source for do not. The host refuses to leave unversioned a fact this answers for
    /// (<c>WorldRuleHost.TryScheduleFact</c>), so the work sheet never prices by change a fact judged every tick.</summary>
    /// <param name="fact">The compiled fact.</param>
    /// <param name="each">Whether the fact is read for the body bound to <c>$each</c>.</param>
    /// <returns><see langword="true"/> when the fact rests.</returns>
    public static bool Rests(ICompiledFact fact, out bool each) {
        each = false;

        switch (fact) {
            case WorldRegionOccupancyOperand or WorldPhysicsQuiescentOperand or WorldPopulationOperand:
                return true;
            case WorldClockOperand clock:
                return (clock.Reading != ClockFacet.PhaseError);
            case WorldBodyFactOperand { Payload: PhysicsQuiescentOperand }:
                return true;
            case WorldBodyFactOperand { Payload: ProducerOperand producer }:
                return BodyRests(body: producer.BodyA, each: out each);
            case WorldBodyFactOperand { Payload: BodyFactOperand bits }:
                return FactRests(body: bits.Body, each: out each);
            // A counter register moves only when something writes its lane row, which the host names as the read's
            // version (WorldRuleHost.TryScheduleFact); a timer's presented value ages with time.
            case WorldBodyFactOperand { Payload: BodyStateOperand { Kind: Puck.Physics.Motion.ActionStateKind.Counter } state }:
                return BodyRests(body: state.Body, each: out each);
            // An identity's record store and a group's roster move only when something writes them, which the host
            // names as the read's version: the identity's revision for the body, the group row it reads.
            case WorldBodyFactOperand { Payload: IdentityRecordOperand record }:
                return BodyRests(body: record.Body, each: out each);
            case WorldBodyFactOperand { Payload: GroupMemberOperand member }:
                return BodyRests(body: member.Body, each: out each);
            // A literal body's index, or the one a sweep bound, never moves for its binding.
            case WorldBodyFactOperand { Payload: BodyIndexOperand index }:
                return BodyRests(body: index.Body, each: out each);
            // A channel moves only when its player's input does: the host versions a literal seat's channel by its
            // value, a chair's holder's by its value too, and the channels of the body bound to $each by that body.
            case WorldBodyFactOperand { Payload: ChannelOperand channel }:
                return (BodyRests(body: channel.Body, each: out each) || (channel.Body.Kind == CompiledBodyRefKind.Chair));
            // Who a literal body or a chair's holder stands for moves only when someone sits down, stands up or takes
            // the body: the host versions it by the occupant's identity. The body a sweep binds is judged every tick.
            case WorldPrincipalOperand principal:
                return (((principal.Body.Kind == CompiledBodyRefKind.Literal) && (principal.Body.Index >= 0)) || (principal.Body.Kind == CompiledBodyRefKind.Chair));
            case WorldBodyFactOperand { Payload: WorldInputOperand input }:
                return InputRests(input: input);
            case WorldBodyFactOperand { Payload: ClockOperand { Input: { } input } }:
                return InputRests(input: input);
            default:
                return false;
        }

        // An input read whose owner is a literal identity and that reads an event, never its age or a pattern's match.
        static bool InputRests(WorldInputOperand input) => ((input.Owner.Body is null) && (input.Pattern < 0) && (input.Facet != WorldInputFacet.Age));
        // A body a version can follow: a literal index, or the body bound to $each.
        static bool BodyRests(in CompiledBodyRef body, out bool each) {
            each = ((body.Kind == CompiledBodyRefKind.Binding) && (((BoundKey)body.Index) == BoundKey.Each));

            return (each || ((body.Kind == CompiledBodyRefKind.Literal) && (body.Index >= 0)));
        }
        // A body's facts are also versioned through the placement it inhabits, a literal one or the one $each names,
        // whose moves the host names by that placement's key (WorldRuleHost.TryFactKey).
        static bool FactRests(in CompiledBodyRef body, out bool each) {
            if (body.Kind != CompiledBodyRefKind.Placement) {
                return BodyRests(body: body, each: out each);
            }
            each = (body.PlacementOrdinals is not null);

            return (each || (body.Index >= 0));
        }
    }

    private static TableSource[] TableSources(WorldDefinition definition) {
        var rows = (definition.Tables ?? []);
        var sources = new TableSource[rows.Count];

        for (var index = 0; (index < rows.Count); index++) {
            sources[index] = (WorldAssetRowLoader.TryLoadTable(
                document: out var document,
                documentDirectory: definition.DocumentDirectory,
                error: out var error,
                row: rows[index]
            )
                ? new TableSource(
                    Document: document,
                    LoadError: null,
                    Name: rows[index].Name
                )
                : new TableSource(
                    Document: null,
                    LoadError: error,
                    Name: rows[index].Name
                )
            );
        }

        return sources;
    }

    /// <summary>Returns how many colon-separated tokens the body reference starting at <paramref name="start"/>
    /// spans.</summary>
    /// <param name="tokens">The colon-separated operand tokens.</param>
    /// <param name="start">Where the body reference starts.</param>
    /// <returns>The token count.</returns>
    public static int BodyRefTokenWidth(string[] tokens, int start) {
        ArgumentNullException.ThrowIfNull(argument: tokens);

        if (start >= tokens.Length) {
            return 2;
        }
        if (tokens[start] is "cell" or "chair") {
            return 3;
        }

        return ((RuleBindingTokens.OfReferenceToken(token: tokens[start]) != BoundKey.None)
            ? 1
            : 2
        );
    }
    /// <summary>Compiles the body a seat read names at a token index: a 1-based local seat number, which names that
    /// seat's body, or a body reference (<see cref="BodyRefVocabulary"/>). Every read of a seat's channels, pointer or
    /// place at a board names its body this one way, so a chair's holder (<see cref="CompiledBodyRefKind.Chair"/>) is
    /// read exactly as a numbered seat is.</summary>
    /// <param name="tokens">The operand's tokens.</param>
    /// <param name="start">Where the seat or reference starts.</param>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <param name="channel">The authored channel, for refusal text.</param>
    /// <param name="body">The compiled reference, when the tokens spell one.</param>
    /// <param name="width">The tokens the seat or reference spans.</param>
    /// <returns><see langword="false"/> when the tokens at <paramref name="start"/> spell neither a seat in range nor a
    /// body reference that fits in <paramref name="tokens"/>; a reference that fits but does not resolve throws.</returns>
    /// <exception cref="RuleException">A body reference fits but names nothing the document declares.</exception>
    public bool TryResolveSeatOrBody(string[] tokens, int start, string ruleName, string channel, out CompiledBodyRef body, out int width) {
        ArgumentNullException.ThrowIfNull(argument: tokens);

        body = default;
        width = 0;
        if (start >= tokens.Length) {
            return false;
        }
        if (int.TryParse(s: tokens[start], style: NumberStyles.Integer, provider: CultureInfo.InvariantCulture, result: out var seat)) {
            if ((seat < 1) || (seat > Definition.Population.LocalSeats)) {
                return false;
            }

            body = new CompiledBodyRef(Index: (seat - 1), Kind: CompiledBodyRefKind.Literal, Row: null);
            width = 1;

            return true;
        }
        if ((RuleBindingTokens.OfReferenceToken(token: tokens[start]) == BoundKey.None) && (tokens[start] is not ("body" or "argmax" or "argmin" or "cell" or "chair" or "placement"))) {
            return false;
        }

        width = BodyRefTokenWidth(start: start, tokens: tokens);
        if ((start + width) > tokens.Length) {
            return false;
        }

        body = ResolveBodyRef(channel: channel, ruleName: ruleName, start: start, tokens: tokens);

        return true;
    }
    /// <summary>Returns a declared channel's ordinal, or <c>-1</c>.</summary>
    /// <param name="name">The channel name.</param>
    /// <returns>The ordinal, or <c>-1</c>.</returns>
    public int ChannelOrdinal(string name) => (WorldInputCatalog.For(definition: Definition).TryGetLogicalId(id: out var logicalId, name: name) ? logicalId : -1);

    internal bool AdmitIdentityTraits(out string reason) =>
        WorldIdentityFactLane.TryAdmitTraits(
            row: WorldDefinitionRows.FindStateRow(Definition.AuthoredState, WorldIdentityFactLane.RowName)!,
            reason: out reason);

    /// <inheritdoc/>
    public override StateDrawDeclaration? FindDraw(StateRowDeclaration row) {
        ArgumentNullException.ThrowIfNull(argument: row);

        return (row.Draw ?? (((WorldDefinitionRows.FindStateRow(Definition.AuthoredState, row.Name) is { } world) && (WorldLatticeFill.FindDraw(trait: world.Field) is { } fill))
            ? new StateDrawDeclaration(
                Generator: fill.Generator,
                Source: fill.Source,
                Timing: DrawTiming.Event,
                Skip: 0L
            )
            : null));
    }
    /// <inheritdoc/>
    public override CompiledTopology? FindTopology(string name) => WorldTopologyCompilation.Find(
        definition: Definition,
        name: name
    );
    /// <inheritdoc/>
    public override bool DeclaresCell(StateRowDeclaration row, string key) {
        ArgumentNullException.ThrowIfNull(row);
        if (row.HostOwned && (row.EffectiveDomain is StateDomain.CellsOf domain) &&
            (WorldTopologyCompilation.FindPhysical(state: Definition.StateRaw, name: domain.Topology) is { } region)) {
            return (long.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal) &&
                (ordinal < ((((long)region.Width) * region.Depth) * region.Layers)));
        }
        return base.DeclaresCell(key: key, row: row);
    }
    /// <inheritdoc/>
    public override Puck.State.Rules.IRuleOperand CreateCellRead(StateRowDeclaration row, int rowOrdinal, CellKey key, CompiledCellRef? keyFrom) =>
        ((row.HostOwned && (row.EffectiveDomain is StateDomain.CellsOf))
            ? new WorldHostOwnedCellOperand(rowOrdinal: rowOrdinal, key: key, keyFrom: keyFrom, valueKind: row.Kind)
            : base.CreateCellRead(key: key, keyFrom: keyFrom, row: row, rowOrdinal: rowOrdinal));
    /// <summary>Returns the placement ordinal per cell of the enclosing rule's <c>forEach</c> row, in cell order,
    /// computed once per compile.</summary>
    /// <param name="channel">The authored channel, for refusal text.</param>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <returns>The ordinals, in cell order.</returns>
    public IReadOnlyList<int> ForEachPlacementOrdinals(string channel, string ruleName) {
        if (Scope.TryGetValue(
            key: PlacementOrdinalsScope,
            value: out var cached
        )) {
            return ((IReadOnlyList<int>)cached);
        }
        if (ForEachRow is not { } forEachRow) {
            throw new RuleException(
                detail: $"'{channel}' names 'placement:$each', which requires the enclosing rule to declare 'forEach'",
                refusal: WorldRuleRefusal.SpatialChannelMalformed,
                ruleName: ruleName
            );
        }
        // A sweep over a row family binds every member's keys, so each member row's keys name placements.
        if (ForEachFamily is { } family) {
            var members = new List<int>();

            foreach (var member in family.Ordinals()) {
                if (FindRowAt(rowOrdinal: member) is { } memberRow) {
                    members.AddRange(collection: PlacementOrdinals(channel: channel, row: memberRow, ruleName: ruleName));
                }
            }
            Scope[PlacementOrdinalsScope] = members;

            return members;
        }

        var row = (FindRow(name: forEachRow)
            ?? throw new RuleException(
            detail: $"'{channel}' names 'placement:$each', but forEach row '{forEachRow}' names no declared state row",
            refusal: WorldRuleRefusal.SpatialChannelMalformed,
            ruleName: ruleName
        ));
        var ordinals = PlacementOrdinals(channel: channel, row: row, ruleName: ruleName);

        Scope[PlacementOrdinalsScope] = ordinals;

        return ordinals;
    }

    internal int[] PlacementOrdinals(StateRowDeclaration row, string channel, string ruleName) {
        var cells = (StateRows.FindStateRow(StateCatalog.ExpandRows(section: Section), row.Name)?.Cells ?? []);
        var ordinals = new int[cells.Count];

        for (var index = 0; (index < ordinals.Length); index++) {
            ordinals[index] = PlacementOrdinal(channel, placementId: cells[index].Key.Value, ruleName: ruleName);
        }
        return ordinals;
    }

    /// <summary>Gets a value indicating whether a placement carries a region facet.</summary>
    /// <param name="placementId">The placement's id.</param>
    /// <returns><see langword="true"/> when the placement declares a region.</returns>
    public bool HasRegion(string placementId) => HasPlacement(placementId: placementId, carries: static placement => (placement.Region is not null));
    /// <summary>Gets a value indicating whether a placement carries a net facet.</summary>
    /// <param name="placementId">The placement's id.</param>
    /// <returns><see langword="true"/> when the placement declares a net.</returns>
    public bool HasNet(string placementId) => HasPlacement(placementId: placementId, carries: static placement => (placement.Net is not null));

    // Whether the document declares a placement of an id that carries the facet a test asks for.
    private bool HasPlacement(string placementId, Func<WorldPlacement, bool> carries) {
        foreach (var placement in Definition.Placements) {
            if (carries(arg: placement) && string.Equals(a: placement.Id, b: placementId, comparisonType: StringComparison.Ordinal)) { return true; }
        }
        return false;
    }

    /// <summary>Gets a value indicating whether the document declares a screen at an index.</summary>
    /// <param name="index">The screen index.</param>
    /// <returns><see langword="true"/> when the document declares the screen.</returns>
    public bool HasScreen(int index) {
        foreach (var screen in Definition.Screens) {
            if (screen.Index == index) {
                return true;
            }
        }

        return false;
    }
    /// <summary>Returns the ordinal of a declared placement whose inhabit facet stands one body
    /// (<see cref="WorldPlacementInhabit.StandsOneBody"/>); the body may be absent at run time while a count cell holds
    /// 0, and a read or pose of the placement then addresses no body.</summary>
    /// <param name="channel">The authored channel, for refusal text.</param>
    /// <param name="placementId">The placement's id.</param>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <returns>The placement ordinal.</returns>
    public int PlacementOrdinal(string channel, string placementId, string ruleName) {
        var placements = Definition.Placements;
        if (WorldPlacementIndex.ById(placements).TryGetPosition(placementId, out var ordinal)) {
            if (placements[ordinal].Inhabit is not { StandsOneBody: true }) {
                throw new RuleException(
                    detail: $"'{channel}' names 'placement:{placementId}', which does not carry an inhabit facet that stands one body (a count of 1, or a count cell over a one-sample disc)",
                    refusal: WorldRuleRefusal.SpatialChannelMalformed,
                    ruleName: ruleName
                );
            }

            return ordinal;
        }

        throw new RuleException(
            detail: $"'{channel}' names 'placement:{placementId}', which is not a declared placement",
            refusal: WorldRuleRefusal.SpatialChannelMalformed,
            ruleName: ruleName
        );
    }
    /// <summary>Returns the ordinal of the board a board row plays on: the first placement whose board facet anchors
    /// the row's topology, with an engagement when <paramref name="engageable"/> asks for a tabletop a seat sits at.</summary>
    /// <param name="channel">The authored channel, for refusal text.</param>
    /// <param name="rowName">The board row's name.</param>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <param name="engageable">Whether the read needs a seat to sit at the board (who sits, in which chair);
    /// <see langword="false"/> for a read any board answers (the cell a pointer meets).</param>
    /// <returns>The placement ordinal.</returns>
    /// <exception cref="RuleException">The row is not a discrete board row over a compiled topology, or no placement's
    /// board facet anchors its topology, with an engagement when one is asked for.</exception>
    public int TabletopOrdinal(string channel, string rowName, string ruleName, bool engageable = true) {
        if ((FindRow(name: rowName)?.EffectiveDomain is not StateDomain.CellsOf board) || (FindTopology(name: board.Topology) is null)) {
            throw new RuleException(
                detail: $"'{channel}' names '{rowName}', which is not a discrete board row",
                refusal: RuleRefusal.StateCellUnaddressable,
                ruleName: ruleName
            );
        }

        var placements = Definition.Placements;

        for (var ordinal = 0; (ordinal < placements.Count); ordinal++) {
            if ((placements[ordinal].Board is { } facet) && (!engageable || (facet.Engage is not null)) && string.Equals(a: facet.Topology, b: board.Topology, comparisonType: StringComparison.Ordinal)) {
                return ordinal;
            }
        }

        throw new RuleException(
            detail: $"'{channel}' names board row '{rowName}', whose topology '{board.Topology}' no placement's board facet anchors{(engageable ? " with an engage block" : string.Empty)}",
            refusal: RuleRefusal.StateCellUnaddressable,
            ruleName: ruleName
        );
    }
    /// <summary>Resolves an effect's body key: a body reference read through <c>bodyIndex</c>
    /// (<c>key: bodyIndex(placement, lamp)</c>, the body a placement's inhabit facet stands now), a dynamic key
    /// indirection, or a literal index inside capacity.</summary>
    /// <param name="reference">The authored key: a body index, or a reserved channel as a call.</param>
    /// <param name="verb">The authored verb, for refusal text.</param>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <returns>The literal index (or <c>-1</c>), the interned key, and the live indirection.</returns>
    public (int Index, CellKey Key, CompiledCellRef? KeyFrom) ResolveBodyAddress(StateChannelRef reference, string verb, string ruleName) {
        ArgumentNullException.ThrowIfNull(argument: reference);

        var key = reference.Spelling;

        // A body reference names the body as the key: the `bodyIndex` read compiled as the expression key of that one
        // read (the `$expr:` spelling's program), resolved at every firing, so a placement's inhabitant is the body
        // the census seats now and -1 (no body) while it has none. A strike meeting's striker or struck body
        // (`key: strike(each, struck)`) is the same: the read compiled as the key, resolved at every firing.
        if (reference.Call is { Channel: BodyIndexChannel or WorldStrikes.ReadChannel }) {
            return (-1, default, RuleCompiler.CompileKeyExpression(
                context: this,
                expression: new Puck.State.ExpressionProgram([Puck.State.Instruction.Operand(name: reference)]),
                ruleName: ruleName,
                where: $"'{verb}' key"
            ));
        }

        if (RuleCompiler.TryResolveDynamicKey(
            cell: out var dynamicKey,
            context: this,
            keyFieldLabel: "key",
            reference: reference,
            ruleName: ruleName,
            verb: verb
        )) {
            return (-1, default, dynamicKey);
        }
        if (
            !int.TryParse(
            s: key,
            style: NumberStyles.Integer,
            provider: CultureInfo.InvariantCulture,
            result: out var index
        ) ||
            (index < 0) ||
            (index >= Definition.Population.Capacity)
        ) {
            throw new RuleException(
                detail: $"'{verb}' key '{key}' does not name a body inside capacity {Definition.Population.Capacity}",
                refusal: WorldRuleRefusal.BodyIndexUnknown,
                ruleName: ruleName
            );
        }

        return (index, RuleCompiler.InternKey(
            context: this,
            name: key
        ), null);
    }
    /// <summary>Compiles the body reference starting at a token index, in the world reader's own form.</summary>
    /// <param name="tokens">The channel's tokens.</param>
    /// <param name="start">Where the reference starts.</param>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <param name="channel">The authored channel, for refusal text.</param>
    /// <returns>The compiled reference.</returns>
    public CompiledBodyRef ResolveBodyRef(string[] tokens, int start, string ruleName, string channel) {
        ArgumentNullException.ThrowIfNull(argument: tokens);

        var kind = tokens[start];

        if (
            (RuleBindingTokens.OfReferenceToken(token: kind) is var bound) &&
            (bound != BoundKey.None)
        ) {
            if (bound is BoundKey.Token or BoundKey.Previous) {
                throw new RuleException(
                    detail: $"'{channel}' names '{kind}', which binds a cell key inside a pattern value expression and never a body",
                    refusal: RuleRefusal.StateCellUnaddressable,
                    ruleName: ruleName
                );
            }

            RuleCompiler.RequireBindingInScope(
                binding: bound,
                context: this,
                ruleName: ruleName,
                spelled: kind,
                where: $"'{channel}'"
            );

            return new CompiledBodyRef(
                Index: ((int)bound),
                Kind: CompiledBodyRefKind.Binding,
                Row: null
            );
        }
        if ((start + 1) >= tokens.Length) {
            throw new RuleException(
                detail: $"'{channel}' names '{kind}' with no value — a body reference is {WorldFactsCompileContext.BodyRefVocabulary}",
                refusal: WorldRuleRefusal.SpatialChannelMalformed,
                ruleName: ruleName
            );
        }

        var value = tokens[(start + 1)];

        switch (kind) {
            case "cell": {
                    if ((start + 2) >= tokens.Length) {
                        throw new RuleException(
                            detail: $"'{channel}' names 'cell:{value}' with no key — spell 'cell:<row>:<key>'",
                            refusal: WorldRuleRefusal.SpatialChannelMalformed,
                            ruleName: ruleName
                        );
                    }

                    var cell = RuleCompiler.ResolveCellRef(
                        channel: channel,
                        context: this,
                        key: tokens[(start + 2)],
                        row: value,
                        ruleName: ruleName
                    );

                    return new CompiledBodyRef(
                        Handle: Catalog.Descriptors[cell.RowOrdinal].Handle,
                        Index: -1,
                        Key: ((cell.InnerKeyBinding == BoundKey.None) ? KeyName(key: cell.Key) : null),
                        KeyBinding: cell.InnerKeyBinding,
                        Kind: CompiledBodyRefKind.Cell,
                        Row: Catalog.Descriptors[cell.RowOrdinal].Name
                    );
                }
            case "chair": {
                    if (((start + 2) >= tokens.Length) ||
                        !int.TryParse(s: tokens[(start + 2)], style: NumberStyles.None, provider: CultureInfo.InvariantCulture, result: out var side) ||
                        (side > WorldTabletopFrame.SideNegativeX)) {
                        throw new RuleException(
                            detail: $"'{channel}' names 'chair:{value}' with no side 0 through 3 — spell 'chair:<boardRow>:<side>'",
                            refusal: WorldRuleRefusal.SpatialChannelMalformed,
                            ruleName: ruleName
                        );
                    }

                    return new CompiledBodyRef(
                        Index: WorldTabletopFrame.ChairOrdinal(placementOrdinal: TabletopOrdinal(channel: channel, rowName: value, ruleName: ruleName), side: side),
                        Kind: CompiledBodyRefKind.Chair,
                        Row: null
                    );
                }
            case "body": {
                    if (
                        !int.TryParse(
                        s: value,
                        style: NumberStyles.Integer,
                        provider: CultureInfo.InvariantCulture,
                        result: out var index
                    ) ||
                        (index < 0)
                    ) {
                        throw new RuleException(
                            detail: $"'{channel}' names 'body:{value}', which is not a non-negative integer",
                            refusal: WorldRuleRefusal.SpatialChannelMalformed,
                            ruleName: ruleName
                        );
                    }
                    if (index >= Definition.Population.Capacity) {
                        throw new RuleException(
                            detail: $"'{channel}' names 'body:{index}', which is outside the document's declared entity-table capacity ({Definition.Population.Capacity})",
                            refusal: WorldRuleRefusal.BodyIndexUnknown,
                            ruleName: ruleName
                        );
                    }

                    return new CompiledBodyRef(
                        Index: index,
                        Kind: CompiledBodyRefKind.Literal,
                        Row: null
                    );
                }
            case "argmax":
            case "argmin": {
                    if (string.IsNullOrEmpty(value: value)) {
                        throw new RuleException(
                            detail: $"'{channel}' names '{kind}:' with no row",
                            refusal: WorldRuleRefusal.SpatialChannelMalformed,
                            ruleName: ruleName
                        );
                    }

                    _ = RuleCompiler.ResolveNumericRow(
                        channel: channel,
                        context: this,
                        malformed: WorldRuleRefusal.SpatialChannelMalformed,
                        name: value,
                        requireKeyed: true,
                        ruleName: ruleName
                    );

                    return new CompiledBodyRef(
                        Handle: Catalog.Descriptors[RuleCompiler.ResolveRowOrdinal(
                            context: this,
                            name: value
                        )].Handle,
                        Index: -1,
                        Kind: ((kind == "argmax")
                        ? CompiledBodyRefKind.ArgMax
                        : CompiledBodyRefKind.ArgMin),
                        Row: value
                    );
                }
            case "placement":
                if (string.Equals(
                    a: value,
                    b: "$each",
                    comparisonType: StringComparison.Ordinal
                )) {
                    return new CompiledBodyRef(
                        Index: -1,
                        Kind: CompiledBodyRefKind.Placement,
                        PlacementOrdinals: ForEachPlacementOrdinals(
                            channel: channel,
                            ruleName: ruleName
                        ),
                        Row: null
                    );
                }

                return new CompiledBodyRef(
                    Index: PlacementOrdinal(
                        channel: channel,
                        placementId: value,
                        ruleName: ruleName
                    ),
                    Kind: CompiledBodyRefKind.Placement,
                    Row: null
                );
            case WorldStrikes.BodyReference: {
                    StrikeParty? party = value switch {
                        "striker" => StrikeParty.Striker,
                        "struck" => StrikeParty.Struck,
                        "body" => StrikeParty.Body,
                        _ => null,
                    };

                    if ((party is null) || (Iteration is not WorldStrikeIteration)) {
                        throw new RuleException(
                            detail: $"'{channel}' names 'strike:{value}' — spell 'strike:striker', 'strike:struck' or 'strike:body' inside 'forEach: strikes()'",
                            refusal: WorldRuleRefusal.StrikeMalformed,
                            ruleName: ruleName
                        );
                    }

                    return new CompiledBodyRef(Index: ((int)party.Value), Kind: CompiledBodyRefKind.Strike, Row: null);
                }
            default:
                throw new RuleException(
                    detail: $"'{channel}' names body-reference token '{kind}:{value}' — expected {BodyRefVocabulary}",
                    refusal: WorldRuleRefusal.SpatialChannelMalformed,
                    ruleName: ruleName
                );
        }
    }
    /// <summary>Returns the ordinal-addressed form of a compiled body reference.</summary>
    /// <param name="body">The reference.</param>
    /// <returns>The ordinal-addressed reference.</returns>
    public WorldBodyRef Ordinals(in CompiledBodyRef body) => new(
        Index: body.Index,
        Key: (((body.Key is { } key) && Catalog.Keys.TryResolve(
            key: out var resolved,
            name: CellName.Parse(candidate: key)
        ))
            ? resolved
            : default),
        Kind: body.Kind,
        KeyBinding: body.KeyBinding,
        PlacementOrdinals: body.PlacementOrdinals,
        RowOrdinal: (body.Handle.IsValid
            ? body.Handle.Ordinal
            : -1)
    );

    private string KeyName(CellKey key) => (Catalog.Keys.TryGetName(
        key: key,
        name: out var name
    )
        ? name.Value
        : string.Empty
    );
}
/// <summary>The families the world registers with the arena-addressed rule compiler: its reserved operand channels,
/// its effect and predicate arms, and the <c>$pair:</c> key.</summary>
public static partial class WorldFactsVocabulary {
    /// <summary>Gets the one registry every world compile against the arena-addressed compiler shares.</summary>
    public static RuleVocabulary Instance { get; } = new(
        effects: [
            new WorldFactsEffectArm(typeof(WorldEffect.ConsumeInput), "consumeInput", static (effect, rule, context) => {
                var consume = ((WorldEffect.ConsumeInput)effect);
                var pattern = WorldFactsOperandFamily.CompileInputPattern(consume.Pattern, context, rule);

                return new WorldInputConsumeEffect(WorldFactsOperandFamily.CompileInputOwner(consume.Owner, context, rule),
                    pattern, WorldInputCatalog.For(definition: context.Definition).PatternWork(pattern, (context.Definition.InputHistory ?? new WorldInputHistory()).EventCapacity),
                    $"consumeInput {consume.Owner} {consume.Pattern}");
            }),
            BodyMotionArm<WorldEffect.SetVerticalVelocity>(discriminator: "setVerticalVelocity"),
            BodyMotionArm<WorldEffect.ScaleVerticalVelocity>(discriminator: "scaleVerticalVelocity"),
            BodyMotionArm<WorldEffect.PlanarImpulse>(discriminator: "planarImpulse"),
            BodyMotionArm<WorldEffect.TimedMove>(discriminator: "timedMove"),
            BodyProgramArm<WorldEffect.Strike>(discriminator: WorldStrikes.EffectDiscriminator),
            BodyProgramArm<WorldEffect.StartTimer>(discriminator: "startTimer"),
            BodyMotionArm<WorldEffect.Designate>(discriminator: "designate"),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolveCue(
                    context: context,
                    effect: ((WorldEffect.EmitCue)effect),
                    ruleName: ruleName
                ),
                discriminator: "emitCue",
                effectType: typeof(WorldEffect.EmitCue)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolveRigidImpulse(
                    context: context,
                    effect: ((WorldEffect.ApplyRigidImpulse)effect),
                    ruleName: ruleName
                ),
                discriminator: "applyRigidImpulse",
                effectType: typeof(WorldEffect.ApplyRigidImpulse)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolveCarry(context: context, effect: ((WorldEffect.CarryBody)effect), ruleName: ruleName),
                discriminator: "carryBody",
                effectType: typeof(WorldEffect.CarryBody)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolveRelease(context: context, effect: ((WorldEffect.ReleaseCarried)effect), ruleName: ruleName),
                discriminator: "releaseCarried",
                effectType: typeof(WorldEffect.ReleaseCarried)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolveFieldPaint(
                    context: context,
                    effect: ((WorldEffect.PaintField)effect),
                    ruleName: ruleName
                ),
                discriminator: "paintField",
                effectType: typeof(WorldEffect.PaintField)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolveUpsertHudPanel(
                    effect: ((WorldEffect.UpsertHudPanel)effect),
                    ruleName: ruleName
                ),
                discriminator: "upsertHudPanel",
                effectType: typeof(WorldEffect.UpsertHudPanel)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolveRemoveHudPanel(
                    effect: ((WorldEffect.RemoveHudPanel)effect),
                    ruleName: ruleName
                ),
                discriminator: "removeHudPanel",
                effectType: typeof(WorldEffect.RemoveHudPanel)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolveUpsertPlacement(
                    context: context,
                    effect: ((WorldEffect.UpsertPlacement)effect),
                    ruleName: ruleName
                ),
                discriminator: "upsertPlacement",
                effectType: typeof(WorldEffect.UpsertPlacement)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolveAimEdit(
                    aim: ((WorldEffect.AimPlace)effect).Aim, context: context, edit: WorldAimEdit.Place, key: ((WorldEffect.AimPlace)effect).Key,
                    members: [], ruleName: ruleName, target: WorldAimTarget.Aimed, verb: "aimPlace"),
                discriminator: "aimPlace",
                effectType: typeof(WorldEffect.AimPlace)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolveAimEdit(
                    aim: ((WorldEffect.AimRemove)effect).Aim, context: context, edit: WorldAimEdit.Remove, key: ((WorldEffect.AimRemove)effect).Key,
                    members: [], ruleName: ruleName, target: ((WorldEffect.AimRemove)effect).Target, verb: "aimRemove"),
                discriminator: "aimRemove",
                effectType: typeof(WorldEffect.AimRemove)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => {
                    var move = ((WorldEffect.AimMove)effect);

                    return WorldFactsCompiler.ResolveAimEdit(aim: move.Aim, context: context, edit: WorldAimEdit.Move, key: move.Key,
                        members: [move.X, move.Y, move.Z, move.YawDegrees, move.Scale], ruleName: ruleName, target: move.Target, verb: "aimMove");
                },
                discriminator: "aimMove",
                effectType: typeof(WorldEffect.AimMove)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolveEditState(context: context, effect: ((WorldEffect.EditState)effect), ruleName: ruleName),
                discriminator: "editState",
                effectType: typeof(WorldEffect.EditState)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolveRemovePlacement(
                    context: context,
                    effect: ((WorldEffect.RemovePlacement)effect),
                    ruleName: ruleName
                ),
                discriminator: "removePlacement",
                effectType: typeof(WorldEffect.RemovePlacement)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => new WorldDocumentEffect(
                    cost: 1L,
                    describe: "save",
                    id: string.Empty,
                    panel: null,
                    placement: null,
                    write: WorldDocumentWrite.Save
                ),
                discriminator: "save",
                effectType: typeof(WorldEffect.Save)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolvePoseCell(context: context, effect: ((WorldEffect.PoseCell)effect), ruleName: ruleName),
                discriminator: "poseCell",
                effectType: typeof(WorldEffect.PoseCell)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolvePose(
                    context: context,
                    effect: ((WorldEffect.Pose)effect),
                    ruleName: ruleName
                ),
                discriminator: "pose",
                effectType: typeof(WorldEffect.Pose)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolveIdentityFact(
                    context: context,
                    effect: ((WorldEffect.SetIdentityFact)effect),
                    ruleName: ruleName
                ),
                discriminator: "setIdentityFact",
                effectType: typeof(WorldEffect.SetIdentityFact)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolveIdentityRecord(context: context, effect: effect, ruleName: ruleName),
                discriminator: "claimIdentityRecord",
                effectType: typeof(WorldEffect.ClaimIdentityRecord)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolveIdentityRecord(context: context, effect: effect, ruleName: ruleName),
                discriminator: "claimIdentityPair",
                effectType: typeof(WorldEffect.ClaimIdentityPair)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolveIdentityRecord(context: context, effect: effect, ruleName: ruleName),
                discriminator: "setIdentityRecord",
                effectType: typeof(WorldEffect.SetIdentityRecord)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolveIdentityRecord(context: context, effect: effect, ruleName: ruleName),
                discriminator: "releaseIdentityRecord",
                effectType: typeof(WorldEffect.ReleaseIdentityRecord)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolveBodyState(
                    context: context,
                    effect: ((WorldEffect.SetBodyState)effect),
                    ruleName: ruleName
                ),
                discriminator: "setBodyState",
                effectType: typeof(WorldEffect.SetBodyState)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolveProducerHold(context: context, hold: true, key: ((WorldEffect.HoldProducer)effect).Key, ruleName: ruleName),
                discriminator: "holdProducer",
                effectType: typeof(WorldEffect.HoldProducer)
            ),
            new WorldFactsEffectArm(
                compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolveProducerHold(context: context, hold: false, key: ((WorldEffect.ReleaseProducer)effect).Key, ruleName: ruleName),
                discriminator: "releaseProducer",
                effectType: typeof(WorldEffect.ReleaseProducer)
            ),
        ],
        keys: [new WorldFactsPairKeyFamily()],
        operands: [new WorldFactsOperandFamily()],
        predicates: [
            new WorldFactsPredicateArm(
                discriminator: "now",
                predicateType: typeof(WorldPredicate.Now)
            ),
            new WorldFactsPredicateArm(
                discriminator: "recently",
                predicateType: typeof(WorldPredicate.Recently)
            ),
            new WorldFactsPredicateArm(
                discriminator: "timerElapsed",
                predicateType: typeof(WorldPredicate.TimerElapsed)
            ),
            new WorldFactsPredicateArm(
                discriminator: "held",
                predicateType: typeof(WorldPredicate.Held)
            ),
        ]
    );

    // A body-motion effect is one operation in both scopes: the rule compiler lowers it through the check a kit's
    // action lowers through (WorldBodyEffects).
    private static WorldFactsEffectArm BodyMotionArm<TEffect>(string discriminator) where TEffect : ActionEffect => new(
        compile: static (effect, ruleName, context) => WorldFactsCompiler.ResolveBodyMotion(
            context: context,
            effect: effect,
            ruleName: ruleName
        ),
        discriminator: discriminator,
        effectType: typeof(TEffect)
    );
    private static WorldFactsEffectArm BodyProgramArm<TEffect>(string discriminator) where TEffect : ActionEffect => new(
        compile: (effect, ruleName, context) => throw new RuleException(
            detail: $"'{discriminator}' has no world-scope meaning — it belongs to a kit's action programs",
            refusal: RuleRefusal.EffectKindInadmissible,
            ruleName: ruleName
        ),
        discriminator: discriminator,
        effectType: typeof(TEffect)
    );

    private sealed class WorldFactsEffectArm : EffectFamily {
        private readonly Func<ActionEffect, string, WorldFactsCompileContext, IRuleEffect> m_compile;

        public WorldFactsEffectArm(Type effectType, string discriminator, Func<ActionEffect, string, WorldFactsCompileContext, IRuleEffect> compile) {
            Discriminator = discriminator;
            EffectType = effectType;
            m_compile = compile;
        }

        public override string Discriminator { get; }
        public override Type EffectType { get; }

        public override IRuleEffect Compile(ActionEffect effect, string ruleName, RuleCompileContext context) => m_compile(
            arg1: effect,
            arg2: ruleName,
            arg3: ((WorldFactsCompileContext)context)
        );
    }
    private sealed class WorldFactsPredicateArm : PredicateFamily {
        public WorldFactsPredicateArm(Type predicateType, string discriminator) {
            Discriminator = discriminator;
            PredicateType = predicateType;
        }

        public override string Discriminator { get; }
        public override Type PredicateType { get; }

        public override GateToken Compile(ActionPredicate predicate, string ruleName, RuleCompileContext context) => throw new RuleException(
            detail: $"'{Discriminator}' has no world-scope meaning — world gates admit 'compareState', 'compareValue', 'all', 'any', and 'not'",
            refusal: RuleRefusal.PredicateKindInadmissible,
            ruleName: ruleName
        );
    }
    private sealed class WorldFactsPairKeyFamily : KeyFamily {
        public override bool TryCompile(StateChannelRef reference, string ruleName, string verb, string keyFieldLabel, RuleCompileContext context, out CompiledCellRef cell) {
            ArgumentNullException.ThrowIfNull(argument: reference);

            if (reference.Call is not { Channel: "pair" } pair) {
                cell = default;

                return false;
            }

            var key = reference.Spelling;
            var world = ((WorldFactsCompileContext)context);
            var tokens = pair.Texts();
            var widthA = WorldFactsCompileContext.BodyRefTokenWidth(
                start: 0,
                tokens: tokens
            );

            if (tokens.Length != (widthA + WorldFactsCompileContext.BodyRefTokenWidth(
                start: widthA,
                tokens: tokens
            ))) {
                throw new RuleException(
                    detail: $"'{verb}' {keyFieldLabel} '{key}' does not spell '{WorldRuleFacts.PairKeyPrefix}<bodyRefA>:<bodyRefB>' (each {WorldFactsCompileContext.BodyRefVocabulary})",
                    refusal: WorldRuleRefusal.PairKeyMalformed,
                    ruleName: ruleName
                );
            }

            var channel = $"{verb} {keyFieldLabel} '{key}'";

            cell = new CompiledCellRef(
                Custom: new WorldPairKeyFact(key: new PairKeyFact(
                    bodyA: world.ResolveBodyRef(
                        channel: channel,
                        ruleName: ruleName,
                        start: 0,
                        tokens: tokens
                    ),
                    bodyB: world.ResolveBodyRef(
                        channel: channel,
                        ruleName: ruleName,
                        start: widthA,
                        tokens: tokens
                    )
                )),
                Key: default,
                RowOrdinal: -1
            );

            return true;
        }
    }
}
