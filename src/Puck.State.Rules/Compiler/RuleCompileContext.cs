namespace Puck.State.Rules;

/// <summary>One static table a section pins, as the compiler sees it: the authored name and either the loaded
/// document or the reason it could not be loaded.</summary>
/// <param name="Name">The table's authored name.</param>
/// <param name="Document">The loaded table document, or <see langword="null"/> when <paramref name="LoadError"/>
/// says why not.</param>
/// <param name="LoadError">The load failure, or <see langword="null"/>.</param>
public readonly record struct TableSource(string Name, TableDocument? Document, string? LoadError);
/// <summary>Everything the rule compiler resolves names against, plus the per-compile scope the resolvers read as
/// they descend one rule's gate, bindings, and effects. A document project derives its own context to carry what
/// only its families resolve and to anchor a topology's frame.</summary>
/// <remarks>A name reaches an ordinal exactly here. Every compiled address the walk produces is a
/// <c>(row ordinal, cell key)</c> pair, so the compiled program the evaluator reads carries no authored name
/// outside a read-back spelling.</remarks>
public class RuleCompileContext : IRuleCostContext {
    private readonly Dictionary<string, CompiledPattern> m_patternsByName = new(comparer: StringComparer.Ordinal);
    private readonly Dictionary<string, object> m_scope = new(comparer: StringComparer.Ordinal);
    private readonly Dictionary<(int RowOrdinal, int DrawCount), BagDrawDistribution> m_bagDraws = [];
    private readonly List<RuleInstanceBinding> m_instanceBindings = [];
    private readonly HashSet<int> m_releasedInstanceSlots = [];

    private readonly IReadOnlyList<StateRow> m_expandedRows;
    private readonly Dictionary<string, int> m_rowIndexByName;
    private readonly string?[] m_tableErrors;
    private readonly CompiledTable?[] m_tables;

    /// <summary>Initializes a context over one section.</summary>
    /// <param name="section">The state section every row name resolves against.</param>
    /// <param name="catalog">The section's compiled catalog — the one every ordinal and key is minted from.</param>
    /// <param name="tables">The section's pinned tables, in <c>tables</c>-row order.</param>
    /// <param name="patterns">The section's pattern rows.</param>
    /// <param name="generators">The section's generator rows.</param>
    /// <param name="simulationRateHz">The authored simulation rate, in ticks per second.</param>
    /// <param name="vocabulary">The families a name may resolve through.</param>
    public RuleCompileContext(IStateSection? section, StateCatalog catalog, IReadOnlyList<TableSource>? tables, IReadOnlyList<PatternRow>? patterns, IReadOnlyList<GeneratorRow>? generators, int simulationRateHz, RuleVocabulary vocabulary) {
        ArgumentNullException.ThrowIfNull(argument: catalog);
        ArgumentNullException.ThrowIfNull(argument: vocabulary);

        Catalog = catalog;
        Section = section;
        Generators = generators;
        Lattices = (section?.Lattices ?? []);
        Patterns = (patterns ?? []);
        // The catalog gives record fields and pool bookkeeping stable row ordinals by expanding them into the
        // section's row universe. Keep the compiler's metadata view over that same universe: resolving a generated
        // field by ordinal and then pricing it against only the authored rows would silently fall back to the
        // section-wide ceiling.
        m_expandedRows = StateCatalog.ExpandRows(section: section);
        Rows = StateRowDeclaration.FromRows(rows: m_expandedRows);
        // Every name a rule reads is resolved here, so a world's rows are found by one map built once rather than a scan
        // a lookup (a whole document's rules times its rows); the first row of a name wins, as the scan's did.
        m_rowIndexByName = new Dictionary<string, int>(capacity: m_expandedRows.Count, comparer: StringComparer.Ordinal);
        for (var index = 0; (index < m_expandedRows.Count); index++) {
            if (m_expandedRows[index] is { } expanded) {
                _ = m_rowIndexByName.TryAdd(key: expanded.Name.Value, value: index);
            }
        }
        SimulationRateHz = simulationRateHz;
        Spaces = (section?.Spaces ?? []);
        Tables = (tables ?? []);
        Vocabulary = vocabulary;
        m_tableErrors = new string?[Tables.Count];
        m_tables = new CompiledTable?[Tables.Count];
    }

    /// <summary>Gets or sets the bindings the rule being compiled may name, for the duration of one compile.</summary>
    public BoundKey[]? BindingScope { get; set; }
    /// <summary>Gets the section's compiled catalog.</summary>
    public StateCatalog Catalog { get; }
    /// <summary>Gets the authored section used for layout and retained-journal admission.</summary>
    public IStateSection? Section { get; }
    /// <summary>Gets or sets the enclosing rule's declared <see cref="Rule.ForEach"/> row name, for the duration of
    /// one compile.</summary>
    public string? ForEachRow { get; set; }
    /// <summary>The bounded extension selected for the rule currently being compiled.</summary>
    public RuleIteration? Iteration { get; set; }
    /// <summary>Gets or sets the row family the rule being compiled sweeps (<see cref="CompiledRule.ForEachFamily"/>),
    /// for the duration of one compile, or <see langword="null"/>.</summary>
    public RowFamily? ForEachFamily { get; set; }

    /// <summary>Resolves a document-owned each source; null leaves resolution to the core row and body vocabulary.</summary>
    public virtual RuleIteration? CompileIteration(StateChannelRef reference, string ruleName) => null;
    /// <summary>Determines whether a transform may publish what it derives into a row: a solver's checkpoint, a
    /// projection's output. The row must be one only the rules write, so nothing else moves what the transform keeps
    /// current.</summary>
    /// <param name="name">The already resolved row name.</param>
    /// <returns>Whether its writes are under the rule host's control.</returns>
    public virtual bool AdmitsPublication(string name) => true;
    /// <summary>Returns the revision of the rules that sweep a row: a text that changes whenever one of those rules does,
    /// so a transform that marks the row's keys for them can mark every key again when they change.</summary>
    /// <param name="name">The already resolved row name.</param>
    /// <returns>The revision, or the empty string when this host keeps none.</returns>
    public virtual string RevisionOfSweeps(string name) => string.Empty;

    private bool[]? m_rowRests;

    /// <summary>Gets a value indicating whether the host the section runs on answers one search ply to every read
    /// (<see cref="IStateReader.SearchPlyIsFixed"/>), so a read of it moves with nothing.</summary>
    public virtual bool SearchPlyIsFixed => false;
    /// <summary>Gets a value indicating whether the host the section runs on versions its live-body roster
    /// (<see cref="IStateReader.TryScheduleLiveBodies"/>), so a body sweep is judged per body.</summary>
    public virtual bool LiveBodiesVersioned => false;

    /// <summary>Returns whether a host fact holds still on a tick in which nothing but time and motion passes, and is
    /// one the host versions: a count, a flag or an event, rather than a pose or a clock. A fact that rests is priced
    /// by its changes (<see cref="RuleResponse"/>); every other fact is priced as moving every tick, which is what a
    /// fact the host cannot version costs too.</summary>
    /// <param name="fact">The compiled fact.</param>
    /// <param name="each">Whether the fact is read for the body bound to <c>$each</c>, so one move reaches one
    /// binding.</param>
    /// <returns><see langword="true"/> when the fact rests; the default answers <see langword="false"/> for every
    /// fact, since only a host knows its own.</returns>
    public virtual bool FactRests(ICompiledFact fact, out bool each) {
        each = false;

        return false;
    }
    /// <summary>Returns whether a host fact that does not rest still moves one binding at a time: one read for the body
    /// bound to <c>$each</c> that the host versions per body, such as its pose, so that only a body that moved is judged
    /// again. Such a fact is priced by change, one change for each body that moves on a tick
    /// (<see cref="MovingBodies"/>).</summary>
    /// <param name="fact">The compiled fact.</param>
    /// <returns><see langword="true"/> when the fact moves per binding; the default answers <see langword="false"/>,
    /// since only a host knows its own.</returns>
    public virtual bool FactMovesPerBinding(ICompiledFact fact) => false;

    /// <summary>Gets the most bodies the host expects to move on one tick of play, which prices a fact that moves per
    /// binding (<see cref="FactMovesPerBinding"/>); the default is every body.</summary>
    public virtual long MovingBodies => BodyCapacity;

    /// <summary>Returns the values a read can answer, from declarations: what <see cref="RuleBounds"/> carries through
    /// a program. A read of one cell of a fixed row answers the row's declared range, every whole number of it when
    /// the row is an Int row and the range is short; a derived context answers for its host's facts.</summary>
    /// <param name="operand">The read.</param>
    /// <param name="variable">A value equal for two reads exactly when both answer the same value within one
    /// evaluation (the same cell under the same key), so a program that reads it twice is bounded with the two held
    /// equal; or <see langword="null"/> when the read is its own variable.</param>
    /// <returns>The bound, in the read's own raw encoding; unbounded when no declaration bounds it.</returns>
    public virtual ValueBounds ReadBounds(IRuleOperand operand, out object? variable) {
        variable = null;
        if ((operand is not StateCellOperand { RowFrom: null } cell) || (FindRowAt(rowOrdinal: cell.RowOrdinal) is not { } row)) {
            return ValueBounds.Unbounded;
        }

        variable = (cell.RowOrdinal, cell.Key, cell.KeyFrom);
        if (row.Kind == CellKind.Bool) {
            return ValueBounds.Exactly(values: [0L, 1L]);
        }
        if ((row.Min is not { } minimum) || (row.Max is not { } maximum) || (row.Kind is not (CellKind.Int or CellKind.Fixed))) {
            return ValueBounds.Unbounded;
        }
        if ((row.Kind != CellKind.Int) || ((maximum - minimum) >= RuleBounds.MaxAssignments)) {
            return ValueBounds.Between(lower: minimum, upper: maximum);
        }

        var values = new long[((maximum - minimum) + 1L)];

        for (var index = 0; (index < values.Length); index++) {
            values[index] = (minimum + index);
        }

        return ValueBounds.Exactly(values: values);
    }
    /// <summary>Returns whether play can change a row at all: whether any rule, host, player or other world can write it
    /// while the world runs. A read of a row play cannot change opens no binding (<see cref="RuleResponse"/>): a lookup
    /// every station's rules read at a computed key wakes none of them. Only an administrative edit or an install can
    /// change such a row, and an install prices the document again.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <returns><see langword="true"/> for every row by default, since only a host knows every writer of a row.</returns>
    public virtual bool RowChangesInPlay(int rowOrdinal) => true;
    /// <summary>Returns whether a row holds still on a tick in which no rule or host writes it: a document row with
    /// no advance or cycle on it or its cells (<see cref="ArenaLayout.VariesWithTime"/>), stored by the arena. It is the test a schedule applies to a row
    /// it names (<see cref="RuleSchedule.Build"/>), read from declarations.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <returns><see langword="true"/> when the row rests.</returns>
    public bool RowRests(int rowOrdinal) {
        if (m_rowRests is null) {
            var rows = StateCatalog.ExpandRows(section: Section);
            var rests = new bool[Catalog.Count];

            for (var ordinal = 0; (ordinal < rests.Length); ordinal++) {
                var descriptor = Catalog.Descriptors[ordinal];

                rests[ordinal] = (
                    (descriptor.Lane == StateLane.Document) &&
                    !descriptor.HostOwned &&
                    (((uint)descriptor.LaneOrdinal) < ((uint)rows.Count)) &&
                    !ArenaLayout.VariesWithTime(row: rows[descriptor.LaneOrdinal])
                );
            }
            m_rowRests = rests;
        }

        return ((((uint)rowOrdinal) < ((uint)m_rowRests.Length)) && m_rowRests[rowOrdinal]);
    }

    /// <summary>Gets the section's generator rows.</summary>
    public IReadOnlyList<GeneratorRow>? Generators { get; }
    /// <summary>Gets the section's lattice topologies.</summary>
    public IReadOnlyList<LatticeTopology> Lattices { get; }

    /// <summary>Gets the needs the rule being compiled accumulates, reset between rules by
    /// <see cref="ClearScope"/>.</summary>
    public RuleNeedsBuilder Needs { get; } = new();

    /// <summary>Gets the section's pattern rows.</summary>
    public IReadOnlyList<PatternRow> Patterns { get; }

    /// <summary>Gets the document's declared cell sets, keyed by the names a rule addresses them with. A document
    /// project that carries a `sets` member assigns this when it builds the context.</summary>
    public IReadOnlyList<CellSetRow> Sets { get; init; } = [];

    /// <summary>Gets the section's rows.</summary>
    public IReadOnlyList<StateRowDeclaration> Rows { get; }

    /// <summary>Gets or sets the rule-scoped bound values the rule being compiled has declared so far — a binding's
    /// own expression sees only the bindings declared before it; the gate and effects see all of them.</summary>
    internal List<CompiledRuleLocal>? RuleLocals { get; set; }

    internal Dictionary<string, int> LocalOrdinals { get; } = new(comparer: StringComparer.Ordinal);

    /// <summary>Gets or sets the set that records the ordinal of every local the program being compiled reads, or
    /// <see langword="null"/> when nothing records. Every <c>$local:</c> spelling resolves through one door, which
    /// adds to it, so the set is complete for whatever compiled while it was installed (<see cref="CompiledRule.Deferred"/>
    /// is derived from it).</summary>
    public HashSet<int>? LocalReads { get; set; }

    // Null compiles the rule as written and records where reads can become placement candidates.
    internal RuleCompiler.SlotPricing? Pricing { get; set; }
    internal RuleCompiler.RulePlacement? Placement { get; set; }

    internal Dictionary<string, CompiledRuleLocal> Substituted { get; } = new(comparer: StringComparer.Ordinal);
    // The cell reads standing for those locals, by identity: each answers absence as its local did, whatever reads it.
    internal HashSet<IRuleOperand> SubstitutedReads { get; } = new(comparer: ReferenceEqualityComparer.Instance);
    // The ordinals of the locals a reference reads through their slot rather than their value (a key binding), which
    // keep it.
    internal HashSet<int> SlotReads { get; } = [];
    internal Dictionary<RuleCompiler.BoundRead, RuleCompiler.ReadOccurrence> ReadOccurrences { get; } = [];

    internal bool SkipReadDiscovery { get; set; }

    // Whether a document project's own compile is running in the rule's scope (RuleExtension): its reads keep their
    // own schedule, so no let of it is placed and no local it did not declare may be read.
    /// <summary>Gets the per-compile scratch a family may cache into, cleared when the compile ends.</summary>
    public IDictionary<string, object> Scope => m_scope;
    /// <summary>Gets the authored simulation rate, in ticks per second.</summary>
    public int SimulationRateHz { get; }
    /// <summary>Gets the section's vector embedding spaces.</summary>
    public IReadOnlyList<StateSpace> Spaces { get; }
    /// <summary>Gets the section's pinned tables, in <c>tables</c>-row order.</summary>
    public IReadOnlyList<TableSource> Tables { get; }
    /// <summary>Gets the families a name may resolve through.</summary>
    public RuleVocabulary Vocabulary { get; }
    /// <summary>Gets or sets the enclosing rule's compiled <see cref="Rule.Zones"/> table, which every
    /// <c>$zones[&lt;index&gt;]</c> spelling in the rule indexes, for the duration of one compile.</summary>
    public ZoneTable? Zones { get; set; }

    /// <summary>Resolves a lexical pool-instance binding visible at the current compilation point.</summary>
    public bool TryInstanceBinding(string name, out RuleInstanceBinding binding) {
        for (var index = (m_instanceBindings.Count - 1); (index >= 0); index--) {
            if (string.Equals(a: m_instanceBindings[index].Name, b: name, comparisonType: StringComparison.Ordinal) && !m_releasedInstanceSlots.Contains(item: m_instanceBindings[index].Slot)) {
                binding = m_instanceBindings[index];
                return true;
            }
        }
        binding = default;
        return false;
    }
    /// <summary>Resolves a declared ordinary pool slot for direct logical field access. The arena binds that slot to
    /// its currently live lifetime at evaluation time.</summary>
    public bool TryStaticPoolHandle(string poolName, int slot, out StatePoolDescriptor? pool, out StateInstanceHandle handle) {
        if (Catalog.TryGetPool(name: CellName.Parse(candidate: poolName), pool: out pool) && (pool is not null) && !pool.IsPair && (((uint)slot) < ((uint)pool.Capacity))) {
            handle = Catalog.CreateInstanceHandle(poolOrdinal: pool.Ordinal, slot: slot, generation: 0L);
            return true;
        }
        pool = null;
        handle = default;
        return false;
    }
    /// <summary>Opens one lexical instance binding and returns its distinct evaluator register.</summary>
    /// <param name="name">The authored binding name.</param>
    /// <param name="pool">The pool the binding belongs to.</param>
    /// <returns>The binding.</returns>
    /// <exception cref="InvalidOperationException">The rule already binds the most instances it may, a binding of the
    /// same name is live, or a declared state row has the name: <c>name.field</c> reads a binding's field or a row's
    /// cell, so the two never share a name.</exception>
    public RuleInstanceBinding PushInstanceBinding(CellName name, StatePoolDescriptor pool) {
        ArgumentNullException.ThrowIfNull(argument: pool);
        if (m_instanceBindings.Count >= StateCapacity.MaxInstanceBindings) {
            throw new InvalidOperationException(message: $"a rule may bind at most {StateCapacity.MaxInstanceBindings} pool instances");
        }
        if (FindRow(name: name.Value) is not null) {
            throw new InvalidOperationException(message: $"instance binding '{name}' takes the name of a declared state row; '{name}.<name>' reads a row's cell or a binding's field, so rename the binding");
        }
        foreach (var existing in m_instanceBindings) {
            if (string.Equals(a: existing.Name, b: name.Value, comparisonType: StringComparison.Ordinal)) {
                throw new InvalidOperationException(message: $"instance binding '{name}' is already live in this scope");
            }
        }
        var binding = new RuleInstanceBinding(Name: name.Value, Pool: pool, Slot: m_instanceBindings.Count);

        m_instanceBindings.Add(item: binding);
        _ = m_releasedInstanceSlots.Remove(item: binding.Slot);
        return binding;
    }
    /// <summary>Marks a lexical binding unavailable after its release effect.</summary>
    public void ReleaseInstanceBinding(RuleInstanceBinding binding) => m_releasedInstanceSlots.Add(item: binding.Slot);
    /// <summary>Closes the most recently opened lexical instance binding.</summary>
    public void PopInstanceBinding(RuleInstanceBinding binding) {
        if ((m_instanceBindings.Count == 0) || !EqualityComparer<RuleInstanceBinding>.Default.Equals(x: m_instanceBindings[^1], y: binding)) {
            throw new InvalidOperationException(message: "pool instance scopes must close in lexical order");
        }
        m_instanceBindings.RemoveAt(index: (m_instanceBindings.Count - 1));
        _ = m_releasedInstanceSlots.Remove(item: binding.Slot);
    }
    /// <summary>Returns the one kept distribution every bag query this context compiles over a row and draw count
    /// reads, created at the first.</summary>
    /// <param name="rowOrdinal">The bag row's catalog ordinal.</param>
    /// <param name="drawCount">The number of items drawn without replacement.</param>
    /// <returns>The distribution.</returns>
    public BagDrawDistribution BagDraw(int rowOrdinal, int drawCount) {
        ref var distribution = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(dictionary: m_bagDraws, exists: out _, key: (rowOrdinal, drawCount));

        return (distribution ??= new BagDrawDistribution(drawCount: drawCount, rowOrdinal: rowOrdinal));
    }

    // Scope identity keeps pattern-local token bindings separate from the enclosing rule's bindings.
    // Each entry keeps the locals its program read, so a reuse records them as a fresh compile would (LocalReads).
    internal Dictionary<(ExpressionProgram Expression, BoundKey[]? Scope), (CompiledCellRef Reference, int[] Locals)> KeyExpressions { get; } = [];

    // The kind of the member the fold whose body is compiling visits, or null outside a fold body: what a key spelled
    // RuleFacts.FoldMemberKey reads.
    internal CellKind? FoldMember { get; set; }
    // Whether the program compiling is the paced fold a paced write lands (RuleCompiler.ResolvePacedWrite): the one
    // place a fold carrying `perTick` compiles, so a paced fold anywhere else is refused where it is compiled.
    internal bool PacedFold { get; set; }
    internal RuleCompiler.LexicalBinding? LexicalBinding { get; set; }

    private ProgramGraph? m_programs;

    internal ProgramGraph Programs => m_programs ??= new();
    private TransformWork.Boards? m_derivedBoards;
    // The boards each row's stores and membership changes recompute, derived once from the rows (TransformWork prices
    // every keyed store and membership change by them).
    internal TransformWork.Boards DerivedBoards => m_derivedBoards ??= new(context: this);

    /// <summary>Resets the per-compile scope between rules.</summary>
    public void ClearScope() {
        BindingScope = null;
        ForEachRow = null;
        ForEachFamily = null;
        Iteration = null;
        m_instanceBindings.Clear();
        m_releasedInstanceSlots.Clear();
        RuleLocals = null;
        LocalOrdinals.Clear();
        LocalReads = null;
        Placement = null;
        Substituted.Clear();
        SubstitutedReads.Clear();
        SlotReads.Clear();
        ReadOccurrences.Clear();
        SkipReadDiscovery = false;
        Zones = null;

        KeyExpressions.Clear();
        Needs.Clear();
        m_scope.Clear();
    }
    /// <summary>Finds the draw a row redraws through on <c>generate</c>: its own <see cref="StateRowDeclaration.Draw"/>. A
    /// document project overrides this to answer a row painted by a fill it declares.</summary>
    /// <param name="row">The row.</param>
    /// <returns>The draw, or <see langword="null"/>.</returns>
    public virtual StateDrawDeclaration? FindDraw(StateRowDeclaration row) {
        ArgumentNullException.ThrowIfNull(argument: row);

        return row.Draw;
    }
    /// <summary>Finds an authored row by name. Generated storage rows are never addressable by an authored name.</summary>
    /// <remarks>Pool field compilation and costing use <see cref="FindRowAt"/> after resolving a pool handle.</remarks>
    /// <param name="name">The row name.</param>
    /// <returns>The row, or <see langword="null"/>.</returns>
    public StateRowDeclaration? FindRow(string name) => (m_rowIndexByName.TryGetValue(key: name, value: out var index) &&
        Rows[index] is { Generated: false } row) ? row : null;
    // The expanded row an authored name names, with its seeded cells, as FindRow finds its declaration.
    private StateRow? FindExpandedRow(string name) => (m_rowIndexByName.TryGetValue(key: name, value: out var index) &&
        m_expandedRows[index] is { Generated: false } row) ? row : null;
    /// <summary>Finds a declared or generated storage row by its catalog ordinal.</summary>
    /// <param name="rowOrdinal">The catalog ordinal.</param>
    /// <returns>The row, or <see langword="null"/>.</returns>
    public StateRowDeclaration? FindRowAt(int rowOrdinal) {
        if (((uint)rowOrdinal) >= ((uint)Catalog.Count)) {
            return null;
        }

        var descriptor = Catalog.Descriptors[rowOrdinal];

        return (((descriptor.Lane == StateLane.Document) && (((uint)descriptor.LaneOrdinal) < ((uint)Rows.Count)))
            ? Rows[descriptor.LaneOrdinal]
            : null
        );
    }
    /// <summary>Finds a declared vector space by name, or the default space when exactly one space exists and the
    /// name is absent.</summary>
    /// <param name="name">The space name, or <see langword="null"/> for the default space.</param>
    /// <returns>The space, or <see langword="null"/>.</returns>
    public StateSpace? FindSpace(string? name = null) {
        if (string.IsNullOrEmpty(value: name)) {
            return ((Spaces.Count == 1)
                ? Spaces[0]
                : null
            );
        }

        foreach (var space in Spaces) {
            if (string.Equals(
                a: space.Name.Value,
                b: name,
                comparisonType: StringComparison.Ordinal
            )) {
                return space;
            }
        }

        return null;
    }
    /// <summary>Finds a discrete topology by name, compiled with no frame anchor. A document project overrides this
    /// to anchor the topology in the frame it declares.</summary>
    /// <param name="name">The topology name.</param>
    /// <returns>The compiled topology, or <see langword="null"/>.</returns>
    public virtual CompiledTopology? FindTopology(string name) => TopologyCompilation.Find(
        lattices: Lattices,
        name: name
    );
    /// <summary>Returns whether a literal key names an authored, topology-defined or token-domain cell: a row keyed
    /// over another row's keys (a pile, a per-token attribute) can hold any key its domain row declares, whether or
    /// not it holds a value yet.</summary>
    /// <param name="row">The declared row.</param>
    /// <param name="key">The literal cell key.</param>
    /// <returns>Whether the row declares that cell.</returns>
    public virtual bool DeclaresCell(StateRowDeclaration row, string key) {
        ArgumentNullException.ThrowIfNull(row);

        // A token domain is itself a row and may be keyed over another; the step count bounds a cycle the validator
        // refuses anyway.
        for (var step = 0; (step < StateCapacity.MaxRows); step++) {
            var seeds = FindExpandedRow(name: row.Name.Value);

            if ((seeds?.HasCell(key: key) == true) || ((row.EffectiveDomain is StateDomain.CellsOf domain) &&
                (FindTopology(name: domain.Topology) is { } topology) &&
                topology.TryCell(cell: out _, key: key))) {
                return true;
            }
            if ((row.EffectiveDomain is not StateDomain.KeysOf keysOf) || (FindRow(name: keysOf.Row) is not { } domainRow)) {
                return false;
            }
            row = domainRow;
        }

        return false;
    }
    /// <summary>Returns whether every token a zone over <paramref name="tokenDomain"/> can hold is a key a row keyed over
    /// <paramref name="keyDomain"/>'s keys may hold: the two rows are one, or the token domain is full (its seeded cells
    /// fill its capacity, so it gains no key) and each of its keys is one <paramref name="keyDomain"/> declares. A
    /// table's own deck holding the shared deck's keys answers true, so a pattern over its piles reads the shared deck's
    /// per-card rows by <c>$token</c>.</summary>
    /// <param name="tokenDomain">The zone's token domain row.</param>
    /// <param name="keyDomain">The row whose keys the read row is keyed over.</param>
    /// <returns>Whether a token of the zone always addresses a cell of the read row.</returns>
    public virtual bool TokensAreKeysOf(string tokenDomain, string keyDomain) {
        if (tokenDomain == keyDomain) { return true; }
        if ((FindRow(name: keyDomain) is not { } keyRow) || (FullTokens(tokenDomain: tokenDomain) is not { } tokens)) {
            return false;
        }
        foreach (var token in tokens) {
            if (!DeclaresCell(key: token.Key, row: keyRow)) { return false; }
        }

        return true;
    }
    /// <summary>Returns the tokens of a full token domain: its seeded cells, when they fill its declared capacity, so the
    /// domain gains no key and its tokens are known when a rule compiles.</summary>
    /// <param name="tokenDomain">The token domain row.</param>
    /// <returns>The domain's cells, or <see langword="null"/> when it is not declared, holds no cells, or could gain a
    /// key.</returns>
    public IReadOnlyList<StateCell>? FullTokens(string tokenDomain) => ((
        (FindExpandedRow(name: tokenDomain) is { Cells: { } tokens } tokenRow) &&
        (tokenRow.Capacity is { } capacity) && (capacity == tokens.Count)
    ) ? tokens : null);
    /// <summary>Creates a read of a declared row; a document context may select the facet that owns its cells.</summary>
    /// <param name="row">The declared row.</param>
    /// <param name="rowOrdinal">Its catalog ordinal.</param>
    /// <param name="key">The literal key, or invalid when the key is indirect.</param>
    /// <param name="keyFrom">The key indirection, or null for a literal key.</param>
    /// <returns>The typed read operand.</returns>
    public virtual IRuleOperand CreateCellRead(StateRowDeclaration row, int rowOrdinal, CellKey key, CompiledCellRef? keyFrom) {
        ArgumentNullException.ThrowIfNull(argument: row);

        // A stored lattice's catalog interns every topology cell's spelling and a ring's every slot index's, so an
        // integer key names exactly the cell at that position (StateCatalog's seed and index keys).
        return new StateCellOperand(
            key: key,
            keyFrom: keyFrom,
            planned: Catalog.PlansReads(rowOrdinal: rowOrdinal),
            positional: (!row.HostOwned && (row.EffectiveDomain is StateDomain.CellsOf or StateDomain.Ring)),
            rowOrdinal: rowOrdinal,
            slot: (row.IsSlot && key.IsValid && (Catalog.Keys[key] == StateRow.SlotKey)),
            valueKind: row.Kind
        );
    }
    /// <summary>Returns the most cells a row can hold, read from declarations only: see <see cref="RowCapacity(int)"/>.
    /// An undeclared name answers the section-wide ceiling.</summary>
    /// <param name="name">The row name.</param>
    /// <returns>The capacity.</returns>
    public long RowCapacity(string name) {
        var row = FindRow(name: name);

        return (((row is not null) && Catalog.TryResolve(lane: StateLane.Document, name: row.Name, handle: out var handle))
            ? RowCapacity(rowOrdinal: handle.Ordinal) : StateCapacity.MaxCellsPerRow);
    }
    /// <inheritdoc/>
    /// <remarks>Every price reads a row's room here, and the answer is a function of declarations alone: a slot is one
    /// cell, a lattice its topology's cells, a ring its declared length, and a keyed or ordered row its declared
    /// <see cref="StateRowShape.CellCeiling"/>, bounded for a row keyed over a token domain by the domain row's own room,
    /// since its keys are the domain's. A keyed row without a capacity is priced at the ceiling it may grow to, never
    /// at the cells it holds or the room the arena has reserved for it, so neither a growth nor a write to any row
    /// moves a price (the work sheet and a search's allowance are text a recipient can be told).</remarks>
    public long RowCapacity(int rowOrdinal) {
        var ceiling = ((long)StateCapacity.MaxCellsPerRow);

        // A token domain is itself a row and may be keyed over another; the walk ends at a row with no domain, and
        // the step count bounds a cycle the validator refuses anyway.
        for (var step = 0; (step < StateCapacity.MaxRows); step++) {
            var row = FindRowAt(rowOrdinal: rowOrdinal);

            if (row is null) { return ceiling; }
            switch (row.Shape) {
                case RowShape.Slot: return 1L;
                case RowShape.Lattice: return Math.Min(val1: ceiling, val2: (FindTopology(name: ((StateDomain.CellsOf)row.EffectiveDomain).Topology)?.CellCount ?? row.CellCeiling));
                case RowShape.Ring: return Math.Min(val1: ceiling, val2: row.CellCeiling);
            }
            ceiling = Math.Min(val1: ceiling, val2: row.CellCeiling);
            if ((row.EffectiveDomain is not StateDomain.KeysOf keysOf) ||
                !Catalog.TryResolve(lane: StateLane.Document, name: keysOf.Row, handle: out var domain)) {
                return ceiling;
            }
            rowOrdinal = domain.Ordinal;
        }
        return ceiling;
    }

    /// <inheritdoc/>
    /// <remarks>The state-neutral context declares no bodies; a document project whose host holds bodies answers its
    /// own capacity.</remarks>
    public virtual long BodyCapacity => 0L;

    /// <summary>Resolves a declared cell set by name.</summary>
    /// <param name="name">The set's name.</param>
    /// <param name="set">The declared set, its name beside its expression, on success.</param>
    /// <returns><see langword="true"/> when the document declares a set of that name.</returns>
    public bool TryCellSet(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out CellSetRow? set) {
        foreach (var row in Sets) {
            if ((row?.Set is not null) && string.Equals(a: row.Name.Value, b: name, comparisonType: StringComparison.Ordinal)) {
                set = row;

                return true;
            }
        }

        set = null;

        return false;
    }
    /// <summary>Resolves a declared pattern row by name, compiling it on first use.</summary>
    /// <param name="name">The pattern's authored name.</param>
    /// <param name="pattern">The compiled pattern, on success.</param>
    /// <param name="reason">Why it did not compile, otherwise.</param>
    /// <returns><see langword="true"/> when the pattern compiled.</returns>
    public bool TryPattern(string name, out CompiledPattern? pattern, out string reason) {
        if (m_patternsByName.TryGetValue(
            key: name,
            value: out var cached
        )) {
            pattern = cached;
            reason = string.Empty;

            return true;
        }

        foreach (var candidate in Patterns) {
            if (
                (candidate is null) ||
                !string.Equals(
                a: candidate.Name.Value,
                b: name,
                comparisonType: StringComparison.Ordinal
            )
            ) {
                continue;
            }
            if (!CompiledPattern.TryCompile(
                compiled: out var compiled,
                reason: out reason,
                row: candidate
            )) {
                pattern = null;

                return false;
            }

            m_patternsByName[name] = compiled!;
            pattern = compiled;

            return true;
        }

        pattern = null;
        reason = $"'{name}' names no pattern";

        return false;
    }
    /// <summary>Resolves a pinned table by name, compiling its document on first use.</summary>
    /// <param name="name">The table's authored name.</param>
    /// <param name="ordinal">The table's ordinal in the <c>tables</c> rows, or <c>-1</c>.</param>
    /// <param name="table">The compiled table, when it loads and compiles.</param>
    /// <param name="error">Why it did not, otherwise.</param>
    /// <returns><see langword="true"/> when the table compiled.</returns>
    public bool TryTable(string name, out int ordinal, out CompiledTable? table, out string? error) {
        ordinal = -1;
        table = null;
        error = null;

        for (var index = 0; (index < Tables.Count); index++) {
            if (!string.Equals(
                a: Tables[index].Name,
                b: name,
                comparisonType: StringComparison.Ordinal
            )) {
                continue;
            }

            ordinal = index;
            if (
                (m_tables[index] is null) &&
                (m_tableErrors[index] is null)
            ) {
                var source = Tables[index];

                if (source.Document is null) {
                    m_tableErrors[index] = (source.LoadError ?? "the table document did not load");
                } else if (!CompiledTable.TryCompile(
                    document: source.Document,
                    error: out var compileError,
                    name: source.Name,
                    table: out var compiled
                )) {
                    m_tableErrors[index] = compileError;
                } else {
                    m_tables[index] = compiled;
                }
            }

            error = m_tableErrors[index];
            table = m_tables[index];

            return (table is not null);
        }

        return false;
    }
}
/// <summary>One typed lexical instance binding and its evaluator register slot.</summary>
/// <param name="Name">The authored binding name.</param>
/// <param name="Pool">The pool the binding belongs to.</param>
/// <param name="Slot">The distinct evaluator register slot.</param>
public readonly record struct RuleInstanceBinding(string Name, StatePoolDescriptor Pool, int Slot);
