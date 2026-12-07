using System.Numerics;
using Puck.Abstractions.Documents;
using Puck.Abstractions.Collections;
using System.Text.Json.Serialization;
using Puck.Assets.Documents;
using Puck.Maths;
using Puck.Physics.Fields;
using Puck.World.Authoring;

namespace Puck.World;

/// <summary>
/// The runtime lattice composite compiled from the state section (see <c>Compile</c>) — a lattice of named fixed-point scalar fields over a region of the world
/// (heat, moisture, fuel, …), the per-cell reactions that evolve them, and the paint that seeds them. A field with a
/// <see cref="WorldFieldRow.HeightScale"/> is geometry: its value raises a solid surface above the lattice origin that
/// bodies stand on and the renderer shows, so a glacier or a forest is field content rather than authored solids.
/// Boot-authored; the live cell values are simulation state beside the population (checkpointed, snapshot-delivered),
/// never document rows.
/// </summary>
/// <param name="Lattice">The lattice's extent, resolution, and step cadence.</param>
/// <param name="Fields">The declared fields, in order; a reaction, paint, or render row names them.</param>
/// <param name="Reactions">The per-step reactions, applied in document order each lattice step.</param>
/// <param name="Paint">The initial fills, applied in order over the fields' <see cref="WorldFieldRow.Initial"/>.</param>
/// <param name="Name">The stable physical region identity, taken from its topology name.</param>
/// <param name="TravelResistance">The nonnegative scalar resistance sampled by bodies inside this region.</param>
public sealed record WorldFieldsSection(
    WorldFieldLatticeDefinition Lattice,
    IReadOnlyList<WorldFieldRow> Fields,
    string Name,
    IReadOnlyList<WorldReaction>? Reactions = null,
    IReadOnlyList<WorldLatticeFill>? Paint = null,
    WorldLatticeScalar? TravelResistance = null
) {
    /// <summary>Determines whether two compiled composites lower to the same reaction program. Paint and display
    /// metadata remain inputs to the companion composite, not to reaction scheduling.</summary>
    internal bool HasSameProgram(WorldFieldsSection other) => (
        (Lattice.Width == other.Lattice.Width) &&
        (Lattice.Depth == other.Lattice.Depth) &&
        (Lattice.Layers == other.Lattice.Layers) &&
        ProgramFieldsEqual(
        left: Fields,
        right: other.Fields
    ) &&
        ReactionsEqual(
        left: Reactions,
        right: other.Reactions
    )
    );

    /// <summary>Determines without allocation whether an authored state section still compiles to a cached
    /// composite.</summary>
    private bool MatchesTopology(WorldFieldTopology topology, WorldStateSection? state) {
        var composite = this;

        if (
            (composite.Name != topology.Name) ||
            (composite.TravelResistance != topology.TravelResistance) ||
            (composite.Lattice.Origin != topology.Origin) ||
            (composite.Lattice.CellSize != topology.CellSize) ||
            (composite.Lattice.Width != topology.Width) ||
            (composite.Lattice.Depth != topology.Depth) ||
            (composite.Lattice.Layers != topology.Layers) ||
            (composite.Lattice.StepEveryTicks != topology.StepEveryTicks) ||
            !ReactionsEqual(
            left: composite.Reactions,
            right: topology.Reactions
        )
        ) {
            return false;
        }

        var fieldIndex = 0;
        var paintIndex = 0;
        var paint = (composite.Paint ?? []);
        var worldRows = (state?.World ?? []);

        for (var rowIndex = 0; (rowIndex < worldRows.Count); rowIndex++) {
            if (worldRows[rowIndex] is not { } row) {
                return false;
            }

            if (row.Field is not { } trait) {
                continue;
            }
            if ((row.EffectiveDomain is not StateDomain.CellsOf domain) || (domain.Topology != topology.Name)) {
                continue;
            }

            if (((uint)fieldIndex) >= ((uint)composite.Fields.Count)) {
                return false;
            }

            var field = composite.Fields[fieldIndex++];

            if (
                !string.Equals(
                a: field.Name,
                b: row.Name,
                comparisonType: StringComparison.Ordinal
            ) ||
                (field.Initial != trait.Initial) ||
                (field.Min != trait.Min) ||
                (field.Max != trait.Max) ||
                (field.HeightScale != trait.HeightScale) ||
                (field.SimulationOnly != trait.SimulationOnly) ||
                (field.Material != trait.Material) ||
                !string.Equals(
                a: field.Color,
                b: trait.Color,
                comparisonType: StringComparison.Ordinal
            ) ||
                (field.Medium != (trait.Medium is not null))
            ) {
                return false;
            }

            var fills = (trait.Paint ?? []);

            for (var fillIndex = 0; (fillIndex < fills.Count); fillIndex++) {
                var fill = fills[fillIndex];

                if (
                    (((uint)paintIndex) >= ((uint)paint.Count)) ||
                    (fill is null) ||
                    !string.Equals(
                    a: paint[paintIndex].Field,
                    b: row.Name,
                    comparisonType: StringComparison.Ordinal
                ) ||
                    !FillEqual(
                    authored: fill,
                    compiled: paint[paintIndex]
                )
                ) {
                    return false;
                }

                paintIndex++;
            }
        }

        return (
            (fieldIndex == composite.Fields.Count) &&
            (paintIndex == paint.Count)
        );
    }

    /// <summary>Checks every physical region against its authored topology and field rows without allocation.</summary>
    internal static bool MatchesState(IReadOnlyList<WorldFieldsSection> composite, WorldStateSection? state) {
        var index = 0;
        var topologies = state?.Lattices;

        for (var topologyIndex = 0; (topologyIndex < (topologies?.Count ?? 0)); topologyIndex++) {
            var topology = topologies![topologyIndex];

            if (topology is not WorldFieldTopology physical) {
                continue;
            }
            if ((index >= composite.Count) || !composite[index++].MatchesTopology(state: state, topology: physical)) {
                return false;
            }
        }
        return (index == composite.Count);
    }

    private static bool FillEqual(WorldLatticeFill authored, WorldLatticeFill compiled) => (authored, compiled) switch {
        (WorldLatticeFill.Cover a, WorldLatticeFill.Cover b) => (a.Top == b.Top),
        (WorldLatticeFill.Rect a, WorldLatticeFill.Rect b) => (
            (a.Value == b.Value) &&
            (a.MinX == b.MinX) &&
            (a.MinZ == b.MinZ) &&
            (a.MaxX == b.MaxX) &&
            (a.MaxZ == b.MaxZ)
        ),
        (WorldLatticeFill.Noise a, WorldLatticeFill.Noise b) => (
            (a.Value == b.Value) &&
            (a.Frequency == b.Frequency) &&
            (a.Threshold == b.Threshold) &&
            (a.Octaves == b.Octaves) &&
            (a.Seed == b.Seed)
        ),
        (WorldLatticeFill.Scatter a, WorldLatticeFill.Scatter b) => (
            (a.Value == b.Value) &&
            (a.Spacing == b.Spacing) &&
            (a.Radius == b.Radius) &&
            (a.Seed == b.Seed)
        ),
        (WorldLatticeFill.Stroke a, WorldLatticeFill.Stroke b) => (
            (a.Value == b.Value) &&
            (a.Width == b.Width) &&
            (a.Falloff == b.Falloff) &&
            a.Points.SequenceEqual(second: b.Points) &&
            ((a.Values is null) ? (b.Values is null) : ((b.Values is not null) && a.Values.SequenceEqual(second: b.Values)))
        ),
        _ => false,
    };
    private static bool ProgramFieldsEqual(IReadOnlyList<WorldFieldRow> left, IReadOnlyList<WorldFieldRow> right) {
        if (left.Count != right.Count) {
            return false;
        }

        for (var index = 0; (index < left.Count); index++) {
            var a = left[index];
            var b = right[index];

            if (
                !string.Equals(
                a: a.Name,
                b: b.Name,
                comparisonType: StringComparison.Ordinal
            ) ||
                (a.Initial != b.Initial) ||
                (a.Min != b.Min) ||
                (a.Max != b.Max) ||
                (a.HeightScale != b.HeightScale) ||
                (a.SimulationOnly != b.SimulationOnly) ||
                (a.Medium != b.Medium)
            ) {
                return false;
            }
        }

        return true;
    }
    private static bool ReactionEqual(WorldReaction left, WorldReaction right) => (left, right) switch {
        (WorldReaction.Diffuse a, WorldReaction.Diffuse b) => (a == b),
        (WorldReaction.Decay a, WorldReaction.Decay b) => (a == b),
        (WorldReaction.Emit a, WorldReaction.Emit b) => (a == b),
        (WorldReaction.Expose a, WorldReaction.Expose b) => (a == b),
        (WorldReaction.Transform a, WorldReaction.Transform b) => (
            (a.When ?? []).SequenceEqual(second: (b.When ?? [])) &&
            (a.Then ?? []).SequenceEqual(second: (b.Then ?? []))
        ),
        (WorldReaction.Flow a, WorldReaction.Flow b) => (
            string.Equals(
        a: a.Field,
        b: b.Field,
        comparisonType: StringComparison.Ordinal
    ) &&
            (a.Rate == b.Rate) &&
            (a.Over ?? []).SequenceEqual(second: (b.Over ?? [])) &&
            (a.Flux ?? []).SequenceEqual(second: (b.Flux ?? [])) &&
            string.Equals(
        a: a.SpillRow,
        b: b.SpillRow,
        comparisonType: StringComparison.Ordinal
    )
        ),
        _ => false,
    };
    private static bool ReactionsEqual(IReadOnlyList<WorldReaction>? left, IReadOnlyList<WorldReaction>? right) {
        var leftRows = (left ?? []);
        var rightRows = (right ?? []);

        if (leftRows.Count != rightRows.Count) {
            return false;
        }

        for (var index = 0; (index < leftRows.Count); index++) {
            if (!ReactionEqual(
                left: leftRows[index],
                right: rightRows[index]
            )) {
                return false;
            }
        }

        return true;
    }

    /// <summary>Compiles each named physical topology and its lattice-shaped rows into a runtime region.
    /// Region and row order follow their state-section declarations --
    /// the order every wire index, checkpoint entry, and render channel keys off. Reaction collections are
    /// snapshotted so mutating a caller-owned list cannot rewrite an already compiled composite.</summary>
    /// <param name="state">The state section.</param>
    /// <returns>The physical regions, or an empty list when none are declared.</returns>
    public static IReadOnlyList<WorldFieldsSection> Compile(WorldStateSection? state) =>
        (state?.Lattices ?? []).OfType<WorldFieldTopology>().Select(selector: topology => CompileRegion(state: state, topology: topology)).ToArray();

    private static WorldFieldsSection CompileRegion(WorldStateSection? state, WorldFieldTopology topology) {

        var rows = new List<WorldFieldRow>();
        var paint = new List<WorldLatticeFill>();

        foreach (var row in (state?.World ?? [])) {
            if (row.Field is not { } trait) {
                continue;
            }
            if ((row.EffectiveDomain is not StateDomain.CellsOf domain) || (domain.Topology != topology.Name)) {
                continue;
            }

            rows.Add(item: new WorldFieldRow(
                Material: trait.Material,
                Color: trait.Color,
                HeightScale: trait.HeightScale,
                Initial: trait.Initial,
                Max: trait.Max,
                Medium: (trait.Medium is not null),
                Min: trait.Min,
                Name: row.Name.Value,
                SimulationOnly: trait.SimulationOnly
            ));

            foreach (var fill in (trait.Paint ?? [])) {
                paint.Add(item: fill with { Field = row.Name.Value });
            }
        }

        return new WorldFieldsSection(
            Name: topology.Name,
            TravelResistance: topology.TravelResistance,
            Fields: rows,
            Lattice: new WorldFieldLatticeDefinition(
                CellSize: topology.CellSize,
                Depth: topology.Depth,
                Layers: topology.Layers,
                Origin: topology.Origin,
                StepEveryTicks: topology.StepEveryTicks,
                Width: topology.Width
            ),
            Paint: paint,
            Reactions: (topology.Reactions ?? []).Select(selector: static reaction => reaction switch {
                WorldReaction.Transform transform => transform with {
                    When = [.. (transform.When ?? [])],
                    Then = [.. (transform.Then ?? [])],
                },
                WorldReaction.Flow flow => flow with {
                    Over = [.. (flow.Over ?? [])],
                    Flux = flow.Flux?.ToArray(),
                },
                _ => reaction,
            }).ToArray()
        );
    }

    /// <summary>Decompiles physical regions back into the state-section spelling — the inverse of <see cref="Compile"/>,
    /// for the projection reconstruction that must hand a client-side definition the SAME lattice through the state
    /// section the compile reads.</summary>
    /// <param name="composite">The ordered physical regions.</param>
    /// <returns>A state section carrying each topology and its lattice-shaped rows.</returns>
    public static WorldStateSection ToStateSection(IReadOnlyList<WorldFieldsSection> composite) {
        var rows = new List<WorldStateRow>();
        var topologies = new List<LatticeTopology>();

        foreach (var region in composite) {

            foreach (var row in region.Fields) {
                var paint = (region.Paint ?? []).Where(predicate: fill => (fill.Field == row.Name)).ToArray();

                rows.Add(item: new WorldStateRow(
                    Kind: CellKind.Fixed,
                    Domain: new StateDomain.CellsOf(Topology: region.Name),
                    Field: new WorldStateFieldTrait(
                        Material: row.Material,
                        Color: row.Color,
                        HeightScale: row.HeightScale,
                        Initial: row.Initial,
                        Max: row.Max,
                        Medium: (row.Medium
                    ? new WorldLatticeMedium()
                    : null),
                        Min: row.Min,
                        Paint: ((paint.Length == 0) ? null : paint),
                        SimulationOnly: row.SimulationOnly
                    ),
                    Name: CellName.Parse(candidate: row.Name)
                ));
            }

            topologies.Add(item: new WorldFieldTopology(
                CellSize: region.Lattice.CellSize,
                Depth: region.Lattice.Depth,
                Layers: region.Lattice.Layers,
                Name: region.Name,
                Origin: region.Lattice.Origin,
                Reactions: region.Reactions,
                StepEveryTicks: region.Lattice.StepEveryTicks,
                Width: region.Lattice.Width,
                TravelResistance: region.TravelResistance
            ));
        }
        return new WorldStateSection(Lattices: topologies, World: rows);
    }
    /// <summary>Returns whether a reader holding the field cells of <paramref name="held"/> keeps every one of them when
    /// <paramref name="next"/> replaces it: each field of <paramref name="next"/> is a field of <paramref name="held"/>
    /// in the same region over the same lattice. A reader's state view keeps a field's delivered cells by the same rule
    /// (<c>WorldDocumentStateView</c>'s reshape, keyed by region and field name with an equal lattice).</summary>
    /// <param name="held">The regions the reader holds.</param>
    /// <param name="next">The regions replacing them.</param>
    /// <returns><see langword="true"/> when no field of <paramref name="next"/> starts from zero.</returns>
    public static bool KeepsCells(IReadOnlyList<WorldFieldsSection> held, IReadOnlyList<WorldFieldsSection> next) {
        ArgumentNullException.ThrowIfNull(argument: held);
        ArgumentNullException.ThrowIfNull(argument: next);
        if (ReferenceEquals(objA: held, objB: next)) { return true; }
        foreach (var region in next) {
            var match = held.FirstOrDefault(predicate: candidate => string.Equals(a: candidate.Name, b: region.Name, comparisonType: StringComparison.Ordinal));

            if ((match is null) || (match.Lattice != region.Lattice)) { return false; }
            foreach (var field in region.Fields) {
                if (!match.Fields.Any(predicate: candidate => string.Equals(a: candidate.Name, b: field.Name, comparisonType: StringComparison.Ordinal))) { return false; }
            }
        }
        return true;
    }
    /// <summary>Flattens this region composite and its compiled reaction program into the kernel's immutable <see cref="FieldLatticeInput"/>.</summary>
    /// <param name="program">The compiled reaction program paired with this region.</param>
    /// <returns>The kernel input.</returns>
    public FieldLatticeInput CompileLatticeInput(WorldFieldProgram program) {
        ArgumentNullException.ThrowIfNull(argument: program);

        var fields = new FieldDescriptorInput[program.Fields.Count];

        for (var index = 0; (index < fields.Length); index++) {
            var descriptor = program.Fields[index];

            fields[index] = new FieldDescriptorInput(
                Name: descriptor.Name,
                Initial: descriptor.Initial,
                Minimum: descriptor.Minimum,
                Maximum: descriptor.Maximum,
                HeightScale: descriptor.HeightScale,
                IsMedium: descriptor.IsMedium,
                Color: Fields[index].Color,
                SimulationOnly: Fields[index].SimulationOnly
            );
        }

        var fieldsByName = new Dictionary<string, int>(comparer: StringComparer.Ordinal);

        for (var index = 0; (index < fields.Length); index++) {
            fieldsByName[fields[index].Name] = index;
        }

        static FieldScalarInput Scalar(WorldFieldScalarInput input) => new(
            Literal: input.Literal,
            State: input.State
        );

        var reactions = new FieldReactionInput[program.Nodes.Count];

        for (var index = 0; (index < reactions.Length); index++) {
            reactions[index] = program.Nodes[index] switch {
                WorldFieldNode.Diffuse diffuse => new FieldReactionInput.Diffuse(
                    Field: diffuse.Field.Ordinal,
                    Rate: Scalar(input: diffuse.Rate)
                ),
                WorldFieldNode.Decay decay => new FieldReactionInput.Decay(
                    Field: decay.Field.Ordinal,
                    Rate: Scalar(input: decay.Rate)
                ),
                WorldFieldNode.Transform transform => new FieldReactionInput.Transform(
                    When: [.. transform.When.Select(selector: condition => new FieldConditionInput(
                        condition.Field.Ordinal,
                        condition.Comparison,
                        Scalar(input: condition.Value)
                    ))],
                    Then: [.. transform.Then.Select(selector: write => new FieldWriteInput(
                        TakeFrom: write.TakeFrom?.Ordinal,
                        Retain: ((write.Retain is { } retain) ? Scalar(input: retain) : null),
                        Field: write.Field.Ordinal,
                        Op: MapWriteOp(op: write.Op),
                        Value: Scalar(input: write.Value)
                    ))]
                ),
                WorldFieldNode.Emit emit => new FieldReactionInput.Emit(
                    emit.Tag,
                    emit.Field.Ordinal,
                    Scalar(input: emit.Amount)
                ),
                WorldFieldNode.Expose expose => new FieldReactionInput.Expose(
                    expose.Field.Ordinal,
                    expose.Comparison,
                    Scalar(input: expose.Value),
                    expose.Row
                ),
                WorldFieldNode.Flow flow => new FieldReactionInput.Flow(
                    flow.Field.Ordinal,
                    Scalar(input: flow.Rate),
                    [.. flow.Over.Select(selector: static over => over.Ordinal)],
                    flow.SpillRow,
                    (flow.Flux is { } flux ? (flux.X.Ordinal, flux.Z.Ordinal) : null)
                ),
                _ => throw new InvalidOperationException(message: "fields.reactions carries an unknown reaction kind."),
            };
        }

        var paint = new List<FieldFillInput>();

        foreach (var fill in (Paint ?? [])) {
            if (!fieldsByName.TryGetValue(key: fill.Field, value: out var field)) {
                throw new InvalidOperationException(message: $"fields: '{fill.Field}' is not a declared field.");
            }

            paint.Add(item: fill switch {
                WorldLatticeFill.Cover cover => new FieldFillInput.Cover(Field: field, Top: FixedQ4816.FromDouble(value: cover.Top)),
                WorldLatticeFill.Rect rect => new FieldFillInput.Rect(
                    field,
                    FixedQ4816.FromDouble(value: rect.Value),
                    FixedQ4816.FromDouble(value: rect.MinX),
                    FixedQ4816.FromDouble(value: rect.MinZ),
                    FixedQ4816.FromDouble(value: rect.MaxX),
                    FixedQ4816.FromDouble(value: rect.MaxZ)
                ),
                WorldLatticeFill.Noise noise => new FieldFillInput.Noise(
                    field,
                    FixedQ4816.FromDouble(value: noise.Value),
                    noise.Frequency,
                    FixedQ4816.FromDouble(value: noise.Threshold),
                    noise.Octaves,
                    noise.Seed
                ),
                WorldLatticeFill.Scatter scatter => new FieldFillInput.Scatter(
                    field,
                    FixedQ4816.FromDouble(value: scatter.Value),
                    scatter.Spacing,
                    scatter.Radius,
                    scatter.Seed
                ),
                WorldLatticeFill.Stroke stroke => new FieldFillInput.Stroke(
                    field,
                    FixedQ4816.FromDouble(value: stroke.Value.GetValueOrDefault()),
                    [.. stroke.Points.Select(selector: static point => new FixedVector2(X: FixedQ4816.FromDouble(value: point.X), Y: FixedQ4816.FromDouble(value: point.Z)))],
                    FixedQ4816.FromDouble(value: (stroke.Width / 2f)),
                    FixedQ4816.FromDouble(value: stroke.Falloff),
                    stroke.Values?.Select(selector: static value => FixedQ4816.FromDouble(value: value)).ToArray()
                ),
                WorldLatticeFill.Draw => new FieldFillInput.DrawMarker(Field: field),
                _ => throw new InvalidOperationException(message: "fields.paint carries an unknown fill kind."),
            });
        }

        return new FieldLatticeInput(
            Lattice: new FieldLatticeTopology(
                Origin: FixedVector3.FromVector3(value: Lattice.Origin),
                CellSize: FixedQ4816.FromDouble(value: Lattice.CellSize),
                Width: Lattice.Width,
                Depth: Lattice.Depth,
                Layers: Lattice.Layers,
                StepEveryTicks: Lattice.StepEveryTicks
            ),
            Fields: fields,
            Reactions: reactions,
            Paint: paint
        );
    }

    private static FieldWriteOp MapWriteOp(WorldFieldWriteOp op) => op switch {
        WorldFieldWriteOp.Set => FieldWriteOp.Set,
        WorldFieldWriteOp.Add => FieldWriteOp.Add,
        _ => throw new ArgumentOutOfRangeException(paramName: nameof(op), actualValue: op, message: null),
    };
}
/// <summary>The physical <c>state.lattices</c> topology: a scalar field over the lattice's footprint, evolved by
/// reactions each <paramref name="StepEveryTicks"/> — the document's own case of <see cref="LatticeTopology"/>,
/// registered under the <c>field</c> discriminator beside the engine's discrete cases.</summary>
/// <param name="Name">The topology's name.</param>
/// <param name="Origin">The minimum corner, world units.</param>
/// <param name="CellSize">The cubic cell edge, world units.</param>
/// <param name="Width">Cells along +X.</param>
/// <param name="Depth">Cells along +Z.</param>
/// <param name="Layers">Cells along +Y -- 1 is a ground lattice.</param>
/// <param name="StepEveryTicks">Simulation ticks between reaction steps.</param>
/// <param name="Reactions">The per-step reactions, applied in document order.</param>
/// <param name="TravelResistance">A nonnegative scalar body motion reads within the bounded region. Zero leaves motion unchanged.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldFieldTopology(
    string Name,
    DocumentVector3 Origin,
    float CellSize,
    int Width,
    int Depth,
    int Layers = 1,
    int StepEveryTicks = 8,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldReaction>? Reactions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldLatticeScalar? TravelResistance = null
) : LatticeTopology(
    Name,
    Origin,
    CellSize
) {
    /// <inheritdoc/>
    [JsonIgnore]
    public override TopologyKind Kind => TopologyKind.Field;

    /// <inheritdoc/>
    public override (int Width, int Depth, int Layers, TopologyWrap Wrap, int Radius) Footprint() => (Width, Depth, Layers, TopologyWrap.None, 0);
}
/// <summary>A state row's <c>field</c> trait — carried only by a row whose <see cref="StateRowShape.Domain"/> is
/// <see cref="StateDomain.CellsOf"/> over a <c>Field</c>-kind topology: the row holds one
/// <see cref="CellKind.Fixed"/> scalar per cell of that topology instead of sparse board cells. Values are authored
/// DECIMAL (like every lattice quantity), not raw Q48.16 bits; a field row refuses slot/keyed members (<c>cells</c>,
/// <c>capacity</c>, <c>advance</c>, <c>dynamics</c>, <c>draw</c> -- per-cell draws are the spatial-draw seam, refused
/// until it lands).</summary>
/// <param name="Initial">The value every cell starts at before paint.</param>
/// <param name="Min">The least value a cell holds.</param>
/// <param name="Max">The greatest value a cell holds.</param>
/// <param name="HeightScale">World units of solid surface per unit of value above the lattice origin -- 0 for a row
/// that is not geometry.</param>
/// <param name="Color">The color the row's surface shades with — a <c>#RRGGBB</c> literal or a
/// <c>state.&lt;row&gt;[.&lt;key&gt;]</c> Text-cell binding (<see cref="WorldColor"/>'s shared grammar, resolved live
/// at emit); defaults to white when no material is supplied.</param>
/// <param name="Material">Optional surface material using the creation palette vocabulary.</param>
/// <param name="SimulationOnly">Keep this row in lattice reactions and omit its surface and body coupling.</param>
/// <param name="Paint">The initial fills, applied in order over <paramref name="Initial"/>.</param>
/// <param name="Medium">Marks this field a fluid MEDIUM, or <see langword="null"/> for an ordinary field. A medium
/// field's value times <paramref name="HeightScale"/> over the lattice origin is a free surface every active body
/// samples each tick at its coupled cell — the same body-coupling ceiling <see cref="WorldReaction.Emit"/>/
/// <see cref="WorldReaction.Expose"/> resolve against — refused unless <paramref name="HeightScale"/> is greater
/// than zero (a surface-less medium is meaningless).</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldStateFieldTrait(
    float Initial = 0f,
    float Min = 0f,
    float Max = 1f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float HeightScale = 0f,
    [property: DocumentText("a color literal")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Color = null,
    IReadOnlyList<WorldLatticeFill>? Paint = null,
    WorldLatticeMedium? Medium = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PaletteEntryDocument? Material = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool SimulationOnly = false
) {
    /// <summary>The initial fills, applied in order over <see cref="Initial"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldLatticeFill>? Paint { get => field; init => field = OwnedLists.Freeze(items: value); } = OwnedLists.Freeze(items: Paint);
    /// <summary>Marks this field a fluid MEDIUM, or <see langword="null"/> for an ordinary field. A medium field's
    /// value times <see cref="HeightScale"/> over the lattice origin is a free surface every active body samples
    /// each tick at its coupled cell — the same body-coupling ceiling <see cref="WorldReaction.Emit"/>/
    /// <see cref="WorldReaction.Expose"/> resolve against — refused unless <see cref="HeightScale"/> is greater than
    /// zero (a surface-less medium is meaningless).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldLatticeMedium? Medium { get; init; } = Medium;
}
/// <summary>Marks a lattice-shaped field as a fluid medium (see <see cref="WorldStateFieldTrait.Medium"/>). No
/// required members today — the growth seam a future medium trait (density, drag) widens without moving what
/// already exists, the same trailing-member shape as every other optional-facet record in this document.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldLatticeMedium;
/// <summary>A lattice's footprint: cubic cells from <paramref name="Origin"/> along +X (<paramref name="Width"/>),
/// +Y (<paramref name="Layers"/>), and +Z (<paramref name="Depth"/>). <paramref name="Layers"/> = 1 is a ground
/// lattice; more layers is a voxel volume and costs proportionally.</summary>
/// <param name="Origin">The minimum corner, world units.</param>
/// <param name="CellSize">The cubic cell edge, world units.</param>
/// <param name="Width">Cells along +X.</param>
/// <param name="Depth">Cells along +Z.</param>
/// <param name="Layers">Cells along +Y.</param>
/// <param name="StepEveryTicks">Simulation ticks between reaction steps.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldFieldLatticeDefinition(
    DocumentVector3 Origin,
    float CellSize,
    int Width,
    int Depth,
    int Layers = 1,
    int StepEveryTicks = 8
);
/// <summary>One field: a scalar per cell clamped to [<paramref name="Min"/>, <paramref name="Max"/>].</summary>
/// <param name="Name">The field's name — unique within the section, dot-free.</param>
/// <param name="Initial">The value every cell starts at before paint.</param>
/// <param name="Min">The least value a cell holds.</param>
/// <param name="Max">The greatest value a cell holds.</param>
/// <param name="HeightScale">World units of solid surface per unit of value above the lattice origin — 0 for a
/// field that is not geometry.</param>
/// <param name="Color">The color the field's surface shades with — a <c>#RRGGBB</c> literal or a
/// <c>state.&lt;row&gt;[.&lt;key&gt;]</c> Text-cell binding; required when <paramref name="HeightScale"/>
/// is nonzero, or omitted for a neutral white surface.</param>
/// <param name="Material">Optional surface material using the creation palette vocabulary.</param>
/// <param name="Medium">Whether this field is a fluid medium (see <see cref="WorldStateFieldTrait.Medium"/>).</param>
/// <param name="SimulationOnly">Keep this row in lattice reactions and omit its surface and body coupling.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldFieldRow(
    [property: DocumentName(WorldNameKind.Field, WorldNameRole.Declares)] string Name,
    float Initial = 0f,
    float Min = 0f,
    float Max = 1f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float HeightScale = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Color = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Medium = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PaletteEntryDocument? Material = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool SimulationOnly = false
) {
    /// <summary>Gets whether presentation should publish and draw a height field for this row.</summary>
    [JsonIgnore]
    public bool DrawsSurface => ((HeightScale > 0f) && !SimulationOnly);
}
/// <summary>One initial fill of a lattice row, applied in order over the row's <c>initial</c>. Every kind decides
/// per CELL with integer hashes and Q48.16 arithmetic only, so a fill is bit-identical on every machine and backend
/// -- lattice values are simulation state. The <c>Field</c> member is compile-stamped from the carrying row (see
/// <see cref="WorldFieldsSection.Compile"/>) and omitted in the document.</summary>
[JsonDerivedType(typeof(WorldLatticeFill.Rect), typeDiscriminator: "rect")]
[JsonDerivedType(typeof(WorldLatticeFill.Noise), typeDiscriminator: "noise")]
[JsonDerivedType(typeof(WorldLatticeFill.Scatter), typeDiscriminator: "scatter")]
[JsonDerivedType(typeof(WorldLatticeFill.Stroke), typeDiscriminator: "stroke")]
[JsonDerivedType(typeof(WorldLatticeFill.Draw), typeDiscriminator: "draw")]
[JsonDerivedType(typeof(WorldLatticeFill.Cover), typeDiscriminator: "cover")]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
public abstract record WorldLatticeFill {
    /// <summary>Gets the filled row's name -- compile-stamped, never authored inside a trait.</summary>
    [DocumentText("compile-stamped from the carrying row, never authored")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public string Field { get; init; } = string.Empty;

    /// <summary>Searches upward from each column of the lattice origin plane in the authority's solid field.</summary>
    /// <param name="Top">The world Y limit of the search, in metres.</param>
    public sealed record Cover(float Top) : WorldLatticeFill;

    /// <summary>Every cell whose XZ centre lies in the rectangle takes <paramref name="Value"/>.</summary>
    /// <param name="Value">The value written.</param>
    /// <param name="MinX">The rectangle's least X, world units.</param>
    /// <param name="MinZ">The rectangle's least Z, world units.</param>
    /// <param name="MaxX">The rectangle's greatest X, world units.</param>
    /// <param name="MaxZ">The rectangle's greatest Z, world units.</param>
    public sealed record Rect(float Value, float MinX, float MinZ, float MaxX, float MaxZ) : WorldLatticeFill;
    /// <summary>Patchy fill: fixed-point hash-lattice fBm over the CELL INDEX decides each cell. Where the octave
    /// sum <c>n</c> (in [0, 1]) reaches <paramref name="Threshold"/>, the cell takes
    /// <c>Value · (n − Threshold) / (1 − Threshold)</c> -- a smooth patch interior rising to the full value. The
    /// hash folds the fill's <paramref name="Seed"/> with the world seed (the generation section's reroll lever),
    /// and every blend runs in Q48.16, so two boots of one document at one seed are bit-identical.</summary>
    /// <param name="Value">The peak value written inside a patch.</param>
    /// <param name="Frequency">Lattice cells per noise cell reciprocal -- noise-cell edge in CELLS (e.g. 8 = one
    /// noise cell spans 8 lattice cells). At least 1.</param>
    /// <param name="Threshold">The patch admission level in [0, 1); higher = sparser patches.</param>
    /// <param name="Octaves">Octave count, 1..4.</param>
    /// <param name="Seed">The hash seed, folded with the world seed.</param>
    public sealed record Noise(float Value, int Frequency, float Threshold, int Octaves, uint Seed = 0u) : WorldLatticeFill;
    /// <summary>Scattered discs: one jittered point per <paramref name="Spacing"/>-cell block (integer-hash offset),
    /// and every cell within <paramref name="Radius"/> cells of a point takes <paramref name="Value"/> -- the CPU
    /// boot-fill sibling of the renderer's CellJitter scatter.</summary>
    /// <param name="Value">The value written inside each disc.</param>
    /// <param name="Spacing">The scatter block edge in CELLS (at least 2).</param>
    /// <param name="Radius">The disc radius in CELLS (at least 1; must leave the disc inside its block's jitter
    /// envelope, refused otherwise).</param>
    /// <param name="Seed">The hash seed, folded with the world seed.</param>
    public sealed record Scatter(float Value, int Spacing, int Radius = 1, uint Seed = 0u) : WorldLatticeFill;
    /// <summary>A stroke along a path: every cell whose XZ centre lies within half of <paramref name="Width"/> of the
    /// polyline through <paramref name="Points"/> takes the value at its nearest point, and a cell within
    /// <paramref name="Falloff"/> beyond that edge moves toward it by the share of the falloff it lies inside, so a way,
    /// a stream or a hedge paints as one continuous band with a soft edge. Distances are exact in Q48.16, so the fill is
    /// bit-identical everywhere.</summary>
    /// <param name="Value">The constant value along the stroke's core when no point values are supplied.</param>
    /// <param name="Points">The path's points in world units, at least two; only X and Z are read.</param>
    /// <param name="Width">The core's whole width, in world units; positive.</param>
    /// <param name="Falloff">The soft edge's width beyond each side of the core, in world units; zero for a hard
    /// edge.</param>
    /// <param name="Values">Optional values, one per point. Each segment interpolates between its endpoints in Q48.16.</param>
    public sealed record Stroke(IReadOnlyList<Vector3> Points, float Width,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? Value = null, float Falloff = 0f,
        IReadOnlyList<float>? Values = null) : WorldLatticeFill {
        /// <summary>Gets the path's points in world units, only X and Z read.</summary>
        public IReadOnlyList<Vector3> Points { get => field; init => field = (OwnedLists.Freeze(items: value) ?? []); } = (OwnedLists.Freeze(items: Points) ?? []);
        /// <summary>Gets the optional values at the path's points.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<float>? Values { get => field; init => field = OwnedLists.Freeze(items: value); } = OwnedLists.Freeze(items: Values);
    }
    /// <summary>Every cell drawn from a numeric authored-randomness source — the per-cell lattice draw. The fill is
    /// one pass of the row's own draw stream (seeded through the same ladder as a state-row site, under the row's
    /// <c>state.&lt;row&gt;</c> descriptor): the cells, in cell-index order, each take the next sample the row's
    /// stream draws from <c>drawCursor</c>, so a weighted source under an exhausting mode draws its units across the
    /// field and restarts as it goes. The pass advances the cursor by the raw words it consumed, a bounded range's
    /// rejected words included. The row's <see cref="StateRow.DrawCursor"/>/<see cref="StateRow.DrawnMasks"/>
    /// name the pass currently painted; <c>generate &lt;row&gt;</c> advances them one whole pass and repaints. Draw
    /// occupies its authored paint position (overwriting earlier fills and preceding later fills); boot, rebuild,
    /// load/reset, and a draw-rewinding undo repaint the pass the document names.</summary>
    /// <param name="Source">A declared <c>generators</c> row, or <see langword="null"/> when <paramref name="Generator"/> is inlined.</param>
    /// <param name="Generator">An inline numeric source, or <see langword="null"/> when <paramref name="Source"/> is named.</param>
    public sealed record Draw(
        [property: DocumentName(WorldNameKind.Generator, WorldNameRole.Names)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CellName? Source = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StateGenerator? Generator = null
    ) : WorldLatticeFill;

    /// <summary>Returns the one <see cref="Draw"/> fill a field trait's paint carries, or <see langword="null"/>.</summary>
    /// <param name="trait">The trait, or <see langword="null"/> for a row that is not a field.</param>
    public static Draw? FindDraw(WorldStateFieldTrait? trait) {
        foreach (var fill in (trait?.Paint ?? [])) {
            if (fill is Draw draw) {
                return draw;
            }
        }

        return null;
    }
}
/// <summary>A reaction scalar: a literal number, or a reference to a scalar <c>fixed</c>-kind state row's slot cell
/// read at each lattice step -- how a rule-driven row (a season, a weather intensity) modulates reaction chemistry
/// live without a new reaction kind. In JSON a plain number is the literal and <c>{"row": "name"}</c> the
/// reference; an unwritten referenced slot reads 0, so a season-gated reaction is inert until something writes the
/// row.</summary>
/// <param name="Literal">The literal value, or <see langword="null"/> when <paramref name="Row"/> is set.</param>
/// <param name="Row">The referenced scalar state row, or <see langword="null"/> for a literal.</param>
[JsonConverter(typeof(WorldLatticeScalarJsonConverter))]
public readonly record struct WorldLatticeScalar(float? Literal = null, [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string? Row = null) {
    /// <summary>Creates a literal scalar.</summary>
    /// <param name="value">The literal.</param>
    public static implicit operator WorldLatticeScalar(float value) => new(Literal: value);
}
/// <summary>Reads a JSON number as a literal <see cref="WorldLatticeScalar"/> and <c>{"row": "name"}</c> as a row
/// reference; writes the same spellings back.</summary>
public sealed class WorldLatticeScalarJsonConverter : System.Text.Json.Serialization.JsonConverter<WorldLatticeScalar> {
    /// <inheritdoc/>
    public override WorldLatticeScalar Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) {
        if (reader.TokenType == System.Text.Json.JsonTokenType.Number) {
            return new WorldLatticeScalar(Literal: reader.GetSingle());
        }

        if (reader.TokenType != System.Text.Json.JsonTokenType.StartObject) {
            throw new System.Text.Json.JsonException(message: "a reaction scalar is a number or {\"row\": \"name\"}.");
        }

        string? row = null;

        while (
            reader.Read() &&
            (reader.TokenType != System.Text.Json.JsonTokenType.EndObject)
        ) {
            if (
                (reader.TokenType != System.Text.Json.JsonTokenType.PropertyName) ||
                (reader.GetString() != "row")
            ) {
                throw new System.Text.Json.JsonException(message: "a reaction scalar object carries exactly one member, 'row'.");
            }

            _ = reader.Read();
            row = reader.GetString();
        }

        if (string.IsNullOrEmpty(value: row)) {
            throw new System.Text.Json.JsonException(message: "a reaction scalar's 'row' must name a state row.");
        }

        return new WorldLatticeScalar(Row: row);
    }
    /// <inheritdoc/>
    public override void Write(System.Text.Json.Utf8JsonWriter writer, WorldLatticeScalar value, System.Text.Json.JsonSerializerOptions options) {
        if (value.Row is { } row) {
            writer.WriteStartObject();
            writer.WriteString(
                propertyName: "row",
                value: row
            );
            writer.WriteEndObject();

            return;
        }

        writer.WriteNumberValue(value: (value.Literal ?? 0f));
    }
}
/// <summary>One per-cell condition of a <see cref="WorldReaction.Transform"/>.</summary>
/// <param name="Field">The field read at the cell.</param>
/// <param name="Comparison">The comparison.</param>
/// <param name="Value">The scalar compared against (literal or state-row reference).</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldFieldCondition(
    [property: DocumentName(WorldNameKind.Field, WorldNameRole.Names)] string Field,
    [property: JsonConverter(typeof(ExpressionComparisonJsonConverter))] ExpressionOp Comparison,
    WorldLatticeScalar Value
);
/// <summary>One per-cell write of a <see cref="WorldReaction.Transform"/>.</summary>
/// <param name="Field">The field written at the cell.</param>
/// <param name="Op">Set or add.</param>
/// <param name="Value">The constant written or added; the result clamps to the field's range.</param>
/// <param name="TakeFrom">For Add, a distinct donor field at the same cell. Transfers at most Value, donor
/// availability above its minimum, and destination capacity; debits exactly what is deposited.</param>
/// <param name="Retain">Optional amount to leave in the donor, or its declared minimum when greater. Requires TakeFrom.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldFieldWrite(
    [property: DocumentName(WorldNameKind.Field, WorldNameRole.Names, WorldExportFacet.Action)] string Field,
    WorldFieldWriteOp Op,
    WorldLatticeScalar Value,
    [property: DocumentName(WorldNameKind.Field, WorldNameRole.Names, WorldExportFacet.Action)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TakeFrom = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldLatticeScalar? Retain = null
);
/// <summary>One reaction — a local rule every cell (or every tagged body) applies each lattice step. Reactions run
/// in document order; <see cref="Diffuse"/> reads the previous step's values for the whole field, every other kind
/// reads and writes cells in place, row-major.</summary>
[JsonDerivedType(typeof(WorldReaction.Diffuse), typeDiscriminator: "diffuse")]
[JsonDerivedType(typeof(WorldReaction.Decay), typeDiscriminator: "decay")]
[JsonDerivedType(typeof(WorldReaction.Transform), typeDiscriminator: "transform")]
[JsonDerivedType(typeof(WorldReaction.Emit), typeDiscriminator: "emit")]
[JsonDerivedType(typeof(WorldReaction.Expose), typeDiscriminator: "expose")]
[JsonDerivedType(typeof(WorldReaction.Flow), typeDiscriminator: "flow")]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
public abstract record WorldReaction {
    /// <summary>Moves each cell a fraction of the way toward the mean of its face neighbours (four on a ground
    /// lattice, six in a volume).</summary>
    /// <param name="Field">The field diffused.</param>
    /// <param name="Rate">The fraction per step, in [0, 1].</param>
    public sealed record Diffuse(
        [property: DocumentName(WorldNameKind.Field, WorldNameRole.Names, WorldExportFacet.Action)] string Field,
        WorldLatticeScalar Rate
    ) : WorldReaction;
    /// <summary>Scales each cell toward zero: <c>v -= v·rate</c>.</summary>
    /// <param name="Field">The field decayed.</param>
    /// <param name="Rate">The fraction per step, in [0, 1].</param>
    public sealed record Decay(
        [property: DocumentName(WorldNameKind.Field, WorldNameRole.Names, WorldExportFacet.Action)] string Field,
        WorldLatticeScalar Rate
    ) : WorldReaction;
    /// <summary>Where every condition holds at a cell, applies every write at that cell — ignition, melting,
    /// evaporation, freezing are rows of this shape.</summary>
    /// <param name="When">The conditions, all of which must hold.</param>
    /// <param name="Then">The writes, applied in order.</param>
    public sealed record Transform(IReadOnlyList<WorldFieldCondition> When, IReadOnlyList<WorldFieldWrite> Then) : WorldReaction;
    /// <summary>Every active body whose cell in the keyed state row <paramref name="Tag"/> reads nonzero adds
    /// <paramref name="Amount"/> to <paramref name="Field"/> at the cell it occupies — a burning body is a heat
    /// source.</summary>
    /// <param name="Tag">The keyed int state row whose nonzero cells name the emitting bodies.</param>
    /// <param name="Field">The field deposited into.</param>
    /// <param name="Amount">The amount per step; the cell clamps to the field's range.</param>
    public sealed record Emit(
        [property: DocumentText("an emission tag")] string Tag,
        [property: DocumentName(WorldNameKind.Field, WorldNameRole.Names, WorldExportFacet.Action)] string Field,
        WorldLatticeScalar Amount
    ) : WorldReaction;
    /// <summary>Writes 1 or 0 into <paramref name="Row"/>'s cell for every active body, by whether
    /// <paramref name="Field"/> at the body's cell satisfies the comparison — a body standing in a burning cell
    /// becomes tagged, and body-level chemistry takes it from there.</summary>
    /// <param name="Field">The field sampled at the body.</param>
    /// <param name="Comparison">The comparison.</param>
    /// <param name="Value">The constant compared against.</param>
    /// <param name="Row">The keyed int state row written, keyed by body index.</param>
    public sealed record Expose(
        [property: DocumentName(WorldNameKind.Field, WorldNameRole.Names, WorldExportFacet.Action)] string Field,
        [property: JsonConverter(typeof(ExpressionComparisonJsonConverter))] ExpressionOp Comparison,
        WorldLatticeScalar Value,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] string Row
    ) : WorldReaction;
    /// <summary>Moves <paramref name="Field"/> downhill, cell to cell, over the combined surface height of
    /// <paramref name="Over"/> plus <paramref name="Field"/>'s own value -- mass-conserving except where a cell's
    /// clamp to its declared [min, max] binds. Every cell donates an equal share of its previous-step value to each
    /// of the lattice's active-axis directions (four on a ground lattice, six in a volume -- the SAME count for
    /// every cell, whether a direction reaches a neighbour or the lattice edge), and sends that share only along a
    /// direction that is strictly downhill; a level or uphill direction moves nothing.</summary>
    /// <param name="Field">The field transported.</param>
    /// <param name="Rate">The fraction of a cell's per-direction share that actually moves each step, in
    /// [0, 1].</param>
    /// <param name="Over">The other lattice rows forming the terrain basis a downhill direction is measured
    /// against; empty or omitted means the field flows over its own height alone.</param>
    /// <param name="SpillRow">The scalar <c>fixed</c>-kind state row an edge cell's outward share accumulates into
    /// each step (a clamped add), or <see langword="null"/> to treat every lattice edge as a wall.</param>
    /// <param name="Flux">The optional pair of rows receiving the signed transfers through each cell, along X and Z.</param>
    public sealed record Flow(
        [property: DocumentName(WorldNameKind.Field, WorldNameRole.Names, WorldExportFacet.Action)] string Field,
        WorldLatticeScalar Rate,
        [property: DocumentName(WorldNameKind.Field, WorldNameRole.Names)] IReadOnlyList<string>? Over = null,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] string? SpillRow = null,
        [property: DocumentName(WorldNameKind.Field, WorldNameRole.Names, WorldExportFacet.Action)] IReadOnlyList<string>? Flux = null
    ) : WorldReaction;
}
/// <summary>How a transform writes a field cell.</summary>
[JsonConverter(typeof(Puck.Abstractions.Documents.StrictEnumConverter<WorldFieldWriteOp>))]
public enum WorldFieldWriteOp : byte {
    /// <summary>Replace the cell.</summary>
    Set,
    /// <summary>Add to the cell.</summary>
    Add,
}
/// <summary>Capacity constants for a lattice.</summary>
public static class WorldFieldCapacity {
    /// <summary>The aggregate physical-cell payload budget for a full primer. The remaining 8 MiB of the
    /// federation frame is available to population, document state and envelope metadata.</summary>
    public const int MaxSnapshotBytes = ((24 * 1024) * 1024);
    /// <summary>The most cells a lattice may declare (width × depth × layers), subject to the aggregate primer budget.</summary>
    public const int MaxCells = (1 << 18);
    /// <summary>The most cells along any one axis.</summary>
    public const int MaxExtent = 1024;
    /// <summary>The most fields a section may declare.</summary>
    public const int MaxFields = 12;
    /// <summary>The most layers along +Y.</summary>
    public const int MaxLayers = 128;
    /// <summary>The most reactions a section may declare.</summary>
    public const int MaxReactions = 64;
    /// <summary>The most cells a height-bearing lattice spans along X or Z: a height field's baked reference
    /// (<see cref="SurfaceVoxels"/>) holds at most <see cref="Puck.SignedDistance.SdfProgramBuilder.MaxSampledRegionDim"/>
    /// voxels an axis, which the columns and a border voxel each side must fit.</summary>
    public const int MaxSurfaceCells = (Puck.SignedDistance.SdfProgramBuilder.MaxSampledRegionDim - 2);
    /// <summary>The most bytes the drawn surfaces of every height field of a world's regions sample together, four a
    /// voxel of each field's baked reference (<see cref="SurfaceVoxels"/>) and four a column of its heights: each
    /// surface's snapshots live in the client, a mesh bake copies the references its groups read into its job, and the
    /// frame's sampled table holds the heights.</summary>
    public const long MaxSurfaceBytes = ((64L * 1024) * 1024);

    /// <summary>Returns the voxel lattice a height field of a region bakes its reference through
    /// (<see cref="Puck.SignedDistance.SdfHeightField.Reference"/>): the lattice's columns padded one voxel on each side
    /// along X and Z, and <see cref="Puck.SignedDistance.SdfHeightField.ReferenceRows"/> rows along +Y, whatever the
    /// heights.</summary>
    /// <param name="region">The region.</param>
    /// <returns>The voxels along each axis.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="region"/> is <see langword="null"/>.</exception>
    public static (int X, int Y, int Z) SurfaceVoxels(WorldFieldsSection region) {
        ArgumentNullException.ThrowIfNull(argument: region);

        var lattice = region.Lattice;

        return ((lattice.Width + 2), Puck.SignedDistance.SdfHeightField.ReferenceRows, (lattice.Depth + 2));
    }

    /// <summary>The most conditions or writes one transform reaction may declare.</summary>
    public const int MaxTransformTerms = 64;
}
