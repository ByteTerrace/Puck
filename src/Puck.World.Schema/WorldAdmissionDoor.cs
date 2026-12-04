using System.Security.Cryptography;
using Puck.Attestation;

namespace Puck.World.Protocol;

/// <summary>An identity-door refusal — separate from <c>WorldHelloRefusal</c> by construction (see that
/// enum's own remarks): a version mismatch and an identity refusal must never share one spelling.</summary>
public enum WorldAdmissionRefusal : byte {
    /// <summary>This world authors no <c>admission</c> section (or an empty one) — no remote peer can ever verify,
    /// regardless of what it offers.</summary>
    NoAdmissionEntries,

    /// <summary>The trust list built from this document's admission entries could not accept the claim's chain, or
    /// the entries themselves do not form a valid trust list — see the carried detail for the exact reason (window,
    /// signature, algorithm, chain shape, self-certification).</summary>
    ChainRefused,

    /// <summary>The claim verified, but its payload does not carry the exact challenge this connection was issued —
    /// a genuine signature over a stale, foreign, or fabricated nonce.</summary>
    ChallengeMismatch,

    /// <summary>The claim verified against the trust list, but no admission entry names the exact (domain, subject,
    /// mode) that decided it — structurally unreachable given the trust list is built from these same entries, kept
    /// as a named refusal rather than an assert so this stays a refusal rather than a null-reference escape if that
    /// ever stops holding.</summary>
    NoMatchingEntry,

    /// <summary>A traveler arrived from an authenticated federation authority, but no
    /// <see cref="WorldAdmissionTrustMode.FederatedAuthority"/> entry names that authority namespace or
    /// <see cref="WorldAdmissionEntry.AnyAuthority"/>.</summary>
    NoArrivalAuthority,
}
/// <summary>
/// The identity door a remote QUIC peer crosses after <c>WorldHelloDoor</c>'s protocol-version check succeeds
/// — a challenge-response over <c>Puck.Attestation</c>'s signed attestations. <c>Server.WorldPeerHost</c> is the
/// one caller: it mints a fresh challenge per connection attempt, reads back a claim (and, for a
/// <see cref="WorldAdmissionTrustMode.Vouches"/> entry, its two-hop chain) over the socket, and calls
/// <see cref="TryAdmit"/> off the tick thread — this door touches no server state beyond a snapshot of the current
/// document's <see cref="WorldAdmissionEntry"/> rows, which is why it is safe to run there (mirrors
/// <c>WorldHelloDoor</c>'s own off-tick-thread reasoning; see <c>WorldPeerHost</c>'s class remarks).
/// <para><b>Freshness is the challenge nonce, not attestation's own audience/sequence machinery.</b> The claim is
/// directed (<see cref="Audience"/>-bound) and carries no sequence, which <see cref="AttestationProfile"/>'s
/// own docs call "replayable at its own audience" for a durable carried claim. That is fine here because this is
/// not a durable carried claim: <see cref="NewChallenge"/> mints a fresh cryptographically random nonce per
/// connection attempt, and this door additionally requires the claim's own payload bytes to equal that exact nonce
/// (<see cref="TryAdmit"/>'s own check below — attestation's verifier does not interpret payload content at all, so
/// this is this door's own responsibility, not a gap in the library). A captured claim only ever verifies against
/// the one nonce it was signed over, and a nonce is never reused, so replay against this door is defeated by nonce
/// uniqueness rather than by the audience/sequence story attestation carries for other purposes (durable cross-world
/// claims, issuer re-attestation).</para>
/// </summary>
public static class WorldAdmissionDoor {
    /// <summary>Whether an entry's operator templates are pinned to one subject at Replica, without payloads.</summary>
    public static bool AllowsOperatorTemplates(WorldAdmissionEntry entry) => !entry.Grants.Any(row => row.Capability == WorldCapability.Operate) ||
        (entry.Tier == WorldDisclosureTier.Replica && entry.Mode is WorldAdmissionTrustMode.SignsDirectly or WorldAdmissionTrustMode.OAuth &&
        !string.IsNullOrWhiteSpace(entry.Domain) && !entry.Domain.Contains('*') && !string.IsNullOrWhiteSpace(entry.Subject) && !entry.Subject.Contains('*') &&
        entry.Grants.Where(row => row.Capability == WorldCapability.Operate).All(row => row.Subject == GrantSubject.All && !row.Exclusive &&
            row.Budget is null && row.EventBudget is null && row.KindMask is null));

    // Document validation and live verification must interpret a keyed admission row identically. Keep only the
    // row-to-attestation mapping here; the validator still reports shape errors and browser crypto deferrals itself.
    internal static TrustListEntry TrustEntry(WorldAdmissionEntry entry, byte[] spki) => new(
        PinnedId: new KeyId {
            Algorithm = (entry.Algorithm ?? string.Empty),
            Domain = (entry.Domain ?? string.Empty),
            KeyHash = KeyId.ComputeKeyHash(subjectPublicKeyInfo: spki),
            Subject = ((entry.Mode == WorldAdmissionTrustMode.Vouches) ? null : entry.Subject),
        },
        PublicKeySubjectPublicKeyInfo: spki,
        Mode: ((entry.Mode == WorldAdmissionTrustMode.Vouches) ? AttestationTrustMode.Vouches : AttestationTrustMode.SignsDirectly),
        Reach: NoReach,
        MaximumAge: null
    );
    private static TrustList BuildTrustList(IReadOnlyList<WorldAdmissionEntry> entries, TimeSpan? defaultMaximumAge, TimeSpan? rootBindingMaximumAge, TimeSpan? subjectBindingMaximumAge) {
        var list = new List<TrustListEntry>(capacity: entries.Count);

        foreach (var entry in entries) {
            if (entry.Mode is WorldAdmissionTrustMode.FederatedAuthority or WorldAdmissionTrustMode.OAuth) {
                // Keyless by construction: an arrival row authorizes a namespace the federation handshake already
                // authenticated, so it can never verify a attestation claim.
                continue;
            }

            // Validation requires a keyed row's key and algorithm; an absent one builds an entry the TrustList
            // constructor below refuses.
            var spki = Convert.FromBase64String(s: (entry.PublicKey ?? string.Empty));
            // The AUTHORED Domain is what is trusted and later matched against — never a recomputed value. For
            // Vouches mode, TrustListEntry.Validate() (called by the TrustList constructor below) refuses an entry
            // whose Domain does not actually equal ComputeKeyHash(spki) (the root-self-certification rule), so an
            // authored typo refuses the WHOLE trust list rather than silently trusting a different root than the
            // document names.
            list.Add(item: TrustEntry(entry: entry, spki: spki));
        }

        return new TrustList(
            defaultMaximumAge: defaultMaximumAge,
            defaultRootBindingMaximumAge: rootBindingMaximumAge,
            defaultSubjectBindingMaximumAge: subjectBindingMaximumAge,
            entries: list,
            replayAcceptanceHorizon: null
        );
    }

    /// <summary>Decodes one admission attestation under the door-owned mandatory base CBOR profile.</summary>
    public static SignedAttestation DecodeAttestation(ReadOnlySpan<byte> wire) => Profile.DecodeAttestation(
        codec: Codec,
        wire: wire
    );
    /// <summary>Binds an admission challenge nonce to both authenticated transport endpoints so a valid proof
    /// elicited on one peer link cannot be relayed onto another connection.</summary>
    /// <param name="challenge">The exact nonce <see cref="NewChallenge"/> minted for this connection attempt.</param>
    /// <param name="clientKeyHash">The authenticated connecting peer's key fingerprint.</param>
    /// <param name="serverKeyHash">The authenticated accepting peer's key fingerprint.</param>
    /// <returns>The endpoint-bound challenge bytes carried in the signed claim.</returns>
    /// <exception cref="ArgumentException">The challenge length or either transport key fingerprint is invalid.</exception>
    public static byte[] BindChallenge(ReadOnlySpan<byte> challenge, string clientKeyHash, string serverKeyHash) {
        if ((challenge.Length != ChallengeBytes) || string.IsNullOrWhiteSpace(value: clientKeyHash) || string.IsNullOrWhiteSpace(value: serverKeyHash)) {
            throw new ArgumentException(message: "admission challenges require a 32-byte nonce and both authenticated transport key hashes");
        }
        return ChannelBinding.Bind(
            clientKeyHash: clientKeyHash,
            label: "puck.world.tcp-admission.v1",
            nonce: challenge,
            serverKeyHash: serverKeyHash
        );
    }
    /// <summary>Mints a fresh, cryptographically random challenge nonce.</summary>
    public static byte[] NewChallenge() => RandomNumberGenerator.GetBytes(count: ChallengeBytes);
    /// <summary>Verifies one connecting peer's presented identity against this world's authored admission entries.</summary>
    /// <param name="entries">The document's current <c>admission</c> rows (a snapshot; see this class's remarks).</param>
    /// <param name="challenge">The exact nonce <see cref="NewChallenge"/> minted for this connection attempt.</param>
    /// <param name="clientKeyHash">The authenticated connecting peer's transport key fingerprint.</param>
    /// <param name="serverKeyHash">The authenticated accepting peer's transport key fingerprint.</param>
    /// <param name="claim">The peer's signed attestation carrying the endpoint-bound challenge.</param>
    /// <param name="chain">The peer's presented chain (0, 1, or 2 bindings — attestation's own depth rule governs which
    /// counts are even reachable for a given trust entry).</param>
    /// <param name="now">The verification instant — an admission-boundary read, never a mid-tick one; see
    /// attestation verification contract's own remarks on why that is legitimate here.</param>
    public static AdmissionOutcome TryAdmit(
        IReadOnlyList<WorldAdmissionEntry>? entries,
        ReadOnlySpan<byte> challenge,
        string clientKeyHash,
        string serverKeyHash,
        SignedAttestation claim,
        IReadOnlyList<SignedAttestation> chain,
        DateTimeOffset now
    ) {
        ArgumentNullException.ThrowIfNull(argument: claim);
        ArgumentNullException.ThrowIfNull(argument: chain);

        if (
            (entries is not { Count: > 0 } rows) ||
            !rows.Any(predicate: static entry => (entry.Mode is WorldAdmissionTrustMode.SignsDirectly or WorldAdmissionTrustMode.Vouches))
        ) {
            return AdmissionOutcome.Refuse(
                detail: "this world authors no key-bearing admission entries; no remote peer can ever verify",
                refusal: WorldAdmissionRefusal.NoAdmissionEntries
            );
        }

        if ((challenge.Length != ChallengeBytes) || string.IsNullOrWhiteSpace(value: clientKeyHash) || string.IsNullOrWhiteSpace(value: serverKeyHash)) {
            return AdmissionOutcome.Refuse(
                detail: "the connection challenge or transport endpoint identity is invalid",
                refusal: WorldAdmissionRefusal.ChallengeMismatch
            );
        }

        // The document validator already refuses a malformed admission row at load (base64 shape, algorithm,
        // self-certification), so a build failure here is a backstop against a document that somehow reached this
        // door without crossing that gate — and a backstop that throws past its own caller is not one.
        if (!TryBuildTrustList(
            entries: rows,
            reason: out var trustReason,
            trustList: out var trustList
        )) {
            return AdmissionOutcome.Refuse(
                detail: trustReason,
                refusal: WorldAdmissionRefusal.ChainRefused
            );
        }

        var result = Profile.VerifyChain(
            chain: chain,
            claim: claim,
            codec: Codec,
            expectedAudience: Audience,
            expectedPurpose: Purpose,
            now: now,
            trustList: trustList!
        );

        if (
            !result.Verified ||
            result.RequiresReplayCommit
        ) {
            return AdmissionOutcome.Refuse(
                WorldAdmissionRefusal.ChainRefused,
                (result.RefusalReason ?? "refused")
            );
        }

        var expectedChallenge = BindChallenge(
            challenge: challenge,
            clientKeyHash: clientKeyHash,
            serverKeyHash: serverKeyHash
        );

        if (
            (claim.PayloadKind != AttestationPayloadKind.Opaque) ||
            !CryptographicOperations.FixedTimeEquals(
                left: expectedChallenge,
                right: claim.PayloadBytes.Span
            )
        ) {
            return AdmissionOutcome.Refuse(
                detail: "the signed claim does not carry the exact endpoint-bound challenge this connection was issued",
                refusal: WorldAdmissionRefusal.ChallengeMismatch
            );
        }

        var domain = claim.Header.Domain;
        var subject = claim.Header.Subject;

        if (!TryMatchEntry(
            trustIdentity: ((result.TrustEntry is { } selected) ? WorldAdmissionTrustIdentity.FromVerified(entry: selected) : null),
            domain: domain,
            entries: rows,
            subject: subject,
            verdict: out var matched
        )) {
            return AdmissionOutcome.Refuse(
                detail: $"claim verified for domain '{domain}' subject '{(subject ?? "(none)")}', but no authored admission entry names it",
                refusal: WorldAdmissionRefusal.NoMatchingEntry
            );
        }

        return AdmissionOutcome.Admit(verdict: matched) with { ValidThrough = result.ValidThrough };
    }
    /// <summary>Returns whether any arrival row (<see cref="WorldAdmissionArrival.Visitor"/> or
    /// <see cref="WorldAdmissionArrival.Session"/>) authorizes <paramref name="sourceAuthority"/>.</summary>
    public static bool AdmitsAnyArrival(IReadOnlyList<WorldAdmissionEntry>? entries, string sourceAuthority) =>
        ((TryAdmitArrival(entries: entries, sourceAuthority: sourceAuthority, verdict: out _, kind: WorldAdmissionArrival.Visitor) is null) ||
        (TryAdmitArrival(entries: entries, sourceAuthority: sourceAuthority, verdict: out _, kind: WorldAdmissionArrival.Session) is null));

    /// <summary>Decides what a traveler or session handed over by an already-authenticated federation authority is minted.</summary>
    /// <remarks>Performs no cryptographic verification: the caller must already have completed
    /// <c>Puck.Networking.IAuthenticator</c>'s signed-claim challenge/proof handshake for <paramref name="sourceAuthority"/>, or be
    /// the in-process authority that produced the namespace itself. The verdict's identity fields name the AUTHORITY,
    /// never anything the traveler's own payload asserts.</remarks>
    /// <param name="entries">The document's current <c>admission</c> rows.</param>
    /// <param name="sourceAuthority">The authenticated source-authority namespace.</param>
    /// <param name="verdict">What the arrival is minted, when admitted.</param>
    /// <param name="kind">Which arrival kind is asking, or <see langword="null"/> when any arrival row matches.</param>
    /// <returns>The named refusal, or <see langword="null"/> when admitted.</returns>
    public static WorldAdmissionRefusal? TryAdmitArrival(IReadOnlyList<WorldAdmissionEntry>? entries, string sourceAuthority, out WorldAdmissionVerdict? verdict, WorldAdmissionArrival? kind = null) {
        verdict = null;

        if (entries is not { Count: > 0 } rows) {
            return WorldAdmissionRefusal.NoAdmissionEntries;
        }

        WorldAdmissionEntry? sessionNamed = null;
        WorldAdmissionEntry? wildcard = null;
        var hasClientSession = TrySplitClientSession(
            keyDomain: out var clientDomain,
            keySubject: out var clientSubject,
            sourceAuthority: sourceAuthority
        );

        foreach (var entry in rows) {
                if (!AllowsOperatorTemplates(entry)) { continue; }
            if ((entry.Mode != WorldAdmissionTrustMode.FederatedAuthority) || !entry.AdmitsArrival(kind: kind)) {
                continue;
            }

            if (string.Equals(
                a: entry.Domain,
                b: sourceAuthority,
                comparisonType: StringComparison.Ordinal
            )) {
                verdict = new WorldAdmissionVerdict(
                    TrustIdentity: WorldAdmissionTrustIdentity.FromEntry(entry: entry),
                    IdentityDomain: sourceAuthority,
                    IdentitySubject: string.Empty,
                    Templates: entry.Grants,
                    Tier: entry.Tier
                );

                return null;
            }

            if (
                hasClientSession &&
                (sessionNamed is null) &&
                (string.Equals(a: entry.Domain, b: clientDomain, comparisonType: StringComparison.Ordinal) ||
                ((clientSubject.Length > 0) && string.Equals(a: entry.Domain, b: clientSubject, comparisonType: StringComparison.Ordinal)))
            ) {
                sessionNamed = entry;
            }

            // A named authority beats the wildcard wherever both are authored, whichever order they appear in.
            wildcard ??= (string.Equals(
                a: entry.Domain,
                b: WorldAdmissionEntry.AnyAuthority,
                comparisonType: StringComparison.Ordinal
            )
                ? entry
                : null
            );
        }

        if ((sessionNamed ?? wildcard) is { } matched) {
            verdict = new WorldAdmissionVerdict(
                TrustIdentity: WorldAdmissionTrustIdentity.FromEntry(entry: matched),
                IdentityDomain: sourceAuthority,
                IdentitySubject: string.Empty,
                Templates: matched.Grants,
                Tier: matched.Tier
            );

            return null;
        }

        return WorldAdmissionRefusal.NoArrivalAuthority;
    }
    /// <summary>Finds the row that still admits an arrival under the row identity its admission retained
    /// (<see cref="WorldAdmissionVerdict.TrustIdentity"/>): the federated-authority row with the same key
    /// (<see cref="WorldRowKeys.Admission"/>) and mode that still authorizes <paramref name="kind"/>. A row that was removed,
    /// re-pinned under another mode or split to the other arrival kind admits it no longer.</summary>
    /// <param name="entries">The admission rows the arrival is re-decided against.</param>
    /// <param name="admission">The admitting row's identity, retained from the arrival's verdict.</param>
    /// <param name="kind">The arrival kind.</param>
    /// <returns>The admitting row, or <see langword="null"/> when no row with that identity admits the arrival.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="admission"/> is <see langword="null"/>.</exception>
    public static WorldAdmissionEntry? AdmittingArrivalRow(IReadOnlyList<WorldAdmissionEntry>? entries, WorldAdmissionTrustIdentity admission, WorldAdmissionArrival kind) {
        ArgumentNullException.ThrowIfNull(argument: admission);

        foreach (var entry in (entries ?? [])) {
            if ((entry.Mode == WorldAdmissionTrustMode.FederatedAuthority) && entry.AdmitsArrival(kind: kind) && AllowsOperatorTemplates(entry: entry) &&
                (WorldAdmissionTrustIdentity.FromEntry(entry: entry) == admission)) {
                return entry;
            }
        }
        return null;
    }

    // Parses a session-qualified client authority (`<64-hex-domain>/<subject>/<32-hex-session>`, which
    // WorldAttestedAuthenticator derives from a session-bound claim, the domain being a direct key's or an issuer root's
    // fingerprint) so a FederatedAuthority row naming the domain or the subject still matches while preserving the
    // per-run sourceAuthority on the verdict.
    private static bool TrySplitClientSession(string sourceAuthority, out string keyDomain, out string keySubject) {
        keyDomain = string.Empty;
        keySubject = string.Empty;
        var lastSlash = sourceAuthority.LastIndexOf(value: '/');

        if ((lastSlash <= 0) || ((sourceAuthority.Length - lastSlash - 1) != 32) || !Guid.TryParseExact(input: sourceAuthority.AsSpan(start: (lastSlash + 1)), format: "N", result: out _)) {
            return false;
        }
        var prefix = sourceAuthority.AsSpan(start: 0, length: lastSlash);
        var firstSlash = prefix.IndexOf(value: '/');

        if ((firstSlash == 64) && (prefix.Length > 65)) {
            for (var i = 0; (i < 64); i++) {
                var ch = prefix[i];
                if (!(((ch >= '0') && (ch <= '9')) || ((ch >= 'a') && (ch <= 'f')))) {
                    return false;
                }
            }
            keyDomain = prefix[..64].ToString();
            keySubject = prefix[65..].ToString();
            return true;
        }
        return false;
    }
    /// <summary>Builds the trust list this world's key-bearing admission entries form, refusing by name rather than
    /// throwing. The seam a second consumer of the same trust decision uses — a counterpart's border attestation is
    /// believed on the same keys a connection is.</summary>
    /// <param name="entries">The document's <c>admission</c> rows.</param>
    /// <param name="trustList">The trust list on success.</param>
    /// <param name="reason">The named refusal on failure.</param>
    /// <param name="defaultMaximumAge">The verifier-side maximum claim age applied to every entry that does not
    /// override it, or <see langword="null"/> for no ceiling beyond the issuer's own signed window (the connection
    /// door's own posture — a fresh per-connection nonce already bounds replay independent of claim age).</param>
    /// <param name="rootBindingMaximumAge">The verifier-side maximum age of a vouching root's binding of an issuing key,
    /// or <see langword="null"/> to inherit <paramref name="defaultMaximumAge"/> (the attestation library's rule, so a
    /// claim ceiling never silently disappears from the bindings).</param>
    /// <param name="subjectBindingMaximumAge">The verifier-side maximum age of an issuing key's binding of a subject
    /// key, or <see langword="null"/> to inherit <paramref name="defaultMaximumAge"/>.</param>
    /// <returns><see langword="true"/> when the entries form a valid trust list with at least one key-bearing row.</returns>
    public static bool TryBuildTrustList(IReadOnlyList<WorldAdmissionEntry>? entries, out TrustList? trustList, out string reason, TimeSpan? defaultMaximumAge = null,
        TimeSpan? rootBindingMaximumAge = null, TimeSpan? subjectBindingMaximumAge = null) {
        trustList = null;

        if (
            (entries is not { Count: > 0 } rows) ||
            !rows.Any(predicate: static entry => (entry.Mode != WorldAdmissionTrustMode.FederatedAuthority))
        ) {
            reason = "this world authors no key-bearing admission entries; no signed claim can ever verify";

            return false;
        }

        try {
            trustList = BuildTrustList(
                defaultMaximumAge: defaultMaximumAge,
                entries: rows,
                rootBindingMaximumAge: rootBindingMaximumAge,
                subjectBindingMaximumAge: subjectBindingMaximumAge
            );
        } catch (Exception exception) when ((exception is FormatException or ArgumentException or CryptographicException)) {
            reason = $"this world's authored admission entries do not form a valid trust list: {exception.Message}";

            return false;
        }

        reason = string.Empty;

        return true;
    }
    /// <summary>Matches the exact verified trust identity against admission entries, retaining mode, pinned key,
    /// domain and subject from <see cref="TryAdmit"/> at first connection — factored out so
    /// a later re-authorization (an admission change or a reset re-checking an already-connected peer against the
    /// current policy rather than the connection-time one — see <c>Server.WorldGrants.ReauthorizePeers</c>)
    /// can never drift from what a fresh connection would decide. This performs no cryptographic verification at
    /// all — the caller already holds a verified identity; this only asks "does this set of admission entries still
    /// trust it, and if so, what does the matching entry mint."</summary>
    /// <param name="entries">The admission entries to match against — a candidate document's own, when
    /// re-authorizing at rebuild.</param>
    /// <param name="domain">The already-verified identity's domain.</param>
    /// <param name="subject">The claim's verified subject, including a vouching chain's resolved subject.</param>
    /// <param name="verdict">What the matching entry authorizes, when matched.</param>
    /// <returns><see langword="true"/> when an entry matches.</returns>
    /// <param name="trustIdentity">The exact mode and pinned identity that authenticated the original admission.</param>
    public static bool TryMatchEntry(IReadOnlyList<WorldAdmissionEntry>? entries, string? domain, string? subject, WorldAdmissionTrustIdentity? trustIdentity, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldAdmissionVerdict? verdict) {
        if (entries is { Count: > 0 } rows) {
            foreach (var entry in rows) {
                if (!AllowsOperatorTemplates(entry)) { continue; }
                if ((trustIdentity is null) || (WorldAdmissionTrustIdentity.FromEntry(entry: entry) != trustIdentity)) {
                    continue;
                }
                var matchesDirect = ((entry.Mode is WorldAdmissionTrustMode.SignsDirectly or WorldAdmissionTrustMode.OAuth) && string.Equals(
                    a: entry.Domain,
                    b: domain,
                    comparisonType: StringComparison.Ordinal
                ) && string.Equals(
                    a: entry.Subject,
                    b: subject,
                    comparisonType: StringComparison.Ordinal
                ));
                var matchesVouching = ((entry.Mode == WorldAdmissionTrustMode.Vouches) && string.Equals(
                    a: entry.Domain,
                    b: domain,
                    comparisonType: StringComparison.Ordinal
                ));

                if (
                    matchesDirect ||
                    matchesVouching
                ) {
                    verdict = new WorldAdmissionVerdict(
                        TrustIdentity: trustIdentity,
                        IdentityDomain: (domain ?? string.Empty),
                        IdentitySubject: (subject ?? string.Empty),
                        Templates: entry.Grants,
                        Tier: entry.Tier
                    );

                    return true;
                }
            }
        }

        verdict = null;

        return false;
    }
    /// <summary>Matches a trusted host's already validated OAuth identity against this World's explicit policy. Performs no token validation.</summary>
    /// <param name="entries">The current immutable admission rows.</param>
    /// <param name="issuer">The exact validated HTTPS issuer.</param>
    /// <param name="subject">The validated subject within that issuer.</param>
    /// <param name="verdict">The World's own grants and disclosure tier.</param>
    /// <returns>Whether an exact OAuth row admits this identity; no wildcard or attestation row can authorize it.</returns>
    public static bool TryMatchOAuthEntry(IReadOnlyList<WorldAdmissionEntry>? entries, string issuer, string subject, out WorldAdmissionVerdict verdict) {
        foreach (var row in (entries ?? [])) {
            if (!AllowsOperatorTemplates(row)) { continue; }
            if (
                (row.Mode == WorldAdmissionTrustMode.OAuth) &&
                (row.Domain == issuer) &&
                (row.Subject == subject)
            ) {
                verdict = new(
                    TrustIdentity: WorldAdmissionTrustIdentity.FromEntry(entry: row),
                    IdentityDomain: issuer,
                    IdentitySubject: subject,
                    Templates: row.Grants,
                    Tier: row.Tier
                );
                return true;
            }
        }
        verdict = null!;
        return false;
    }

    private static readonly IAttestationCodec Codec = new CborAttestationCodec();
    private static readonly AttestationProfile Profile = AttestationProfile.Base;
    // Reach is deliberately empty for every entry: this door never consults Puck.Attestation's own slot-reach
    // mechanism (that vocabulary is for a carried CLAIM's downstream authorization — see TrustListEntry.Reach's own
    // remarks), because this door already carries its OWN, more specific authorization vocabulary —
    // WorldAdmissionEntry.Grants, resolved directly into WorldGrant rows once a peer is admitted. Reusing Reach for
    // that would be the SAME decision expressed twice in two different string vocabularies, free to drift apart.
    private static readonly IReadOnlySet<string> NoReach = new HashSet<string>(comparer: StringComparer.Ordinal);

    /// <summary>The fixed audience every admission claim must be directed at. A placeholder single-audience value
    /// until worlds carry an addressable per-document identity of their own (docs/architecture/worlds.md's "Authenticating
    /// the game wire" row, and the open "unembodied session authority" question) — today every World process's
    /// admission door is the same addressable thing, so one constant names it honestly rather than inventing
    /// per-world scoping this change does not need yet.</summary>
    public const string Audience = "puck.world";
    /// <summary>The challenge nonce's byte width — generous against a birthday collision across any realistic
    /// connection volume, and small enough to stay a rounding error against the attestation bytes around it.</summary>
    public const int ChallengeBytes = 32;
    /// <summary>The fixed purpose every admission claim must declare — stops a claim minted for anything else (a
    /// different game, a different purpose within this one) being replayed here as an admission proof.</summary>
    public const string Purpose = "puck.world.tcp-admission";

    /// <summary>The outcome of one identity-door decision.</summary>
    /// <param name="Admitted">Whether the claim verified, matched an authored entry, and carried the challenge.</param>
    /// <param name="Refusal">The named refusal on failure; <see langword="null"/> when admitted.</param>
    /// <param name="Detail">Narration only — never used for control flow.</param>
    /// <param name="Verdict">What the admission authorizes, when admitted; <see langword="null"/> on refusal.</param>
    public readonly record struct AdmissionOutcome(bool Admitted, WorldAdmissionRefusal? Refusal, string Detail, WorldAdmissionVerdict? Verdict) {
        /// <summary>Last inclusive Unix second verified across the claim and its chain.</summary>
        public long ValidThrough { get; init; }
        /// <summary>Gets the verified identity's domain, when admitted.</summary>
        public string? Domain => Verdict?.IdentityDomain;
        /// <summary>Gets the admitting entry's own authored grant templates, when admitted.</summary>
        public IReadOnlyList<WorldAdmissionGrant>? Grants => Verdict?.Templates;
        /// <summary>Gets the verified identity's subject, when admitted — empty, never null, for a
        /// <see cref="WorldAdmissionTrustMode.Vouches"/> entry's own chain-resolved subject, which the entry itself
        /// does not pin.</summary>
        public string? Subject => Verdict?.IdentitySubject;
        /// <summary>Gets how much of this world's document the admitted peer receives; on refusal,
        /// <see cref="WorldDisclosureTier.Frames"/> — a refused peer receives no document at all.</summary>
        public WorldDisclosureTier Tier => (Verdict?.Tier ?? WorldDisclosureTier.Frames);

        /// <summary>Builds an admitted outcome.</summary>
        public static AdmissionOutcome Admit(WorldAdmissionVerdict verdict) => new(
            Admitted: true,
            Detail: string.Empty,
            Refusal: null,
            Verdict: verdict
        );
        /// <summary>Builds a refusal outcome.</summary>
        public static AdmissionOutcome Refuse(WorldAdmissionRefusal refusal, string detail) => new(
            Admitted: false,
            Detail: detail,
            Refusal: refusal,
            Verdict: null
        );
    }
}
