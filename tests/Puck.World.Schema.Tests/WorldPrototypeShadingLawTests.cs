using System.Numerics;
using Puck.Abstractions.Counting;
using Puck.SignedDistance;
using Puck.World.Authoring;
using Xunit;

namespace Puck.World.Schema.Tests;

/// <summary>
/// THE LAW: a creation row differs in shading alone (<see cref="WorldPrototype.DiffersInShadingAlone"/>, the test a
/// live edit's presentation install rests on) only when nothing but its palette's colours and materials moved: a rebuilt
/// but equal row qualifies, and a shape, a palette length or a slot's glass does not.
/// </summary>
public sealed class WorldPrototypeShadingLawTests {
    private static PaletteEntryDocument Slot(float? roughness = null, PaletteGlassDocument? glass = null) => new(
        Color: "#D8D2C4",
        Emissive: null,
        Specular: null,
        Roughness: roughness,
        Glass: glass
    );
    private static WorldPrototype Row(IReadOnlyList<PaletteEntryDocument> palette, float scale = 0.5f) => new(
        Document: new CreationDocument(
            Schema: CreationDocument.CurrentSchema,
            Name: "row",
            Palette: palette,
            Shapes: [new ShapeDocument(
                Id: 0,
                Name: "torso",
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
        Id: "row"
    );

    [Fact]
    public void OnlyAPaletteThatKeepsItsLengthAndGlassDiffersInShadingAlone() {
        var installed = Row(palette: [Slot(), Slot()]);

        Assert.True(condition: installed.DiffersInShadingAlone(other: Row(palette: [Slot(), Slot()])));
        Assert.True(condition: installed.DiffersInShadingAlone(other: Row(palette: [Slot(), Slot(roughness: 0.4f)])));
        Assert.False(condition: installed.DiffersInShadingAlone(other: Row(palette: [Slot(), Slot()], scale: 0.6f)));
        Assert.False(condition: installed.DiffersInShadingAlone(other: Row(palette: [Slot()])));
        Assert.False(condition: installed.DiffersInShadingAlone(other: Row(palette: [Slot(), Slot(glass: new PaletteGlassDocument(Depth: 0.1f))])));
    }

    [Fact]
    public void RebuiltShadingOnlyRowsMatchWithoutNormalizingOrCopyingShapes() {
        var shapes = Enumerable.Range(start: 0, count: 64).Select(selector: static index => new ShapeDocument(
            Id: index,
            Name: $"part_{index}",
            Type: SdfSolidPrimitive.Box,
            Position: new Vector3(x: index, y: 0f, z: 0f),
            Rotation: Quaternion.Identity,
            Scale: new Vector3(x: 0.5f, y: 0.5f, z: 0.5f),
            Material: 0,
            Blend: SdfBlendOp.Union,
            Smooth: 0f,
            Group: 0
        )).ToArray();
        var installed = new WorldPrototype(
            Document: new CreationDocument(
                Schema: CreationDocument.CurrentSchema,
                Name: "multi",
                Palette: [Slot(), Slot()],
                Shapes: shapes,
                Frames: null
            ),
            Id: "multi"
        );
        var rebuiltShapes = shapes.Select(selector: static shape => shape with { }).ToArray();
        var rebuilt = new WorldPrototype(
            Document: installed.Document with {
                Palette = [Slot(), Slot(roughness: 0.3f)],
                Shapes = rebuiltShapes,
            },
            Id: "multi"
        );

        var validationErrors = CreationCanonicalizer.Validate(document: installed.Document);

        Assert.True(condition: installed.DiffersInShadingAlone(other: rebuilt), userMessage: $"validation=[{string.Join(separator: "; ", values: validationErrors.Select(static e => $"{e.Path}:{e.Message}"))}]");
        Assert.Equal(expected: 0L, actual: AllocationWindow.Least(window: () => {
            var validationErrors = CreationCanonicalizer.Validate(document: installed.Document);

        Assert.True(condition: installed.DiffersInShadingAlone(other: rebuilt), userMessage: $"validation=[{string.Join(separator: "; ", values: validationErrors.Select(static e => $"{e.Path}:{e.Message}"))}]");
        }));
        Assert.True(condition: AllocationWindow.Measure(window: () => {
            var next = installed with {
                Document = installed.Document with {
                    Palette = [Slot(), Slot(roughness: 0.4f)],
                    Shapes = rebuiltShapes,
                },
            };

            Assert.True(condition: installed.DiffersInShadingAlone(other: next));
        }) < 1024L);
    }

    [Fact]
    public void ADocumentRefusedByValidationDoesNotDifferInShadingAlone() {
        var invalid = Row(palette: [Slot(), Slot()]);
        var bad = invalid with {
            Document = invalid.Document with { Schema = "invalid.schema.v0" },
        };
        var recoloured = bad with {
            Document = bad.Document with { Palette = [Slot(), Slot(roughness: 0.25f)] },
        };

        Assert.False(condition: bad.DiffersInShadingAlone(other: recoloured));
    }
}
