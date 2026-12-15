using Puck.Networking;

namespace Puck.World.Protocol;

/// <summary>What one authority journal entry records.</summary>
public enum WorldAuthorityJournalEntryKind : byte {
    /// <summary>A committed document mutation, encoded by the committed-mutation codec.</summary>
    Mutation = 0,

    /// <summary>A crossing record the authority wrote ahead of a crossing step, encoded by the crossing-log
    /// codec.</summary>
    Crossing = 1,

    /// <summary>A committed mutation with its authority-only private inputs and starting positions.</summary>
    PrivateMutation = 2,
}
/// <summary>One authority journal entry — opaque encoded bytes (a committed mutation or a crossing record, opaque to
/// the store) plus the simulation tick and engine tick it was recorded at. The two clocks are independent:
/// <see cref="Tick"/> is the simulation-tick coordinate a replayed Cycle epoch rebases against,
/// <see cref="EngineTick"/> the engine-tick coordinate a replayed Advance epoch rebases against — never derived from
/// one another at any simulation rate.</summary>
/// <param name="Tick">The simulation tick the entry was recorded at.</param>
/// <param name="EngineTick">The engine tick the entry was recorded at.</param>
/// <param name="Encoded">The entry's own encoded bytes.</param>
/// <param name="Kind">What the entry records.</param>
[WireRecord]
public readonly partial record struct WorldAuthorityJournalEntry(
    [WireSent] ulong Tick,
    [WireSent] ulong EngineTick,
    [WireSent] WorldAuthorityJournalEntryKind Kind,
    [WireSent(Cap = WorldAuthorityStoreWireCodec.MaxEntryBytes)] ReadOnlyMemory<byte> Encoded
) {
    /// <summary>Initializes a committed document mutation entry.</summary>
    /// <param name="Tick">The simulation tick.</param>
    /// <param name="EngineTick">The engine tick.</param>
    /// <param name="Encoded">The committed mutation.</param>
    public WorldAuthorityJournalEntry(ulong Tick, ulong EngineTick, ReadOnlyMemory<byte> Encoded)
        : this(Tick, EngineTick, WorldAuthorityJournalEntryKind.Mutation, Encoded) { }
}
/// <summary>Encodes and decodes the journal segment <c>Puck.World.Server.WorldAuthorityBlobStore</c> writes beside the
/// checkpoint blob and names from its authority root: one segment's sequence of entries. It uses the same bounded
/// <see cref="WireWriter"/>/<see cref="WireReader"/> discipline every peer decoder in this engine follows; its
/// magic-and-version pair refuses a foreign or future blob by name rather than misreading it.</summary>
public static partial class WorldAuthorityStoreWireCodec {
    // "PJNL" — Puck Journal.
    private const uint JournalMagic = 0x4C4E4A50U;
    // Raise it whenever the segment layout changes; never reuse an earlier value.
    private const ushort JournalVersion = 4;
    /// <summary>Largest payload one journal entry can carry.</summary>
    public const int MaxEntryBytes = ((8 * 1024) * 1024);

    // The header has its own read check so an incompatible journal is refused before decoding any entries.
    [WireRecord(Check = nameof(CheckHeader))]
    private readonly partial record struct Header([WireSent] uint Magic, [WireSent] uint Version) {
        private static void CheckHeader(ref WireReader reader, in Header header) {
            if (header.Magic != JournalMagic) {
                reader.Fail(WireRefusal.PayloadMalformed, $"journal magic {header.Magic:x8} is not the journal magic");
            } else if (header.Version != JournalVersion) {
                reader.Fail(WireRefusal.PayloadMalformed, $"journal version {header.Version} is not the supported version {JournalVersion}");
            }
        }
    }

    // In addition to this format bound the generated reader checks that every entry fits before allocation.
    private const int MaxEntries = int.MaxValue / (2 * sizeof(ulong) + sizeof(byte) + sizeof(int));

    [WireRecord(Check = nameof(CheckSegment))]
    private readonly partial record struct Segment(
        [WireSent] Header Format,
        [WireSent] long PreviousSequence,
        [WireSent(Cap = 80)] string? PreviousHash,
        [WireSent(Cap = MaxEntries)] IReadOnlyList<WorldAuthorityJournalEntry> Entries
    ) {
        private static void CheckSegment(ref WireReader reader, in Segment segment) {
            if (segment.PreviousSequence < 0 || ((segment.PreviousSequence == 0) != (segment.PreviousHash is null))) {
                reader.Fail(WireRefusal.PayloadMalformed, "journal predecessor is invalid");
            } else if (segment.Entries.Count == 0) {
                reader.Fail(WireRefusal.PayloadMalformed, "journal segment contains no entries");
            }
        }
    }

    /// <summary>Encodes one journal segment's whole entry sequence.</summary>
    /// <param name="entries">The entries, in append order.</param>
    /// <param name="previousSequence">Storage sequence of the preceding segment, or zero for the first.</param>
    /// <param name="previousHash">Content pin of the preceding segment, or null for the first.</param>
    /// <returns>The segment's raw bytes.</returns>
    public static byte[] EncodeJournalSegment(IReadOnlyList<WorldAuthorityJournalEntry> entries, long previousSequence = 0, string? previousHash = null) {
        ArgumentOutOfRangeException.ThrowIfNegative(previousSequence);
        return WireRecordSupport.Encode(new Segment(new Header(JournalMagic, JournalVersion), previousSequence, previousHash, entries));
    }
    /// <summary>Decodes one journal segment's whole entry sequence.</summary>
    /// <param name="bytes">The segment's raw bytes.</param>
    /// <param name="entries">The decoded entries on success.</param>
    /// <param name="previousSequence">Storage sequence of the preceding segment.</param>
    /// <param name="previousHash">Content pin of the preceding segment.</param>
    /// <param name="reason">The one-line refusal reason, or empty on success.</param>
    /// <returns><see langword="true"/> when the page decoded exactly.</returns>
    public static bool TryDecodeJournalSegment(ReadOnlySpan<byte> bytes, out IReadOnlyList<WorldAuthorityJournalEntry> entries, out long previousSequence, out string? previousHash, out string reason) {
        if (!WireRecordSupport.TryDecode(bytes, out Segment segment, out var failure)) {
            previousSequence = 0;
            previousHash = null;
            entries = [];
            reason = failure.ToString();
            return false;
        }
        previousSequence = segment.PreviousSequence;
        previousHash = segment.PreviousHash;
        entries = segment.Entries;
        reason = string.Empty;

        return true;
    }
}
