using Puck.Commands;
using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

public static partial class WorldAuthorityCheckpointCodec {
    // ---- the checkpoint's principal and grantee ----

    // The world's own program is authority-local: it holds grant rows and authorizes scripted input in a checkpoint,
    // but the live wire refuses it. A checkpoint principal or grantee is therefore a tag, then the wire value only
    // when the tag says it is one; an empty principal (a timer slot no actor holds) is its own tag.
    private const byte NoPrincipalTag = 0;
    private const byte ProgramTag = 1;
    private const byte WireValueTag = 2;

    private static byte ReadLocalTag(ref WireReader reader, string field, bool admitsNone) {
        var tag = reader.ReadByte();

        if (!reader.Failed && ((tag > WireValueTag) || (!admitsNone && (tag == NoPrincipalTag)))) {
            reader.Fail(detail: $"{field} carries principal tag {tag}, which is not declared", refusal: WireRefusal.EnumValueUnknown);
        }
        return tag;
    }
    private static byte PrincipalTag(Principal principal) => ((principal == default)
        ? NoPrincipalTag
        : ((principal.Kind == PrincipalKind.World) ? ProgramTag : WireValueTag));
    internal static void WriteCheckpointPrincipal(WireWriter writer, Principal principal) {
        var tag = PrincipalTag(principal: principal);

        writer.WriteByte(value: tag);
        if (tag == WireValueTag) { WorldWireCodec.WritePrincipal(principal: principal, writer: writer); }
    }
    internal static Principal ReadCheckpointPrincipal(ref WireReader reader, string field) => ReadLocalTag(admitsNone: true, field: field, reader: ref reader) switch {
        WireValueTag => WorldWireCodec.ReadPrincipal(reader: ref reader),
        ProgramTag => Principal.World,
        _ => default,
    };
    internal static int CheckpointPrincipalSize(Principal principal) =>
        (1 + ((PrincipalTag(principal: principal) == WireValueTag) ? WorldWireCodec.PrincipalSize(principal: principal) : 0));
    private static bool IsProgram(Grantee grantee) => ((grantee.Kind == GranteeKind.Principal) && (grantee.Principal == Principal.World));
    internal static void WriteCheckpointGrantee(WireWriter writer, Grantee grantee) {
        var program = IsProgram(grantee: grantee);

        writer.WriteByte(value: (program ? ProgramTag : WireValueTag));
        if (!program) { WorldWireCodec.WriteGrantee(grantee: grantee, writer: writer); }
    }
    internal static Grantee ReadCheckpointGrantee(ref WireReader reader, string field) => ((ReadLocalTag(admitsNone: false, field: field, reader: ref reader) == ProgramTag)
        ? Principal.World
        : WorldWireCodec.ReadGrantee(reader: ref reader));
    internal static int CheckpointGranteeSize(Grantee grantee) => (1 + (IsProgram(grantee: grantee) ? 0 : WorldWireCodec.GranteeSize(grantee: grantee)));

    // ---- admission ----

    internal static void WriteAdmissionGrant(WireWriter writer, WorldAdmissionGrant grant) {
        WorldWireCodec.WriteCapability(
            capability: grant.Capability,
            writer: writer
        );
        writer.WriteOptional(
            value: grant.Subject,
            writeValue: WorldWireCodec.WriteSubject
        );
        writer.WriteBoolean(value: grant.Exclusive);
        writer.WriteOptional(
            value: grant.Budget,
            writeValue: static (w, v) => w.WriteUInt16(value: v)
        );
        writer.WriteOptional(
            value: grant.EventBudget,
            writeValue: static (w, v) => w.WriteUInt16(value: v)
        );
        writer.WriteOptional(
            value: grant.KindMask,
            writeValue: static (w, v) => w.WriteUInt128(
                value: v.Bits
            )
        );
    }
    internal static int AdmissionGrantSize(WorldAdmissionGrant grant) =>
        (WorldWireCodec.CapabilitySize(capability: grant.Capability) +
            1 + ((grant.Subject is { } subject) ? WorldWireCodec.SubjectSize(subject: subject) : 0) +
            1 +
            1 + (grant.Budget.HasValue ? sizeof(ushort) : 0) +
            1 + (grant.EventBudget.HasValue ? sizeof(ushort) : 0) +
            1 + (grant.KindMask.HasValue ? (2 * sizeof(ulong)) : 0));
    internal static WorldAdmissionGrant ReadAdmissionGrant(ref WireReader reader) {
        var capability = WorldWireCodec.ReadCapability(reader: ref reader);
        var subject = reader.ReadOptional(
            readValue: static (ref WireReader r) => WorldWireCodec.ReadSubject(reader: ref r)
        );
        var exclusive = reader.ReadBoolean();
        var budget = reader.ReadOptional(
            readValue: static (ref WireReader r) => r.ReadUInt16()
        );
        var eventBudget = reader.ReadOptional(
            readValue: static (ref WireReader r) => r.ReadUInt16()
        );
        var kindMask = reader.ReadOptional(
            readValue: static (ref WireReader r) => new MutationKindMask(Bits: r.ReadUInt128())
        );

        return new WorldAdmissionGrant(
            Budget: budget,
            Capability: capability,
            EventBudget: eventBudget,
            Exclusive: exclusive,
            KindMask: kindMask,
            Subject: subject
        );
    }

    internal static int AdmissionVerdictSize(WorldAdmissionVerdict verdict) {
        var bytes = (WireRecordSupport.StringSize(value: verdict.IdentityDomain) + WireRecordSupport.StringSize(value: verdict.IdentitySubject) +
            1 + ((verdict.TrustIdentity is { } trust) ? WorldAdmissionTrustIdentity.Size(value: trust) : 0) + sizeof(int) + 1);

        foreach (var template in verdict.Templates) { bytes += AdmissionGrantSize(grant: template); }
        return bytes;
    }
    internal const int AdmissionVerdictMinimumBytes = (sizeof(ushort) + sizeof(ushort) + 1 + sizeof(int) + 1);
    internal static void WriteAdmissionVerdict(WireWriter writer, WorldAdmissionVerdict verdict) {
        writer.WriteString(value: verdict.IdentityDomain);
        writer.WriteString(value: verdict.IdentitySubject);
        writer.WriteOptionalClass(value: verdict.TrustIdentity, writeValue: static (w, trust) => WorldAdmissionTrustIdentity.Write(writer: w, value: trust));
        writer.WriteArray(
            items: verdict.Templates,
            writeItem: WriteAdmissionGrant
        );
        writer.WriteByte(value: ((byte)verdict.Tier));
    }
    internal static WorldAdmissionVerdict ReadAdmissionVerdict(ref WireReader reader) {
        var domain = reader.ReadString(
            field: "verdict identity domain",
            maxBytes: MaxStringBytes
        );
        var subject = reader.ReadString(
            field: "verdict identity subject",
            maxBytes: MaxStringBytes
        );
        var trustIdentity = reader.ReadOptionalClass(readValue: static (ref WireReader r) => WorldAdmissionTrustIdentity.Read(reader: ref r));
        var templates = reader.ReadArray(
            field: "verdict templates",
            readItem: static (ref WireReader r) => ReadAdmissionGrant(reader: ref r),
            maximum: WorldGrantsCheckpoint.MaxRows
        );
        var tier = WorldWireLeaves.ReadDisclosureTier(reader: ref reader);

        return WorldAdmissionVerdict.Restore(
            identityDomain: domain,
            identitySubject: subject,
            templates: templates,
            tier: tier,
            trustIdentity: trustIdentity
        );
    }

    // ---- WorldSubmissionCodec's own leaves, each a length-prefixed block ----

    private delegate bool TryEncodeLeaf<T>(T value, out byte[] bytes, out WorldCodecFailure failure);
    private delegate bool TryDecodeLeaf<T>(ReadOnlySpan<byte> bytes, out T? value, out WorldCodecFailure failure) where T : class;

    private static byte[] EncodeLeafBlock<T>(T value, string what, TryEncodeLeaf<T> tryEncode) {
        if (!tryEncode(value, out var bytes, out var failure)) {
            throw new InvalidOperationException(message: $"{what} failed to encode — {failure}");
        }
        return bytes;
    }
    private static T ReadLeafBlock<T>(ref WireReader reader, string field, TryDecodeLeaf<T> tryDecode) where T : class {
        var bytes = reader.ReadBlock(field: field, maxBytes: MaxSectionBytes);

        if (reader.Failed) { return null!; }
        if (!tryDecode(bytes, out var value, out var failure)) {
            reader.Fail(detail: $"{field}: {failure}", refusal: WireRefusal.PayloadMalformed);
            return null!;
        }
        return value!;
    }
    private static int LeafBlockSize<T>(T value, string what, TryEncodeLeaf<T> tryEncode) => (sizeof(int) + EncodeLeafBlock(tryEncode: tryEncode, value: value, what: what).Length);
    // The fewest bytes a block leaf takes: its length prefix.
    internal const int LeafBlockMinimumBytes = sizeof(int);

    // A committed mutation, as the journal and a scope's inputs hold it: the trusted-storage form, which admits the
    // world's own actor.
    internal static void WriteCommittedMutation(WireWriter writer, WorldMutation mutation) =>
        writer.WriteBlock(value: EncodeLeafBlock(tryEncode: WorldSubmissionCodec.TryEncodeCommittedMutation, value: mutation, what: "committed mutation"));
    internal static WorldMutation ReadCommittedMutation(ref WireReader reader, string field) => ReadLeafBlock<WorldMutation>(field: field, reader: ref reader, tryDecode: WorldSubmissionCodec.TryDecodeCommittedMutation);
    internal static int CommittedMutationSize(WorldMutation mutation) => LeafBlockSize(tryEncode: WorldSubmissionCodec.TryEncodeCommittedMutation, value: mutation, what: "committed mutation");
    // A buffered external submission keeps the live actor restriction.
    internal static void WriteSubmittedMutation(WireWriter writer, WorldMutation mutation) =>
        writer.WriteBlock(value: EncodeLeafBlock(tryEncode: WorldSubmissionCodec.TryEncodeMutation, value: mutation, what: "pending mutation"));
    internal static WorldMutation ReadSubmittedMutation(ref WireReader reader, string field) => ReadLeafBlock<WorldMutation>(field: field, reader: ref reader, tryDecode: WorldSubmissionCodec.TryDecodeMutation);
    internal static int SubmittedMutationSize(WorldMutation mutation) => LeafBlockSize(tryEncode: WorldSubmissionCodec.TryEncodeMutation, value: mutation, what: "pending mutation");
    internal static void WriteRebuildRequest(WireWriter writer, WorldRebuildRequest request) =>
        writer.WriteBlock(value: EncodeLeafBlock(tryEncode: WorldSubmissionCodec.TryEncodeRebuild, value: request, what: "pending rebuild"));
    internal static WorldRebuildRequest ReadRebuildRequest(ref WireReader reader, string field) => ReadLeafBlock<WorldRebuildRequest>(field: field, reader: ref reader, tryDecode: WorldSubmissionCodec.TryDecodeRebuild);
    internal static int RebuildRequestSize(WorldRebuildRequest request) => LeafBlockSize(tryEncode: WorldSubmissionCodec.TryEncodeRebuild, value: request, what: "pending rebuild");
    internal static void WriteCommand(WireWriter writer, WorldCommand command) =>
        writer.WriteBlock(value: EncodeLeafBlock(tryEncode: WorldSubmissionCodec.TryEncodeCommand, value: command, what: "scope command"));
    internal static WorldCommand ReadCommand(ref WireReader reader, string field) => ReadLeafBlock<WorldCommand>(field: field, reader: ref reader, tryDecode: WorldSubmissionCodec.TryDecodeCommand);
    internal static int CommandSize(WorldCommand command) => LeafBlockSize(tryEncode: WorldSubmissionCodec.TryEncodeCommand, value: command, what: "scope command");

    // An admitted intent: the live wire's own submission leaf.
    internal static void WriteIntentSubmission(WireWriter writer, IntentSubmission submission) {
        if (!WorldWireCodec.TryWriteIntentSubmission(submission: in submission, writer: writer)) {
            throw new InvalidOperationException(message: $"{nameof(PrincipalKind)}.{submission.Principal.Kind} has no live wire value");
        }
    }
    internal static IntentSubmission ReadIntentSubmission(ref WireReader reader) => WorldWireCodec.ReadIntentSubmission(reader: ref reader);
    internal static int IntentSubmissionSize(IntentSubmission submission) => WireRecordSupport.MeasuredSize(value: submission, write: WriteIntentSubmission);
}
