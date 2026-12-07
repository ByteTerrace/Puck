using Puck.Commands;
using Puck.Networking;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

public sealed partial class WorldReplaySnapshot {
    // A session lifecycle entry: 16 admitted (the verdict's templates, the rows minted without a body and the admitting
    // row's identity), 17 embodied (the body, its generation and the body-relative rows), 18 ended (nothing more: its
    // apply revokes what the session holds). Each opens with the session principal, which must be a session.
    private static WorldReplayEntry ReadSessionEntry(ref WireReader reader, byte kind) {
        var session = WorldGrantWire.ReadPrincipal(reader: ref reader);

        if (
            !reader.Failed &&
            (session.Kind != PrincipalKind.Session)
        ) {
            throw new InvalidDataException(message: $"Corrupt .puckreplay session entry: {session.Describe()} is not a session principal.");
        }

        WorldServerEvent serverEvent = kind switch {
            16 => new WorldServerEvent.SessionAdmitted(
                Tier: WorldWireLeaves.ReadDisclosureTier(reader: ref reader),
                Session: session,
                Templates: ReadTapeArray(
                    minimumBytesEach: 6,
                    readItem: static (ref WireReader r) => WorldAdmissionGrant.Read(reader: ref r),
                    reader: ref reader,
                    what: "session template"
                ),
                MintedGrants: ReadGrants(reader: ref reader),
                Admission: reader.ReadOptionalClass(readValue: static (ref WireReader r) => WorldAdmissionTrustIdentity.Read(reader: ref r))
            ),
            17 => new WorldServerEvent.SessionEmbodied(
                Session: session,
                BodyIndex: reader.ReadInt32(),
                BodyGeneration: reader.ReadInt32(),
                MintedGrants: ReadGrants(reader: ref reader)
            ),
            _ => new WorldServerEvent.SessionEnded(Session: session),
        };

        return new WorldReplayEntry.SessionEvent(Value: serverEvent);
    }
    private static void WriteSessionEntry(WireWriter writer, WorldServerEvent serverEvent) {
        switch (serverEvent) {
            case WorldServerEvent.SessionAdmitted admitted:
                writer.WriteByte(value: 16);
                WritePrincipal(
                    principal: admitted.Session,
                    writer: writer
                );
                writer.WriteByte(value: ((byte)admitted.Tier));
                writer.WriteArray(
                    items: admitted.Templates,
                    writeItem: static (w, template) => WorldAdmissionGrant.Write(value: template, writer: w)
                );
                WriteGrants(writer: writer, grants: admitted.MintedGrants);
                writer.WriteOptionalClass(value: admitted.Admission, writeValue: static (w, admission) => WorldAdmissionTrustIdentity.Write(value: admission, writer: w));

                break;
            case WorldServerEvent.SessionEmbodied embodied:
                writer.WriteByte(value: 17);
                WritePrincipal(
                    principal: embodied.Session,
                    writer: writer
                );
                writer.WriteInt32(value: embodied.BodyIndex);
                writer.WriteInt32(value: embodied.BodyGeneration);
                WriteGrants(writer: writer, grants: embodied.MintedGrants);

                break;
            case WorldServerEvent.SessionEnded ended:
                writer.WriteByte(value: 18);
                WritePrincipal(
                    principal: ended.Session,
                    writer: writer
                );

                break;
            default:
                throw new WorldReplayCodecException(message: $"no .puckreplay encoding for server event '{serverEvent.GetType().Name}' as a session entry.");
        }
    }
}
