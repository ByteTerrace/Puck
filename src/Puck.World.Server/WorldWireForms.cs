using Puck.Commands;
using Puck.Networking;
using Puck.Physics;
using Puck.World;
using Puck.World.Protocol;
using Puck.World.Server;

// The wire forms of the types this assembly's wire records hold whose codecs are still written by hand: a validated or
// conditional encoding, or a type whose own conversion to a record is a later step. A record member of one of these
// types is sent through the codec named here (WireRecordGenerator).
[assembly: WireLeaf(typeof(PlayerIntent), typeof(WorldWireCodec), nameof(WorldWireCodec.WriteIntent), nameof(WorldWireCodec.ReadIntent))]
[assembly: WireLeaf(typeof(IntentSource), typeof(WorldWireLeaves), nameof(WorldWireLeaves.WriteIntentSource), nameof(WorldWireCodec.ReadIntentSource), ReadCodec = typeof(WorldWireCodec))]
[assembly: WireLeaf(typeof(Principal), typeof(WorldAuthorityCheckpointCodec), nameof(WorldAuthorityCheckpointCodec.WriteScriptActor), nameof(WorldAuthorityCheckpointCodec.ReadScriptActor))]
[assembly: WireLeaf(typeof(WorldTimedBodyMove), typeof(WorldTimedBodyMove), nameof(WorldTimedBodyMove.Write), nameof(WorldTimedBodyMove.Read))]
[assembly: WireLeaf(typeof(WorldContinuumTrajectory), typeof(WorldWireLeaves), nameof(WorldWireLeaves.WriteContinuum), nameof(WorldWireLeaves.ReadContinuum))]
[assembly: WireLeaf(typeof(WorldMobilityIdentity), typeof(WorldWireLeaves), nameof(WorldWireLeaves.WriteMobility), nameof(WorldWireLeaves.ReadMobility))]
[assembly: WireLeaf(typeof(WorldAdmissionGrant), typeof(WorldAuthorityCheckpointCodec), nameof(WorldAuthorityCheckpointCodec.WriteAdmissionGrant), nameof(WorldAuthorityCheckpointCodec.ReadAdmissionGrant))]
[assembly: WireLeaf(typeof(WorldCapability), typeof(WorldWireCodec), nameof(WorldWireCodec.WriteCapability), nameof(WorldWireCodec.ReadCapability))]
[assembly: WireLeaf(typeof(GrantSubject), typeof(WorldWireCodec), nameof(WorldWireCodec.WriteSubject), nameof(WorldWireCodec.ReadSubject))]
[assembly: WireLeaf(typeof(WorldAdmissionTrustIdentity), typeof(WorldWireLeaves), nameof(WorldWireLeaves.WriteAdmissionTrust), nameof(WorldWireLeaves.ReadAdmissionTrust))]
[assembly: WireLeaf(typeof(WorldIdentityProjection), typeof(WorldIdentityProjectionWire), nameof(WorldIdentityProjectionWire.Write), nameof(WorldIdentityProjectionWire.Read))]
[assembly: WireShape(typeof(FixedTetherConstraintState))]
