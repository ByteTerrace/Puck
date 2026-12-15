using Puck.Commands;
using Puck.Networking;
using Puck.World.Protocol;

// The wire forms of the types this assembly's wire records hold whose codecs are written by hand: a closed union or a
// validated kind table a record cannot state. A record member of one of these types is sent through the codec named
// here (WireRecordGenerator).
[assembly: WireShape(typeof(WorldDurableWatermark))]
[assembly: WireShape(typeof(WorldDocumentVersion))]
[assembly: WireLeaf(typeof(PlayerIntent), typeof(WorldWireCodec), nameof(WorldWireCodec.WriteIntent), nameof(WorldWireCodec.ReadIntent), nameof(WorldWireCodec.IntentSize), WorldWireCodec.IntentMinimumBytes)]
[assembly: WireLeaf(typeof(IntentSource), typeof(WorldWireCodec), nameof(WorldWireCodec.WriteIntentSource), nameof(WorldWireCodec.ReadIntentSource), nameof(WorldWireCodec.IntentSourceSize), 1)]
[assembly: WireLeaf(typeof(Principal), typeof(WorldGrantWire), nameof(WorldGrantWire.WritePrincipal), nameof(WorldGrantWire.ReadPrincipal), nameof(WorldGrantWire.PrincipalSize), WorldGrantWire.PrincipalMinimumBytes)]
