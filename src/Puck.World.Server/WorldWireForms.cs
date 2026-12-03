using Puck.Commands;
using Puck.Networking;
using Puck.Physics;
using Puck.World;
using Puck.World.Protocol;
using Puck.World.Server;

// The wire forms of the types this assembly's wire records hold whose codecs are still written by hand: a validated or
// conditional encoding, or a type whose own conversion to a record is a later step. A record member of one of these
// types is sent through the codec named here, sized by its sizer, and counted against its fewest bytes
// (WireRecordGenerator).
[assembly: WireLeaf(typeof(PlayerIntent), typeof(WorldWireCodec), nameof(WorldWireCodec.WriteIntent), nameof(WorldWireCodec.ReadIntent), nameof(WorldWireCodec.IntentSize), WorldWireCodec.IntentMinimumBytes)]
[assembly: WireLeaf(typeof(IntentSource), typeof(WorldWireCodec), nameof(WorldWireCodec.WriteIntentSource), nameof(WorldWireCodec.ReadIntentSource), nameof(WorldWireCodec.IntentSourceSize), 1)]
[assembly: WireLeaf(typeof(Principal), typeof(WorldAuthorityCheckpointCodec), nameof(WorldAuthorityCheckpointCodec.WriteScriptActor), nameof(WorldAuthorityCheckpointCodec.ReadScriptActor), nameof(WorldAuthorityCheckpointCodec.ScriptActorSize), 1)]
[assembly: WireLeaf(typeof(WorldTimedBodyMove), typeof(WorldTimedBodyMove), nameof(WorldTimedBodyMove.Write), nameof(WorldTimedBodyMove.Read), nameof(WorldTimedBodyMove.Size), 1)]
[assembly: WireLeaf(typeof(WorldContinuumTrajectory), typeof(WorldWireLeaves), nameof(WorldWireLeaves.WriteContinuum), nameof(WorldWireLeaves.ReadContinuum), nameof(WorldWireLeaves.ContinuumSize), WorldWireLeaves.ContinuumBytes)]
[assembly: WireLeaf(typeof(WorldMobilityIdentity), typeof(WorldWireLeaves), nameof(WorldWireLeaves.WriteMobility), nameof(WorldWireLeaves.ReadMobility), nameof(WorldWireLeaves.MobilitySize), WorldWireLeaves.MobilityMinimumBytes)]
[assembly: WireLeaf(typeof(WorldAdmissionGrant), typeof(WorldAuthorityCheckpointCodec), nameof(WorldAuthorityCheckpointCodec.WriteAdmissionGrant), nameof(WorldAuthorityCheckpointCodec.ReadAdmissionGrant), nameof(WorldAuthorityCheckpointCodec.AdmissionGrantSize), 6)]
[assembly: WireLeaf(typeof(WorldCapability), typeof(WorldWireCodec), nameof(WorldWireCodec.WriteCapability), nameof(WorldWireCodec.ReadCapability), nameof(WorldWireCodec.CapabilitySize), 1)]
[assembly: WireLeaf(typeof(GrantSubject), typeof(WorldWireCodec), nameof(WorldWireCodec.WriteSubject), nameof(WorldWireCodec.ReadSubject), nameof(WorldWireCodec.SubjectSize), 3)]
[assembly: WireLeaf(typeof(WorldAdmissionTrustIdentity), typeof(WorldWireLeaves), nameof(WorldWireLeaves.WriteAdmissionTrust), nameof(WorldWireLeaves.ReadAdmissionTrust), nameof(WorldWireLeaves.AdmissionTrustSize), 1)]
[assembly: WireLeaf(typeof(WorldIdentityProjection), typeof(WorldIdentityProjectionWire), nameof(WorldIdentityProjectionWire.Write), nameof(WorldIdentityProjectionWire.Read), nameof(WorldIdentityProjectionWire.Size), WorldIdentityProjectionWire.MinimumBytes)]
[assembly: WireShape(typeof(FixedTetherConstraintState))]
[assembly: WireShape(typeof(Puck.Physics.Fields.FieldLattice.Checkpoint))]
[assembly: WireShapeMember(typeof(Puck.Physics.Fields.FieldLattice.Checkpoint), nameof(Puck.Physics.Fields.FieldLattice.Checkpoint.Raw), Cap = WorldFieldCapacity.MaxFields, ElementCap = WorldFieldCapacity.MaxCells)]
[assembly: WireShape(typeof(FixedNetState), Cap = (WorldPlacementNet.MaxNodesPerEdge * WorldPlacementNet.MaxNodesPerEdge))]
