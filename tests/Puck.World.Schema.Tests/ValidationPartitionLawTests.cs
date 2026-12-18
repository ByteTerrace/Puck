using System.Numerics;
using Puck.SignedDistance;
using Puck.World.Authoring;
using Xunit;

namespace Puck.World.Schema.Tests;

/// <summary>
/// THE LAW: document validation is one table of partitions (<see cref="WorldDefinitionValidator.Partitions"/>) that
/// owns every part of a document exactly once, and a change is judged only by the units it reaches
/// (<see cref="WorldDefinitionValidator.TryValidateChange"/>): a creation's palette edit is one unit, and a unit the
/// change does not reach, left invalid beside it, answers nothing to it, while whole-document validation still sees
/// that unit.
/// </summary>
public sealed class ValidationPartitionLawTests {
    private readonly WorldBootWork m_work = new();

    private static WorldPrototype Creation(string id, string color, float scale = 0.5f) => new(
        Document: new CreationDocument(
            Schema: CreationDocument.CurrentSchema,
            Name: id,
            Palette: [new PaletteEntryDocument(Color: color, Emissive: null, Specular: null, Roughness: null, Glass: null)],
            Shapes: [new ShapeDocument(
                Id: 0,
                Name: "body",
                Type: SdfSolidPrimitive.Box,
                Position: Vector3.Zero,
                Rotation: Quaternion.Identity,
                Scale: new Vector3(x: scale, y: scale, z: scale),
                Material: 0,
                Blend: SdfBlendOp.Union,
                Smooth: 0f,
                Group: 0
            )],
            Frames: null
        ),
        Id: id
    );
    // A world whose second creation binds its colour to a state row the world does not declare, which only a
    // validation of that creation refuses.
    private static WorldDefinition WithBrokenNeighbour(WorldPrototype first) => new(
        Simulation: new WorldSimulationDefaults(RateHz: 240),
        HostRaw: (WorldHostDefaults.Absent with { Authority = "127.0.0.1:7777", Height = 1, Listen = "127.0.0.1:7777", Width = 1 }),
        CreationsRaw: [first, Creation(id: "broken", color: "state.nowhere")]
    );

    private long Units() => m_work.Read(kind: WorldBootWork.Validations);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConcurrentChecksPreserveTheSerialVerdictAndOrderedFindings(bool valid) {
        var definition = new WorldDefinition(Simulation: new WorldSimulationDefaults(RateHz: 240)) {
            StateRaw = new WorldStateSection(World: [new WorldStateRow(CellName.Parse("hp"), CellKind.Int)]),
            Rules = [new WorldRule(CellName.Parse("tick"), [new ActionEffect.SetState(
                State: valid ? "hp" : "missing", Expression: ExpressionProgram.Parse("1"))])],
        };
        if (!valid) {
            definition = definition with {
                CreationsRaw = [Creation("bad", "state.nowhere")],
                Metadata = new WorldMetadataSection(Title: "Bad]"),
                PlacementRowsRaw = [new WorldPlacement("one", "absent", Vector3.Zero, 0f, 1f)],
            };
        }
        var errors = new List<string>();
        var notices = new List<string>();
        var accepted = WorldDefinitionValidator.TryValidateLocally(definition, null, errors, notices, out var serial, parallel: false);
        Assert.True(accepted == valid, string.Join(Environment.NewLine, errors));
        if (!valid) { Assert.True(errors.Count >= 3); }
        for (var attempt = 0; attempt < 8; attempt++) {
            var actual = new List<string>();
            var deferred = new List<string>();
            using var attribution = WorldBootWork.Attribute(m_work);
            var start = Units();
            Assert.Equal(accepted, WorldDefinitionValidator.TryValidateLocally(definition, null, actual, deferred, out var concurrent));
            Assert.Equal(errors, actual);
            Assert.Equal(notices, deferred);
            Assert.Same(serial?.Definition, concurrent?.Definition);
            Assert.Equal(WorldDefinitionValidator.UnitsIn(definition), Units() - start);
        }
    }

    [Fact]
    public void ReplacingOrRemovingMetadataValidatesOneSectionWithoutCompilingRules() {
        var before = WithBrokenNeighbour(Creation("lamp", "#D8D2C4"));
        var after = before with { Metadata = new WorldMetadataSection(Title: "Summer") };
        using var attribution = WorldBootWork.Attribute(m_work);
        var start = Units();
        Assert.True(WorldDefinitionValidator.TryValidateChange(before, after, out var reason, out var compilation), reason);
        Assert.Null(compilation);
        Assert.Equal(1L, Units() - start);

        Assert.True(WorldDefinitionValidator.TryValidateChange(after, before, out reason, out compilation), reason);
        Assert.Null(compilation);
        Assert.Equal(2L, Units() - start);

        var invalid = after with { Metadata = new WorldMetadataSection(Title: "Bad]") };
        Assert.False(WorldDefinitionValidator.TryValidateChange(after, invalid, out reason, out _));
        Assert.Contains("metadata.title", reason);
        Assert.Equal(3L, Units() - start);
    }

    [Fact]
    public void EveryPartOfADocumentHasExactlyOneOwningPartition() {
        var owned = WorldDocumentInputs.None;

        foreach (var partition in WorldDefinitionValidator.Partitions) {
            Assert.False(condition: owned.Overlaps(other: partition.Owns), userMessage: $"{partition} owns a part another partition owns");
            Assert.True(condition: (partition.Reads.Intersect(other: partition.Owns) == partition.Owns), userMessage: $"{partition} does not read what it owns");
            if (partition.Granularity == WorldValidationGranularity.Rows) {
                Assert.True(partition.SupportsBoundWrites, $"{partition} claims row granularity without a unit validator");
            }
            owned |= partition.Owns;
        }
        Assert.Equal(expected: WorldDocumentInputs.All, actual: owned);
    }

    [Theory]
    [InlineData(WorldDocumentInput.PlacementRows)]
    [InlineData(WorldDocumentInput.Screens)]
    [InlineData(WorldDocumentInput.Curves)]
    [InlineData(WorldDocumentInput.Render)]
    [InlineData(WorldDocumentInput.Probes)]
    [InlineData(WorldDocumentInput.LookRows)]
    [InlineData(WorldDocumentInput.LookAssignment)]
    public void APartitionedSectionCanValidateBoundWrites(WorldDocumentInput input) {
        var partition = Assert.Single(WorldDefinitionValidator.Partitions, partition => partition.Owns.Contains(input));
        Assert.True(partition.SupportsBoundWrites, $"{partition} owns {input} but has no bound-write unit");
    }

    [Fact]
    public void APlacementMoveDoesNotJudgeAnUnchangedPlacement() {
        var before = WithBrokenNeighbour(Creation("lamp", "#D8D2C4")) with {
            PlacementRowsRaw = [
                new WorldPlacement("first", "lamp", Vector3.Zero, 0f, 1f),
                new WorldPlacement("other", "lamp", Vector3.One, 0f, 1f, Mirror: new WorldPlacementMirror(Vector3.Zero, 0f)),
            ],
        };
        Assert.False(WorldDefinitionValidator.TryValidateLocally(before, out var full));
        Assert.Contains("placements[1].mirror.normal", full);
        var after = before with {
            PlacementRowsRaw = [before.Placements[0] with { Position = Vector3.UnitX }, before.Placements[1]],
        };
        using var attribution = WorldBootWork.Attribute(m_work);
        var start = Units();

        Assert.True(WorldDefinitionValidator.TryValidateChange(before, after, out var reason, out _), reason);
        var others = WorldDefinitionValidator.Partitions.Where(partition =>
            !partition.Owns.Contains(WorldDocumentInput.PlacementRows) && partition.Reads.Contains(WorldDocumentInput.PlacementRows));
        Assert.Equal(1L + others.Sum(partition => partition.UnitsIn(after)), Units() - start);
    }
    [Fact]
    public void APaletteEditIsOneUnitAndAnUnreachedInvalidUnitAnswersNothing() {
        using var attribution = WorldBootWork.Attribute(work: m_work);

        var before = WithBrokenNeighbour(first: Creation(id: "lamp", color: "#D8D2C4"));

        Assert.False(condition: WorldDefinitionValidator.TryValidateLocally(definition: before, reason: out var whole));
        Assert.Contains(expectedSubstring: "prototypes[1]", actualString: whole);

        var after = (before with { CreationsRaw = [Creation(id: "lamp", color: "#203040"), before.Creations[1]] });
        var start = Units();

        Assert.True(condition: WorldDefinitionValidator.TryValidateChange(after: after, before: before, compilation: out _, reason: out var reason), userMessage: reason);
        Assert.Equal(expected: 1L, actual: (Units() - start));

        // The edited unit itself is still judged.
        var refused = (before with { CreationsRaw = [Creation(id: "lamp", color: "state.nowhere"), before.Creations[1]] });

        Assert.False(condition: WorldDefinitionValidator.TryValidateChange(after: refused, before: before, compilation: out _, reason: out var refusal));
        Assert.Contains(expectedSubstring: "prototypes[0]", actualString: refusal);
    }
    [Fact]
    public void AShapeEditReachesEveryPartitionThatReadsTheCreations() {
        using var attribution = WorldBootWork.Attribute(work: m_work);

        var before = WithBrokenNeighbour(first: Creation(id: "lamp", color: "#D8D2C4"));
        var after = (before with { CreationsRaw = [Creation(id: "lamp", color: "#D8D2C4", scale: 0.75f), before.Creations[1]] });
        var start = Units();

        Assert.True(condition: WorldDefinitionValidator.TryValidateChange(after: after, before: before, compilation: out _, reason: out var reason), userMessage: reason);

        // The edited creation, and every partition reading the creations whole; never the broken neighbour.
        var reached = WorldDefinitionValidator.Partitions.Where(predicate: static partition =>
            !partition.Owns.Contains(input: WorldDocumentInput.Prototypes) && partition.Reads.Contains(input: WorldDocumentInput.Prototypes));

        Assert.Equal(expected: (1L + reached.Sum(selector: partition => partition.UnitsIn(definition: after))), actual: (Units() - start));
    }
}
