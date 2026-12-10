# Research: browser transport, identity and the table's wire

A research record for [the web and phone plan](../web-and-phone.md): how a browser, and later a phone, joins a table
world on a hosted authority and reads only what disclosure lets it read. It is a snapshot of the code it read and loses
to the decision and the code.

## Recommendation

1. **Transport: WebTransport over HTTP/3, served by the silo's own QUIC listener.** The silo keeps its self-signed
   certificate made over its key, and the browser pins it with `serverCertificateHashes`. The transport sits behind
   `Puck.Networking` as a second `IPeerTransport`, so `PeerStream` and the World codecs do not change. The fallback is
   WebSocket over TLS, for browsers without WebTransport and networks that block UDP. Under it messages stay
   authenticated end to end, but anything that terminates TLS on the way can read them, and that weaker guarantee is
   stated. WebRTC data channels are rejected.
2. **Identity: a guest key minted on the first visit, vouched for by a guest sign-in provider on the host's existing
   issuer.** The key is a non-extractable WebCrypto P-256 key kept in IndexedDB. Linking an account later means the
   account's sign-in vouches for the same key. No admission row admits a self-certified key today, so the voucher is
   required.
3. **Wire: a new federation request for a remote session with no body.** It admits a session through
   `TryAdmitSession`, streams that session's own disclosed view, and accepts submissions re-stamped with the session's
   principal. Both halves exist in process; the wire request does not.
4. **Carrying a table moves only what the rules choose to carry, at a hand boundary.** The hosted table starts from the
   standard's document plus those carried rows, never from a checkpoint the browser produced. The tables decision
   forbids a seated party as dealer, so a hand dealt in the tab is compromised once a second human sits down.

## Browser transport

The authority speaks QUIC alone: "There is no TCP fallback" (`src/Puck.World.Server/README.md:1893`), and
`src/Puck.World.Server/WorldPeerNetwork.cs:62` throws without it. The seam is `IPeerTransport` and `IPeerConnection`
(`src/Puck.Networking/Peers/IPeerTransport.cs:10-50`). The peer refuses an empty `RemoteTransportKey` as
`ChannelUnbound` and requires the offered key to equal the key proved at TLS (`docs/reference/networking.md:301-309`).
The transport-lane decision rules out depending on unreliable delivery
(`docs/decisions/worlds-and-federation.md:713-718`), so datagrams are not needed.

Browser support:

- WebTransport: Chrome 97+, Edge 98+, Firefox 114+, Safari and iOS Safari 26.4+, Baseline since March 2026
  ([caniuse](https://caniuse.com/webtransport),
  [webrtc.ventures](https://webrtc.ventures/2026/04/webtransport-is-now-baseline-what-it-means-for-real-time-media/)).
- `serverCertificateHashes`: Chrome and Edge 100+, Firefox 125+, iOS Safari 26.4+
  ([caniuse](https://caniuse.com/mdn-api_webtransport_webtransport_options_servercertificatehashes_parameter)).
- WebSocket is universal, which is why it is the fallback.

Certificate-bound identity:

- The W3C specification limits a pinned certificate to two weeks and "does not provide any means of authenticating the
  client" in the TLS handshake ([W3C §14.4](https://www.w3.org/TR/webtransport/)), so the browser never fills
  `RemoteTransportKey`.
- The client is still bound: it signs `ChannelBinding.Bind(nonce, clientKeyHash, serverKeyHash)`
  (`src/Puck.Attestation/ChannelBinding.cs:26`) over the server's fresh nonce, the server key hash being the pinned one,
  and the pin means nothing terminates TLS in the middle. The peer handshake needs a second binding mode, "server key
  pinned, client key proved in band", decided in one place, the handshake.
- `exportKeyingMaterial` would give a true channel binding. It ships in Chrome 159 and Firefox 155, not yet on iOS or
  Android ([caniuse](https://caniuse.com/mdn-api_webtransport_exportkeyingmaterial)), and .NET's `QuicConnection` has
  no exporter; only msquic offers one, as a preview
  ([msquic](https://microsoft.github.io/msquic/msquicdocs/docs/api/ConnectionExportKeyingMaterial.html),
  [dotnet/runtime#112529](https://github.com/dotnet/runtime/issues/112529)).

Hosting on Azure without containers:

- The worker already sits behind an L4 load balancer on UDP 7825 (`docs/development/ci.md:136`), so HTTP/3 needs no
  Front Door.
- One `QuicListener` can offer both `puck-peer` and `h3` and choose options per connection. The `h3` profile needs more
  inbound streams than today's single one (`src/Puck.Networking/Peers/QuicPeerTransport.cs:38`).
- Kestrel's WebTransport has been experimental since .NET 7, and the .NET 11 notes say nothing of it
  ([devblogs](https://devblogs.microsoft.com/dotnet/experimental-webtransport-over-http-3-support-in-kestrel/),
  [ASP.NET Core 11](https://learn.microsoft.com/en-us/aspnet/core/release-notes/aspnetcore-11)). Under "Puck stands on
  its own", Puck owns a minimal HTTP/3 session layer (SETTINGS, extended CONNECT, QPACK with the static table only and
  WebTransport stream signals), learned from RFC 9114, RFC 9204, RFC 9220, draft-ietf-webtrans-http3 and the W3C API.

The fallback's hosting: Front Door supports WebSocket but talks HTTP/1.1 to the origin
([learn](https://learn.microsoft.com/en-us/azure/frontdoor/standard-premium/websocket)). TCP 443 already reaches Caddy,
which holds an ACME certificate the silo deliberately cannot read (`src/Puck.Azure.Resources/README.md:163-177`), so a
WebSocket either goes through Caddy as a relay on the same machine or needs a second certificate path.

WebRTC needs an ICE, DTLS and SCTP stack on the server, which the base library lacks, and its unreliable channels buy
nothing under the reliable-stream decision.

## Identity

What exists:

- A host issuer vouches for a per-run key after a sign-in, and worlds verify offline
  (`docs/decisions/worlds-and-federation.md:1295-1309`).
- The sign-in providers are `azure.api-users` (`src/Puck.World.Azure/EntraSignIn.cs:22`) and `puck.accounts`
  (`src/Puck.World.Server/WorldAccountSignIn.cs:18`); the second needs every key enrolled in advance.
- Admission matches only pinned `SignsDirectly` rows or a `Vouches` root domain
  (`src/Puck.World.Schema/WorldAdmissionDoor.cs:441-454`), and refuses a world with no key-bearing row (`:394-400`).

So the guest design is a `puck.guest` provider whose subject is the key's fingerprint, under its own root and rate
limited, and tables admit that root's domain.

Browser constraints:

- .NET's `ECDsa` throws `PlatformNotSupportedException` in the browser
  ([learn](https://learn.microsoft.com/en-us/dotnet/core/compatibility/cryptography/5.0/cryptography-apis-not-supported-on-blazor-webassembly)),
  so signing goes through WebCrypto.
- WebCrypto is asynchronous, but `ISigningOracle.Sign` is synchronous
  (`src/Puck.World.Protocol/Codecs/ISigningOracle.cs:14-19`) and the browser build is single threaded
  (`src/Puck.World.Browser/Puck.World.Browser.csproj:30`), so the oracle becomes asynchronous.
- Every peer message is signed (`docs/reference/networking.md:327-339`): one asynchronous WebCrypto signature per
  message on a phone.

What a seat with no body needs:

- Session principals exist, `session:<ordinal>:<epoch>` (`src/Puck.Commands/Principal.cs:83`, `:104`), and disclosure
  compares a reader against `Principal.Describe()` (`src/Puck.World.Schema/WorldStateDisclosure.cs:826-827`), so a seat
  row holding a session's token already discloses that seat's hand to that session.
- Seat principals are written today only from bodies, `principal(<body>)` and `chairPrincipal`
  (`docs/reference/state/worlds.md:154-161`).
- Missing: a rule-readable way, or an authored admission surface, to write an admitted session into a seat's row
  (`<game>Seat<s>Of`, `worlds/standard/games/cards/table.puck`). The epoch changes at every reconnect, so a seat is keyed
  by the verified identity and its token rewritten at each admission.
- `sessionAdmissionRow` grants Observe only (`worlds/standard/visitors.puck:25-31`); a table also needs a narrow Mutate
  grant for the inbox.

## What the wire carries

The producers of a recipient's view are `WorldStateDisclosure.Compose` and `Disclose`
(`src/Puck.World.Schema/WorldStateDisclosure.cs:175`, `:341`), behind `WorldRecipientView` and `WorldProjection.Compose`
(`src/Puck.World.Schema/WorldProjection.cs:569`), all in `Puck.World.Schema`, which the browser build references.

The gap is the stream:

- A remote `Observe` composes for the public observer, `m_server.DeliveryView(null, tier)`
  (`src/Puck.World.Server/WorldPeerHost.cs:2120`).
- Per-principal streams exist only for a traveller with a body (`ObserveTraveler`).
- Per-session views exist only in process: `WorldSessionObservation.View = server.DeliveryView(session, …)`
  (`src/Puck.World.Server/WorldSessionObservation.cs:22`) and `TryObserveAsSession`
  (`src/Puck.World.Server/WorldServer.Sessions.cs:64`). The new request wraps that view in a wire sink, as
  `WorldFederationProjectionSink` does.

Moves arrive as ordinary submissions writing the seat's sealed inbox (`worlds/standard/sealed.puck`). The door already
re-stamps every payload's principal with the admitted identity, so a move cannot claim another seat. The tables decision
asks for this shape: "a seat's private view is a session the seat's own authority opens with the table"
(`docs/decisions/worlds-and-federation.md:1148-1153`).

The federation codec and its client half sit in `Puck.World.Server`, which also references Audio, Shaders, Storage and
Hosting; whether they compile for the browser is unknown.

## Carrying a table's authority

What exists: a fenced authority store whose epoch and fence token advance in one root compare-and-swap, with every write
bound to that fence; the checkpoint codec (`WorldAuthorityCheckpointCodec`); the rule that a restored image never
replaces the definition the host runs (`docs/plans/hub-and-saves.md`, I15); the release's drain-and-activate
transaction; body transfer with escrow and custody; and `WorldStateFollow`.

What is missing: the world tick in the browser; a protocol for handing a world's authority across trust domains
(freeze, carry, redirect the seats); fresh randomness, since a draw's seed folds only the document seed, the instance
identity and the site (`docs/decisions/worlds-and-federation.md:1170-1173`) and a hosted table needs entropy no seat
knows; and an authored carry set, the public rows that survive the move.

## Risks

- UDP is blocked on many corporate and hotel networks, so the fallback carries real traffic.
- A pinned certificate lasts at most 14 days, so the silo rotates it and publishes the current hashes; the hash covers
  the whole certificate, not only the key.
- Per-message signing costs something on a phone. Card-table message rates are low; the cost is unmeasured.
- A WebSocket relayed through Caddy leaves the silo's process boundary for the TLS hop.

## Unknown

- Whether HKDF, the attestation codec and `Puck.World.Server` work in the browser build.
- Whether any browser ships WebTransport over HTTP/2.
- A phone's behaviour while the browser is in the background; the disconnect lease (`docs/plans/remote-content.md`)
  is unbuilt.
- How predictable a hosted instance's identity is.

## Found while reading

- `WorldAdmissionDoor.Purpose = "puck.world.tcp-admission"` (`src/Puck.World.Schema/WorldAdmissionDoor.cs:525`) names
  TCP on a QUIC-only wire. Renaming it changes the claim's purpose, so it lands with the transport work.
