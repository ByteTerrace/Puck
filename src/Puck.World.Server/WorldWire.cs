namespace Puck.World.Server;

/// <summary>The wire identity of this World build. <c>Identity</c> is written by <c>WireIdentityGenerator</c> from this
/// assembly's source and every wire source it references (the networking substrate, attestation, assets, state, the
/// schema, authoring and the protocol), so it covers every byte any World connection carries. Every
/// <see cref="WorldPeerNetwork"/> offers it at the peer handshake, the first exchange of every connection, and a peer of
/// another build is refused there by name.</summary>
[WireIdentity(member: "Identity", domain: "world")]
public static partial class WorldWire;
