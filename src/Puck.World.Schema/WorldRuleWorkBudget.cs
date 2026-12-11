using CompiledExpressionToken = Puck.State.Rules.CompiledExpressionToken;
using CompiledRule = Puck.State.Rules.CompiledRule;
using RuleEvaluationOrder = Puck.State.Rules.RuleEvaluationOrder;
using RulePinnedCell = Puck.State.Rules.RulePinnedCell;
using RuleWorkBudget = Puck.State.Rules.RuleWorkBudget;
using RuleWorkContributor = Puck.State.Rules.RuleWorkContributor;
namespace Puck.World;

/// <summary>The world's work sheet over <see cref="RuleWorkBudget"/>: rules multiplied by their <c>forEach</c> row's
/// capacity, interactions by the pair count their co-occurrence can visit, plus the flock-affinity and
/// decision-perception passes that run outside the rule sweep.</summary>
/// <param name="RuleRows">The rule count.</param>
/// <param name="InteractionRows">The interaction count.</param>
/// <param name="EvaluationSlots">The evaluations per tick, every multiplier summed.</param>
/// <param name="WorkUnitsPerTick">The work units per tick admission holds against the ceiling, or why no number
/// bounds them: every line at its price (<see cref="RuleWorkContributor"/>), which for a rule a due list judges by
/// change is a tick at rest plus one change, and for every other line every binding every tick.</param>
/// <param name="FlockAffinityWorkUnitsPerTick">The flock-affinity share.</param>
/// <param name="DecisionImagePointsPerTick">The pose-image points a decision perception pass copies.</param>
/// <param name="DecisionGridBuildsPerTick">The grids a decision perception pass builds, one per distinct cell width.</param>
/// <param name="DecisionGridPointsPerTick">The points those grids group.</param>
/// <param name="WorstWorkUnitsPerTick">What a tick costs when every binding of every line is judged and every admitted
/// one fires at once: the sum of the lines' worst cases. Reported beside the price; a tick like it (a boot, every
/// group changing at once) is a spike, never the rule.</param>
public readonly record struct WorldRuleWorkBudget(int RuleRows, int InteractionRows, long EvaluationSlots, RuleWork WorkUnitsPerTick,
    RuleWork FlockAffinityWorkUnitsPerTick = default, int DecisionImagePointsPerTick = 0, int DecisionGridBuildsPerTick = 0, long DecisionGridPointsPerTick = 0,
    RuleWork WorstWorkUnitsPerTick = default) {
    /// <summary>Gets the work one tick of play spends in the passes the host runs beside the rules: the decision
    /// perception's units, and the flock affinities' evaluations and their check units, spread over their sensing
    /// period.</summary>
    public Puck.State.Rules.RuleHostWork HostWorkPerTick { get; init; }
    /// <summary>Gets the work those passes spend when every observer runs at once (a boot, or every producer changing
    /// together), which the worst case reports.</summary>
    public Puck.State.Rules.RuleHostWork HostWorstWorkPerTick { get; init; }

    /// <summary>Gets the sheet's lines in the evaluation order's own order: one per rule of
    /// <see cref="RuleEvaluationOrder.Rules"/>, then one per interaction, so a host prices each compiled rule it runs
    /// from the line at its index.</summary>
    public IReadOnlyList<RuleWorkContributor> RuleLines { get; init; } = [];
    /// <summary>Gets, per cell, the firings per tick that can write it and their places in the pass, which the sheet's
    /// exclusion tree read; a time pricing tallies the same tree over the lines in time
    /// (<see cref="Puck.State.Rules.RuleCostCalibration.Price"/>).</summary>
    public IReadOnlyDictionary<(int RowOrdinal, CellKey Key), Puck.State.Rules.RuleCellWriters> Writers { get; init; } = new Dictionary<(int RowOrdinal, CellKey Key), Puck.State.Rules.RuleCellWriters>();

    private static readonly RulePinnedCell[] EmptyDiscriminators = [];

    /// <summary>Determines whether two work sheets carry identical budgets, contributor lines, and cell-writer sets.</summary>
    /// <param name="other">The other budget.</param>
    /// <returns><see langword="true"/> when every scalar, contributor line, and writer set agrees by value.</returns>
    public bool Equals(WorldRuleWorkBudget other) {
        if (
            (RuleRows != other.RuleRows) ||
            (InteractionRows != other.InteractionRows) ||
            (EvaluationSlots != other.EvaluationSlots) ||
            (WorkUnitsPerTick != other.WorkUnitsPerTick) ||
            (FlockAffinityWorkUnitsPerTick != other.FlockAffinityWorkUnitsPerTick) ||
            (DecisionImagePointsPerTick != other.DecisionImagePointsPerTick) ||
            (DecisionGridBuildsPerTick != other.DecisionGridBuildsPerTick) ||
            (DecisionGridPointsPerTick != other.DecisionGridPointsPerTick) ||
            (WorstWorkUnitsPerTick != other.WorstWorkUnitsPerTick) ||
            (HostWorkPerTick != other.HostWorkPerTick) ||
            (HostWorstWorkPerTick != other.HostWorstWorkPerTick)
        ) {
            return false;
        }

        var leftLines = (RuleLines ?? []);
        var rightLines = (other.RuleLines ?? []);

        if (leftLines.Count != rightLines.Count) {
            return false;
        }

        for (var index = 0; (index < leftLines.Count); index++) {
            if (!ContributorsEqual(left: leftLines[index], right: rightLines[index])) {
                return false;
            }
        }

        var leftWriters = Writers;
        var rightWriters = other.Writers;
        var leftCount = (leftWriters?.Count ?? 0);
        var rightCount = (rightWriters?.Count ?? 0);

        if (leftCount != rightCount) {
            return false;
        }

        if ((leftWriters is not null) && (rightWriters is not null) && (leftCount > 0)) {
            foreach (var (key, leftSet) in leftWriters) {
                if (
                    !rightWriters.TryGetValue(key: key, value: out var rightSet) ||
                    !WritersEqual(left: leftSet, lines: leftLines, right: rightSet)
                ) {
                    return false;
                }
            }
        }

        return true;
    }
    /// <inheritdoc/>
    public override int GetHashCode() {
        var hash = default(HashCode);

        hash.Add(value: RuleRows);
        hash.Add(value: InteractionRows);
        hash.Add(value: EvaluationSlots);
        hash.Add(value: WorkUnitsPerTick);
        hash.Add(value: FlockAffinityWorkUnitsPerTick);
        hash.Add(value: DecisionImagePointsPerTick);
        hash.Add(value: DecisionGridBuildsPerTick);
        hash.Add(value: DecisionGridPointsPerTick);
        hash.Add(value: WorstWorkUnitsPerTick);
        hash.Add(value: HostWorkPerTick);
        hash.Add(value: HostWorstWorkPerTick);

        if (RuleLines is { Count: > 0 } lines) {
            hash.Add(value: lines.Count);
            for (var index = 0; (index < lines.Count); index++) {
                var line = lines[index];

                hash.Add(value: (line with { Discriminators = EmptyDiscriminators }));
                if (line.Discriminators is { Count: > 0 } discriminators) {
                    hash.Add(value: discriminators.Count);
                    for (var pin = 0; (pin < discriminators.Count); pin++) {
                        hash.Add(value: discriminators[pin]);
                    }
                }
            }
        }

        if (Writers is { Count: > 0 } writers) {
            var folded = 0;

            foreach (var (key, set) in writers) {
                folded ^= ((set is null)
                    ? key.GetHashCode()
                    : HashCode.Combine(value1: key, value2: set.Total, value3: set.Between(high: 0L, low: 0L)));
            }

            hash.Add(value: writers.Count);
            hash.Add(value: folded);
        }

        return hash.ToHashCode();
    }

    private static bool ContributorsEqual(RuleWorkContributor left, RuleWorkContributor right) {
        if ((left with { Discriminators = right.Discriminators }) != right) {
            return false;
        }

        var leftPins = (left.Discriminators ?? EmptyDiscriminators);
        var rightPins = (right.Discriminators ?? EmptyDiscriminators);

        if (leftPins.Count != rightPins.Count) {
            return false;
        }

        for (var index = 0; (index < leftPins.Count); index++) {
            if (leftPins[index] != rightPins[index]) {
                return false;
            }
        }

        return true;
    }
    private static bool WritersEqual(Puck.State.Rules.RuleCellWriters? left, Puck.State.Rules.RuleCellWriters? right, IReadOnlyList<RuleWorkContributor> lines) {
        if (ReferenceEquals(objA: left, objB: right)) {
            return true;
        }
        if ((left is null) || (right is null)) {
            return false;
        }
        if ((left.Total != right.Total) || (left.Between(high: 0L, low: 0L) != right.Between(high: 0L, low: 0L))) {
            return false;
        }

        for (var index = 0; (index < lines.Count); index++) {
            var order = lines[index].Order;

            if ((order >= 0L) && (left.Between(high: (order + 1L), low: order) != right.Between(high: (order + 1L), low: order))) {
                return false;
            }
        }

        return true;
    }

    internal static IReadOnlyList<(string Rule, string Cell)> ContradictoryGates(CompiledRule[] rules, StateCatalog catalog) {
        var result = new List<(string, string)>();

        foreach (var rule in rules) {
            foreach (var pinned in RuleWorkBudget.PinnedCells(
                gate: rule.Gate,
                contradictory: out _
            )) {
                if (pinned.IsEmpty) {
                    result.Add(item: (rule.Name, pinned.Name(catalog: catalog)));
                }
            }
        }

        return result;
    }

    /// <summary>Reads the shared contributor lines without compiling or analyzing the programs again.</summary>
    /// <param name="compilation">The exact definition's unchanged compilation.</param>
    /// <returns>The work contributors, costliest first.</returns>
    public static IReadOnlyList<RuleWorkContributor> Contributors(WorldRuleCompilation compilation) {
        ArgumentNullException.ThrowIfNull(argument: compilation);
        return compilation.WorkContributors;
    }

    private static void Sort(List<RuleWorkContributor> contributors) {
        contributors.Sort(comparison: static (left, right) => {
            var byWork = RuleWork.Compare(
                left: right.WorkUnits,
                right: left.WorkUnits
            );

            return ((byWork != 0)
                ? byWork
                : string.CompareOrdinal(
                    strA: left.Name,
                    strB: right.Name
                )
            );
        });

    }

    // The one computation of a tick's work: admission runs it over the rules and groups it validated, and every
    // other reader takes the sheet a compilation of the whole document retained, so no reader prices a rule the
    // document's own groups have not bound.
    internal static (WorldRuleWorkBudget Budget, IReadOnlyList<RuleWorkContributor> Contributors) Analyze(WorldDefinition definition, RuleEvaluationOrder order, CompiledRule[] interactions, WorldFactsCompileContext? context = null) {
        context ??= WorldFactsCompiler.Context(definition: definition);
        // The sheet prices a read by the changes it can see, and a row play cannot change is none.
        context.LearnRuleWrites(rules: order.Rules.Concat(second: interactions));
        var lines = Lines(context: context, definition: definition, interactions: interactions, order: order);
        var budget = Measure(context: context, definition: definition, interactions: interactions, lines: lines, order: order) with { RuleLines = lines.ToArray() };

        Sort(contributors: lines);
        return (budget, lines.AsReadOnly());
    }

    private static WorldRuleWorkBudget Measure(WorldDefinition definition, RuleEvaluationOrder order, CompiledRule[] interactions, WorldFactsCompileContext context, List<RuleWorkContributor> lines) {
        var rules = order.Rules;
        var decisionScales = new HashSet<long>();

        foreach (var rule in rules) {
            if ((rule as CompiledWorldFactsRule)?.Decision is { } decision) {
                foreach (var option in decision.Options) {
                    if (option.Neighbors is { } neighbors) { decisionScales.Add(item: neighbors.CellWidth.Value); }
                }
            }
        }

        var writers = RuleWorkBudget.CountWriters(rules: Multiplied(
            context: context,
            definition: definition,
            interactions: interactions,
            order: order
        ));

        var (slots, work) = RuleWorkBudget.Tally(
            contributors: lines,
            writers: writers
        );
        var (flockRecurring, flockWorst) = FlockAffinityCost(
            context: context,
            definition: definition
        );
        var capacity = definition.Population.Capacity;
        var imagePoints = ((decisionScales.Count == 0)
            ? 0
            : capacity
        );
        var gridPoints = (((long)capacity) * decisionScales.Count);
        // All policies may reconsider together. The pose image is shared and its freeze visits every slot once; each
        // distinct grid keys its points, radix-sorts them and groups the sorted run into cells, linear in the points
        // (FixedSpatialNeighborhood.RebuildWork, the bound the rebuild's own counted work stays within).
        var perceptionCost = RuleWork.Known(units: imagePoints);

        foreach (var width in decisionScales) {
            perceptionCost += Puck.Physics.FixedSpatialNeighborhood.RebuildWork(capacity: capacity, cellWidth: Puck.Maths.FixedQ4816.FromRawBits(value: width), count: capacity);
        }

        var perception = new Puck.State.Rules.RuleHostWork(EvaluationChecks: RuleWork.Zero, Evaluations: RuleWork.Zero, Units: perceptionCost);
        var hostWorst = (perception + flockWorst);
        var worst = hostWorst.TotalUnits;

        foreach (var line in lines) {
            worst += line.WorstUnits;
        }

        return new WorldRuleWorkBudget(
            RuleRows: rules.Length,
            InteractionRows: interactions.Length,
            EvaluationSlots: slots,
            WorstWorkUnitsPerTick: worst,
            WorkUnitsPerTick: (work + hostWorst.TotalUnits),
            FlockAffinityWorkUnitsPerTick: flockWorst.TotalUnits,
            DecisionImagePointsPerTick: imagePoints,
            DecisionGridBuildsPerTick: decisionScales.Count,
            DecisionGridPointsPerTick: gridPoints
        ) {
            HostWorkPerTick = (perception + flockRecurring),
            HostWorstWorkPerTick = hostWorst,
            Writers = writers,
        };
    }
    private static string DescribeRegionMultiplier(WorldDefinition definition, string placementId) {
        var (bound, terms) = RegionCapacityBound(
            definition: definition,
            placementId: placementId
        );

        return $"region '{placementId}' {terms} = {bound}";
    }
    // The flock-affinity pass's work: every observer's neighbor weights at once (Worst: initial samples and explicit
    // producer changes may align every observer), and what one tick of play runs (Recurring). A follower re-perceives
    // once per its profile's period, and WorldPopulation.RefreshFlockPerception spreads the followers' phases evenly
    // through the period (period * index / capacity), so a tick sees at most the share of the population one world
    // step covers. Each body runs one producer at a time, so the dearest producer prices every observer in both. Each
    // weight is a program the rule evaluator runs detached (WorldRuleHost.EvaluateFlockAffinity), so it is an evaluation
    // with its check units, priced at the figures the evaluator measures.
    private static (Puck.State.Rules.RuleHostWork Recurring, Puck.State.Rules.RuleHostWork Worst) FlockAffinityCost(WorldDefinition definition, WorldFactsCompileContext context) {
        var capacity = definition.Population.Capacity;
        var stepTicks = Puck.Maths.FixedTickConversion.PerRate(ratePerSecond: (uint)WorldRuleTimePricing.BudgetRateHz(definition: definition));
        var recurring = Puck.State.Rules.RuleHostWork.Zero;
        var worst = Puck.State.Rules.RuleHostWork.Zero;

        foreach (var kit in definition.Kits) {
            foreach (var producer in kit.Producers.Values) {
                if (producer.Flock is not { } profile) { continue; }

                var compiled = new CompiledWorldFlockAffinities(
                    definition: definition,
                    profile: profile
                );
                var programs = (((compiled.Cohesion is null) ? 0L : 1L) + ((compiled.Alignment is null) ? 0L : 1L));
                var perObserverChecks = (profile.MaxNeighbors * compiled.WorkUnitsPerNeighbor);
                var perObserverEvaluations = (profile.MaxNeighbors * programs);
                var period = FixedWorldFlockProfile.PeriodOf(source: profile);
                var perTick = ((period <= stepTicks)
                    ? capacity
                    : (long)UInt128.Min(x: (ulong)capacity, y: (((((UInt128)(ulong)capacity) * stepTicks) + (period - 1UL)) / period)));

                recurring = Dearest(left: recurring, observers: perTick, evaluations: perObserverEvaluations, checks: perObserverChecks);
                worst = Dearest(left: worst, observers: capacity, evaluations: perObserverEvaluations, checks: perObserverChecks);
            }
        }

        return (recurring, worst);

        static Puck.State.Rules.RuleHostWork Dearest(Puck.State.Rules.RuleHostWork left, long observers, long evaluations, RuleWork checks) => new(
            EvaluationChecks: RuleWork.Max(left: left.EvaluationChecks, right: (observers * checks)),
            Evaluations: RuleWork.Max(left: left.Evaluations, right: (observers * RuleWork.Known(units: evaluations))),
            Units: left.Units
        );
    }
    // FromCreation carries no statically-derivable footprint; the caller falls back to the population capacity for it.
    private static float? FootprintRadius(WorldCollider? collider) => collider switch {
        WorldCollider.Sphere sphere => sphere.Radius,
        WorldCollider.Capsule capsule => capsule.Radius,
        WorldCollider.Box box => Math.Min(
        val1: box.HalfExtents.Value.X,
        val2: box.HalfExtents.Value.Z
    ),
        _ => null,
    };
    // Each line is placed where the host runs it: RuleEvaluationOrder is the one ordering the host's tick
    // (WorldRuleHost.EvaluateWorldRules) and this sheet both read.
    private static List<RuleWorkContributor> Lines(WorldDefinition definition, WorldFactsCompileContext context, RuleEvaluationOrder order, CompiledRule[] interactions) {
        var rules = order.Rules;
        var contributors = new List<RuleWorkContributor>(capacity: (rules.Length + interactions.Length));
        var gate = GateCommitCost(definition: definition);
        var writes = new List<Puck.State.CellAccess>();

        for (var index = 0; (index < rules.Length); index++) {
            var rule = rules[index];

            var place = order.Place(index: index).Line;

            contributors.Add(item: RuleWorkBudget.Contributor(
                commit: (WritesGate(definition: definition, rule: rule, writes: writes) ? gate : 0L),
                rule: rule,
                multiplier: Multiplier(
                    context: context,
                    definition: definition,
                    rule: rule
                ),
                isInteraction: false,
                context: context,
                // The host walks its ungrouped rules through a due list; a group's passes and a decision judge every
                // binding in place (WorldRuleHost.EvaluateWorldRules).
                inPlace: ((place < 0L) || ((rule as CompiledWorldFactsRule)?.Decision is not null)),
                order: place
            ));
        }
        for (var index = 0; (index < interactions.Length); index++) {
            var interaction = interactions[index];

            contributors.Add(item: RuleWorkBudget.Contributor(
                commit: (WritesGate(definition: definition, rule: interaction, writes: writes) ? gate : 0L),
                rule: interaction,
                multiplier: Multiplier(
                    context: context,
                    definition: definition,
                    rule: interaction
                ),
                isInteraction: true,
                context: context,
                order: order.InteractionPlace(index: index)
            ));
        }

        return contributors;
    }
    // A firing that writes a drive-gate cell resyncs, at its commit, the gate of the body the cell is keyed by (one
    // read of each gate row's cell under that key) and then that body's routing owner, one pass over the input
    // families and the kit selection each to validate and to synchronize (WorldServer.CommitStateTransaction).
    private static long GateCommitCost(WorldDefinition definition) {
        var rows = 0L;

        for (var ordinal = 0; (ordinal < definition.State.Count); ordinal++) {
            if (definition.State[ordinal].GatesDrive) { rows++; }
        }
        return ((rows == 0L) ? 0L : (rows + (2L * (WorldInputCatalog.For(definition: definition).Selectors.Length + 1L))));
    }
    private static bool WritesGate(WorldDefinition definition, CompiledRule rule, List<Puck.State.CellAccess> writes) {
        writes.Clear();
        rule.CollectWrites(into: writes);
        foreach (var write in writes) {
            if ((write.RowOrdinal >= 0) && (write.RowOrdinal < definition.State.Count) && definition.State[write.RowOrdinal].GatesDrive) { return true; }
        }
        return false;
    }
    private static List<(CompiledRule Rule, long Multiplier, long Order)> Multiplied(WorldDefinition definition, WorldFactsCompileContext context, RuleEvaluationOrder order, CompiledRule[] interactions) {
        var rules = order.Rules;
        var result = new List<(CompiledRule, long, long)>(capacity: (rules.Length + interactions.Length));

        for (var index = 0; (index < rules.Length); index++) {
            result.Add(item: (rules[index], Multiplier(
                context: context,
                definition: definition,
                rule: rules[index]
            ), order.Place(index: index).Writer));
        }
        for (var index = 0; (index < interactions.Length); index++) {
            result.Add(item: (interactions[index], Multiplier(
                context: context,
                definition: definition,
                rule: interactions[index]
            ), order.InteractionPlace(index: index)));
        }

        return result;
    }
    // A rule carries no forEach at all when it reads only fixed cells — a literal seat's own channel
    // ($channel:<seat>:*) included — so ForEachCount's default of 1 already prices a per-seat rule once, not once
    // per body; nothing here needs to special-case that shape.
    private static long Multiplier(WorldDefinition definition, WorldFactsCompileContext context, CompiledRule rule) {
        if ((rule as CompiledWorldFactsRule)?.Interaction is { } interaction) {
            return WorldInteractionBound.Of(
                context: context,
                interaction: interaction
            ).Evaluations;
        }

        return RuleWorkBudget.ForEachCount(
            context: context,
            rule: rule
        );
    }

    /// <summary>Returns the most carriers a region interaction could ever have inside it, with the terms that
    /// produced it. Membership is by a body's own centre, so the carriers' centres all lie in a disc of radius R and
    /// two carriers of footprint radius r are at least 2r apart; their r-discs are then disjoint and all contained
    /// in a disc of radius R + r, so N·πr² ≤ π(R + r)² and N ≤ ((R + r)/r)². The result is clamped to the population
    /// capacity it replaces. Falls back to the population capacity when the region is absent, or when
    /// <see cref="SmallestKitFootprintRadius"/> cannot answer for it — the packing argument holds only among kits
    /// that mutually exclude each other, and a property (the tag a region interaction's <c>left</c> names) carries
    /// no static link to a kit, so any body of any kit could be the one standing in the region.</summary>
    internal static (long Bound, string Terms) RegionCapacityBound(WorldDefinition definition, string placementId) {
        var capacity = ((long)definition.Population.Capacity);
        var region = WorldDefinitionRows.FindPlacement(
            placements: definition.Placements,
            id: placementId
        )?.Region;

        if (region is null) {
            return (capacity, $"undeclared — population capacity {capacity}");
        }

        if (
            (SmallestKitFootprintRadius(definition: definition) is not { } footprint) ||
            (footprint <= 0f)
        ) {
            return (capacity, $"radius={region.Radius} — no solid-only kit footprint resolvable, population capacity {capacity}");
        }

        // A box's centres lie within its half-diagonal on the ground plane, the radius of the disc that holds it.
        var radius = ((region.HalfExtents is { } half) ? Math.Sqrt(d: ((((double)half.X) * half.X) + (((double)half.Z) * half.Z))) : region.Radius);
        var reach = ((radius + footprint) / footprint);
        var packed = ((long)Math.Floor(d: (reach * reach)));

        return (
            Math.Clamp(
            max: capacity,
            min: 1L,
            value: packed
        ),
            $"radius={radius:0.###}, smallest solid-kit footprint={footprint} -> floor(((R+r)/r)^2)={packed}, clamped to population {capacity}"
        );
    }

    /// <summary>Returns the occupants a rule's <c>forEach: region(...)</c> sweep is priced at, with the terms that
    /// produced it: the region's authored <see cref="WorldPlacementRegion.Capacity"/>, or the most carriers that fit
    /// it (<see cref="RegionCapacityBound"/>), clamped to the population capacity.</summary>
    /// <param name="definition">The world.</param>
    /// <param name="placementId">The region-carrying placement's id.</param>
    /// <returns>The bound and its derivation.</returns>
    public static (long Bound, string Terms) RegionSweepCapacity(WorldDefinition definition, string placementId) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        var population = ((long)definition.Population.Capacity);

        return ((WorldDefinitionRows.FindPlacement(placements: definition.Placements, id: placementId)?.Region?.Capacity is { } authored)
            ? (Math.Clamp(max: Math.Max(val1: 1L, val2: population), min: 1L, value: authored), $"region '{placementId}' capacity={authored}")
            : RegionCapacityBound(definition: definition, placementId: placementId));
    }

    // Two bodies depenetrate only when both kits declare Solid contact (WorldBodyContactMode); an Overlap kit could
    // co-locate any number of its own bodies at one point, so its mere presence in the document defeats a
    // circle-packing bound for every region, not only the ones it could occupy.
    private static float? SmallestKitFootprintRadius(WorldDefinition definition) {
        float? smallest = null;

        foreach (var kit in definition.Kits) {
            if (kit.BodyContact != WorldBodyContactMode.Solid) { return null; }
            if (
                (FootprintRadius(collider: kit.Collider) is not { } radius) ||
                (radius <= 0f)
            ) { continue; }
            if (
                (smallest is null) ||
                (radius < smallest)
            ) { smallest = radius; }
        }

        return smallest;
    }

    /// <summary>Lists every rule whose gate pins a cell to an empty range, with that cell.</summary>
    /// <param name="definition">The world.</param>
    public static IReadOnlyList<(string Rule, string Cell)> ContradictoryGates(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        return ContradictoryGates(
            catalog: definition.StateCatalog,
            rules: WorldFactsCompiler.CompileAll(definition: definition)
        );
    }
    /// <summary>Lists every contributor line, costliest first, then by name: the lines admission reads, over the
    /// document's rules, groups and interactions compiled together.</summary>
    /// <param name="definition">The world.</param>
    public static IReadOnlyList<RuleWorkContributor> Contributors(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        return WorldRuleCompilation.Compile(definition: definition).WorkContributors;
    }
    /// <summary>Returns the keyed rows a compiled rule iterates, reads or writes whose price is the engine's cell
    /// ceiling only because they declare no capacity and no capped token domain: the rows whose capacity an author
    /// would write to bring the rule's price down.</summary>
    /// <param name="context">The context the rule was priced in.</param>
    /// <param name="rule">The compiled rule or interaction.</param>
    /// <returns>The row names, in catalog order.</returns>
    public static IReadOnlyList<string> RowsAtCeiling(Puck.State.Rules.RuleCompileContext context, CompiledRule rule) {
        ArgumentNullException.ThrowIfNull(argument: rule);

        return RowsAtCeiling(context: context, ordinals: Puck.State.Rules.RuleDataflow.Reads(rule: rule).Concat(second: Puck.State.Rules.RuleDataflow.Writes(rule: rule))
            .Select(selector: static access => access.RowOrdinal).Append(element: rule.ForEachOrdinal));
    }
    /// <summary>Returns the rows among <paramref name="ordinals"/> priced at the engine's cell ceiling only because
    /// they are keyed and declare no capacity and no capped token domain.</summary>
    /// <param name="context">The context the rows were priced in.</param>
    /// <param name="ordinals">The catalog ordinals to judge; a negative ordinal is skipped.</param>
    /// <returns>The row names, in catalog order, each once.</returns>
    public static IReadOnlyList<string> RowsAtCeiling(Puck.State.Rules.RuleCompileContext context, IEnumerable<int> ordinals) {
        ArgumentNullException.ThrowIfNull(argument: context);
        ArgumentNullException.ThrowIfNull(argument: ordinals);

        return [.. new SortedSet<int>(collection: ordinals.Where(predicate: static ordinal => (ordinal >= 0)))
            .Select(selector: ordinal => (Ordinal: ordinal, Row: context.FindRowAt(rowOrdinal: ordinal)))
            .Where(predicate: entry => ((entry.Row is { Capacity: null, Shape: (RowShape.Keyed or RowShape.Ordered), Generated: false }) &&
                (context.RowCapacity(rowOrdinal: entry.Ordinal) >= StateCapacity.MaxCellsPerRow)))
            .Select(selector: static entry => entry.Row!.Name.Value)];
    }
    /// <summary>Describes why one contributor's multiplier is what it is — the forEach row's capacity, the
    /// interaction's carrier/pair-count formula, or the region-capacity bound's own terms — for
    /// <c>world.budget.rules --why</c>.</summary>
    /// <param name="definition">The world.</param>
    /// <param name="rule">The compiled rule or interaction.</param>
    public static string DescribeMultiplier(WorldDefinition definition, CompiledRule rule) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: rule);

        if ((rule as CompiledWorldFactsRule)?.Interaction is { } interaction) {
            var bound = WorldInteractionBound.Of(
                context: WorldFactsCompiler.Context(definition: definition),
                interaction: interaction
            );

            if ((interaction.CoOccurrence == WorldInteractionCoOccurrence.Region) && (interaction.LeftPool is not null)) {
                return $"region '{interaction.Right}': {bound.Lefts} logical pool instances, each independently eligible even when they share a body";
            }

            return ((interaction.CoOccurrence == WorldInteractionCoOccurrence.Region)
                ? $"{DescribeRegionMultiplier(
                    definition: definition,
                    placementId: interaction.Right
                )}, of {bound.Lefts} left carriers"
                : $"distance: {bound.Lefts} left carriers x min(neighbours {((interaction.Neighbours > 0)
                    ? interaction.Neighbours.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)
                    : "unbounded")}, {bound.Rights} right carriers, eligible partners) = {bound.Evaluations} evaluations, after {bound.Lefts} x {bound.Rights} distance tests charged as setup"
            );
        }

        var firings = ((rule.MaxFirings > 0)
            ? $", firings priced at maxFirings={rule.MaxFirings}"
            : string.Empty);

        return ((rule.ForEachOrdinal >= 0)
            ? $"forEach '{definition.StateCatalog.Descriptors[rule.ForEachOrdinal].Name}' row capacity={RuleWorkBudget.ForEachCount(
                rule: rule,
                context: WorldFactsCompiler.Context(definition: definition)
            )}{firings}"
            : ((rule.ForEachFamily is { } family)
                ? $"forEach family '{family.Name}' capacity={RuleWorkBudget.ForEachCount(rule: rule, context: WorldFactsCompiler.Context(definition: definition))} over {family.Count} member(s){firings}"
                : (rule.ForEachBodies
                ? $"forEach {RuleFacts.ForEachBodies} body capacity={definition.Population.Capacity}{firings}"
                : ((rule.PoolForEach is { } pool)
                    ? $"pool sweep over '{pool.Name}' capacity={pool.Capacity}{firings}"
                    : ((rule.Iteration is WorldInputIteration events)
                        ? $"forEach inputEvents, the events one step admits={events.StepCapacity} (of {events.HistoryCapacity} retained){firings}"
                        : ((rule.Iteration is WorldRegionIteration occupants)
                            ? $"forEach region occupants, {RegionSweepCapacity(definition: definition, placementId: occupants.PlacementId).Terms}{firings}"
                            : ((rule.Iteration is WorldPlayerIteration players)
                                ? $"forEach {WorldPlayerIteration.Spelling} players={players.Players} (localSeats + networkPlayers){firings}"
                                : ((rule.Iteration is WorldContactIteration contacts)
                                    ? $"forEach contacts({contacts.Surface}), the contacts one tick carries={contacts.Capacity} ({contacts.Participants} participants x {Puck.Commands.SurfaceContact.MaximumPerTick}){firings}"
                                    : ((rule.Iteration is WorldStrikeIteration strikes)
                                        ? $"forEach {WorldStrikeIteration.Channel}(), the meetings one tick takes={strikes.Capacity}{firings}"
                                        : "no forEach — priced once"))))))))
        );
    }
    /// <summary>Returns the work units an expression costs against a document.</summary>
    public static RuleWork ExpressionCost(CompiledExpressionToken[] tokens, WorldDefinition definition) => RuleWorkBudget.ExpressionCost(
        tokens: tokens,
        context: WorldFactsCompiler.Context(definition: definition)
    );
    /// <summary>Measures a document's worst-case per-tick rule work: the sheet admission holds against the ceiling,
    /// over the document's rules, groups and interactions compiled together.</summary>
    /// <param name="definition">The world.</param>
    public static WorldRuleWorkBudget Measure(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        return WorldRuleCompilation.Compile(definition: definition).WorkBudget;
    }
    /// <summary>Reads the shared work sheet without compiling the programs or analyzing them again.</summary>
    /// <param name="compilation">The exact definition's unchanged compilation.</param>
    /// <returns>The worst-case per-tick rule work.</returns>
    public static WorldRuleWorkBudget Measure(WorldRuleCompilation compilation) {
        ArgumentNullException.ThrowIfNull(argument: compilation);
        return compilation.WorkBudget;
    }
}
