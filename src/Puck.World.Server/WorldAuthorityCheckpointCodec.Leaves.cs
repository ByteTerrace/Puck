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
    // A grantee that may be the world's own program, which holds rows in the checkpoint's grant tables but is forbidden
    // on the live wire: a flag, then the wire grantee unless the flag names the program.
    internal static Grantee ReadCheckpointGrantee(ref WireReader reader) => (reader.ReadBoolean() ? Principal.World : WorldWireCodec.ReadGrantee(reader: ref reader));
    internal static void WriteCheckpointGrantee(WireWriter writer, Grantee grantee) {
        var program = IsProgram(grantee: grantee);

        writer.WriteBoolean(value: program);
        if (program) { return; }
        WorldWireCodec.WriteGrantee(
            grantee: grantee,
            writer: writer
        );
    }
    internal static int CheckpointGranteeSize(Grantee grantee) => (1 + (IsProgram(grantee: grantee) ? 0 : WorldWireCodec.GranteeSize(grantee: grantee)));
    private static bool IsProgram(Grantee grantee) => ((grantee.Kind == GranteeKind.Principal) && (grantee.Principal == Principal.World));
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

    // ---- leaf reuse: WorldSubmissionCodec's own mutation/rebuild/addon-lifecycle leaves ----

    private delegate bool TryEncodeLeaf<T>(T value, out byte[] bytes, out WorldCodecFailure failure);
    private delegate bool TryDecodeLeaf<T>(ReadOnlySpan<byte> bytes, out T? value, out WorldCodecFailure failure) where T : class;
}
