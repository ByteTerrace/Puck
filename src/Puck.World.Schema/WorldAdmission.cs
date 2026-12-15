using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;
using Puck.Commands;
using Puck.Networking;

namespace Puck.World.Protocol;

/// <summary>The proof an admission entry accepts: a pinned signing key, a vouched chain, an authenticated federation
/// authority, or a host-validated OAuth identity. Each mode retains the World's own grants and disclosure policy.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldAdmissionTrustMode>))]
public enum WorldAdmissionTrustMode : byte {
    /// <summary>The pinned key signs the connecting peer's claim directly — no chain travels with it. Pins one
    /// individual (a friend, a known peer) without trusting whatever domain minted them.</summary>
    SignsDirectly,

    /// <summary>The pinned key is a domain root that vouches for an issuing key, which vouches for the connecting
    /// peer's subject key — a two-hop chain travels with the claim.</summary>
    Vouches,

    /// <summary><see cref="WorldAdmissionEntry.Domain"/> names an authenticated federation authority namespace (or
    /// <see cref="WorldAdmissionEntry.AnyAuthority"/>), and the row says what a traveler that authority hands over is
    /// minted. The proof behind it is <c>Puck.Networking.IAuthenticator</c>'s signed-claim challenge/proof handshake
    /// (<c>Puck.World.Protocol.WorldAttestedAuthenticator</c>) rather than an admission-door
    /// attestation claim, so such a row carries no <see cref="WorldAdmissionEntry.Algorithm"/> and no
    /// <see cref="WorldAdmissionEntry.PublicKey"/>, and <see cref="WorldAdmissionDoor"/> skips it when building its
    /// trust list. An arriving traveler's body index, profile id, and display name are all supplied by the handing
    /// authority; which authority is speaking is the only verified fact, so it is the only one trust is authored
    /// against.</summary>
    FederatedAuthority,

    /// <summary>A trusted host has validated an OAuth issuer and subject. Domain is the exact HTTPS issuer;
    /// Subject is exact. No signing key is stored in the world document. Grants still belong to this world.</summary>
    OAuth,
}
/// <summary>How much of an authority's document a peer is authorized to receive. Decided by the current admission
/// door policy, and carried on <see cref="WorldAdmissionVerdict.Tier"/>; every remote egress reads it and nothing else
/// decides disclosure.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldDisclosureTier>))]
public enum WorldDisclosureTier : byte {
    /// <summary>Pixels only. No document of any kind crosses.</summary>
    Frames,

    /// <summary>A <c>puck.world.projection.v1</c> document — what a visitor's client needs to render and be embodied.
    /// The wire default: a peer whose admission entry authors no tier receives this.</summary>
    Presentation,

    /// <summary>The whole <c>puck.world.definition.v1</c> document, verbatim — the sanctioned download. Authored
    /// explicitly, never defaulted into.</summary>
    Replica,
}
/// <summary>Which kind of federated arrival a <see cref="WorldAdmissionTrustMode.FederatedAuthority"/> row authorizes:
/// an embodied traveler (<see cref="Visitor"/>) or an unembodied screen/window observation (<see cref="Session"/>).
/// Omitting <see cref="WorldAdmissionEntry.Admits"/> authorizes both.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldAdmissionArrival>))]
public enum WorldAdmissionArrival : byte {
    /// <summary>An arriving body or party reservation, its traveler projection, and its routed input/submissions.</summary>
    Visitor,

    /// <summary>An unembodied screen, portal window, or infinity-layer observation session.</summary>
    Session,
}
/// <summary>One capability a verified admission entry mints for the connecting peer once its identity checks out —
/// the same fields <see cref="WorldGrant"/> carries for a Peer principal, minus <see cref="WorldGrant.Grantee"/>
/// itself (unknowable until <c>Server.WorldPopulation.TryAdmitRemotePeer</c> assigns the connection's body index and
/// generation) and minus the co-driving payloads (<see cref="WorldGrant.Reach"/>/<see cref="WorldGrant.Consent"/>/
/// <see cref="WorldGrant.Ceiling"/>), which are seat-authored pool mechanics that presuppose a body already exists.
/// <c>Server.WorldServer.TryAdmitPeerConnection</c> rebinds each template onto
/// <c>Principal.Peer(index, generation)</c> the moment the body is admitted, through the same
/// <c>Server.WorldServer.Grant</c> door the document's own <c>grants</c> section goes through — an admission-minted
/// grant is subject to the identical budget/exclusivity rules a live <c>world.grant</c> row is.</summary>
/// <param name="Capability">The capability minted.</param>
/// <param name="Subject">The subject it scopes to; <see langword="null"/> means the body this admission assigns,
/// resolved by <see cref="SubjectFor"/> once that index is known. An authored template cannot name a body index —
/// the door runs before the population picks one — so a row that must follow the admitted body omits its subject.</param>
/// <param name="Exclusive">Whether the mint is exclusive.</param>
/// <param name="Budget">The untrusted-principal per-tick dispatch budget — required by the live grant door on a
/// Drive/Observe row, and on an untrusted <c>Mutate</c>/<c>section:&lt;name&gt;</c> row, exactly as for any other
/// Peer/Addon grant; an admission entry that omits it on such a row mints a row the door refuses at admission
/// time.</param>
/// <param name="EventBudget">The untrusted-principal per-tick event-push budget for an Observe row over an
/// event-bearing subject.</param>
/// <param name="KindMask">The verb-scoped narrowing beneath a <c>Mutate</c>/<c>section:&lt;name&gt;</c> row —
/// required by the live grant door on an untrusted principal's such a row (an absent mask there is refused rather
/// than read as full reach).</param>
[WireRecord]
public readonly partial record struct WorldAdmissionGrant([WireSent] WorldCapability Capability, [WireSent] GrantSubject? Subject = null, [WireSent] bool Exclusive = false,
    [WireSent] ushort? Budget = null, [WireSent] ushort? EventBudget = null, [WireSent] MutationKindMask? KindMask = null) {
    /// <summary>Returns the concrete subject this template mints over for a body index.</summary>
    /// <param name="bodyIndex">The 0-based entity index admission assigned.</param>
    public GrantSubject SubjectFor(int bodyIndex) => (Subject ?? GrantSubject.Body(index: bodyIndex));

    /// <summary>Returns the concrete grant row this template mints: the grantee and the subject
    /// (<see cref="SubjectFor"/>) are the only fields filled in, every other field passes through unchanged.</summary>
    /// <param name="grantee">The admitted principal the row is minted to.</param>
    /// <param name="bodyIndex">The 0-based entity index admission assigned, read only when the template names no subject.</param>
    /// <returns>The minted row.</returns>
    public WorldGrant MintFor(Principal grantee, int bodyIndex) => new(Grantee: grantee, Capability: Capability, Subject: SubjectFor(bodyIndex: bodyIndex),
        Exclusive: Exclusive, Budget: Budget, EventBudget: EventBudget, KindMask: KindMask);
}
/// <summary>What one admission decision authorizes. Only <see cref="WorldAdmissionDoor"/> produces one — from a
/// verified attestation claim, from an already-verified identity re-matched against a candidate document, or from an
/// authenticated federation authority's namespace — so no ingress can mint authority by assembling grant rows of its
/// own.</summary>
/// <remarks>Its wire form is generated from the constructor, whose parameters are its members in wire order. A checkpoint
/// or tape restores a verdict through that form, since the value it restores travelled through a codec rather than a
/// fresh admission-door decision.</remarks>
[WireRecord]
public sealed partial record WorldAdmissionVerdict {
    internal WorldAdmissionVerdict([WireSent(Cap = WireLimits.MaxStringBytes)] string IdentityDomain, [WireSent(Cap = WireLimits.MaxStringBytes)] string IdentitySubject,
        [WireSent] WorldAdmissionTrustIdentity? TrustIdentity, [WireSent(Cap = WorldBodiesLimits.IndexLimit)] IReadOnlyList<WorldAdmissionGrant> Templates,
        [WireSent] WorldDisclosureTier Tier) {
        this.IdentityDomain = IdentityDomain;
        this.IdentitySubject = IdentitySubject;
        this.TrustIdentity = TrustIdentity;
        this.Templates = Templates;
        this.Tier = Tier;
    }

    /// <summary>Gets the verified identity's domain.</summary>
    public string IdentityDomain { get; }
    /// <summary>Gets the verified identity's subject; empty when the admitting entry pins none.</summary>
    public string IdentitySubject { get; }
    /// <summary>Gets the admitting entry's own authored grant templates.</summary>
    public IReadOnlyList<WorldAdmissionGrant> Templates { get; }
    /// <summary>Gets how much of this authority's document the admitted peer receives.</summary>
    public WorldDisclosureTier Tier { get; }
    /// <summary>The exact policy identity that authenticated this admission.</summary>
    public WorldAdmissionTrustIdentity? TrustIdentity { get; }

    /// <summary>Reconstructs a verdict from its own public fields, for a host that admits a connection it has already
    /// verified outside the door.</summary>
    /// <param name="identityDomain">The verified identity's domain.</param>
    /// <param name="identitySubject">The verified identity's subject.</param>
    /// <param name="templates">The admitting entry's own authored grant templates.</param>
    /// <param name="tier">How much of the authority's document the admitted peer receives.</param>
    /// <param name="trustIdentity">The retained authentication provenance.</param>
    /// <returns>The verdict.</returns>
    public static WorldAdmissionVerdict Restore(string identityDomain, string identitySubject, IReadOnlyList<WorldAdmissionGrant> templates, WorldDisclosureTier tier, WorldAdmissionTrustIdentity? trustIdentity) => new(
        IdentityDomain: identityDomain, IdentitySubject: identitySubject, Templates: templates, Tier: tier, TrustIdentity: trustIdentity);
}
/// <summary>One row of the <c>admission</c> section — durable configuration naming one identity or issuer this world
/// admits through a trusted transport, and what a peer verified under it is minted (see <see cref="Grants"/>). Never a live
/// grant row itself: <see cref="WorldAdmissionDoor"/> matches verified identities before population admission.
/// Its rows are keyed by <see cref="WorldRowKeys.Admission"/> and written live only by the operator, through the
/// <see cref="WorldSection.Admission"/> mutations. Absent (the default) admits no remote peer at all — deny by default,
/// the same posture an empty <c>Puck.Attestation.TrustList</c> already carries.</summary>
/// <param name="Domain">The trusted key's own id domain — a lowercase-hex SHA-256 fingerprint (64 characters). For
/// <see cref="WorldAdmissionTrustMode.Vouches"/> this must be <see cref="PublicKey"/>'s own fingerprint (a root is
/// self-certifying). For <see cref="WorldAdmissionTrustMode.SignsDirectly"/> it names the domain namespace this
/// individual is pinned under, which need not equal their own key's hash. For
/// <see cref="WorldAdmissionTrustMode.FederatedAuthority"/> it is not a key id at all: it names the authenticated
/// source-authority namespace, or <see cref="WorldAdmissionEntry.AnyAuthority"/> for any authority that completes the
/// federation handshake. For <see cref="WorldAdmissionTrustMode.OAuth"/> it is the exact HTTPS issuer.</param>
/// <param name="Mode">The trusted identity proof this row accepts.</param>
/// <param name="Grants">What a peer verified under this entry is minted, INSTEAD OF the blanket
/// <c>Control</c>/<c>all</c> every admitted peer used to receive unconditionally. Empty (never null) is a legitimate
/// authored choice: a verified-but-granted-nothing identity, admitted onto the connection table and able to hold a
/// socket open, but unable to submit anything the grant table would honor.</param>
/// <param name="Subject">The platform user id this entry pins, required for <see cref="WorldAdmissionTrustMode.SignsDirectly"/>
/// and refused for <see cref="WorldAdmissionTrustMode.Vouches"/> (a root vouches for every subject its two-hop chain
/// resolves, never one named here). OAuth requires an exact subject within its issuer, never a wildcard. Absent
/// pins no subject.</param>
/// <param name="Algorithm">Exactly <c>ecdsa-p256-sha256</c>, the only signing algorithm enabled by the
/// admission door's mandatory <c>attestation-v1-base</c> profile, required for a keyed row. Sealing algorithms and
/// optional signing extensions are refused by document validation. OAuth and federated-authority rows are keyless
/// and author none.</param>
/// <param name="PublicKey">The pinned key's actual <c>SubjectPublicKeyInfo</c> bytes, base64-encoded, required for a
/// keyed row — carried alongside the id because offline verification needs the real bytes, never a fetch
/// (docs/architecture/worlds.md, "Signed attestation": consulting the issuer at verification time is a ruled-out
/// design). OAuth and federated-authority rows author none.</param>
/// <param name="Disclosure">How much of this world's document a peer verified under this entry receives (see
/// <see cref="WorldDisclosureTier"/>). Absent resolves to <see cref="WorldDisclosureTier.Presentation"/>, so a
/// projection-only wire is the default and nothing has to be edited to stay closed.
/// <see cref="WorldDisclosureTier.Replica"/> is reachable only by authoring it.</param>
/// <param name="Admits">Which federated arrival kind this row authorizes (<see cref="WorldAdmissionArrival.Visitor"/>
/// or <see cref="WorldAdmissionArrival.Session"/>). Absent authorizes both.</param>
/// <param name="Guests">Additional seats a federated visitor may bring without independent identity proofs in
/// one transfer. The authenticated visitor is the first seat. A supplied proof must always verify.</param>
/// <param name="Endpoint">The <c>host:port</c> at which the authority this row names is reached, on a row that names one
/// authority namespace (<see cref="WorldAdmissionTrustMode.SignsDirectly"/>, whose <see cref="Subject"/> is the
/// namespace, or <see cref="WorldAdmissionTrustMode.FederatedAuthority"/> with an exact <see cref="Domain"/>). It is the
/// one place this world learns where another authority is reached for a traveller's way back
/// (<see cref="ReachedAt"/>): a way back to a world on another host dials only an endpoint a row vouches for, never one
/// a traveller's record supplies, and the authority answering there must still prove the namespace. Absent, a traveller
/// whose way back leads to that authority takes its door's fallback.</param>
public sealed record WorldAdmissionEntry(
    [property: DocumentText("an authority namespace")] string Domain,
    WorldAdmissionTrustMode Mode,
    IReadOnlyList<WorldAdmissionGrant> Grants,
    [property: DocumentText("a principal identifier")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Subject = null,
    [property: DocumentText("a signature algorithm")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Algorithm = null,
    [property: DocumentText("a public key")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PublicKey = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldDisclosureTier? Disclosure = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldAdmissionArrival? Admits = null,
    [property: DocumentText("a network endpoint")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Endpoint = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Guests = 0
) {
    /// <summary>Gets the authority namespace this row names, or <see langword="null"/> for a row that names none: the
    /// subject of a <see cref="WorldAdmissionTrustMode.SignsDirectly"/> row, or the exact domain of a
    /// <see cref="WorldAdmissionTrustMode.FederatedAuthority"/> row.</summary>
    [JsonIgnore]
    public string? NamedAuthority => Mode switch {
        WorldAdmissionTrustMode.SignsDirectly => Subject,
        WorldAdmissionTrustMode.FederatedAuthority when !string.Equals(a: Domain, b: AnyAuthority, comparisonType: StringComparison.Ordinal) => Domain,
        _ => null,
    };

    /// <summary>Returns the endpoint at which <paramref name="authority"/> is reached, as this world's admission rows
    /// vouch for it (<see cref="Endpoint"/>): the endpoint of the row naming that authority, or <see langword="null"/>
    /// when none does. Validation refuses two rows naming one authority at two endpoints.</summary>
    /// <param name="rows">The admission rows, or <see langword="null"/> for none.</param>
    /// <param name="authority">The authority namespace.</param>
    /// <returns>The vouched endpoint, or <see langword="null"/>.</returns>
    public static string? ReachedAt(IReadOnlyList<WorldAdmissionEntry>? rows, string authority) {
        foreach (var row in (rows ?? [])) {
            if ((row?.Endpoint is { } endpoint) && string.Equals(a: row.NamedAuthority, b: authority, comparisonType: StringComparison.Ordinal)) {
                return endpoint;
            }
        }
        return null;
    }

    /// <summary>Gets the tier this entry mints — <see cref="Disclosure"/>, or
    /// <see cref="WorldDisclosureTier.Presentation"/> when it authors none.</summary>
    [JsonIgnore]
    public WorldDisclosureTier Tier => (Disclosure ?? WorldDisclosureTier.Presentation);

    /// <summary>Returns whether this row authorizes <paramref name="kind"/> (<see langword="null"/> matches any arrival row).</summary>
    public bool AdmitsArrival(WorldAdmissionArrival? kind) =>
        ((kind is null) || (Admits is null) || (Admits.Value == kind.Value));

    /// <summary>The <see cref="Domain"/> value a <see cref="WorldAdmissionTrustMode.FederatedAuthority"/> row uses to
    /// name every authority that completes the federation handshake rather than one namespace.</summary>
    public const string AnyAuthority = "*";

    /// <summary>Returns the row that pins one signing key: it trusts a claim the key signs directly as
    /// <paramref name="subject"/>, under the key's own fingerprint as its domain, vouches that the authority is
    /// reached at <paramref name="endpoint"/> when one is given (<see cref="ReachedAt"/>), and grants nothing beyond
    /// that.</summary>
    /// <param name="subject">The subject the key's holder signs as.</param>
    /// <param name="subjectPublicKeyInfo">The key's DER <c>SubjectPublicKeyInfo</c> bytes.</param>
    /// <param name="endpoint">The <c>host:port</c> the authority listens at, or <see langword="null"/> when none is vouched.</param>
    /// <returns>The row; document validation judges the key and endpoint.</returns>
    public static WorldAdmissionEntry Pin(string subject, ReadOnlySpan<byte> subjectPublicKeyInfo, string? endpoint = null) => new(
        Domain: Puck.Attestation.KeyId.ComputeKeyHash(subjectPublicKeyInfo: subjectPublicKeyInfo),
        Mode: WorldAdmissionTrustMode.SignsDirectly,
        Grants: [],
        Subject: subject,
        Algorithm: Puck.Attestation.AttestationAlgorithms.EcdsaP256Sha256,
        PublicKey: Convert.ToBase64String(inArray: subjectPublicKeyInfo.ToArray()),
        Endpoint: endpoint
    );
}
