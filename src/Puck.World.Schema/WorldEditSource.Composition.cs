using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Puck.Abstractions;
using Puck.Abstractions.Machines;
using Puck.Assets;

namespace Puck.World;

internal sealed partial class WorldEditSource {
    // A root's compiled members, in order, and the proof of every import, including carrier
    // searches and negative probes. Keep neither a compiled document nor a composition alive.
    private sealed record Part(string Name, byte[] Digest, bool Independent, Overlay? Settings);
    private sealed record Composition(string Path, Type Source, string Catalog, bool HasCatalog, Part[] Parts,
        IReadOnlyList<CompileInput> Imports, byte[][] Links);
    private sealed record Indexed(Composition Proof, byte[] Digest);
    [SideTable(reason: "carries the import proof from composition into the prepared source revision")]
    private static readonly CodeDerivedTable<byte[], Indexed> Compositions = new();
    private Composition? m_chain;

    public static void RememberComposition(WorldComposedDocument image, byte[] root, IMachineValidationCatalog? catalog,
        string fingerprint, IWorldDocumentSource source) {
        var inputs = image.Layers?.ImportInputs ?? image.CachedLayers?.ImportInputs;
        if (inputs is not { Count: > 0 } || image.ComposedJson.Length < 4096 ||
            WorldDefinitionFileSource.MembersOf(root) is not { } members) { return; }

        var independent = image.Layers?.OwnOnly() ?? image.CachedLayers!.OwnOnly;
        var parts = new Part[members.Length];
        for (var i = 0; i < parts.Length; i++) {
            var item = members[i];
            var value = root.AsSpan(item.Start, item.Length);
            parts[i] = new(item.Name, SHA256.HashData(value), independent.Contains(item.Name, StringComparer.Ordinal) &&
                Opaque(item.Name, value), Overlay.Capture(item.Name, value, image));
        }
        var proof = new Composition(image.Chain[0].Path, source.GetType(), catalog?.CompositionFingerprint ?? fingerprint,
            catalog is not null, parts, inputs, [.. image.Chain.Skip(1).Select(static link => link.Digest)]);
        Compositions.AddOrUpdate(image.ComposedJson, new(proof, SHA256.HashData(image.ComposedJson)));
    }

    private static Composition? CompositionOf(ReadOnlyMemory<byte> bytes) =>
        MemoryMarshal.TryGetArray(bytes, out var array) && array.Array is { } key && bytes.Length == key.Length &&
        Compositions.TryGetValue(key, out var found) && found.Digest.AsSpan().SequenceEqual(SHA256.HashData(bytes.Span))
            ? found.Proof : null;

    // No names, identifiers, references, directives or merges. Only the root wrote the member,
    // and every scalar of the old and new object is an opaque string according to the model.
    private static bool Opaque(string name, ReadOnlySpan<byte> value) {
        if (value.IsEmpty || value[0] != '{' || WorldModelShape.Of(typeof(WorldDefinition))?.Members
            .FirstOrDefault(member => member.Name == name) is not { } field ||
            WorldModelShape.Of(field.Type) is not { } shape) { return false; }
        var reader = new Utf8JsonReader(value);
        if (!reader.Read()) { return false; }
        var names = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName) {
            var key = reader.GetString()!;
            if (!names.Add(key) || shape.Members.FirstOrDefault(member => member.Name == key) is not
                    { TextPurpose: "literal text", NameField: null } member || member.Type != typeof(string) ||
                !reader.Read() || reader.TokenType != JsonTokenType.String) { return false; }
        }
        return reader.TokenType == JsonTokenType.EndObject && !reader.Read();
    }

    public bool TryReadComposition(byte[] root, string path, string shown, IWorldDocumentSource source,
        IMachineValidationCatalog? catalog, out WorldDefinition? edited, out string pin) {
        edited = null;
        pin = string.Empty;
        var directory = WorldDocumentPaths.DirectoryOf(path);
        if (previous is null || !Prepared.TryGetValue(previous, out var receipt) || receipt.Chain is not { } proof ||
            receipt.Identity != identity || directory != previous.DocumentDirectory || source.GetType() != proof.Source ||
            proof.Path != PuckPaths.Slashed(path) || (catalog is not null) != proof.HasCatalog ||
            (catalog?.CompositionFingerprint ?? string.Empty) != proof.Catalog ||
            !source.RecordInputs(proof.Path, root) || !CompileInputs.Stand(proof.Imports) ||
            WorldDefinitionFileSource.MembersOf(root) is not { } members || proof.Parts.Length != members.Length) { return false; }

        var current = new Dictionary<string, byte[]>(receipt.Members, StringComparer.Ordinal);
        var parts = proof.Parts.ToArray();
        var changes = new List<WorldDefinitionFileSource.Member>();
        Dictionary<string, byte[]>? overlays = null;
        for (var i = 0; i < parts.Length; i++) {
            var part = parts[i];
            var item = members[i];
            if (part.Name != item.Name) { return false; }
            var value = root.AsSpan(item.Start, item.Length);
            var digest = SHA256.HashData(value);
            if (part.Digest.AsSpan().SequenceEqual(digest)) { continue; }
            if (part.Settings is { } settings) {
                if (settings.Apply(item.Name, value) is not { } merged) { return false; }
                (overlays ??= new(StringComparer.Ordinal)).Add(item.Name, merged);
                current[item.Name] = SHA256.HashData(merged);
            } else {
                if (!part.Independent || !Opaque(item.Name, value) ||
                    !receipt.Members.TryGetValue(item.Name, out var old) || !old.AsSpan().SequenceEqual(part.Digest)) { return false; }
                current[item.Name] = digest;
            }
            parts[i] = part with { Digest = digest };
            changes.Add(item);
        }
        m_chain = proof with { Parts = parts };
        if (!Replace(root, shown, directory, [.. changes], current, receipt, out edited, overlays)) { return false; }
        pin = WorldDefinitionFileSource.HashLengthPrefixedParts([SHA256.HashData(root), .. proof.Links]);
        WorldBootWork.Count(WorldBootWork.CompositionMembers, changes.Count);
        return true;
    }
}
