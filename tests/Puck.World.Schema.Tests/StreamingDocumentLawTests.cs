using System.Numerics;
using System.Text.Json;
using Puck.Abstractions.Counting;
using Puck.Assets;
using Puck.World.Authoring;
using Xunit;

namespace Puck.World.Schema.Tests;

public sealed class StreamingDocumentLawTests {
    [Fact]
    public void CompletionIsLocalToTheRootShapeAndConsumesExactlyOneCreation() {
        var reader = new Utf8JsonReader("""[{"shapes":[{"id":9},{"metadata":0}]},7]"""u8);
        Assert.True(reader.Read());
        Assert.True(reader.Read());
        try {
            _ = CreationDocumentJson.Read(ref reader);
            Assert.Fail("An unknown shape property was accepted.");
        } catch (JsonException) { }

        reader = new Utf8JsonReader("""[{"shapes":[{"id":9},{"position":[1,2,3]},{"id":0,"scale":null}]},7]"""u8);
        Assert.True(reader.Read());
        Assert.True(reader.Read());
        var shapes = CreationDocumentJson.Read(ref reader)!.Shapes!;
        Assert.Equal([9, 1, 0], shapes.Select(static shape => shape.Id));
        Assert.Equal(Vector3.Zero, shapes[0].Position.Value);
        Assert.Equal(new Vector3(1, 2, 3), shapes[1].Position.Value);
        Assert.Equal(Quaternion.Identity, shapes[1].Rotation.Value);
        Assert.Equal(Vector3.One, shapes[1].Scale.Value);
        Assert.Null(shapes[2].Scale);
        Assert.Equal(JsonTokenType.EndObject, reader.TokenType);
        Assert.True(reader.Read());
        Assert.Equal(7, reader.GetInt32());
    }

    [Fact]
    public void PinningFreshRevisionsDoesNotMaterializeTheCreationPayload() {
        var reader = new Utf8JsonReader("""{"shapes":[{"type":"Box"}]}"""u8);
        var sample = CreationDocumentJson.Read(ref reader)!;
        var document = sample with { Shapes = Enumerable.Repeat(sample.Shapes![0], 24000).ToArray() };
        var definition = new WorldDefinition(CreationsRaw: [new WorldPrototype("large", document)]);
        var json = WorldDefinitionSerialization.SerializeCompact(definition);
        Assert.True(json.Length > 2 * 1024 * 1024);
        var expectedHeader = AssetContentHash.Compute(WorldDefinitionSerialization.Serialize(definition));
        _ = CompiledWorldChunks.Standard.EngineBuild;
        var headerBytes = AllocationWindow.Total(() => Assert.Equal(expectedHeader,
            CompiledWorld.HeaderFor(definition, "catalog", "instance").DefinitionHash));
        Assert.True(headerBytes < json.Length / 2, $"Hashing the compiled header allocated {headerBytes} bytes.");
        var measured = WorldDefinitionMembers.Of(definition);
        using var parsed = JsonDocument.Parse(json);
        Assert.Equal(parsed.RootElement.EnumerateObject().Count(), measured.Members.Count);
        foreach (var property in parsed.RootElement.EnumerateObject()) {
            Assert.True(measured.TryGet(property.Name, out var member));
            var expected = System.Runtime.InteropServices.JsonMarshal.GetRawUtf8Value(property.Value);
            Assert.Equal(ContentPin.Compute(expected).Hex, member.Digest);
            Assert.Equal(expected.Length, member.Length);
            Assert.True(expected.SequenceEqual(member.Value.Span));
        }
        var bytes = AllocationWindow.Total(() => Assert.Equal(measured.Pin, WorldDefinitionMembers.Of(definition with { }).Pin));
        Assert.True(bytes < json.Length / 2, $"Pinning {json.Length} bytes allocated {bytes} bytes.");
    }
}
