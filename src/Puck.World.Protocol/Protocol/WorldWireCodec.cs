using Puck.Commands;
using Puck.Maths;
using Puck.Networking;

namespace Puck.World.Protocol;

/// <summary>The shared byte layout for the leaves every binary codec over this project's types encodes identically:
/// the live submission wire (<see cref="WorldSubmissionCodec"/>), the persisted <c>.puckreplay</c> tape
/// (<c>Puck.World.WorldReplaySnapshot</c>), the authority checkpoint
/// (<c>Puck.World.Server.WorldAuthorityCheckpointCodec</c>), and the federation frames
/// (<c>Puck.World.Server.WorldFederationCodec</c>). Every one of them reads and writes through
/// <see cref="WireReader"/>/<see cref="WireWriter"/>. Sibling to <see cref="WorldWireTags"/>, which holds the
/// enum-to-byte tables these leaves cross on; this type holds the field order around them.</summary>
/// <remarks>A read never throws: an undeclared byte latches <see cref="WireRefusal.EnumValueUnknown"/> on the reader,
/// naming the type and the value, and the caller learns of it at <see cref="WireReader.TryFinish"/>. A write that
/// cannot represent its value writes nothing and returns <see langword="false"/>, so each codec raises its own
/// host-bug exception (a <c>WorldCodecRefusal</c> leaf failure, a tape codec exception, an invalid-operation throw)
/// in its own wording.</remarks>
public static partial class WorldWireCodec {
    private static void Undeclared(ref WireReader reader, string type, byte wire) => reader.Fail(
        detail: $"{type} wire value {wire} is not declared",
        refusal: WireRefusal.EnumValueUnknown
    );
    // One tag byte through its WorldWireTags table; an undeclared byte latches the reader's refusal by type name.
    private static T ReadTag<T>(ref WireReader reader, TryFromWire<T> fromWire) where T : struct, Enum {
        var wire = reader.ReadByte();

        if (!fromWire(
            wire,
            out var value
        )) {
            Undeclared(
                reader: ref reader,
                type: typeof(T).Name,
                wire: wire
            );
        }

        return value;
    }

    /// <summary>Reads a <see cref="WorldCapability"/> through its <see cref="WorldWireTags"/> byte.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The capability; an undeclared byte latches a refusal.</returns>
    public static WorldCapability ReadCapability(ref WireReader reader) => ReadTag<WorldCapability>(
        fromWire: WorldWireTags.TryFromWire,
        reader: ref reader
    );
    /// <summary>Reads an intent in <see cref="WriteIntent"/>'s layout: 32 raw 64-bit numeric lanes,
    /// one packed 64-bit button word, then the pointer-ray flag byte (<c>0</c> absent, <c>1</c>
    /// present) and, when present, the ray's origin and direction as six raw <see cref="FixedQ4816"/> values.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The decoded intent; every lane reads zero, and the ray absent, once a refusal has latched. An undeclared
    /// flag byte latches <see cref="WireRefusal.EnumValueUnknown"/>.</returns>
    public static PlayerIntent ReadIntent(ref WireReader reader) => ReadInputImage(numericCount: ChannelLimits.MaxAxes, reader: ref reader);

    private static PlayerIntent ReadInputImage(ref WireReader reader, int numericCount) {
        var channels = default(ChannelValues);

        for (var ordinal = 0; (ordinal < numericCount); ordinal++) {
            channels.Axes[ordinal] = reader.ReadInt64();
        }

        channels.Buttons = reader.ReadUInt64();
        var flag = reader.ReadByte();
        SourceRay? ray = null;

        switch (flag) {
            case 0:
                break;
            case 1: {
                    var origin = reader.ReadFixedVector();
                    var direction = reader.ReadFixedVector();

                    ray = new SourceRay(
                        Direction: direction,
                        Origin: origin
                    );

                    break;
                }
            default:
                Undeclared(
                    reader: ref reader,
                    type: nameof(SourceRay),
                    wire: flag
                );

                break;
        }

        return new PlayerIntent(
            Channels: channels,
            SourceRay: (reader.Failed
                ? null
                : ray
            )
        );
    }

    /// <summary>Reads the two independent channel support banks.</summary>
    public static ChannelMask ReadChannelMask(ref WireReader reader) => new(Axes: reader.ReadUInt32(), Buttons: reader.ReadUInt64());
    /// <summary>Writes the two independent channel support banks.</summary>
    public static void WriteChannelMask(WireWriter writer, ChannelMask mask) {
        writer.WriteUInt32(value: mask.Axes);
        writer.WriteUInt64(value: mask.Buttons);
    }
    /// <summary>Reads channel reach and its independent target-register reach.</summary>
    public static ChannelReachMask ReadChannelReach(ref WireReader reader) => new(Bits: ReadChannelMask(reader: ref reader), Registers: reader.ReadUInt64());
    /// <summary>Writes channel reach and its independent target-register reach.</summary>
    public static void WriteChannelReach(WireWriter writer, ChannelReachMask reach) {
        WriteChannelMask(writer: writer, mask: reach.Bits);
        writer.WriteUInt64(value: reach.Registers);
    }
    /// <summary>Reads the intent-source union: one discriminant byte (<c>0</c> live, <c>1</c> idle, <c>2</c>
    /// producer), followed by the producer name for <c>2</c>. A producer name that reads back blank latches the
    /// reader's own required-string refusal and yields <see cref="IntentSource.Live"/>, so an untrusted frame never
    /// drives the closed union's own argument check.</summary>
    /// <param name="reader">The reader.</param>
    /// <param name="producerNameField">The field name the producer-name refusal narrates.</param>
    /// <returns>The source; an undeclared discriminant latches a refusal and yields <see cref="IntentSource.Live"/>.</returns>
    public static IntentSource ReadIntentSource(ref WireReader reader, string producerNameField = "intent source producer name") {
        var wire = reader.ReadByte();

        switch (wire) {
            case 0: return IntentSource.Live;
            case 1: return IntentSource.Idle;
            case 2: {
                    var name = reader.ReadRequiredString(field: producerNameField);

                    return (reader.Failed
                        ? IntentSource.Live
                        : IntentSource.Producer(name: name)
                    );
                }
            default:
                Undeclared(
                    reader: ref reader,
                    type: nameof(IntentSource),
                    wire: wire
                );

                return IntentSource.Live;
        }
    }
    /// <summary>Reads one <see cref="IntentSubmission"/>: tick, entity index, intent, principal, held channels, and
    /// the measured hold ticks.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The submission.</returns>
    public static IntentSubmission ReadIntentSubmission(ref WireReader reader) {
        var tick = reader.ReadUInt64();
        var entityIndex = reader.ReadInt32();
        var intent = ReadIntent(reader: ref reader);
        var principal = ReadPrincipal(reader: ref reader);
        var inputOwner = ReadPrincipal(reader: ref reader);
        var measuredHoldTicks = reader.ReadInt32();
        var input = ReadInputBatch(maximumEvents: ushort.MaxValue, maximumSources: WorldInputCatalog.MaximumSources, reader: ref reader);

        return new IntentSubmission(
            EntityIndex: entityIndex,
            Input: input,
            InputOwner: ((inputOwner == principal) ? null : inputOwner),
            Intent: intent,
            MeasuredHoldTicks: measuredHoldTicks,
            Principal: principal,
            Tick: tick
        );
    }
    /// <summary>Reads a principal: the <see cref="WorldWireTags"/> kind byte, <c>Index</c>, <c>Generation</c>, then a
    /// present-flag-prefixed <c>Name</c>. On an undeclared kind byte only that byte is consumed and a refusal
    /// latches.</summary>
    /// <param name="reader">The reader.</param>
    /// <param name="nameField">The field name the <c>Name</c> refusal narrates.</param>
    /// <returns>The principal, or <see langword="default"/> once a refusal has latched.</returns>
    public static Principal ReadPrincipal(ref WireReader reader, string nameField = "principal name") {
        var kindWire = reader.ReadByte();

        if (!WorldWireTags.TryFromWire(
            value: out PrincipalKind kind,
            wire: kindWire
        )) {
            Undeclared(
                reader: ref reader,
                type: nameof(PrincipalKind),
                wire: kindWire
            );

            return default;
        }

        var index = reader.ReadInt32();
        var generation = reader.ReadInt32();
        var name = reader.ReadNullableString(field: nameField);

        return new Principal(
            Generation: generation,
            Index: index,
            Kind: kind,
            Name: name
        );
    }
    /// <summary>Reads a grantee: the <see cref="WorldWireTags"/> grantee-kind byte, then a principal
    /// (<see cref="ReadPrincipal"/>) for an actor or the group id for a group.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The grantee, or <see langword="default"/> once a refusal has latched.</returns>
    public static Grantee ReadGrantee(ref WireReader reader) {
        var kind = ReadTag<GranteeKind>(
            fromWire: WorldWireTags.TryFromWire,
            reader: ref reader
        );

        return (kind switch {
            GranteeKind.Group => Grantee.Group(id: reader.ReadString(field: "group id")),
            _ => ReadPrincipal(reader: ref reader),
        });
    }
    /// <summary>Reads a <see cref="WorldRebuildKind"/> through its <see cref="WorldWireTags"/> byte.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The rebuild kind; an undeclared byte latches a refusal.</returns>
    public static WorldRebuildKind ReadRebuildKind(ref WireReader reader) => ReadTag<WorldRebuildKind>(
        fromWire: WorldWireTags.TryFromWire,
        reader: ref reader
    );
    /// <summary>Reads a rebuild origin: a case byte (zero for none, one for a file, two for a store), then the case's
    /// fields — a file's path, or a store's owner oid and world id.</summary>
    /// <param name="reader">The reader.</param>
    /// <param name="field">The field name a refusal names.</param>
    /// <returns>The origin, or <see langword="null"/> for none; an undeclared case byte or a world id that is not a
    /// safe name latches a refusal.</returns>
    public static WorldRebuildOrigin? ReadRebuildOrigin(ref WireReader reader, string field) {
        var wire = reader.ReadByte();

        if (wire == 0) {
            return null;
        }

        if (wire == 1) {
            return new WorldRebuildOrigin.File(Path: reader.ReadString(field: field));
        }

        if (wire != 2) {
            Undeclared(
                reader: ref reader,
                type: nameof(WorldRebuildOrigin),
                wire: wire
            );

            return null;
        }

        var owner = reader.ReadGuid();
        var world = reader.ReadString(field: field);

        if (reader.Failed) {
            return null;
        }

        if (!SafeName.TryParse(
            candidate: world,
            name: out var name,
            reason: out var reason
        )) {
            reader.Fail(
                detail: $"{field} names store world '{world}', which is not a safe name: {reason}",
                refusal: WireRefusal.PayloadMalformed
            );

            return null;
        }

        return new WorldRebuildOrigin.Store(
            Owner: owner,
            World: name
        );
    }
    /// <summary>Returns the bytes <see cref="WriteRebuildOrigin"/> writes for an origin.</summary>
    /// <param name="origin">The origin, or <see langword="null"/> for none.</param>
    /// <returns>The byte count.</returns>
    public static int RebuildOriginSize(WorldRebuildOrigin? origin) => (1 + origin switch {
        WorldRebuildOrigin.File file => WireRecordSupport.StringSize(value: file.Path),
        WorldRebuildOrigin.Store store => (16 + WireRecordSupport.StringSize(value: store.World.Value)),
        _ => 0,
    });
    /// <summary>Writes a rebuild origin in the layout <see cref="ReadRebuildOrigin"/> reads.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="origin">The origin, or <see langword="null"/> for none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    public static void WriteRebuildOrigin(WireWriter writer, WorldRebuildOrigin? origin) {
        ArgumentNullException.ThrowIfNull(argument: writer);

        if (origin is WorldRebuildOrigin.File file) {
            writer.WriteByte(value: 1);
            writer.WriteString(value: file.Path);
        } else if (origin is WorldRebuildOrigin.Store store) {
            writer.WriteByte(value: 2);
            writer.WriteGuid(value: store.Owner);
            writer.WriteString(value: store.World.Value);
        } else {
            writer.WriteByte(value: 0);
        }
    }
    /// <summary>Reads a <see cref="WorldSection"/> through its <see cref="WorldWireTags"/> byte.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The section; an undeclared byte latches a refusal.</returns>
    public static WorldSection ReadSection(ref WireReader reader) => ReadTag<WorldSection>(
        fromWire: WorldWireTags.TryFromWire,
        reader: ref reader
    );
    /// <summary>Reads a <see cref="SnapPoseMode"/> through its <see cref="WorldWireTags"/> byte.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The snap mode; an undeclared byte latches a refusal.</returns>
    public static SnapPoseMode ReadSnapPoseMode(ref WireReader reader) => ReadTag<SnapPoseMode>(
        fromWire: WorldWireTags.TryFromWire,
        reader: ref reader
    );
    /// <summary>Reads a grant subject: the <see cref="WorldWireTags"/> kind byte, then the value — a
    /// <see cref="WorldSection"/> byte for a section subject, a 32-bit integer otherwise — then the present-flag-prefixed
    /// id.</summary>
    /// <param name="reader">The reader.</param>
    /// <param name="idField">The field name the id refusal narrates.</param>
    /// <returns>The subject; an undeclared byte latches a refusal.</returns>
    public static GrantSubject ReadSubject(ref WireReader reader, string idField = "subject id") {
        var kind = ReadTag<GrantSubjectKind>(
            fromWire: WorldWireTags.TryFromWire,
            reader: ref reader
        );
        var value = ((kind == GrantSubjectKind.Section)
            ? ((int)ReadSection(reader: ref reader))
            : reader.ReadInt32()
        );
        var id = reader.ReadNullableString(field: idField);

        return new GrantSubject(
            Id: id,
            Kind: kind,
            Value: value
        );
    }
    /// <summary>Writes a <see cref="WorldCapability"/> as its <see cref="WorldWireTags"/> byte. Nothing is written
    /// when the capability has no wire value.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="capability">The capability.</param>
    /// <returns><see langword="true"/> when <paramref name="capability"/> has a wire value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    public static bool TryWriteCapability(WireWriter writer, WorldCapability capability) {
        ArgumentNullException.ThrowIfNull(argument: writer);

        if (!WorldWireTags.TryToWire(
            value: capability,
            wire: out var wire
        )) {
            return false;
        }

        writer.WriteByte(value: wire);

        return true;
    }
    /// <summary>Writes the intent-source union. Nothing is written when the source names no declared shape.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="source">The source to write.</param>
    /// <returns><see langword="true"/> when <paramref name="source"/> has a wire shape.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    public static bool TryWriteIntentSource(WireWriter writer, IntentSource source) {
        ArgumentNullException.ThrowIfNull(argument: writer);

        if (source.IsLive) {
            writer.WriteByte(value: 0);

            return true;
        }

        if (source.IsIdle) {
            writer.WriteByte(value: 1);

            return true;
        }

        if (source.ProducerName is { } name) {
            writer.WriteByte(value: 2);
            writer.WriteString(value: name);

            return true;
        }

        return false;
    }
    /// <summary>Writes one <see cref="IntentSubmission"/> in <see cref="ReadIntentSubmission"/>'s order. Nothing past
    /// the entity index is meaningful when the principal has no wire value, so the caller discards the writer on
    /// <see langword="false"/>.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="submission">The submission.</param>
    /// <returns><see langword="true"/> when the submission's principal has a wire value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    public static bool TryWriteIntentSubmission(WireWriter writer, in IntentSubmission submission) {
        ArgumentNullException.ThrowIfNull(argument: writer);

        writer.WriteUInt64(value: submission.Tick);
        writer.WriteInt32(value: submission.EntityIndex);
        WriteIntent(
            intent: submission.Intent,
            writer: writer
        );

        if (!TryWritePrincipal(
            principal: submission.Principal,
            writer: writer
        )) {
            return false;
        }
        if (!TryWritePrincipal(writer, (submission.InputOwner ?? submission.Principal))) { return false; }

        writer.WriteInt32(value: submission.MeasuredHoldTicks);
        if (!TryWriteInputBatch(writer, submission.Input)) { return false; }

        return true;
    }
    /// <summary>Writes a principal. Nothing is written when the kind has no wire value. A caller imposing a shape
    /// ruling beyond the kind table checks it before this call.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="principal">The principal to write.</param>
    /// <returns><see langword="true"/> when <paramref name="principal"/>'s kind has a wire value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    public static bool TryWritePrincipal(WireWriter writer, Principal principal) {
        ArgumentNullException.ThrowIfNull(argument: writer);

        if (!WorldWireTags.TryToWire(
            value: principal.Kind,
            wire: out var kindWire
        )) {
            return false;
        }

        writer.WriteByte(value: kindWire);
        writer.WriteInt32(value: principal.Index);
        writer.WriteInt32(value: principal.Generation);
        writer.WriteNullableString(value: principal.Name);

        return true;
    }
    /// <summary>Writes a grantee in <see cref="ReadGrantee"/>'s layout. Nothing is written when the grantee's kind, or
    /// an actor's principal kind, has no live wire value.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="grantee">The grantee to write.</param>
    /// <returns><see langword="true"/> when <paramref name="grantee"/> has a live wire shape.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    public static bool TryWriteGrantee(WireWriter writer, Grantee grantee) {
        ArgumentNullException.ThrowIfNull(argument: writer);

        if (
            !WorldWireTags.TryToWire(
            value: grantee.Kind,
            wire: out var kindWire
        ) ||
            ((grantee.Kind == GranteeKind.Principal) && !WorldWireTags.TryToWire(
            value: grantee.Principal.Kind,
            wire: out _
        ))
        ) {
            return false;
        }

        writer.WriteByte(value: kindWire);

        if (grantee.Kind == GranteeKind.Group) {
            writer.WriteString(value: (grantee.Name ?? string.Empty));

            return true;
        }

        return TryWritePrincipal(
            principal: grantee.Principal,
            writer: writer
        );
    }
    /// <summary>Writes a grant subject in <see cref="ReadSubject"/>'s layout. Nothing is written when the kind, or a
    /// section subject's section, has no wire value.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="subject">The subject to write.</param>
    /// <returns><see langword="true"/> when <paramref name="subject"/> has a wire shape.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    public static bool TryWriteSubject(WireWriter writer, GrantSubject subject) {
        ArgumentNullException.ThrowIfNull(argument: writer);

        if (!WorldWireTags.TryToWire(
            value: subject.Kind,
            wire: out var kindWire
        )) {
            return false;
        }

        var sectionWire = default(byte);

        if (
            (subject.Kind == GrantSubjectKind.Section) &&
            !WorldWireTags.TryToWire(
                value: ((WorldSection)subject.Value),
                wire: out sectionWire
            )
        ) {
            return false;
        }

        writer.WriteByte(value: kindWire);

        if (subject.Kind == GrantSubjectKind.Section) {
            writer.WriteByte(value: sectionWire);
        } else {
            writer.WriteInt32(value: subject.Value);
        }

        writer.WriteNullableString(value: subject.Id);

        return true;
    }
    /// <summary>Writes a <see cref="WorldCapability"/> as <see cref="TryWriteCapability"/> does, refusing by exception
    /// for a codec whose encoder has no refusal channel.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="capability">The capability.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    /// <exception cref="WorldWireEncodeException"><paramref name="capability"/> has no wire value.</exception>
    public static void WriteCapability(WireWriter writer, WorldCapability capability) {
        if (!TryWriteCapability(writer, capability)) {
            throw new WorldWireEncodeException(message: $"{nameof(WorldCapability)}.{capability} has no wire value");
        }
    }
    /// <summary>Writes a grantee as <see cref="TryWriteGrantee"/> does, refusing by exception for a codec whose
    /// encoder has no refusal channel.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="grantee">The grantee to write.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    /// <exception cref="WorldWireEncodeException"><paramref name="grantee"/> has no live wire shape.</exception>
    public static void WriteGrantee(WireWriter writer, Grantee grantee) {
        if (!TryWriteGrantee(writer, grantee)) {
            throw new WorldWireEncodeException(message: $"{grantee.Describe()} has no live wire value — its row is authored with world.grant.set (the document's Grants section, read by the cross-document write-back channel), never granted into the runtime table where nothing would read it");
        }
    }
    /// <summary>Writes a principal as <see cref="TryWritePrincipal"/> does, refusing by exception for a codec whose
    /// encoder has no refusal channel.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="principal">The principal to write.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    /// <exception cref="WorldWireEncodeException"><paramref name="principal"/>'s kind has no live wire value.</exception>
    public static void WritePrincipal(WireWriter writer, Principal principal) {
        if (!TryWritePrincipal(writer, principal)) {
            throw new WorldWireEncodeException(message: $"{nameof(PrincipalKind)}.{principal.Kind} has no live wire value");
        }
    }
    /// <summary>Writes a grant subject as <see cref="TryWriteSubject"/> does, refusing by exception for a codec whose
    /// encoder has no refusal channel.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="subject">The subject to write.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    /// <exception cref="WorldWireEncodeException"><paramref name="subject"/> has no wire shape.</exception>
    public static void WriteSubject(WireWriter writer, GrantSubject subject) {
        if (!TryWriteSubject(writer, subject)) {
            throw new WorldWireEncodeException(message: $"{nameof(GrantSubject)} {subject.Kind}:{subject.Value} has no wire value");
        }
    }
    /// <summary>Writes an intent: 32 raw 64-bit numeric lanes and one packed button word,
    /// then one flag byte for the pointer ray and,
    /// only when the ray is present, its origin and direction as six raw <see cref="FixedQ4816"/> values, so an absent
    /// ray costs one byte. The vector's capacity is what is wire-shaped, not a document's declared channel count, so no
    /// codec needs the world's channel table to decode. Every intent path shares this layout: submission, held
    /// channels, authority checkpoints, federation, and the replay tape.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="intent">The intent to write.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    public static void WriteIntent(WireWriter writer, PlayerIntent intent) => WriteInputImage(intent: intent, numericCount: ChannelLimits.MaxAxes, writer: writer);
    /// <summary>Returns the bytes <see cref="WriteIntent"/> writes for an intent.</summary>
    /// <param name="intent">The intent.</param>
    /// <returns>The byte count: <see cref="IntentMinimumBytes"/>, and the ray's six lanes when it is present.</returns>
    public static int IntentSize(PlayerIntent intent) => (IntentMinimumBytes + (intent.SourceRay.HasValue ? (6 * sizeof(long)) : 0));
    /// <summary>The bytes <see cref="WriteIntent"/> writes for an intent with no pointer ray: the numeric lanes, the
    /// button word and the ray flag.</summary>
    public const int IntentMinimumBytes = ((ChannelLimits.MaxAxes * sizeof(long)) + sizeof(ulong) + 1);
    /// <summary>Returns the bytes <see cref="WriteCapability"/> writes: its tag byte.</summary>
    /// <param name="capability">The capability.</param>
    /// <returns>The byte count.</returns>
    public static int CapabilitySize(WorldCapability capability) => 1;
    /// <summary>Returns the bytes <see cref="WriteSubject"/> writes for a subject.</summary>
    /// <param name="subject">The subject.</param>
    /// <returns>The byte count.</returns>
    public static int SubjectSize(GrantSubject subject) =>
        (1 + ((subject.Kind == GrantSubjectKind.Section) ? 1 : sizeof(int)) + WireRecordSupport.NullableStringSize(value: subject.Id));
    /// <summary>Returns the bytes <see cref="WritePrincipal"/> writes for a principal.</summary>
    /// <param name="principal">The principal.</param>
    /// <returns>The byte count.</returns>
    public static int PrincipalSize(Principal principal) => ((1 + sizeof(int) + sizeof(int)) + WireRecordSupport.NullableStringSize(value: principal.Name));
    /// <summary>Returns the bytes <see cref="WriteGrantee"/> writes for a grantee: its kind byte, then a group's id or
    /// an actor's principal.</summary>
    /// <param name="grantee">The grantee.</param>
    /// <returns>The byte count.</returns>
    public static int GranteeSize(Grantee grantee) => (1 + ((grantee.Kind == GranteeKind.Group)
        ? WireRecordSupport.StringSize(value: (grantee.Name ?? string.Empty))
        : PrincipalSize(principal: grantee.Principal)));
    /// <summary>The bytes <see cref="WritePrincipal"/> writes for a principal with no name: the kind byte, the index,
    /// the generation and the name's presence byte.</summary>
    public const int PrincipalMinimumBytes = (1 + sizeof(int) + sizeof(int) + 1);
    /// <summary>Writes an intent source as <see cref="TryWriteIntentSource"/> does, refusing by exception for a codec
    /// whose encoder has no refusal channel.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="source">The source.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    /// <exception cref="WorldWireEncodeException"><paramref name="source"/> names no declared shape.</exception>
    public static void WriteIntentSource(WireWriter writer, IntentSource source) {
        if (!TryWriteIntentSource(writer, source)) {
            throw new WorldWireEncodeException(message: $"intent source '{source}' is not defined");
        }
    }
    /// <summary>Returns the bytes <see cref="TryWriteIntentSource"/> writes for a source with a wire shape.</summary>
    /// <param name="source">The source.</param>
    /// <returns>The byte count.</returns>
    public static int IntentSourceSize(IntentSource source) =>
        (1 + ((source.IsLive || source.IsIdle || (source.ProducerName is not { } name)) ? 0 : WireRecordSupport.StringSize(value: name)));

    private static void WriteInputImage(WireWriter writer, in PlayerIntent intent, int numericCount) {
        ArgumentNullException.ThrowIfNull(argument: writer);
        var channels = intent.Channels;
        ReadOnlySpan<long> axes = channels.Axes;

        writer.WriteInt64s(values: axes[..numericCount]);
        writer.WriteUInt64(value: channels.Buttons);
        if (intent.SourceRay is not { } ray) {
            writer.WriteByte(value: 0);

            return;
        }

        writer.WriteByte(value: 1);
        writer.WriteFixedVector(value: ray.Origin);
        writer.WriteFixedVector(value: ray.Direction);
    }

    private delegate bool TryFromWire<T>(byte wire, out T value);
}
