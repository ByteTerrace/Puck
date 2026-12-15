using System.Security.Cryptography;
using Puck.Abstractions;

namespace Puck.World;

public static partial class WorldDefinitionFileSource {
    // Keep the spelling of a substantial root member by digest only. The section itself belongs to the
    // installed source revision. A replacement made by a host override, settlement or live edit has no
    // such proof. A code update forgets every proof along with the parser that made it.
    private sealed record SourceMember(string Name, byte[] Digest, byte[]? Shades);
    private static readonly CodeDerivedTable<object, SourceMember> SourceMembers = new();

    // A small member costs less to read than to hash, match and splice. A draw changes the authored
    // state, host or population. The shade table is computed from the uses and must be read as written.
    // A placement may be expanded, mounted or posed during installation. Read all five from the source.
    private static bool Reusable(Member member) => member.Length >= 4096 &&
        member.Name is not ("state" or "host" or "bodies" or "shades" or "placements") &&
        WorldDefinitionMembers.IsModelMember(member.Name);

    // A bound shade use keeps its program as well as its key. A change of table invalidates that binding
    // even when the spelling of the use did not change. State references are resolved again by TryFinish.
    private static byte[]? ShadeDigest(ReadOnlySpan<byte> text, Member[] members) {
        foreach (var member in members) {
            if (member.Name == "shades") { return SHA256.HashData(text.Slice(member.Start, member.Length)); }
        }
        return null;
    }

    // On a compiled-world hit the primary parse was of DEFN. Associate its unaltered sections with the
    // composed inputs the cache verified, before the host applies its overrides.
    internal static void RememberSourceMembers(ReadOnlySpan<byte> text, WorldDefinition definition) {
        if (text.Length < 4096 || MembersOf(text) is not { } members || !DistinctNames(members)) { return; }
        // The comparison reads the model but contributes no inputs to preparation.
        using var comparison = WorldDocumentReads.Unrecorded();
        var shades = ShadeDigest(text, members);
        foreach (var member in members) {
            if (!Reusable(member) || WorldDocumentWalker.ReadMember(root: definition, name: member.Name) is not { } value) { continue; }
            SourceMembers.AddOrUpdate(value, new(member.Name, SHA256.HashData(text.Slice(member.Start, member.Length)), shades));
        }
    }

    // Repeated member names have the root reader's own semantics. Leave them and every malformed
    // document to that reader, with its complete diagnostic path.
    private static bool DistinctNames(Member[] members) {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in members) {
            if (!names.Add(member.Name)) { return false; }
        }
        return true;
    }

    // Read the changed members through the ordinary strict root serializer. Its defaults supply any
    // removed member, including a member omitted entirely by the edited source. The proven sections
    // join the result before placement expansion and reference binding.
    private static ReadOnlyMemory<byte> EditBytes(ReadOnlyMemory<byte> document, WorldDefinition? previous,
        out Dictionary<string, object?>? reuse) {
        reuse = null;
        var text = document.Span;
        if (previous is null || text.Length < 4096 || MembersOf(text) is not { } members || !DistinctNames(members)) { return document; }
        using var comparison = WorldDocumentReads.Unrecorded();
        var shades = ShadeDigest(text, members);
        var size = 2;
        Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
        foreach (var member in members) {
            if (Reusable(member) && WorldDocumentWalker.ReadMember(root: previous, name: member.Name) is { } value &&
                SourceMembers.TryGetValue(value, out var held) && held.Name == member.Name &&
                held.Shades.AsSpan().SequenceEqual(shades)) {
                _ = SHA256.HashData(text.Slice(member.Start, member.Length), digest);
                if (digest.SequenceEqual(held.Digest)) {
                    (reuse ??= new(StringComparer.Ordinal)).Add(member.Name, value);
                    continue;
                }
            }
            size += member.Start - member.KeyStart + member.Length + 1;
        }
        if (reuse is null) { return document; }
        var reduced = new byte[size];
        reduced[0] = (byte)'{';
        var at = 1;
        foreach (var member in members) {
            if (reuse.ContainsKey(member.Name)) { continue; }
            if (at != 1) { reduced[at++] = (byte)','; }
            var original = text[member.KeyStart..(member.Start + member.Length)];
            original.CopyTo(reduced.AsSpan(at));
            at += original.Length;
        }
        reduced[at++] = (byte)'}';
        return reduced.AsMemory(0, at);
    }
}
