using Puck.Commands;
using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

public static partial class WorldAuthorityCheckpointCodec {
    // ---- the arena's interned key: its UTF-16 code units, which a safe name's validation reads back ----

    internal static void WriteArenaKey(WireWriter writer, CellName key) => writer.WriteUtf16String(value: key.Value);
    internal static CellName ReadArenaKey(ref WireReader reader, string field) {
        var spelling = reader.ReadUtf16String(field: field, maxBytes: ArenaKeyMaxBytes);
        var name = default(CellName);

        if (!reader.Failed && !CellName.TryParse(candidate: spelling, name: out name, reason: out var parseReason)) {
            reader.Fail(detail: $"{field} '{spelling}' is invalid: {parseReason}", refusal: WireRefusal.PayloadMalformed);
        }
        return name;
    }
    internal static int ArenaKeySize(CellName key) => WireRecordSupport.Utf16StringSize(value: key.Value);
    // A cell name has no length rule of its own; the arena that interns it holds at most its byte ceiling.
    private const int ArenaKeyMaxBytes = ((int)ArenaCapacity.MaxBytes);
    internal const int ArenaKeyMinimumBytes = sizeof(int);

    // A private draw table restored at a document edit or a reload: its installation counter and the sites it numbered,
    // every site named, numbered at most the counter and numbered once.
    internal static void CheckDrawPositions(ref WireReader reader, in WorldDrawPositions positions) {
        if (!positions.IsValid) {
            reader.Fail(detail: "invalid private draw installation table", refusal: WireRefusal.PayloadMalformed);
        }
    }

    // ---- the journal ----

    // A journal entry is a committed edit, with whether a replay played it and the private draws it consumed, or a
    // reload's source patch with the draw table it restored and its author.
    [WireRecord]
    private abstract partial record JournalWire {
        [WireRecord, WireTag(0)]
        public sealed partial record Edit([WireSent] ulong Tick, [WireSent] ulong EngineTick, [WireSent] bool Undone, [WireSent] WorldMutation Mutation, [WireSent] bool Played,
            [WireSent] MutationDrawHistory? DrawHistory, [WireSent] WorldMutation? Restore) : JournalWire;
        [WireRecord, WireTag(1)]
        public sealed partial record Reload([WireSent] ulong Tick, [WireSent] ulong EngineTick, [WireSent] bool Undone, [WireSent(Cap = MaxSectionBytes)] byte[] Patch,
            [WireSent] WorldDrawPositions? Positions, [WireSent] Principal Author) : JournalWire;
    }
    private static JournalWire ToWire(in WorldJournalEntry entry) => ((entry.ReloadPatch is { } patch)
        ? new JournalWire.Reload(Author: entry.Author, EngineTick: entry.EngineTick, Patch: patch, Positions: entry.ReloadDrawPositions, Tick: entry.Tick, Undone: entry.Undone)
        : new JournalWire.Edit(DrawHistory: entry.DrawHistory, EngineTick: entry.EngineTick, Mutation: entry.Mutation, Played: entry.Played, Restore: entry.Restore, Tick: entry.Tick, Undone: entry.Undone));
    internal static void WriteJournalEntry(WireWriter writer, WorldJournalEntry entry) => JournalWire.Write(writer: writer, value: ToWire(entry: in entry));
    internal static int JournalEntrySize(WorldJournalEntry entry) => JournalWire.Size(value: ToWire(entry: in entry));
    internal static WorldJournalEntry ReadJournalEntry(ref WireReader reader) => JournalWire.Read(reader: ref reader) switch {
        JournalWire.Reload reload => new WorldJournalEntry(tick: reload.Tick, engineTick: reload.EngineTick, reloadPatch: reload.Patch, positions: reload.Positions, author: reload.Author) { Undone = reload.Undone },
        JournalWire.Edit edit => new WorldJournalEntry(Tick: edit.Tick, EngineTick: edit.EngineTick, Mutation: edit.Mutation) { DrawHistory = edit.DrawHistory, Played = edit.Played, Restore = edit.Restore, Undone = edit.Undone },
        _ => default,
    };
    internal const int JournalEntryMinimumBytes = (1 + sizeof(ulong) + sizeof(ulong) + 1);

    // ---- the private draws one committed edit consumed ----

    // The draw words in the order the edit consumed them, and each site's cursor and masks before it, by installation.
    [WireRecord(Check = nameof(CheckDrawHistory))]
    private readonly partial record struct DrawHistoryWire(
        [WireSent(Cap = MaxServerSectionElements)] IReadOnlyList<PrivateDrawWord> Words,
        [WireSent(Cap = StateCapacity.MaxRows)] IReadOnlyList<MutationDrawHistory.Position> Positions) {
        private static void CheckDrawHistory(ref WireReader reader, in DrawHistoryWire history) {
            for (var index = 1; (!reader.Failed && (index < history.Positions.Count)); index++) {
                if (history.Positions[index - 1].Installation >= history.Positions[index].Installation) {
                    reader.Fail(detail: "private mutation positions are not in strictly ascending installation order", refusal: WireRefusal.PayloadMalformed);
                }
            }
        }
    }
    private static DrawHistoryWire ToWire(MutationDrawHistory? history) => ((history is null)
        ? new DrawHistoryWire(Positions: [], Words: [])
        : new DrawHistoryWire(Positions: history.Positions.Values.OrderBy(keySelector: static position => position.Installation).ToArray(), Words: history.Words));
    internal static void WriteDrawHistory(WireWriter writer, MutationDrawHistory? history) => DrawHistoryWire.Write(writer: writer, value: ToWire(history: history));
    internal static int DrawHistorySize(MutationDrawHistory? history) => DrawHistoryWire.Size(value: ToWire(history: history));
    // An edit that consumed no draw has no history.
    internal static MutationDrawHistory? ReadDrawHistory(ref WireReader reader) {
        var wire = DrawHistoryWire.Read(reader: ref reader);

        if (reader.Failed || (wire.Words.Count == 0)) { return null; }
        var history = new MutationDrawHistory();

        history.Words.AddRange(collection: wire.Words);
        foreach (var position in wire.Positions) { history.Positions.Add(key: position.Installation, value: position); }
        return history;
    }

    /// <summary>Encodes a committed mutation for the authority's durable recovery tail.</summary>
    /// <param name="entry">The committed journal entry.</param>
    /// <param name="encoded">The encoded tail entry on success.</param>
    /// <param name="reason">The refusal, or empty on success.</param>
    /// <returns><see langword="true"/> when the mutation encoded.</returns>
    public static bool TryEncodeJournalMutation(WorldJournalEntry entry, out WorldAuthorityJournalEntry encoded, out string reason) {
        encoded = default;
        // A private mutation is its mutation as a block, then its draw history; the mutation is encoded once, in place.
        var history = ((entry.DrawHistory is { Words.Count: > 0 } words) ? words : null);
        var writer = new WireWriter();
        var start = ((history is null) ? -1 : writer.BeginBlock());

        if (!WorldSubmissionCodec.TryWriteCommittedMutation(failure: out var failure, mutation: entry.Mutation, writer: writer)) {
            reason = failure.ToString();
            return false;
        }
        if (history is not null) {
            writer.EndBlock(start: start);
            WriteDrawHistory(writer, history);
        }
        encoded = new(entry.Tick, entry.EngineTick,
            history is null ? WorldAuthorityJournalEntryKind.Mutation : WorldAuthorityJournalEntryKind.PrivateMutation, writer.ToArray());
        reason = string.Empty;
        return true;
    }

    /// <summary>Decodes the authority's recovery inputs before the journaled mutation is applied.</summary>
    /// <param name="encoded">The encoded tail entry.</param>
    /// <param name="entry">The journal entry on success.</param>
    /// <param name="reason">The refusal, or empty on success.</param>
    /// <returns><see langword="true"/> when the entry decoded exactly.</returns>
    public static bool TryDecodeJournalMutation(WorldAuthorityJournalEntry encoded, out WorldJournalEntry entry, out string reason) {
        entry = default;
        var bytes = encoded.Encoded.Span;
        MutationDrawHistory? history = null;
        if (encoded.Kind == WorldAuthorityJournalEntryKind.PrivateMutation) {
            var reader = new WireReader(bytes);
            bytes = reader.ReadBlock("journal mutation", MaxSectionBytes);
            history = ReadDrawHistory(ref reader);
            if (!reader.TryFinish(out var failure) || history is null) {
                reason = $"invalid private mutation inputs: {failure}";
                return false;
            }
        } else if (encoded.Kind != WorldAuthorityJournalEntryKind.Mutation) {
            reason = "expected a committed mutation";
            return false;
        }
        if (!WorldSubmissionCodec.TryDecodeCommittedMutation(bytes, out var mutation, out var decodeFailure) || mutation is null) {
            reason = decodeFailure.ToString();
            return false;
        }
        entry = new(encoded.Tick, encoded.EngineTick, mutation) { DrawHistory = history };
        reason = string.Empty;
        return true;
    }

    // ---- server section ----

    // The server record, then its base document: a base byte-identical to the live document (every activation with no
    // journaled edit) is a flag alone. The writer starts at the documents' size and grows rather than being presized by
    // the record's sizer, which would serialize every journaled mutation's JSON a second time.
    private static byte[] EncodeServer(WorldServerCheckpoint section) {
        var baseIsDefinition = section.BaseDefinitionJson.AsSpan().SequenceEqual(other: section.DefinitionJson);
        var writer = new WireWriter(capacity: (section.DefinitionJson.Length + (baseIsDefinition ? 0 : section.BaseDefinitionJson.Length) + 4096));

        WorldServerCheckpoint.Write(writer: writer, value: section);
        writer.WriteBoolean(value: baseIsDefinition);
        if (!baseIsDefinition) { writer.WriteBlock(value: section.BaseDefinitionJson); }
        return writer.ToArray();
    }
    private static bool TryDecodeServer(byte[] bytes, string definitionHash, out string reason, out WorldServerCheckpoint section) {
        var reader = new WireReader(bytes: bytes);
        var decoded = WorldServerCheckpoint.Read(reader: ref reader);
        var baseIsDefinition = reader.ReadBoolean();
        var baseDefinitionJson = (baseIsDefinition ? [] : reader.ReadBlock(field: "server base definition", maxBytes: MaxSectionBytes));

        if (!reader.TryFinish(failure: out var failure)) {
            section = null!;
            reason = $"server section: {failure}";
            return false;
        }
        if (!string.Equals(a: WorldDefinitionFileSource.ComputeContentHash(content: decoded.DefinitionJson), b: definitionHash, comparisonType: StringComparison.Ordinal)) {
            section = null!;
            reason = "server section: server definition does not match the checkpoint's own content-address pin";
            return false;
        }
        section = (decoded with { BaseDefinitionJson = (baseIsDefinition ? decoded.DefinitionJson : baseDefinitionJson) });
        reason = string.Empty;
        return true;
    }
}
