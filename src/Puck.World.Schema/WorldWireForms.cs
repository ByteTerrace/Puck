using Puck.Commands;
using Puck.Networking;
using Puck.World.Protocol;

// The wire forms of the grant vocabulary this assembly's records hold: kind tables and validated shapes a record
// cannot state, written by hand once in WorldGrantWire (WireRecordGenerator). A grantee here is a live one; a record of
// an assembly whose grantees include the world's own program declares its own form.
[assembly: WireLeaf(typeof(Principal), typeof(WorldGrantWire), nameof(WorldGrantWire.WritePrincipal), nameof(WorldGrantWire.ReadPrincipal), nameof(WorldGrantWire.PrincipalSize), WorldGrantWire.PrincipalMinimumBytes)]
[assembly: WireLeaf(typeof(Grantee), typeof(WorldGrantWire), nameof(WorldGrantWire.WriteGrantee), nameof(WorldGrantWire.ReadGrantee), nameof(WorldGrantWire.GranteeSize), 3)]
[assembly: WireLeaf(typeof(WorldCapability), typeof(WorldGrantWire), nameof(WorldGrantWire.WriteCapability), nameof(WorldGrantWire.ReadCapability), nameof(WorldGrantWire.CapabilitySize), 1)]
[assembly: WireLeaf(typeof(GrantSubject), typeof(WorldGrantWire), nameof(WorldGrantWire.WriteSubject), nameof(WorldGrantWire.ReadSubject), nameof(WorldGrantWire.SubjectSize), WorldGrantWire.SubjectMinimumBytes)]
[assembly: WireLeaf(typeof(WorldChannelSelection), typeof(WorldGrantWire), nameof(WorldGrantWire.WriteChannelSelection), nameof(WorldGrantWire.ReadChannelSelection), nameof(WorldGrantWire.ChannelSelectionSize), WorldGrantWire.ChannelSelectionMinimumBytes)]
[assembly: WireLeaf(typeof(MutationKindMask), typeof(WorldGrantWire), nameof(WorldGrantWire.WriteKindMask), nameof(WorldGrantWire.ReadKindMask), nameof(WorldGrantWire.KindMaskSize), WorldGrantWire.KindMaskBytes)]
[assembly: WireLeaf(typeof(DocumentWriteMask), typeof(WorldGrantWire), nameof(WorldGrantWire.WriteWriteMask), nameof(WorldGrantWire.ReadWriteMask), nameof(WorldGrantWire.WriteMaskSize), sizeof(ulong))]
