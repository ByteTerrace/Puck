using Puck.Abstractions.Machines;
using Puck.Commands;
using Puck.Networking;
using Puck.World.Protocol;
using Puck.Physics.Motion;

namespace Puck.World.Server;

public static partial class WorldAuthorityCheckpointCodec {
    private static void WriteArenaKey(WireWriter writer, CellName key) {
        var value = key.Value;
        var bytes = new byte[checked((value.Length * 2))];

        for (var index = 0; (index < value.Length); index++) {
            var codeUnit = value[index];

            bytes[(index * 2)] = unchecked((byte)codeUnit);
            bytes[((index * 2) + 1)] = unchecked((byte)(codeUnit >> 8));
        }

        writer.WriteBlock(value: bytes);
    }
    private static CellName ReadArenaKey(ref WireReader reader) {
        var bytes = reader.ReadBlock(
            field: "server arena key",
            maxBytes: ((int)ArenaCapacity.MaxBytes)
        );

        if (!reader.Failed && ((bytes.Length & 1) != 0)) {
            reader.Fail(
                detail: $"server arena key carries {bytes.Length} bytes, which is not a whole number of UTF-16 code units",
                refusal: WireRefusal.PayloadMalformed
            );
        }

        var characters = (reader.Failed ? [] : new char[(bytes.Length / 2)]);

        for (var index = 0; (index < characters.Length); index++) {
            characters[index] = unchecked((char)(bytes[(index * 2)] | (bytes[((index * 2) + 1)] << 8)));
        }

        var spelling = (reader.Failed ? string.Empty : new string(value: characters));
        var name = default(CellName);

        if (
            !reader.Failed &&
            !CellName.TryParse(
                candidate: spelling,
                name: out name,
                reason: out var parseReason
            )
        ) {
            reader.Fail(
                detail: $"server arena key '{spelling}' is invalid: {parseReason}",
                refusal: WireRefusal.PayloadMalformed
            );
        }

        return name;
    }
    private static void WriteRuleLatchEntry(WireWriter writer, WorldRuleLatchEntry entry) {
        writer.WriteString(value: entry.Rule);
        writer.WriteString(value: entry.Key);
        writer.WriteInt32(value: entry.Left);
        writer.WriteInt32(value: entry.Right);
        writer.WriteBoolean(value: entry.Held);
        writer.WriteInt64(value: entry.LeftGeneration);
        writer.WriteInt64(value: entry.RightGeneration);
    }
    private static WorldRuleLatchEntry ReadRuleLatchEntry(ref WireReader reader, string field) {
        var rule = reader.ReadString(
            field: $"{field} name",
            maxBytes: MaxStringBytes
        );
        var key = reader.ReadString(
            field: $"{field} key",
            maxBytes: MaxStringBytes
        );
        var left = reader.ReadInt32();
        var right = reader.ReadInt32();
        var held = reader.ReadBoolean();
        var leftGeneration = reader.ReadInt64();
        var rightGeneration = reader.ReadInt64();

        if ((leftGeneration < 0) || (rightGeneration < 0)) {
            reader.Fail(detail: $"{field} carries a negative pool generation", refusal: Puck.Networking.WireRefusal.PayloadMalformed);
        }

        return new WorldRuleLatchEntry(
            Held: held,
            Key: key,
            Left: left,
            LeftGeneration: leftGeneration,
            Right: right,
            RightGeneration: rightGeneration,
            Rule: rule
        );
    }
    private static void WriteIntentSubmission(WireWriter writer, IntentSubmission submission) {
        if (!WorldWireCodec.TryWriteIntentSubmission(
            submission: in submission,
            writer: writer
        )) {
            throw new InvalidOperationException(message: $"{nameof(PrincipalKind)}.{submission.Principal.Kind} has no live wire value");
        }
    }
    private static void WriteDocumentSubmission(WireWriter writer, WorldDocumentSubmission submission) {
        writer.WriteString(value: submission.SourceDocumentId);
        writer.WriteString(value: submission.OwnerDocumentId);
        writer.WriteUInt64(value: submission.Tick);
        writer.WriteString(value: submission.Slot);
        writer.WriteByte(value: ((byte)submission.Kind));
        writer.WriteByte(value: ((byte)submission.StorageKind));
        writer.WriteInt64(value: submission.Value);
        writer.WriteNullableString(value: submission.Text);
    }
    private static WorldDocumentSubmission ReadDocumentSubmission(ref WireReader reader) {
        var sourceDocumentId = reader.ReadString(
            field: "document submission source",
            maxBytes: MaxStringBytes
        );
        var ownerDocumentId = reader.ReadString(
            field: "document submission owner",
            maxBytes: MaxStringBytes
        );
        var tick = reader.ReadUInt64();
        var slot = reader.ReadString(
            field: "document submission slot",
            maxBytes: MaxStringBytes
        );
        var kind = ((WorldDocumentWriteKind)reader.ReadByte());

        if (
            !reader.Failed &&
            !Enum.IsDefined(value: kind)
        ) {
            reader.Fail(
                detail: $"{nameof(WorldDocumentWriteKind)} wire value {((byte)kind)} is not declared",
                refusal: WireRefusal.EnumValueUnknown
            );
        }

        var storageKind = ((ActionStateKind)reader.ReadByte());

        if (
            !reader.Failed &&
            !Enum.IsDefined(value: storageKind)
        ) {
            reader.Fail(
                detail: $"{nameof(ActionStateKind)} wire value {((byte)storageKind)} is not declared",
                refusal: WireRefusal.EnumValueUnknown
            );
        }

        var value = reader.ReadInt64();
        var text = reader.ReadNullableString(
            field: "document submission text",
            maxBytes: MaxStringBytes
        );

        return new WorldDocumentSubmission(
            Kind: kind,
            OwnerDocumentId: ownerDocumentId,
            Slot: slot,
            SourceDocumentId: sourceDocumentId,
            StorageKind: storageKind,
            Text: text,
            Tick: tick,
            Value: value
        );
    }
    private static void WriteDocumentReceipt(WireWriter writer, WorldDocumentSubmissionReceipt receipt) {
        WriteDocumentSubmission(
            writer: writer,
            submission: receipt.Submission
        );
        writer.WriteBoolean(value: receipt.Accepted);
        writer.WriteString(value: receipt.Reason);
        writer.WriteByte(value: ((byte)receipt.Durability));
    }
    private static WorldDocumentSubmissionReceipt ReadDocumentReceipt(ref WireReader reader) {
        var submission = ReadDocumentSubmission(reader: ref reader);
        var accepted = reader.ReadBoolean();
        var reasonText = reader.ReadString(
            field: "document receipt reason",
            maxBytes: MaxStringBytes
        );
        var durability = reader.ReadByte();

        if (!Enum.IsDefined(value: ((WorldWriteDurability)durability))) {
            throw new InvalidDataException(message: $"document receipt carries an unknown durability {durability}");
        }

        return new WorldDocumentSubmissionReceipt(
            Accepted: accepted,
            Durability: ((WorldWriteDurability)durability),
            Reason: reasonText,
            Submission: submission
        );
    }
    private static void WritePendingOp(WireWriter writer, WorldPendingOpCheckpoint op) {
        switch (op) {
            case WorldPendingOpCheckpoint.Mutate value:
                writer.WriteByte(value: 0);
                writer.WriteBlock(value: EncodeLeafBlock<WorldMutation>(
                    value: value.Mutation,
                    what: "pending mutation",
                    tryEncode: WorldSubmissionCodec.TryEncodeMutation
                ));
                writer.WriteInt32(value: value.ConnectionId);
                writer.WriteInt64(value: value.CorrelationId);
                writer.WriteInt64(value: value.SourceAddonInstanceId);
                writer.WriteUInt16(
                    value: value.ActOrdinal
                );
                break;
            case WorldPendingOpCheckpoint.Rebuild value:
                writer.WriteByte(value: 1);
                writer.WriteBlock(value: EncodeLeafBlock<WorldRebuildRequest>(
                    value: value.Request,
                    what: "pending rebuild",
                    tryEncode: WorldSubmissionCodec.TryEncodeRebuild
                ));
                WorldWireCodec.WritePrincipal(
                    writer: writer,
                    principal: value.Principal
                );
                writer.WriteInt32(value: value.ConnectionId);
                writer.WriteInt64(value: value.CorrelationId);
                writer.WriteNullableString(value: value.ExpectedContentHash);
                writer.WriteNullableString(value: value.PreparationFailure);
                break;
            case WorldPendingOpCheckpoint.Undo value:
                writer.WriteByte(value: 2);
                writer.WriteInt32(value: value.Count);
                WorldWireCodec.WritePrincipal(
                    writer: writer,
                    principal: value.Principal
                );
                writer.WriteInt32(value: value.ConnectionId);
                writer.WriteInt64(value: value.CorrelationId);
                writer.WriteBoolean(value: value.Redo);
                break;
            default:
                throw new InvalidOperationException(message: $"pending op '{op.GetType().Name}' has no wire discriminant");
        }
    }
    private static WorldPendingOpCheckpoint ReadPendingOp(ref WireReader reader) {
        var kind = reader.ReadByte();

        switch (kind) {
            case 0: {
                    var mutation = ReadLeafBlock<WorldMutation>(
                        field: "pending mutation",
                        reader: ref reader,
                        tryDecode: WorldSubmissionCodec.TryDecodeMutation
                    );
                    var connectionId = reader.ReadInt32();
                    var correlationId = reader.ReadInt64();
                    var sourceAddonInstanceId = reader.ReadInt64();
                    var actOrdinal = reader.ReadUInt16();

                    return new WorldPendingOpCheckpoint.Mutate(
                        ActOrdinal: actOrdinal,
                        ConnectionId: connectionId,
                        CorrelationId: correlationId,
                        Mutation: mutation!,
                        SourceAddonInstanceId: sourceAddonInstanceId
                    );
                }
            case 1: {
                    var request = ReadLeafBlock<WorldRebuildRequest>(
                        field: "pending rebuild",
                        reader: ref reader,
                        tryDecode: WorldSubmissionCodec.TryDecodeRebuild
                    );
                    var principal = WorldWireCodec.ReadPrincipal(reader: ref reader);
                    var connectionId = reader.ReadInt32();
                    var correlationId = reader.ReadInt64();
                    var expectedContentHash = reader.ReadNullableString(
                        field: "pending rebuild expected hash",
                        maxBytes: MaxStringBytes
                    );
                    var preparationFailure = reader.ReadNullableString(
                        field: "pending rebuild preparation failure",
                        maxBytes: MaxStringBytes
                    );

                    return new WorldPendingOpCheckpoint.Rebuild(
                        ConnectionId: connectionId,
                        CorrelationId: correlationId,
                        ExpectedContentHash: expectedContentHash,
                        PreparationFailure: preparationFailure,
                        Principal: principal,
                        Request: request!
                    );
                }
            case 2: {
                    var count = reader.ReadInt32();
                    var principal = WorldWireCodec.ReadPrincipal(reader: ref reader);
                    var connectionId = reader.ReadInt32();
                    var correlationId = reader.ReadInt64();
                    var redo = reader.ReadBoolean();

                    return new WorldPendingOpCheckpoint.Undo(
                        ConnectionId: connectionId,
                        CorrelationId: correlationId,
                        Count: count,
                        Principal: principal,
                        Redo: redo
                    );
                }
            default:
                if (!reader.Failed) {
                    reader.Fail(
                        detail: $"pending op discriminant {kind} is not declared",
                        refusal: WireRefusal.PayloadMalformed
                    );
                }

                return new WorldPendingOpCheckpoint.Undo(
                    ConnectionId: 0,
                    CorrelationId: 0,
                    Count: 0,
                    Principal: default
                );
        }
    }
    // ---- server section ----

    // A base origin names a loaded file only relative to the world's document directory, the root the restoring host
    // supplies, so a decoded file path is forward-slashed, not rooted, and never climbs out of that root. A store origin
    // resolves against nothing and is decoded as it was written.
    private static WorldBaseOrigin ReadBaseOrigin(ref WireReader reader) {
        var kind = reader.ReadByte();
        var source = WorldWireCodec.ReadRebuildOrigin(field: "server base origin", reader: ref reader);
        var depth = reader.ReadInt32();
        var loaded = (kind is ((byte)WorldBaseOriginKind.Load) or ((byte)WorldBaseOriginKind.Reload));

        if (
            !reader.Failed &&
            ((kind > ((byte)WorldBaseOriginKind.JournalFold)) ||
            (loaded != (source is not null)) ||
            ((source is WorldRebuildOrigin.File { Path: var path }) && ((path.Length == 0) || !WorldCheckpointPaths.IsRelativeUnderRoot(path: path))) ||
            (depth < 0))
        ) {
            reader.Fail(
                detail: $"server base origin (kind {kind}, '{source}', depth {depth}) is not a loaded file named under its root or a store",
                refusal: WireRefusal.PayloadMalformed
            );
        }

        return new WorldBaseOrigin(
            Depth: depth,
            Kind: ((WorldBaseOriginKind)kind),
            Source: source
        );
    }
    private static byte[] EncodeServer(WorldServerCheckpoint section) {
        var writer = new WireWriter();

        writer.WriteBlock(value: section.DefinitionJson);

        // A base byte-identical to the live document — every activation with no journaled edit — is written once.
        var baseIsDefinition = section.BaseDefinitionJson.AsSpan().SequenceEqual(other: section.DefinitionJson);

        writer.WriteBoolean(value: baseIsDefinition);

        if (!baseIsDefinition) {
            writer.WriteBlock(value: section.BaseDefinitionJson);
        }

        writer.WriteByte(value: ((byte)section.BaseOrigin.Kind));
        WorldWireCodec.WriteRebuildOrigin(
            origin: section.BaseOrigin.Source,
            writer: writer
        );
        writer.WriteInt32(value: section.BaseOrigin.Depth);
        WriteArena(writer: writer, arena: section.Arena);
        writer.WriteArray(items: (section.ScopedReplays ?? []), writeItem: WriteScopedReplay);
        writer.WriteOptionalClass(
            value: section.Undo,
            writeValue: WriteUndoHistory
        );
        writer.WriteArray(
            items: section.Journal,
            writeItem: static (w, entry) => {
                w.WriteUInt64(value: entry.Tick);
                w.WriteUInt64(value: entry.EngineTick);
                w.WriteBoolean(entry.Undone);
                w.WriteBoolean(entry.ReloadPatch is not null);
                if (entry.ReloadPatch is { } patch) {
                    w.WriteBlock(patch);
                    WriteDrawPositions(w, entry.ReloadDrawPositions);
                    WorldWireCodec.WritePrincipal(writer: w, principal: entry.Author);
                    return;
                }
                w.WriteBlock(value: EncodeLeafBlock<WorldMutation>(
                    tryEncode: WorldSubmissionCodec.TryEncodeCommittedMutation,
                    value: entry.Mutation,
                    what: "journal mutation"
                ));
                w.WriteBoolean(entry.Played);
                WriteDrawHistory(w, entry.DrawHistory);
            }
        );
        writer.WriteUInt64(value: section.LastCompletedTick);
        writer.WriteUInt64(value: section.LastCompletedEngineTicks);
        writer.WriteUInt64(value: section.LastStepTicks);
        WriteInputRuntime(writer, (section.Input ?? WorldInputRuntimeCheckpoint.Empty));
        writer.WriteArray(
            items: section.Intents,
            writeItem: WriteIntentSubmission
        );
        writer.WriteArray(items: section.RoutedInputs, writeItem: WriteRoutedInput);
        writer.WriteArray(items: section.FederatedInputs, writeItem: WorldWireLeaves.WriteFederatedInput);
        writer.WriteArray(
            items: section.Pending,
            writeItem: WritePendingOp
        );
        writer.WriteArray(
            items: section.RuleGateHeld,
            writeItem: WriteRuleLatchEntry
        );
        writer.WriteArray(
            items: section.RuleGroups,
            writeItem: static (w, row) => {
                w.WriteString(value: row.Group);
                w.WriteInt32(value: row.Step);
                w.WriteBoolean(value: row.Running);
                w.WriteBoolean(value: row.Breached);
            }
        );
        writer.WriteArray(
            items: section.Decisions,
            writeItem: static (w, s) => {
                w.WriteString(value: s.Rule); w.WriteInt32(value: s.Key); w.WriteInt32(value: s.Generation); w.WriteInt32(value: s.Selected);
                w.WriteBoolean(value: s.Evaluated); w.WriteBoolean(value: s.InterruptHeld);
                w.WriteUInt64(value: s.PeriodRemaining); w.WriteUInt64(value: s.CommitmentRemaining); w.WriteUInt64(value: s.RandomState);
                w.WriteUInt64(value: s.DrawCount); w.WriteUInt64(value: s.Reconsiderations); w.WriteInt64(value: s.LastScore);
                w.WriteInt32(value: s.Candidate); w.WriteInt32(value: s.CandidateGeneration);
            }
        );
        writer.WriteArray(
            items: section.InteractionGateHeld,
            writeItem: WriteRuleLatchEntry
        );
        writer.WriteOptional(
            value: section.LastDocumentReceipt,
            writeValue: WriteDocumentReceipt
        );
        writer.WriteInt32(value: section.SolidRevision);
        writer.WriteOptional(
            value: section.MusicClockElapsedTicks,
            writeValue: static (w, v) => w.WriteUInt64(value: v)
        );
        writer.WriteArray(
            items: section.MachineBindings,
            writeItem: static (w, entry) => {
                w.WriteString(value: entry.Machine);
                w.WriteString(value: entry.Binding);
                w.WriteUInt64(value: entry.State.Generation);
                w.WriteByte(value: ((byte)entry.State.Status));
                w.WriteOptional(
                    value: entry.State.LastValue,
                    writeValue: static (v, value) => v.WriteInt64(value: value)
                );
                w.WriteNullableString(value: entry.State.Reason);
            }
        );
        writer.WriteNullableString(value: section.AuthorityIdentity);
        WriteDrawPositions(writer, section.DrawPositions);
        WriteDrawPositions(writer, section.BaseDrawPositions);
        writer.WriteNullableString(section.SourceContentHash);
        writer.WriteBlock(section.SourceRevisionPatch ?? []);

        return writer.ToArray();
    }
    private static void WriteDrawHistory(WireWriter w, MutationDrawHistory? history) {
        w.WriteArray(history?.Words ?? [], WorldReplaySnapshot.WritePrivateWord);
        w.WriteArray(history?.Positions.Values.OrderBy(p => p.Installation).ToArray() ?? [], static (v, position) => {
            v.WriteInt64(position.Installation);
            v.WriteInt64(position.Cursor);
            v.WriteArray(position.Masks ?? [], static (m, bits) => {
                m.WriteUInt64(bits.Word0); m.WriteUInt64(bits.Word1); m.WriteUInt64(bits.Word2); m.WriteUInt64(bits.Word3);
            });
        });
    }

    private static MutationDrawHistory? ReadDrawHistory(ref WireReader r) {
        var words = r.ReadArray("private mutation inputs", WorldReplaySnapshot.ReadPrivateWord, MaxCollectionCount);
        var starts = r.ReadArray("private mutation positions", static (ref WireReader v) => new MutationDrawHistory.Position(
            v.ReadInt64(), v.ReadInt64(), v.ReadArray("private mutation masks", static (ref WireReader m) =>
                new ClosedBitset256(m.ReadUInt64(), m.ReadUInt64(), m.ReadUInt64(), m.ReadUInt64()), MaxCollectionCount)), MaxCollectionCount);
        var history = words.Length == 0 ? null : new MutationDrawHistory();
        history?.Words.AddRange(words);
        foreach (var start in starts) {
            if (start.Installation <= 0 || start.Cursor < 0 || history?.Positions.TryAdd(start.Installation, start) != true) {
                r.Fail(WireRefusal.PayloadMalformed, "invalid private mutation position");
            }
        }
        return history;
    }

    /// <summary>Encodes a committed mutation for the authority's durable recovery tail.</summary>
    public static bool TryEncodeJournalMutation(WorldJournalEntry entry, out WorldAuthorityJournalEntry encoded, out string reason) {
        encoded = default;
        if (!WorldSubmissionCodec.TryEncodeCommittedMutation(entry.Mutation, out var bytes, out var failure)) {
            reason = failure.ToString();
            return false;
        }
        var kind = WorldAuthorityJournalEntryKind.Mutation;
        if (entry.DrawHistory is { Words.Count: > 0 } history) {
            var writer = new WireWriter();
            writer.WriteBlock(bytes);
            WriteDrawHistory(writer, history);
            bytes = writer.ToArray();
            kind = WorldAuthorityJournalEntryKind.PrivateMutation;
        }
        encoded = new(entry.Tick, entry.EngineTick, bytes, kind);
        reason = string.Empty;
        return true;
    }

    /// <summary>Decodes the authority's recovery inputs before the journaled mutation is applied.</summary>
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

    private static void WriteDrawPositions(WireWriter writer, WorldDrawPositions? positions) =>
        writer.WriteOptionalClass(positions, static (w, p) => {
            w.WriteInt64(p.Last);
            w.WriteArray(p.Sites.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray(), static (v, pair) => {
                v.WriteString(pair.Key);
                v.WriteInt64(pair.Value);
            });
        });

    private static WorldDrawPositions? ReadDrawPositions(ref WireReader reader) => reader.ReadOptionalClass(static (ref WireReader r) => {
        var last = r.ReadInt64();
        var sites = r.ReadArray(field: "private draw sites", maximum: MaxCollectionCount, readItem: static (ref WireReader v) =>
            KeyValuePair.Create(v.ReadString("private draw site"), v.ReadInt64()));
        var byName = new Dictionary<string, long>(StringComparer.Ordinal);
        var positions = new WorldDrawPositions(last, byName);
        if (sites.Any(site => !byName.TryAdd(site.Key, site.Value)) || !positions.IsValid) {
            r.Fail(WireRefusal.PayloadMalformed, "invalid private draw installation table");
        }
        return positions;
    });

    private static bool TryDecodeServer(byte[] bytes, string definitionHash, out string reason, out WorldServerCheckpoint section) => TryDecodeSection(
        bytes: bytes,
        name: "server",
        read: (ref WireReader reader) => ReadServer(definitionHash, ref reader),
        reason: out reason,
        section: out section
    );
    private static WorldServerCheckpoint ReadServer(string definitionHash, ref WireReader reader) {
        var definitionJson = reader.ReadBlock(
            field: "server definition",
            maxBytes: MaxSectionBytes
        );

        if (
            !reader.Failed &&
            !string.Equals(
            a: WorldDefinitionFileSource.ComputeContentHash(content: definitionJson),
            b: definitionHash,
            comparisonType: StringComparison.Ordinal
        )
        ) {
            reader.Fail(
                detail: "server definition does not match the checkpoint's own content-address pin",
                refusal: WireRefusal.PayloadMalformed
            );
        }

        var baseDefinitionJson = (reader.ReadBoolean()
            ? definitionJson
            : reader.ReadBlock(
                field: "server base definition",
                maxBytes: MaxSectionBytes
            ));

        var baseOrigin = ReadBaseOrigin(reader: ref reader);
        var arena = ReadArena(reader: ref reader);
        var scopedReplays = reader.ReadArray(field: "scoped replays", maximum: MaxCollectionCount, readItem: ReadScopedReplay);
        var undo = reader.ReadOptionalClass(
            readValue: ReadUndoHistory
        );
        var journal = reader.ReadArray(
            field: "server journal",
            readItem: static (ref WireReader r) => {
                var tick = r.ReadUInt64();
                var engineTick = r.ReadUInt64();
                var undone = r.ReadBoolean();
                if (r.ReadBoolean()) {
                    var patch = r.ReadBlock("journal reload patch", MaxSectionBytes);
                    var positions = ReadDrawPositions(ref r);
                    return new WorldJournalEntry(tick, engineTick, patch, positions, author: WorldWireCodec.ReadPrincipal(reader: ref r)) { Undone = undone };
                }
                var mutation = ReadLeafBlock<WorldMutation>(
                    field: "journal mutation",
                    reader: ref r,
                    tryDecode: WorldSubmissionCodec.TryDecodeCommittedMutation
                );

                var played = r.ReadBoolean();
                return new WorldJournalEntry(tick, engineTick, mutation!) { Played = played, Undone = undone, DrawHistory = ReadDrawHistory(ref r) };
            },
            maximum: MaxCollectionCount
        );
        var lastCompletedTick = reader.ReadUInt64();
        var lastCompletedEngineTicks = reader.ReadUInt64();
        var lastStepTicks = reader.ReadUInt64();
        var inputRuntime = ReadInputRuntime(reader: ref reader);
        var intents = reader.ReadArray(
            field: "server intents",
            readItem: static (ref WireReader r) => WorldWireCodec.ReadIntentSubmission(reader: ref r),
            maximum: MaxCollectionCount
        );
        var routedInputs = reader.ReadArray(field: "server routed input", maximum: MaxCollectionCount, readItem: ReadRoutedInput);
        var federatedInputs = reader.ReadArray(field: "server federated input", maximum: WorldBodiesLimits.IndexLimit, readItem: WorldWireLeaves.ReadFederatedInput);
        var pending = reader.ReadArray(
            field: "server pending",
            readItem: static (ref WireReader r) => ReadPendingOp(reader: ref r),
            maximum: MaxCollectionCount
        );
        var ruleGateHeld = reader.ReadArray(
            field: "server rule gate held",
            readItem: static (ref WireReader r) => ReadRuleLatchEntry(
                field: "rule gate",
                reader: ref r
            ),
            maximum: MaxCollectionCount
        );
        var ruleGroups = reader.ReadArray(
            field: "server rule groups",
            readItem: static (ref WireReader r) => new WorldRuleGroupEntry(
                Group: r.ReadString(
                    field: "rule group name",
                    maxBytes: MaxStringBytes
                ),
                Step: r.ReadInt32(),
                Running: r.ReadBoolean(),
                Breached: r.ReadBoolean()
            ),
            maximum: MaxCollectionCount
        );
        var decisions = reader.ReadArray(
            field: "server decisions",
            readItem: static (ref WireReader r) => new WorldDecisionCheckpoint(
                r.ReadString(
                    field: "decision rule",
                    maxBytes: MaxStringBytes
                ),
                r.ReadInt32(),
                r.ReadInt32(),
                r.ReadInt32(),
                r.ReadBoolean(),
                r.ReadBoolean(),
                r.ReadUInt64(),
                r.ReadUInt64(),
                r.ReadUInt64(),
                r.ReadUInt64(),
                r.ReadUInt64(),
                r.ReadInt64(),
                r.ReadInt32(),
                r.ReadInt32()
            ),
            maximum: MaxCollectionCount
        );
        var interactionGateHeld = reader.ReadArray(
            field: "server interaction gate held",
            readItem: static (ref WireReader r) => ReadRuleLatchEntry(
                field: "interaction gate",
                reader: ref r
            ),
            maximum: MaxCollectionCount
        );
        var lastDocumentReceipt = reader.ReadOptional(
            readValue: static (ref WireReader r) => ReadDocumentReceipt(reader: ref r)
        );
        var solidRevision = reader.ReadInt32();
        var musicClockElapsedTicks = reader.ReadOptional(
            readValue: static (ref WireReader r) => r.ReadUInt64()
        );
        var machineBindings = reader.ReadArray(
            field: "server machine bindings",
            readItem: static (ref WireReader r) => {
                var machine = r.ReadRequiredString(
                    field: "machine binding machine",
                    maxBytes: MaxStringBytes
                );
                var binding = r.ReadRequiredString(
                    field: "machine binding name",
                    maxBytes: MaxStringBytes
                );
                var generation = r.ReadUInt64();
                var status = ((MachineAccessStatus)r.ReadByte());

                if (!Enum.IsDefined(value: status)) {
                    r.Fail(
                        detail: "machine binding status is unknown",
                        refusal: WireRefusal.EnumValueUnknown
                    );
                }

                var lastValue = r.ReadOptional(
                    readValue: static (ref WireReader v) => v.ReadInt64()
                );
                var reason = r.ReadNullableString(
                    field: "machine binding reason",
                    maxBytes: MaxStringBytes
                );

                return new WorldMachineBindingEntry(
                    Binding: binding,
                    Machine: machine,
                    State: new WorldMachineBindingState(
                        Generation: generation,
                        LastValue: lastValue,
                        Reason: reason,
                        Status: status
                    )
                );
            },
            maximum: MaxCollectionCount
        );

        // One encoding per memo: strictly ascending by machine, then binding, so equal servers write equal bytes and a
        // repeated binding cannot name two outcomes.
        for (var index = 1; (!reader.Failed && (index < machineBindings.Length)); index++) {
            if (WorldServer.CompareBindingOrder(left: machineBindings[(index - 1)], right: machineBindings[index]) >= 0) {
                reader.Fail(
                    detail: $"server machine binding '{machineBindings[index].Machine}.{machineBindings[index].Binding}' is out of binding order",
                    refusal: WireRefusal.PayloadMalformed
                );
            }
        }

        var authorityIdentity = reader.ReadNullableString(
            field: "server authority identity",
            maxBytes: MaxStringBytes
        );

        var positions = ReadDrawPositions(ref reader);
        var basePositions = ReadDrawPositions(ref reader);
        var sourceContentHash = reader.ReadNullableString("source revision content hash", MaxStringBytes);
        var sourceRevisionPatch = reader.ReadBlock("source revision patch", MaxSectionBytes);
        return new WorldServerCheckpoint(
            DrawPositions: positions, BaseDrawPositions: basePositions,
            Arena: arena,
            AuthorityIdentity: authorityIdentity,
            BaseDefinitionJson: baseDefinitionJson,
            BaseOrigin: baseOrigin,
            Decisions: decisions,
            DefinitionJson: definitionJson,
            FederatedInputs: federatedInputs,
            Input: inputRuntime,
            Intents: intents,
            InteractionGateHeld: interactionGateHeld,
            Journal: journal,
            LastCompletedEngineTicks: lastCompletedEngineTicks,
            LastCompletedTick: lastCompletedTick,
            LastDocumentReceipt: lastDocumentReceipt,
            LastStepTicks: lastStepTicks,
            MachineBindings: machineBindings,
            MusicClockElapsedTicks: musicClockElapsedTicks,
            Pending: pending,
            RoutedInputs: routedInputs,
            RuleGateHeld: ruleGateHeld,
            RuleGroups: ruleGroups,
            ScopedReplays: scopedReplays,
            SolidRevision: solidRevision,
            SourceContentHash: sourceContentHash,
            SourceRevisionPatch: sourceRevisionPatch.Length == 0 ? null : sourceRevisionPatch,
            Undo: undo
        );
    }
}
