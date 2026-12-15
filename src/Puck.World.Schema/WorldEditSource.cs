using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Puck.Abstractions;

namespace Puck.World;

// A receipt for preparing a source, never for admitting it. An edit that touches no input of the
// placement expansion, reference resolution, first fills or boot settlement can keep their results.
// The authority still validates the merged document. Only bounded host and population overlays retain section bytes.
internal sealed partial class WorldEditSource(string identity, WorldDefinition? previous = null) {
    [SideTable(reason: "records the input digests and setup reads of a loaded source for the next edit")]
    private static readonly CodeDerivedTable<WorldDefinition, Receipt> Prepared = new();
    private sealed record Receipt(string Identity, Dictionary<string, byte[]> Members, WorldDocumentInputs Reads, Composition? Chain);

    // A compiled definition can have answered a draw before this process started recording its
    // reads. The source of those decisions and the cells they touched must still be read afresh.
    private static readonly WorldDocumentInputs Boot = WorldDocumentInputs.State | WorldDocumentInputs.Placements |
        WorldDocumentInputs.Of(WorldDocumentInput.Schema, WorldDocumentInput.Generators, WorldDocumentInput.Generation,
            WorldDocumentInput.Dynamics, WorldDocumentInput.Simulation, WorldDocumentInput.Bodies,
            WorldDocumentInput.Host, WorldDocumentInput.Shades, WorldDocumentInput.Render);

    private Dictionary<string, byte[]>? m_members;
    public WorldDefinition? Previous => previous;
    public WorldDocumentInputs ParseReads { get; set; }
    public bool Reused { get; private set; }
    public WorldDocumentReads.Recording Trace() => m_members is null ? default : WorldDocumentReads.BeginPreparation();

    public void Remember(WorldDefinition prepared, WorldDocumentInputs reads, bool overridden = false) {
        // A host override is local to the boot. A private stream has a different sampler on an
        // editing host. Neither installed value can stand in for a new source read.
        if (m_members is null || overridden || prepared.AuthoredState.Any(static row => row?.Draw?.PrivateStream == true)) { return; }
        Prepared.AddOrUpdate(prepared, new(identity, m_members, Boot | ParseReads | reads, m_chain));
    }

    public static void Carry(WorldDefinition source, WorldDefinition revision) {
        // Reload reconstruction shares equal rows from the earlier revision. It proves the target
        // pin, so the resulting model stands for the same source reading.
        if (Prepared.TryGetValue(source, out var receipt)) { Prepared.AddOrUpdate(revision, receipt); }
    }

    public bool Read(ReadOnlyMemory<byte> bytes, string sourceName, string? directory,
        [NotNullWhen(true)] out WorldDefinition? edited) {
        edited = null;
        if (bytes.Length < 4096 || WorldDefinitionFileSource.MembersOf(bytes.Span) is not { } members) { return false; }
        var current = new Dictionary<string, byte[]>(members.Length, StringComparer.Ordinal);
        foreach (var item in members) {
            if (!current.TryAdd(item.Name, SHA256.HashData(bytes.Span.Slice(item.Start, item.Length)))) { return false; }
        }
        m_members = current;
        m_chain = CompositionOf(bytes);
        if (previous is null || !Prepared.TryGetValue(previous, out var receipt) ||
            receipt.Identity != identity || directory != previous.DocumentDirectory) {
            return false;
        }

        return Replace(bytes, sourceName, directory, members, current, receipt, out edited);
    }

    private bool Replace(ReadOnlyMemory<byte> bytes, string sourceName, string? directory,
        WorldDefinitionFileSource.Member[] members, Dictionary<string, byte[]> current, Receipt receipt,
        [NotNullWhen(true)] out WorldDefinition? edited, Dictionary<string, byte[]>? overlays = null) {
        edited = null;
        if (previous is null) { return false; }
        // Ask the generated getter which inputs each changed member supplies, including split
        // sections like state. Extensions take the whole path. The strict root parser supplies
        // the same default for an omitted member as for a fresh load.
        bool Independent(string name) {
            if (!WorldDefinitionMembers.IsModelMember(name)) { return false; }
            _ = WorldDocumentReads.Record(() => WorldDocumentWalker.ReadMember(previous, name), out var inputs);
            return !inputs.IsEmpty && !inputs.Except(PolicySections).Overlaps(receipt.Reads);
        }
        var changes = new List<WorldDefinitionFileSource.Member>();
        var names = new List<string>();
        foreach (var item in members) {
            if (receipt.Members.TryGetValue(item.Name, out var old) && old.AsSpan().SequenceEqual(current[item.Name])) { continue; }
            if (!Independent(item.Name)) { return false; }
            names.Add(item.Name);
            changes.Add(item);
        }
        foreach (var name in receipt.Members.Keys) {
            if (current.ContainsKey(name)) { continue; }
            if (!Independent(name)) { return false; }
            names.Add(name);
        }
        if (names.Count == 0) { edited = previous; }
        else {
            var body = new byte[2 + changes.Sum(item => item.Start - item.KeyStart +
                (overlays?.GetValueOrDefault(item.Name)?.Length ?? item.Length) + 1)];
            var at = 1;
            body[0] = (byte)'{';
            foreach (var item in changes) {
                if (at > 1) { body[at++] = (byte)','; }
                var key = bytes.Span[item.KeyStart..item.Start];
                key.CopyTo(body.AsSpan(at));
                at += key.Length;
                var value = overlays?.GetValueOrDefault(item.Name) is { } merged ? merged.AsSpan() : bytes.Span.Slice(item.Start, item.Length);
                value.CopyTo(body.AsSpan(at));
                at += value.Length;
            }
            body[at++] = (byte)'}';
            // Keep the same strict root parser and refusal checks. A changed member that requires
            // another member (for instance, a state reference) takes the whole reading instead.
            if (!WorldDefinitionFileSource.TryParseDocument(body.AsMemory(0, at), sourceName, out var parsed, out _)) { return false; }
            var replacements = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var name in names) {
                var value = WorldDocumentWalker.ReadMember(parsed!, name);
                if (value is not null && WorldStateDocumentValues.HasReference(value)) { return false; }
                replacements.Add(name, value);
            }
            var candidate = WorldDefinitionMembers.With(previous, replacements, directory);
            var changed = WorldDocumentInputs.Changed(previous, candidate);
            if (changed.Except(PolicySections).Overlaps(receipt.Reads) || !SameSetup(previous, candidate, changed)) { return false; }
            edited = candidate;
        }
        Prepared.AddOrUpdate(edited, receipt with { Members = current, Chain = m_chain });
        WorldDocumentReads.Note(receipt.Reads);
        Reused = true;
        return true;
    }
}
