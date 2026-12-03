using Puck.Commands;
using Puck.Maths;
using Puck.Networking;
using Puck.World.Protocol;
using System.Runtime.InteropServices;

namespace Puck.World.Server;

public static partial class WorldAuthorityCheckpointCodec {
    // The counted tables: a count, then the elements. The span forms are the one encoding of each; a list that is an
    // array takes its span, and any other list writes the same bytes an element at a time.
    internal static void WriteULongs(WireWriter writer, ReadOnlySpan<ulong> values) {
        writer.WriteArrayCount(count: values.Length);
        writer.WriteInt64s(values: MemoryMarshal.Cast<ulong, long>(span: values));
    }
    private static void WriteULongArray(WireWriter writer, IReadOnlyList<ulong> values) {
        if (values is ulong[] array) {
            WriteULongs(values: array, writer: writer);
        } else {
            writer.WriteArray(items: values, writeItem: static (w, v) => w.WriteUInt64(value: v));
        }
    }
    internal static ulong[] ReadULongArray(ref WireReader reader, string field) => reader.ReadArray(
        field: field,
        readItem: static (ref WireReader r) => r.ReadUInt64(),
        maximum: MaxCollectionCount
    );
    private static void WriteLongs(WireWriter writer, ReadOnlySpan<long> values) {
        writer.WriteArrayCount(count: values.Length);
        writer.WriteInt64s(values: values);
    }
    private static void WriteLongArray(WireWriter writer, IReadOnlyList<long> values) {
        if (values is long[] array) {
            WriteLongs(values: array, writer: writer);
        } else {
            writer.WriteArray(items: values, writeItem: static (w, v) => w.WriteInt64(value: v));
        }
    }
    internal static long[] ReadLongArray(ref WireReader reader, string field) => reader.ReadArray(
        field: field,
        readItem: static (ref WireReader r) => r.ReadInt64(),
        maximum: MaxCollectionCount
    );
    private static void WriteIntArray(WireWriter writer, IReadOnlyList<int> values) => writer.WriteArray(
        items: values,
        writeItem: static (w, v) => w.WriteInt32(value: v)
    );
    private static int[] ReadIntArray(ref WireReader reader, string field) => reader.ReadArray(
        field: field,
        readItem: static (ref WireReader r) => r.ReadInt32(),
        maximum: MaxCollectionCount
    );
    internal static void WriteBools(WireWriter writer, ReadOnlySpan<bool> values) {
        writer.WriteArrayCount(count: values.Length);
        writer.WriteBooleans(values: values);
    }
    private static void WriteBoolArray(WireWriter writer, IReadOnlyList<bool> values) {
        if (values is bool[] array) {
            WriteBools(values: array, writer: writer);
        } else {
            writer.WriteArray(items: values, writeItem: static (w, v) => w.WriteBoolean(value: v));
        }
    }
    internal static bool[] ReadBoolArray(ref WireReader reader, string field, int maximum = MaxCollectionCount) => reader.ReadArray(
        field: field,
        maximum: maximum,
        readItem: static (ref WireReader r) => r.ReadBoolean()
    );
    private static void WriteStringArray(WireWriter writer, IReadOnlyList<string> values) => writer.WriteArray(
        items: values,
        writeItem: static (w, v) => w.WriteString(value: v)
    );
    private static string[] ReadStringArray(ref WireReader reader, string field) => reader.ReadArray(
        field: field,
        readItem: (ref WireReader r) => r.ReadString(
            field: field,
            maxBytes: MaxStringBytes
        ),
        maximum: MaxCollectionCount
    );
    internal static void WriteFixeds(WireWriter writer, ReadOnlySpan<FixedQ4816> values) {
        writer.WriteArrayCount(count: values.Length);
        writer.WriteInt64s(values: MemoryMarshal.Cast<FixedQ4816, long>(span: values));
    }
    private static void WriteFixedArray(WireWriter writer, IReadOnlyList<FixedQ4816> values) {
        if (values is FixedQ4816[] array) {
            WriteFixeds(values: array, writer: writer);
        } else {
            writer.WriteArray(items: values, writeItem: static (w, v) => w.WriteFixed(value: v));
        }
    }
    internal static FixedQ4816[] ReadFixedArray(ref WireReader reader, string field) => reader.ReadArray(
        field: field,
        readItem: static (ref WireReader r) => r.ReadFixed(),
        maximum: MaxCollectionCount
    );
    // ---- shared leaf types ----

    // A principal that may be the world's own program, which is authority-local and forbidden on the live wire: a
    // flag, then the wire principal unless the flag names the program.
    internal static void WriteProgramOrPrincipal(WireWriter writer, Principal actor) {
        var program = (actor.Kind == PrincipalKind.World);

        writer.WriteBoolean(value: program);
        if (!program) {
            WorldWireCodec.WritePrincipal(
                principal: actor,
                writer: writer
            );
        }
    }
    internal static Principal ReadProgramOrPrincipal(ref WireReader reader) => (reader.ReadBoolean()
        ? Principal.World
        : WorldWireCodec.ReadPrincipal(reader: ref reader)
    );
    private static Grantee ReadCheckpointGrantee(ref WireReader reader) => (reader.ReadBoolean() ? Principal.World : WorldWireCodec.ReadGrantee(reader: ref reader));
    private static void WriteGrantee(WireWriter writer, Grantee grantee) {
        var program = ((grantee.Kind == GranteeKind.Principal) && (grantee.Principal == Principal.World));

        writer.WriteBoolean(value: program);
        if (program) { return; }
        WorldWireCodec.WriteGrantee(
            grantee: grantee,
            writer: writer
        );
    }
    private static void WritePeerEventEntry(WireWriter writer, WorldPeerEventEntry peer) {
        if (!WorldWireLeaves.TryWritePeerEventEntry(
            peer: peer,
            writer: writer
        )) {
            throw new InvalidOperationException(message: $"peer event entry {peer.Identity.Describe()} (source '{peer.Source}') has no live wire value");
        }
    }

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
            writeValue: static (w, v) => w.WriteInt32(value: v)
        );
        writer.WriteOptional(
            value: grant.EventBudget,
            writeValue: static (w, v) => w.WriteInt32(value: v)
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
            1 + (grant.Budget.HasValue ? sizeof(int) : 0) +
            1 + (grant.EventBudget.HasValue ? sizeof(int) : 0) +
            1 + (grant.KindMask.HasValue ? (2 * sizeof(ulong)) : 0));
    internal static WorldAdmissionGrant ReadAdmissionGrant(ref WireReader reader) {
        var capability = WorldWireCodec.ReadCapability(reader: ref reader);
        var subject = reader.ReadOptional(
            readValue: static (ref WireReader r) => WorldWireCodec.ReadSubject(reader: ref r)
        );
        var exclusive = reader.ReadBoolean();
        var budget = reader.ReadOptional(
            readValue: static (ref WireReader r) => ((ushort)r.ReadInt32())
        );
        var eventBudget = reader.ReadOptional(
            readValue: static (ref WireReader r) => ((ushort)r.ReadInt32())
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

    // Reuses the same leaf shape the "Grant"/"Revoke" tape entries already encode a WorldGrant with
    // (WorldSubmissionCodec.TryEncodeGrant/TryDecodeGrant) rather than re-deriving the field list here — the leaf
    // owns the definitive layout, this call site only frames the resulting bytes as one checkpoint block.
    private static void WriteWorldGrant(WireWriter writer, WorldGrant grant) {
        if (!WorldSubmissionCodec.TryEncodeGrant(
            bytes: out var bytes,
            failure: out var failure,
            grant: grant
        )) {
            throw new InvalidOperationException(message: $"checkpoint grant failed to encode — {failure}");
        }

        writer.WriteBlock(value: bytes);
    }
    private static WorldGrant ReadWorldGrant(ref WireReader reader) {
        var bytes = reader.ReadBlock(
            field: "grant",
            maxBytes: MaxSectionBytes
        );

        if (reader.Failed) {
            return default;
        }
        if (!WorldSubmissionCodec.TryDecodeGrant(
            bytes: bytes,
            failure: out var failure,
            grant: out var grant
        )) {
            reader.Fail(
                detail: $"grant: {failure}",
                refusal: WireRefusal.PayloadMalformed
            );

            return default;
        }

        return grant;
    }
    private static void WriteAdmissionVerdict(WireWriter writer, WorldAdmissionVerdict verdict) {
        writer.WriteString(value: verdict.IdentityDomain);
        writer.WriteString(value: verdict.IdentitySubject);
        WorldWireLeaves.WriteAdmissionTrust(writer: writer, trust: verdict.TrustIdentity);
        writer.WriteArray(
            items: verdict.Templates,
            writeItem: WriteAdmissionGrant
        );
        writer.WriteByte(value: ((byte)verdict.Tier));
    }
    private static WorldAdmissionVerdict ReadAdmissionVerdict(ref WireReader reader) {
        var domain = reader.ReadString(
            field: "verdict identity domain",
            maxBytes: MaxStringBytes
        );
        var subject = reader.ReadString(
            field: "verdict identity subject",
            maxBytes: MaxStringBytes
        );
        var trustIdentity = WorldWireLeaves.ReadAdmissionTrust(reader: ref reader);
        var templates = reader.ReadArray(
            field: "verdict templates",
            readItem: static (ref WireReader r) => ReadAdmissionGrant(reader: ref r),
            maximum: MaxCollectionCount
        );
        var tier = ((WorldDisclosureTier)reader.ReadByte());

        if (
            !reader.Failed &&
            !Enum.IsDefined(value: tier)
        ) {
            reader.Fail(
                detail: $"{nameof(WorldDisclosureTier)} wire value {((byte)tier)} is not declared",
                refusal: WireRefusal.EnumValueUnknown
            );
        }

        return WorldAdmissionVerdict.Restore(
            identityDomain: domain,
            identitySubject: subject,
            templates: templates,
            tier: tier,
            trustIdentity: trustIdentity
        );
    }

    // ---- leaf reuse: WorldSubmissionCodec's own mutation/rebuild/addon-lifecycle leaves ----

    private delegate bool TryEncodeLeaf<T>(T value, out byte[] bytes, out WorldCodecFailure failure);
    private delegate bool TryDecodeLeaf<T>(ReadOnlySpan<byte> bytes, out T? value, out WorldCodecFailure failure) where T : class;
}
