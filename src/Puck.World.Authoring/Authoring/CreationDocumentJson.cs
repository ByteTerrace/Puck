using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Puck.Assets.Documents;

namespace Puck.World.Authoring;

/// <summary>The one door a composed creation document is read through: it completes what a shape row omits, so a
/// layer that refines a row by naming only the members it changes composes first and is completed after.</summary>
public static class CreationDocumentJson {
    /// <summary>Reads a creation document from <paramref name="reader"/>, completing each shape row that omits
    /// <c>id</c> (its position in the list) or a member of <see cref="ShapeDocument.OmittedMembers"/>.</summary>
    /// <param name="reader">The reader positioned at the document's first token; it is left after the document.</param>
    /// <returns>The document, or <see langword="null"/> when the token is JSON <c>null</c>.</returns>
    /// <exception cref="JsonException">The document is not a valid creation document.</exception>
    public static CreationDocument? Read(ref Utf8JsonReader reader) => JsonSerializer.Deserialize(ref reader, Composed);

    // Only the root shapes are completed after composition. Frames use the ordinary creation contract.
    private static readonly JsonTypeInfo<CreationDocument> Composed = ComposedType();

    private static JsonTypeInfo<CreationDocument> ComposedType() {
        var options = new JsonSerializerOptions(CreationJsonContext.Document.Options) {
            TypeInfoResolver = CreationJsonContext.Document.WithAddedModifier(static type => {
                if (type.Type == typeof(CreationDocument)) {
                    type.Properties.Single(static property => property.Name == "shapes").CustomConverter = new Shapes();
                }
            }),
        };
        options.MakeReadOnly();
        return (JsonTypeInfo<CreationDocument>)options.GetTypeInfo(typeof(CreationDocument));
    }

    private sealed class Shapes : JsonConverter<IReadOnlyList<ShapeDocument>> {
        public override IReadOnlyList<ShapeDocument> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) {
            if (reader.TokenType != JsonTokenType.StartArray) { throw new JsonException(); }
            var result = new List<ShapeDocument>();
            while (reader.Read()) {
                if (reader.TokenType == JsonTokenType.EndArray) { return result; }
                // A copy of the cursor distinguishes omission from explicit zero or null. It borrows the
                // input even across sequence segments and never makes a JsonDocument of the creation.
                var scan = reader;
                var row = JsonSerializer.Deserialize(ref reader, CreationJsonContext.Document.ShapeDocument);
                if (row is null) { result.Add(null!); continue; }
                bool id = false, position = false, rotation = false, scale = false;
                while (scan.Read() && scan.TokenType == JsonTokenType.PropertyName) {
                    if (scan.ValueTextEquals("id"u8)) { id = true; }
                    else if (scan.ValueTextEquals("position"u8)) { position = true; }
                    else if (scan.ValueTextEquals("rotation"u8)) { rotation = true; }
                    else if (scan.ValueTextEquals("scale"u8)) { scale = true; }
                    scan.Skip();
                }
                result.Add(id && position && rotation && scale ? row : row with {
                    Id = id ? row.Id : result.Count,
                    Position = position ? row.Position : new DocumentVector3(0, 0, 0),
                    Rotation = rotation ? row.Rotation : new DocumentQuaternion(0, 0, 0, 1),
                    Scale = scale ? row.Scale : new DocumentVector3(1, 1, 1),
                });
            }
            throw new JsonException();
        }

        public override void Write(Utf8JsonWriter writer, IReadOnlyList<ShapeDocument> value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value, CreationJsonContext.Document.IReadOnlyListShapeDocument);
    }
}
