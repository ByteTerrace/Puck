using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

public static partial class WorldAuthorityCheckpointCodec {
    // ---- host row section ----

    private static void WriteLandedMember(WireWriter writer, WorldLandedMemberCheckpoint member) {
        writer.WriteInt32(value: member.SourceSlot);
        writer.WriteInt32(value: member.TargetSlot);
        writer.WriteVector(value: member.BodyColor);
        writer.WriteFixedVector(value: member.Position);
        writer.WriteFixed(value: member.Yaw);
        WriteTransferState(
            writer: writer,
            state: member.DynamicState
        );
        writer.WriteArray(
            items: member.Designations,
            writeItem: static (w, target) => WorldTargetDesignation.Write(writer: w, value: target)
        );
        writer.WriteOptional(
            value: member.Peer,
            writeValue: WritePeerEventEntry
        );
        writer.WriteArray(
            items: member.AdmissionGrants,
            writeItem: WriteAdmissionGrant
        );
        writer.WriteArray(
            items: member.SourceGrants,
            writeItem: WriteWorldGrant
        );
        WorldMobilityIdentity.Write(
            writer: writer,
            value:member.Mobility
        );
        writer.WriteByte(value: member.FollowedSeatMask);
        writer.WriteOptionalClass(
            value: member.Companion,
            writeValue: static (w, companion) => WorldTransferCompanion.Write(writer: w, value: companion)
        );
        writer.WriteBoolean(value: member.Shed);
    }
    private static WorldLandedMemberCheckpoint ReadLandedMember(ref WireReader reader) {
        var sourceSlot = reader.ReadInt32();
        var targetSlot = reader.ReadInt32();
        var bodyColor = reader.ReadFiniteVector(field: "landed member body color");
        var position = reader.ReadFixedVector();
        var yaw = reader.ReadFixed();
        var dynamicState = ReadTransferState(reader: ref reader);
        var designations = reader.ReadArray(
            field: "landed member designations",
            readItem: static (ref WireReader r) => WorldTargetDesignation.Read(reader: ref r),
            maximum: MaxCollectionCount
        );
        var peer = reader.ReadOptional(
            readValue: static (ref WireReader r) => WorldWireLeaves.ReadPeerEventEntry(reader: ref r)
        );
        var admissionGrants = reader.ReadArray(
            field: "landed member admission grants",
            readItem: static (ref WireReader r) => ReadAdmissionGrant(reader: ref r),
            maximum: MaxCollectionCount
        );
        var sourceGrants = reader.ReadArray(
            field: "landed member source grants",
            readItem: static (ref WireReader r) => ReadWorldGrant(reader: ref r),
            maximum: MaxCollectionCount
        );
        var mobility = WorldMobilityIdentity.Read(reader: ref reader);
        var followedSeatMask = reader.ReadByte();
        var companion = reader.ReadOptionalClass(readValue: static (ref WireReader r) => WorldTransferCompanion.Read(reader: ref r));
        var shed = reader.ReadBoolean();

        return new WorldLandedMemberCheckpoint(
            AdmissionGrants: admissionGrants,
            BodyColor: bodyColor,
            Companion: companion,
            Shed: shed,
            Designations: designations,
            DynamicState: dynamicState,
            FollowedSeatMask: followedSeatMask,
            Mobility: mobility,
            Peer: peer,
            Position: position,
            SourceGrants: sourceGrants,
            SourceSlot: sourceSlot,
            TargetSlot: targetSlot,
            Yaw: yaw
        );
    }
    private static void WriteInDoubtTransfer(WireWriter writer, WorldInDoubtTransferCheckpoint row) {
        writer.WriteString(value: row.SourceInstance);
        writer.WriteUInt64(value: row.TransferId);
        writer.WriteNullableString(value: row.TargetName);
        writer.WriteString(value: row.TargetAuthority);
        writer.WriteNullableString(value: row.TargetEndpoint);
        writer.WriteBoolean(value: row.Spawned);
        writer.WriteUInt64(value: row.SourceDeadlineTick);
        writer.WriteInt32(value: row.MemberCount);
        writer.WriteBoolean(value: row.RollbackOnly);
        writer.WriteBoolean(value: row.CommitConfirmed);
        writer.WriteBoolean(value: row.RestoreOnly);
        writer.WriteOptionalClass(
            value: row.Continuation,
            writeValue: static (w, continuation) => WorldTransferContinuationCheckpoint.Write(writer: w, value: continuation)
        );
        writer.WriteOptionalClass(
            value: row.TargetDefinitionJson,
            writeValue: static (w, bytes) => w.WriteBlock(value: bytes)
        );
        writer.WriteArray(
            items: row.CommitMembers,
            writeItem: WorldWireLeaves.WriteCommitMember
        );
        writer.WriteArray(
            items: row.Landed,
            writeItem: WriteLandedMember
        );
    }
    private static WorldInDoubtTransferCheckpoint ReadInDoubtTransfer(ref WireReader reader) {
        var sourceInstance = reader.ReadString(
            field: "in-doubt transfer source instance",
            maxBytes: MaxStringBytes
        );
        var transferId = reader.ReadUInt64();
        var targetName = reader.ReadNullableString(
            field: "in-doubt transfer target name",
            maxBytes: MaxStringBytes
        );
        var targetAuthority = reader.ReadString(
            field: "in-doubt transfer target authority",
            maxBytes: MaxStringBytes
        );
        var targetEndpoint = reader.ReadNullableString(
            field: "in-doubt transfer target endpoint",
            maxBytes: MaxStringBytes
        );
        var spawned = reader.ReadBoolean();
        var sourceDeadlineTick = reader.ReadUInt64();
        var memberCount = reader.ReadInt32();
        var rollbackOnly = reader.ReadBoolean();
        var commitConfirmed = reader.ReadBoolean();
        var restoreOnly = reader.ReadBoolean();
        var continuation = reader.ReadOptionalClass(
            readValue: WorldTransferContinuationCheckpoint.Read
        );
        var targetDefinition = reader.ReadOptionalClass(
            readValue: static (ref WireReader r) => r.ReadBlock(
                field: "recovery destination definition",
                maxBytes: MaxSectionBytes
            )
        );
        var commitMembers = reader.ReadArray(
            field: "in-doubt transfer commit members",
            readItem: (ref WireReader r) => WorldWireLeaves.ReadCommitMember(
                reader: ref r
            ),
            maximum: MaxCollectionCount
        );
        var landed = reader.ReadArray(
            field: "in-doubt transfer landed members",
            readItem: static (ref WireReader r) => ReadLandedMember(reader: ref r),
            maximum: MaxCollectionCount
        );

        return new WorldInDoubtTransferCheckpoint(
            CommitConfirmed: commitConfirmed,
            CommitMembers: commitMembers,
            Continuation: continuation,
            Landed: landed,
            MemberCount: memberCount,
            RestoreOnly: restoreOnly,
            RollbackOnly: rollbackOnly,
            SourceDeadlineTick: sourceDeadlineTick,
            SourceInstance: sourceInstance,
            Spawned: spawned,
            TargetAuthority: targetAuthority,
            TargetDefinitionJson: targetDefinition,
            TargetEndpoint: targetEndpoint,
            TargetName: targetName,
            TransferId: transferId
        );
    }
    private static void WriteForwardedBody(WireWriter writer, WorldForwardedBodyCheckpoint row) {
        WorldEntityAddress.Write(
            writer: writer,
            value:row.SourceIncarnation
        );
        WorldEntityAddress.Write(
            writer: writer,
            value:row.DestinationAddress
        );
        writer.WriteInt32(value: row.DestinationBodyIndex);
        WorldMobilityIdentity.Write(
            writer: writer,
            value:row.Mobility
        );
        writer.WriteString(value: row.SourceAuthority);
        writer.WriteNullableString(value: row.DestinationEndpoint);
        writer.WriteOptionalClass(
            value: row.DestinationDefinitionJson,
            writeValue: static (w, bytes) => w.WriteBlock(value: bytes)
        );
    }
    private static WorldForwardedBodyCheckpoint ReadForwardedBody(ref WireReader reader) {
        var sourceIncarnation = WorldEntityAddress.Read(reader: ref reader);
        var destinationAddress = WorldEntityAddress.Read(reader: ref reader);
        var destinationBodyIndex = reader.ReadInt32();
        var mobility = WorldMobilityIdentity.Read(reader: ref reader);
        var sourceAuthority = reader.ReadString(
            field: "forwarding source authority",
            maxBytes: MaxStringBytes
        );
        var endpoint = reader.ReadNullableString(
            field: "forwarding destination endpoint",
            maxBytes: MaxStringBytes
        );
        var definition = reader.ReadOptionalClass(
            readValue: static (ref WireReader r) => r.ReadBlock(
                field: "forwarding destination definition",
                maxBytes: MaxSectionBytes
            )
        );

        return new WorldForwardedBodyCheckpoint(
            DestinationAddress: destinationAddress,
            DestinationBodyIndex: destinationBodyIndex,
            DestinationDefinitionJson: definition,
            DestinationEndpoint: endpoint,
            Mobility: mobility,
            SourceAuthority: sourceAuthority,
            SourceIncarnation: sourceIncarnation
        );
    }
}
