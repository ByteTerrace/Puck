using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>Encodes and decodes a full <see cref="WorldAuthorityCheckpoint"/> over the same bounded
/// <see cref="WireWriter"/>/<see cref="WireReader"/> discipline every peer decoder in this engine follows: a
/// <c>"PCKP"</c> magic, a fail-closed <c>u16</c> version (refuses any value other than the current one by name — a checkpoint
/// carries no compat path), a <c>sha256-64</c> content pin of the whole framed body, then that body — itself a
/// <c>sha256-64</c> pin of the captured definition JSON followed by the checkpoint sections in the record's
/// own declared order, each its own length-prefixed block. Journal entries and a buffered
/// <see cref="WorldPendingOpCheckpoint.Mutate"/> op reuse <see cref="WorldSubmissionCodec"/>'s own mutation leaf.
/// Committed journal entries permit the canonical world actor through the trusted-storage entry point; pending
/// external submissions retain the live actor restriction. Every embedded document (the definition, the base definition, an escrow lease's destination definition)
/// is written verbatim as the capture serialized it — this codec never re-serializes a document itself; the server
/// section's documents are <see cref="WorldServerCheckpoint.DocumentBytes"/> — and a base byte-identical to the
/// definition is written once, behind a flag. Every read is bounded; every decoder — the outer envelope, the body, and each of the
/// sections — asks its own <see cref="WireReader.TryFinish"/> exactly once, so a truncated or trailing-byte payload
/// refuses by name at the scope that actually owns the leftover bytes.</summary>
public static partial class WorldAuthorityCheckpointCodec {
    // "PCKP" — Puck Checkpoint.
    private const uint Magic = 0x504B4350U;

    /// <summary>The admission bound for a variable-length authority collection.</summary>
    public const int MaxCollectionCount = 1_000_000;

    private const int MaxHashChars = 128;

    /// <summary>The shared admission bound for an ordinary checkpoint section.</summary>
    public const int MaxSectionBytes = ((64 * 1024) * 1024);

    // Version 5 bounded the complete body, including the server section and every other section, to MaxSectionBytes.
    // Version 6 adds at most one arena's MaxBytes-charged key ledger: its two bytes per UTF-16 code unit plus four
    // framing bytes per name fit inside the table's more conservative 96 + 2*length charge. Doubling the old bounds
    // therefore admits every previously readable body plus the complete ledger without opening an unbounded read.
    private const int MaxServerSectionBytes = (2 * MaxSectionBytes);
    private const int MaxCheckpointBodyBytes = (2 * MaxSectionBytes);
    private const int MaxStringBytes = WireLimits.MaxStringBytes;

    /// <summary>The largest encoded checkpoint this codec writes or reads: the body bound plus the envelope that frames
    /// it (magic, version, the length-prefixed body pin, and the body's length prefix). Storage that holds checkpoints
    /// sizes its per-blob budget from this, never from a separate number.</summary>
    public const int MaxEncodedBytes = (MaxCheckpointBodyBytes + sizeof(uint) + sizeof(ushort) + sizeof(ushort) + MaxHashChars + sizeof(int));

    /// <summary>The one envelope version this codec writes and reads. An envelope of any other version is refused
    /// before its payload is read; there is no compatibility reader. Raise it whenever the envelope or body layout
    /// changes, and never reuse an earlier value.</summary>
    public const ushort SupportedVersion = 50;

    /// <summary>Encodes a full checkpoint.</summary>
    /// <param name="checkpoint">The checkpoint to encode.</param>
    /// <returns>The encoded blob.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="checkpoint"/> is <see langword="null"/>.</exception>
    public static byte[] Encode(WorldAuthorityCheckpoint checkpoint) {
        ArgumentNullException.ThrowIfNull(argument: checkpoint);

        var body = new WireWriter();

        body.WriteString(value: WorldDefinitionFileSource.ComputeContentHash(content: checkpoint.Server.DefinitionJson));
        WriteSection(body, EncodeServer(section: checkpoint.Server), MaxServerSectionBytes);
        WriteSection(body, WireRecordSupport.Encode(value: checkpoint.Population), MaxSectionBytes);
        WriteSection(body, WireRecordSupport.Encode(value: checkpoint.Grants), MaxSectionBytes);
        WriteSection(body, WireRecordSupport.Encode(value: checkpoint.Escrow), MaxSectionBytes);
        WriteSection(body, WireRecordSupport.Encode(value: checkpoint.InputHold), MaxSectionBytes);
        WriteSection(body, WireRecordSupport.Encode(value: checkpoint.EventFeed), MaxSectionBytes);
        WriteSection(body, WireRecordSupport.Encode(value: checkpoint.HostRow), MaxSectionBytes);
        WriteSection(body, WireRecordSupport.Encode(value: new FieldsSection(Regions: (checkpoint.Fields ?? []))), MaxSectionBytes);
        WriteSection(body, EncodeSearch(section: (checkpoint.Search ?? ArenaSearchCheckpoint.Empty)), MaxSectionBytes);
        WriteSection(body, WireRecordSupport.Encode(value: (checkpoint.BoardEnforcement ?? WorldBoardEnforcementCheckpoint.Empty)), MaxSectionBytes);
        WriteSection(body, WireRecordSupport.Encode(value: (checkpoint.Machines ?? WorldMachineHostCheckpoint.Empty)), MaxSectionBytes);
        WriteSection(body, (checkpoint.Addons ?? []), MaxSectionBytes);

        var bodyBytes = body.ToArray();

        if (bodyBytes.Length > MaxCheckpointBodyBytes) { throw new InvalidDataException(message: "Authority checkpoint exceeds the body byte limit."); }
        var writer = new WireWriter();

        writer.WriteUInt32(value: Magic);
        writer.WriteUInt16(
            value: SupportedVersion
        );
        // A whole-body content pin, over everything the envelope frames — the per-section decoders below also pin
        // the definition specifically (by its own sha256-64), but a corruption landing outside the definition bytes
        // (a section's own field, a length prefix, a discriminant) has no other structural reason to be caught, so
        // this is what makes a single-bit flip anywhere in the payload refuse by name rather than silently decoding
        // a different value.
        writer.WriteString(value: WorldDefinitionFileSource.ComputeContentHash(content: bodyBytes));
        writer.WriteBlock(value: bodyBytes);

        return writer.ToArray();
    }

    private static void WriteSection(WireWriter writer, byte[] bytes, int limit) {
        if (bytes.Length > limit) { throw new InvalidDataException(message: "Authority checkpoint exceeds a section byte limit."); }
        writer.WriteBlock(value: bytes);
    }

    // A section whose hand-written reader its conversion to a record has not yet replaced.
    private delegate TSection SectionReader<out TSection>(ref WireReader reader);

    private static bool TryDecodeSection<TSection>(byte[] bytes, string name, SectionReader<TSection> read, out string reason, out TSection section) where TSection : class? {
        var reader = new WireReader(bytes: bytes);
        var decoded = read(reader: ref reader);

        if (!reader.TryFinish(failure: out var failure)) {
            section = null!;
            reason = $"{name} section: {failure}";
            return false;
        }
        section = decoded;
        reason = string.Empty;
        return true;
    }

    // The one end-of-section discipline: reads a section's record, then asks the reader for its single TryFinish, so
    // a truncated or trailing-byte section refuses by the section's name.
    internal static bool TryDecodeSection<TSection>(byte[] bytes, string name, out string reason, out TSection section) where TSection : IWireRecord<TSection> {
        var reader = new WireReader(bytes: bytes);
        var decoded = TSection.Read(reader: ref reader);

        if (!reader.TryFinish(failure: out var failure)) {
            section = default!;
            reason = $"{name} section: {failure}";

            return false;
        }

        section = decoded;
        reason = string.Empty;

        return true;
    }

    /// <summary>Decodes a full checkpoint.</summary>
    /// <param name="bytes">The encoded blob.</param>
    /// <param name="checkpoint">The decoded checkpoint on success.</param>
    /// <param name="reason">The one-line refusal reason, or empty on success.</param>
    /// <param name="documentDirectory">The captured definition's asset directory, when its paths are relative.</param>
    /// <returns><see langword="true"/> when the blob decoded exactly.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> bytes, out WorldAuthorityCheckpoint? checkpoint, out string reason, string? documentDirectory = null) {
        checkpoint = null;

        var reader = new WireReader(bytes: bytes);
        var magic = reader.ReadUInt32();

        if (
            !reader.Failed &&
            (magic != Magic)
        ) {
            reader.Fail(
                detail: $"checkpoint magic {magic:x8} is not the checkpoint magic",
                refusal: WireRefusal.PayloadMalformed
            );
        }

        var version = reader.ReadUInt16();

        if (
            !reader.Failed &&
            (version != SupportedVersion)
        ) {
            reader.Fail(
                detail: $"CheckpointVersionUnsupported: checkpoint version {version} is not the supported version {SupportedVersion}",
                refusal: WireRefusal.PayloadMalformed
            );
        }

        var bodyHash = reader.ReadRequiredString(
            field: "body hash",
            maxBytes: MaxHashChars
        );
        var bodyBytes = reader.ReadBlock(
            field: "checkpoint body",
            maxBytes: MaxCheckpointBodyBytes
        );

        if (!reader.TryFinish(failure: out var outerFailure)) {
            reason = $"checkpoint envelope: {outerFailure}";

            return false;
        }

        if (!string.Equals(
            a: WorldDefinitionFileSource.ComputeContentHash(content: bodyBytes),
            b: bodyHash,
            comparisonType: StringComparison.Ordinal
        )) {
            reason = "checkpoint body does not match its own content-address pin";

            return false;
        }

        var body = new WireReader(bytes: bodyBytes);
        var definitionHash = body.ReadRequiredString(
            field: "definition hash",
            maxBytes: MaxHashChars
        );
        var serverBytes = body.ReadBlock(
            field: "server section",
            maxBytes: MaxServerSectionBytes
        );
        var populationBytes = body.ReadBlock(
            field: "population section",
            maxBytes: MaxSectionBytes
        );
        var grantsBytes = body.ReadBlock(
            field: "grants section",
            maxBytes: MaxSectionBytes
        );
        var escrowBytes = body.ReadBlock(
            field: "escrow section",
            maxBytes: MaxSectionBytes
        );
        var inputHoldBytes = body.ReadBlock(
            field: "input hold section",
            maxBytes: MaxSectionBytes
        );
        var eventFeedBytes = body.ReadBlock(
            field: "event feed section",
            maxBytes: MaxSectionBytes
        );
        var hostRowBytes = body.ReadBlock(
            field: "host row section",
            maxBytes: MaxSectionBytes
        );
        var fieldsBytes = body.ReadBlock(
            field: "fields section",
            maxBytes: MaxSectionBytes
        );
        var searchBytes = body.ReadBlock(
            field: "search section",
            maxBytes: MaxSectionBytes
        );
        var boardEnforcementBytes = body.ReadBlock(
            field: "board enforcement section",
            maxBytes: MaxSectionBytes
        );
        var machineBytes = body.ReadBlock(
            field: "machine section",
            maxBytes: MaxSectionBytes
        );
        var addonBytes = body.ReadBlock(field: "addon section", maxBytes: MaxSectionBytes);

        if (!body.TryFinish(failure: out var bodyFailure)) {
            reason = $"checkpoint body: {bodyFailure}";

            return false;
        }

        if (!TryDecodeServer(
            bytes: serverBytes,
            definitionHash: definitionHash,
            reason: out reason,
            section: out var server
        )) {
            return false;
        }

        try {
            _ = WorldDefinitionSerialization.Deserialize(documentDirectory: documentDirectory, utf8Json: server.DefinitionJson);
        } catch (Exception exception) when ((exception is ArgumentException or InvalidDataException or NotSupportedException)) {
            reason = $"server section: definition failed to parse — {exception.Message.ReplaceLineEndings(replacementText: " ")}";

            return false;
        }


        if (!TryDecodeSection(bytes: populationBytes, name: "population", reason: out reason, section: out WorldPopulationCheckpoint population)) {
            return false;
        }
        if (!TryDecodeSection(bytes: grantsBytes, name: "grants", reason: out reason, section: out WorldGrantsCheckpoint grants)) {
            return false;
        }
        if (!TryDecodeSection(bytes: escrowBytes, name: "escrow", reason: out reason, section: out WorldTransferEscrowCheckpoint escrow)) {
            return false;
        }
        if (!TryDecodeSection(bytes: inputHoldBytes, name: "input hold", reason: out reason, section: out WorldInputHoldCheckpoint inputHold)) {
            return false;
        }
        if (!TryDecodeSection(bytes: eventFeedBytes, name: "event feed", reason: out reason, section: out WorldEventFeedCheckpoint eventFeed)) {
            return false;
        }
        if (!TryDecodeSection(bytes: hostRowBytes, name: "host row", reason: out reason, section: out WorldAuthorityHostRowCheckpoint hostRow)) {
            return false;
        }

        if (!TryDecodeSection(bytes: fieldsBytes, name: "fields", reason: out reason, section: out FieldsSection fields)) {
            return false;
        }
        if (!TryDecodeSearch(
            bytes: searchBytes,
            reason: out reason,
            section: out var search
        )) {
            return false;
        }
        if (!TryDecodeSection(bytes: boardEnforcementBytes, name: "board enforcement", reason: out reason, section: out WorldBoardEnforcementCheckpoint boardEnforcement)) {
            return false;
        }

        if (!TryDecodeSection(bytes: machineBytes, name: "machine", reason: out reason, section: out WorldMachineHostCheckpoint machines)) { return false; }

        checkpoint = new WorldAuthorityCheckpoint(
            BoardEnforcement: boardEnforcement,
            Escrow: escrow,
            EventFeed: eventFeed,
            Fields: fields.Regions,
            Grants: grants,
            HostRow: hostRow,
            InputHold: inputHold,
            Machines: machines,
            Addons: ((addonBytes.Length == 0) ? null : addonBytes),
            Population: population,
            Search: search,
            Server: server
        );
        reason = string.Empty;

        return true;
    }

    // The fields section: every physical region's lattice image, empty when the definition declares none.
    [WireRecord]
    private readonly partial record struct FieldsSection([WireSent(Cap = StateCapacity.MaxRows)] IReadOnlyList<WorldFieldRegionCheckpoint> Regions);

    // ---- shared primitive helpers ----

    private static byte[] EncodeLeafBlock<T>(T value, string what, TryEncodeLeaf<T> tryEncode) {
        if (!tryEncode(
            value,
            out var bytes,
            out var failure
        )) {
            throw new InvalidOperationException(message: $"{what} failed to encode — {failure}");
        }

        return bytes;
    }
    private static T? ReadLeafBlock<T>(ref WireReader reader, string field, TryDecodeLeaf<T> tryDecode) where T : class {
        var bytes = reader.ReadBlock(
            field: field,
            maxBytes: MaxSectionBytes
        );

        if (reader.Failed) {
            return null;
        }
        if (!tryDecode(
            bytes,
            out var value,
            out var failure
        )) {
            reader.Fail(
                detail: $"{field}: {failure}",
                refusal: WireRefusal.PayloadMalformed
            );

            return null;
        }

        return value;
    }
    // ---- server section leaves ----

}
