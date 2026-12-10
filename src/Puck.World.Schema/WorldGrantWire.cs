using Puck.Commands;
using Puck.Networking;

namespace Puck.World.Protocol;

/// <summary>The wire forms of the grant vocabulary: <see cref="Principal"/>, <see cref="Grantee"/>,
/// <see cref="GrantSubject"/>, <see cref="WorldCapability"/>, <see cref="WorldSection"/>,
/// <see cref="WorldChannelSelection"/> and the two masks a grant row carries, with the byte each enum crosses on. They
/// live beside the types they encode so a record of this assembly (<see cref="WorldGrant"/>,
/// <see cref="WorldAdmissionGrant"/>, <see cref="WorldAdmissionVerdict"/>) is generated from its declaration, and every
/// codec above it (the submission wire, the replay tape, the authority checkpoint, the federation frames) reads and
/// writes these values through the one layout.</summary>
/// <remarks>A read never throws: an undeclared byte latches <see cref="WireRefusal.EnumValueUnknown"/> on the reader.
/// A write of a value with no wire byte throws <see cref="WorldWireEncodeException"/>, a host bug rather than data.
/// No codec derives a byte from an enum's declaration ordinal, which would reorder on a member insertion, except
/// <see cref="WorldSection"/>, whose ordinal is validated rather than assumed.</remarks>
public static class WorldGrantWire {
    /// <summary>The bytes <see cref="WritePrincipal"/> writes for a principal with no name: the kind byte, the index,
    /// the generation and the name's presence byte.</summary>
    public const int PrincipalMinimumBytes = (1 + sizeof(int) + sizeof(int) + 1);
    /// <summary>The fewest bytes <see cref="WriteSubject"/> writes: the kind byte, a section byte and the id's presence
    /// byte.</summary>
    public const int SubjectMinimumBytes = 3;
    /// <summary>The bytes <see cref="WriteChannelSelection"/> writes for a selection that names no channel: the count
    /// and the register bank.</summary>
    public const int ChannelSelectionMinimumBytes = (sizeof(int) + sizeof(ulong));

    // ---- the byte each enum crosses on: each TryFromWire maps a wire byte back to its value and each TryToWire a value
    // to its byte, returning false for a byte or value the table does not name ----

    /// <summary>Maps a wire byte back to its <see cref="WorldCapability"/>.</summary>
    /// <param name="wire">The wire byte.</param>
    /// <param name="value">The capability, on success.</param>
    /// <returns><see langword="true"/> when <paramref name="wire"/> names a capability.</returns>
    public static bool TryFromWire(byte wire, out WorldCapability value) {
        value = wire switch {
            0 => WorldCapability.Drive, 1 => WorldCapability.Observe, 2 => WorldCapability.Control,
            3 => WorldCapability.Mutate, 4 => WorldCapability.Edit, 5 => WorldCapability.Operate,
            _ => default,
        };
        return (wire <= 5);
    }
    /// <summary>Maps a <see cref="WorldCapability"/> to its wire byte.</summary>
    /// <param name="value">The capability.</param>
    /// <param name="wire">The wire byte, on success.</param>
    /// <returns><see langword="true"/> when <paramref name="value"/> has a wire value.</returns>
    public static bool TryToWire(WorldCapability value, out byte wire) {
        wire = value switch {
            WorldCapability.Drive => 0, WorldCapability.Observe => 1, WorldCapability.Control => 2,
            WorldCapability.Mutate => 3, WorldCapability.Edit => 4, WorldCapability.Operate => 5,
            _ => byte.MaxValue,
        };
        return (wire != byte.MaxValue);
    }
    /// <summary>Maps a wire byte back to its live <see cref="PrincipalKind"/>.</summary>
    /// <param name="wire">The wire byte.</param>
    /// <param name="value">The principal kind, on success.</param>
    /// <returns><see langword="true"/> when <paramref name="wire"/> names a live principal kind.</returns>
    public static bool TryFromWire(byte wire, out PrincipalKind value) {
        value = wire switch {
            0 => PrincipalKind.Console, 1 => PrincipalKind.Seat, 2 => PrincipalKind.Addon, 3 => PrincipalKind.Peer,
            4 => PrincipalKind.Session, _ => default,
        };
        return (wire <= 4);
    }
    /// <summary>Maps a <see cref="PrincipalKind"/> to its wire byte. <see cref="PrincipalKind.World"/> has no live wire
    /// value (the world's own program is stamped structurally, never carried on a submission), and
    /// <see cref="PrincipalKind.Unspecified"/> is no identity.</summary>
    /// <param name="value">The principal kind.</param>
    /// <param name="wire">The wire byte, on success.</param>
    /// <returns><see langword="true"/> when <paramref name="value"/> has a live wire value.</returns>
    public static bool TryToWire(PrincipalKind value, out byte wire) {
        wire = value switch {
            PrincipalKind.Console => 0, PrincipalKind.Seat => 1, PrincipalKind.Addon => 2, PrincipalKind.Peer => 3,
            PrincipalKind.Session => 4, _ => byte.MaxValue,
        };
        return (wire != byte.MaxValue);
    }
    // Document has no live wire value: a document's grant row is read off the owning document by the cross-document
    // write-back channel, never held in the runtime table.
    private static bool TryFromWire(byte wire, out GranteeKind value) {
        value = ((wire == 1) ? GranteeKind.Group : GranteeKind.Principal);
        return (wire <= 1);
    }
    private static bool TryToWire(GranteeKind value, out byte wire) {
        wire = value switch { GranteeKind.Principal => 0, GranteeKind.Group => 1, _ => byte.MaxValue };
        return (wire != byte.MaxValue);
    }
    private static bool TryFromWire(byte wire, out GrantSubjectKind value) {
        value = wire switch {
            0 => GrantSubjectKind.All, 1 => GrantSubjectKind.Body, 2 => GrantSubjectKind.Screen, 3 => GrantSubjectKind.Section,
            4 => GrantSubjectKind.Composition, 5 => GrantSubjectKind.State, 6 => GrantSubjectKind.Region, 7 => GrantSubjectKind.Seat,
            8 => GrantSubjectKind.Creation, 9 => GrantSubjectKind.Placement, 10 => GrantSubjectKind.Adjacency,
            11 => GrantSubjectKind.Machine, 12 => GrantSubjectKind.History, 13 => GrantSubjectKind.Inhabitant, _ => default,
        };
        return (wire <= 13);
    }
    private static bool TryToWire(GrantSubjectKind value, out byte wire) {
        wire = value switch {
            GrantSubjectKind.All => 0, GrantSubjectKind.Body => 1, GrantSubjectKind.Screen => 2, GrantSubjectKind.Section => 3,
            GrantSubjectKind.Composition => 4, GrantSubjectKind.State => 5, GrantSubjectKind.Region => 6, GrantSubjectKind.Seat => 7,
            GrantSubjectKind.Creation => 8, GrantSubjectKind.Placement => 9, GrantSubjectKind.Adjacency => 10,
            GrantSubjectKind.Machine => 11, GrantSubjectKind.History => 12, GrantSubjectKind.Inhabitant => 13, _ => byte.MaxValue,
        };
        return (wire != byte.MaxValue);
    }
    /// <summary>Maps a wire byte back to its <see cref="WorldSection"/>: its own declaration ordinal, validated.</summary>
    /// <param name="wire">The wire byte.</param>
    /// <param name="value">The section, on success.</param>
    /// <returns><see langword="true"/> when <paramref name="wire"/> names a declared member.</returns>
    public static bool TryFromWire(byte wire, out WorldSection value) {
        value = ((WorldSection)wire);
        return Enum.IsDefined(value: value);
    }
    /// <summary>Maps a <see cref="WorldSection"/> to its wire byte: its own declaration ordinal, validated.</summary>
    /// <param name="value">The section.</param>
    /// <param name="wire">The wire byte, on success.</param>
    /// <returns><see langword="true"/> when <paramref name="value"/> is a declared member.</returns>
    public static bool TryToWire(WorldSection value, out byte wire) {
        wire = ((byte)value);
        return Enum.IsDefined(value: value);
    }

    /// <summary>Maps a wire byte back to its enum value.</summary>
    /// <typeparam name="T">The enum.</typeparam>
    /// <param name="wire">The wire byte.</param>
    /// <param name="value">The value, on success.</param>
    /// <returns><see langword="true"/> when <paramref name="wire"/> names a declared value.</returns>
    public delegate bool TryFromWireTag<T>(byte wire, out T value);

    /// <summary>Reads one tag byte through its table: the one enum read every world binary codec shares.</summary>
    /// <typeparam name="T">The enum.</typeparam>
    /// <param name="reader">The reader.</param>
    /// <param name="fromWire">The table mapping a byte back to its value.</param>
    /// <returns>The value; an undeclared byte latches <see cref="WireRefusal.EnumValueUnknown"/> naming the type.</returns>
    public static T ReadTag<T>(ref WireReader reader, TryFromWireTag<T> fromWire) where T : struct, Enum {
        var wire = reader.ReadByte();

        if (!fromWire(wire, out var value) && !reader.Failed) {
            reader.Fail(detail: $"{typeof(T).Name} wire value {wire} is not declared", refusal: WireRefusal.EnumValueUnknown);
        }
        return value;
    }

    // ---- principal ----

    /// <summary>Reads a principal: the kind byte, <c>Index</c>, <c>Generation</c>, then a present-flag-prefixed
    /// <c>Name</c>. On an undeclared kind byte only that byte is consumed and a refusal latches.</summary>
    /// <param name="reader">The reader.</param>
    /// <param name="nameField">The field name the <c>Name</c> refusal narrates.</param>
    /// <returns>The principal, or <see langword="default"/> once a refusal has latched.</returns>
    public static Principal ReadPrincipal(ref WireReader reader, string nameField = "principal name") {
        var kind = ReadTag<PrincipalKind>(fromWire: TryFromWire, reader: ref reader);

        if (reader.Failed) { return default; }
        var index = reader.ReadInt32();
        var generation = reader.ReadInt32();
        var name = reader.ReadNullableString(field: nameField);

        return new Principal(Generation: generation, Index: index, Kind: kind, Name: name);
    }
    /// <summary>Writes a principal. Nothing is written when the kind has no live wire value. A caller imposing a shape
    /// ruling beyond the kind table checks it before this call (<see cref="TryValidateLivePrincipal"/>).</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="principal">The principal to write.</param>
    /// <returns><see langword="true"/> when <paramref name="principal"/>'s kind has a wire value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    public static bool TryWritePrincipal(WireWriter writer, Principal principal) {
        ArgumentNullException.ThrowIfNull(argument: writer);
        if (!TryToWire(value: principal.Kind, wire: out var kindWire)) { return false; }
        writer.WriteByte(value: kindWire);
        writer.WriteInt32(value: principal.Index);
        writer.WriteInt32(value: principal.Generation);
        writer.WriteNullableString(value: principal.Name);
        return true;
    }
    /// <summary>Writes a principal as <see cref="TryWritePrincipal"/> does, refusing by exception.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="principal">The principal to write.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    /// <exception cref="WorldWireEncodeException"><paramref name="principal"/>'s kind has no live wire value.</exception>
    public static void WritePrincipal(WireWriter writer, Principal principal) {
        if (!TryWritePrincipal(writer: writer, principal: principal)) {
            throw new WorldWireEncodeException(message: $"{nameof(PrincipalKind)}.{principal.Kind} has no live wire value");
        }
    }
    /// <summary>Returns the bytes <see cref="WritePrincipal"/> writes for a principal.</summary>
    /// <param name="principal">The principal.</param>
    /// <returns>The byte count.</returns>
    public static int PrincipalSize(Principal principal) => ((1 + sizeof(int) + sizeof(int)) + WireRecordSupport.NullableStringSize(value: principal.Name));

    // ---- grantee ----

    /// <summary>Reads a grantee: the grantee-kind byte, then a principal (<see cref="ReadPrincipal"/>) for an actor or
    /// the group id for a group.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The grantee, or <see langword="default"/> once a refusal has latched.</returns>
    public static Grantee ReadGrantee(ref WireReader reader) => (ReadTag<GranteeKind>(fromWire: TryFromWire, reader: ref reader) switch {
        GranteeKind.Group => Grantee.Group(id: reader.ReadString(field: "group id")),
        _ => ReadPrincipal(reader: ref reader),
    });
    /// <summary>Writes a grantee in <see cref="ReadGrantee"/>'s layout.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="grantee">The grantee to write.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    /// <exception cref="WorldWireEncodeException"><paramref name="grantee"/>'s kind, or an actor's principal kind, has
    /// no live wire value.</exception>
    public static void WriteGrantee(WireWriter writer, Grantee grantee) {
        ArgumentNullException.ThrowIfNull(argument: writer);
        if (!TryToWire(value: grantee.Kind, wire: out var kindWire) ||
            ((grantee.Kind == GranteeKind.Principal) && !TryToWire(value: grantee.Principal.Kind, wire: out _))) {
            throw new WorldWireEncodeException(message: $"{grantee.Describe()} has no live wire value — its row is authored with world.grant.set (the document's Grants section, read by the cross-document write-back channel), never granted into the runtime table where nothing would read it");
        }
        writer.WriteByte(value: kindWire);
        if (grantee.Kind == GranteeKind.Group) {
            writer.WriteString(value: (grantee.Name ?? string.Empty));
        } else {
            WritePrincipal(principal: grantee.Principal, writer: writer);
        }
    }
    /// <summary>Returns the bytes <see cref="WriteGrantee"/> writes for a grantee: its kind byte, then a group's id or
    /// an actor's principal.</summary>
    /// <param name="grantee">The grantee.</param>
    /// <returns>The byte count.</returns>
    public static int GranteeSize(Grantee grantee) => (1 + ((grantee.Kind == GranteeKind.Group)
        ? WireRecordSupport.StringSize(value: (grantee.Name ?? string.Empty))
        : PrincipalSize(principal: grantee.Principal)));

    // ---- subject, capability and section ----

    /// <summary>Reads a grant subject: the kind byte, then the value (a <see cref="WorldSection"/> byte for a section
    /// subject, a 32-bit integer otherwise), then the present-flag-prefixed id.</summary>
    /// <param name="reader">The reader.</param>
    /// <param name="idField">The field name the id refusal narrates.</param>
    /// <returns>The subject; an undeclared byte latches a refusal.</returns>
    public static GrantSubject ReadSubject(ref WireReader reader, string idField = "subject id") {
        var kind = ReadTag<GrantSubjectKind>(fromWire: TryFromWire, reader: ref reader);
        var value = ((kind == GrantSubjectKind.Section) ? ((int)ReadSection(reader: ref reader)) : reader.ReadInt32());
        var id = reader.ReadNullableString(field: idField);

        return new GrantSubject(Id: id, Kind: kind, Value: value);
    }
    /// <summary>Writes a grant subject in <see cref="ReadSubject"/>'s layout.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="subject">The subject to write.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    /// <exception cref="WorldWireEncodeException">The kind, or a section subject's section, has no wire value.</exception>
    public static void WriteSubject(WireWriter writer, GrantSubject subject) {
        ArgumentNullException.ThrowIfNull(argument: writer);
        var sectionWire = default(byte);

        if (!TryToWire(value: subject.Kind, wire: out var kindWire) ||
            ((subject.Kind == GrantSubjectKind.Section) && !TryToWire(value: ((WorldSection)subject.Value), wire: out sectionWire))) {
            throw new WorldWireEncodeException(message: $"{nameof(GrantSubject)} {subject.Kind}:{subject.Value} has no wire value");
        }
        writer.WriteByte(value: kindWire);
        if (subject.Kind == GrantSubjectKind.Section) {
            writer.WriteByte(value: sectionWire);
        } else {
            writer.WriteInt32(value: subject.Value);
        }
        writer.WriteNullableString(value: subject.Id);
    }
    /// <summary>Returns the bytes <see cref="WriteSubject"/> writes for a subject.</summary>
    /// <param name="subject">The subject.</param>
    /// <returns>The byte count.</returns>
    public static int SubjectSize(GrantSubject subject) =>
        (1 + ((subject.Kind == GrantSubjectKind.Section) ? 1 : sizeof(int)) + WireRecordSupport.NullableStringSize(value: subject.Id));
    /// <summary>Reads a <see cref="WorldCapability"/> through its wire byte.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The capability; an undeclared byte latches a refusal.</returns>
    public static WorldCapability ReadCapability(ref WireReader reader) => ReadTag<WorldCapability>(fromWire: TryFromWire, reader: ref reader);
    /// <summary>Writes a <see cref="WorldCapability"/> as its wire byte.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="capability">The capability.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    /// <exception cref="WorldWireEncodeException"><paramref name="capability"/> has no wire value.</exception>
    public static void WriteCapability(WireWriter writer, WorldCapability capability) {
        ArgumentNullException.ThrowIfNull(argument: writer);
        if (!TryToWire(value: capability, wire: out var wire)) {
            throw new WorldWireEncodeException(message: $"{nameof(WorldCapability)}.{capability} has no wire value");
        }
        writer.WriteByte(value: wire);
    }
    /// <summary>Returns the bytes <see cref="WriteCapability"/> writes: its tag byte.</summary>
    /// <param name="capability">The capability.</param>
    /// <returns>The byte count.</returns>
    public static int CapabilitySize(WorldCapability capability) => 1;
    /// <summary>Reads a <see cref="WorldSection"/> through its wire byte.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The section; an undeclared byte latches a refusal.</returns>
    public static WorldSection ReadSection(ref WireReader reader) => ReadTag<WorldSection>(fromWire: TryFromWire, reader: ref reader);

    // ---- channel selection and masks ----

    /// <summary>Writes an authored logical selection. Physical slot masks never cross a grant persistence boundary.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="selection">The selection.</param>
    public static void WriteChannelSelection(WireWriter writer, WorldChannelSelection selection) {
        ArgumentNullException.ThrowIfNull(argument: writer);
        writer.WriteArray(items: selection.Channels, writeItem: static (w, name) => w.WriteString(value: name));
        writer.WriteUInt64(value: selection.Registers);
    }
    /// <summary>Reads a bounded logical selection shared by submissions, replays and authority checkpoints.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The selection.</returns>
    public static WorldChannelSelection ReadChannelSelection(ref WireReader reader) {
        var names = reader.ReadArray("channel selection", static (ref WireReader r) => r.ReadRequiredString("channel name"), WorldInputCatalog.MaximumLogicalChannels);
        var registers = reader.ReadUInt64();

        return new(channels: names, registers: registers);
    }
    /// <summary>Returns the bytes <see cref="WriteChannelSelection"/> writes for a selection.</summary>
    /// <param name="selection">The selection.</param>
    /// <returns>The byte count.</returns>
    public static int ChannelSelectionSize(WorldChannelSelection selection) {
        var bytes = ChannelSelectionMinimumBytes;

        foreach (var name in selection.Channels) { bytes += WireRecordSupport.StringSize(value: name); }
        return bytes;
    }
    /// <summary>Writes a mutation-kind mask as its 128 bits.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="mask">The mask.</param>
    public static void WriteKindMask(WireWriter writer, MutationKindMask mask) {
        ArgumentNullException.ThrowIfNull(argument: writer);
        writer.WriteUInt128(value: mask.Bits);
    }
    /// <summary>Reads what <see cref="WriteKindMask"/> writes.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The mask.</returns>
    public static MutationKindMask ReadKindMask(ref WireReader reader) => new(Bits: reader.ReadUInt128());
    /// <summary>Returns the bytes <see cref="WriteKindMask"/> writes.</summary>
    /// <param name="mask">The mask.</param>
    /// <returns>The byte count.</returns>
    public static int KindMaskSize(MutationKindMask mask) => KindMaskBytes;
    /// <summary>The bytes <see cref="WriteKindMask"/> writes for every mask.</summary>
    public const int KindMaskBytes = (2 * sizeof(ulong));
    /// <summary>Writes a document write mask as its 64 bits.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="mask">The mask.</param>
    public static void WriteWriteMask(WireWriter writer, DocumentWriteMask mask) {
        ArgumentNullException.ThrowIfNull(argument: writer);
        writer.WriteUInt64(value: mask.Bits);
    }
    /// <summary>Reads what <see cref="WriteWriteMask"/> writes.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The mask.</returns>
    public static DocumentWriteMask ReadWriteMask(ref WireReader reader) => new(Bits: reader.ReadUInt64());
    /// <summary>Returns the bytes <see cref="WriteWriteMask"/> writes.</summary>
    /// <param name="mask">The mask.</param>
    /// <returns>The byte count.</returns>
    public static int WriteMaskSize(DocumentWriteMask mask) => sizeof(ulong);

    // ---- the live shapes ----

    /// <summary>Returns whether a principal has the canonical shape its kind requires on the live wire: a seat by index
    /// alone, the console as itself, an addon by name, a peer by body index and a positive generation, a session by
    /// index and a positive generation. The world's own principal never acts from outside.</summary>
    /// <param name="principal">The principal.</param>
    /// <param name="detail">Why the shape is refused, or empty when it is admitted.</param>
    /// <returns><see langword="true"/> when the shape is admitted.</returns>
    public static bool TryValidateLivePrincipal(Principal principal, out string detail) {
        var valid = principal.Kind switch {
            PrincipalKind.Seat => ((principal.Index >= 0) && (principal.Name is null) && (principal.Generation == 0)),
            PrincipalKind.Console => ((principal.Index == 0) && (principal.Name is null) && (principal.Generation == 0)),
            PrincipalKind.Addon => ((principal.Index == 0) && !string.IsNullOrEmpty(value: principal.Name) && (principal.Generation == 0)),
            PrincipalKind.Peer => (WorldBodiesLimits.IsBodyIndex(index: principal.Index) && (principal.Name is null) && (principal.Generation > 0)),
            PrincipalKind.Session => ((principal.Index >= 0) && (principal.Name is null) && (principal.Generation > 0)),
            _ => false,
        };

        detail = (valid ? string.Empty : principal.Kind switch {
            PrincipalKind.Peer when !WorldBodiesLimits.IsBodyIndex(index: principal.Index) => $"Peer principal index {principal.Index} is outside 0..{(WorldBodiesLimits.IndexLimit - 1)}",
            PrincipalKind.World => $"{principal.Describe()} cannot act from outside — the world's own authored program acts inside this process (a rule's effects, a kit's generate effect) and is stamped by the server itself; a submitter claiming it would be asserting the world's structural exemption from outside",
            _ => $"{principal.Kind} principal has index {principal.Index}, generation {principal.Generation}, name '{principal.Name}'",
        });
        return valid;
    }
    /// <summary>Returns whether a grantee has a live grant row's shape: an actor of a canonical live principal shape
    /// other than the world, or a named group; with <paramref name="documentAllowed"/>, also a named document, which a
    /// document's own grant rows may name.</summary>
    /// <param name="grantee">The grantee.</param>
    /// <param name="detail">Why the shape is refused, or empty when it is admitted.</param>
    /// <param name="documentAllowed">Whether a document grantee is admitted.</param>
    /// <returns><see langword="true"/> when the shape is admitted.</returns>
    public static bool TryValidateLiveGrantee(Grantee grantee, out string detail, bool documentAllowed = false) {
        switch (grantee.Kind) {
            case GranteeKind.Principal when (grantee.Principal.Kind == PrincipalKind.World):
                detail = $"{grantee.Describe()} holds no grant row — the world's authority is structural (the admission door admits it before consulting the table at all), so a row naming it would be accepted and inert; there is nothing to author. To change what the world's own program does, change the program: authoring a rule takes mutate section:rules, authoring a kit takes mutate section:kits";
                return false;
            case GranteeKind.Principal when (grantee.Name is null):
                return TryValidateLivePrincipal(principal: grantee.Principal, detail: out detail);
            case GranteeKind.Group when ((grantee.Principal == default) && !string.IsNullOrEmpty(value: grantee.Name)):
            case GranteeKind.Document when (documentAllowed && (grantee.Principal == default) && !string.IsNullOrEmpty(value: grantee.Name)):
                detail = string.Empty;
                return true;
            case GranteeKind.Document when !documentAllowed:
                detail = $"{grantee.Describe()} has no live grant row — a document's capability is authored as a grant row with world.grant.set, which the cross-document write-back channel reads off the owner's document";
                return false;
            default:
                detail = $"{grantee.Kind} grantee has principal '{grantee.Principal.Describe()}', name '{grantee.Name}'";
                return false;
        }
    }
    /// <summary>Returns whether a grantee has a live grant row's shape (<see cref="TryValidateLiveGrantee"/>): the wire
    /// check of every grant a record holds, applied on write and on read.</summary>
    /// <param name="grantee">The grantee.</param>
    /// <returns><see langword="true"/> when the shape is admitted.</returns>
    public static bool IsLiveGrantee(Grantee grantee) => TryValidateLiveGrantee(grantee: grantee, detail: out _);
}
