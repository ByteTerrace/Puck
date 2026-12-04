using Puck.Commands;
using Puck.Networking;
using System.Globalization;

namespace Puck.World;

/// <summary>
/// The transport-neutral local resolver docs/architecture/worlds.md's "Resolve once; consume with separate lifetimes" and
/// "Durability, scope and generation" sections describe — the one place a <see cref="WorldDestination"/> row plus a
/// traveling cohort's claims become a scoped identity: a target-issued generation, a scope key, and the
/// process-local instance name that generation resolves to. <c>Puck.World.WorldInstanceHost</c>'s portal-scan path
/// (<c>ResolveAndEnqueueCoalescedTransfers</c>/<c>EnqueueCoalescedGroup</c>, and <c>ApplyTransfer</c>'s own
/// drain-time re-verification via <see cref="TryDeriveScopeKey"/>) is today's only caller (see those methods' own
/// remarks on the console <c>world.transfer</c> verb's raw <c>ephemeral</c>/<c>persisted</c> forms, which name no
/// destinations row and so have nothing for this type to resolve). Public rather than internal: this type carries
/// no dependency on the composition root, since every type it touches (<see cref="WorldDefinition"/>,
/// <see cref="WorldDestination"/>, <see cref="WorldGroupSelector"/>, <see cref="WorldGroup"/>,
/// <see cref="Principal"/>) already lives in this assembly, so it is declared here rather than in
/// <c>Puck.World</c> behind an <c>InternalsVisibleTo</c> grant. This also lets an in-process law in
/// <c>tests/Puck.World.Schema.Tests</c> (which references this assembly but deliberately never <c>Puck.World</c> — see
/// that project's own README) exercise the idempotence and generation-lifecycle rules directly.
/// </summary>
/// <remarks>
/// <para><b>Idempotent by construction.</b> Resolving the same (destination, durability, scope key, referenced
/// document) while a generation is still active returns the identical generation id and instance name — never a
/// fresh mint — so two travelers crossing the same scoped door in the same tick, or a later display/entry consumer
/// resolving the same door again, land on one generation (docs/architecture/worlds.md "Idempotent resolution").</para>
/// <para><b>A generation is minted only when its instance comes to run.</b> The invariant: the counter
/// (<see cref="NextGenerationId"/>) stands one past the highest generation an instance of this host has run under, and
/// moves at one door, <see cref="NoteRunning"/>, which the host calls where a name comes to answer (a row admitted, a
/// remote authority opened). A first resolution installs a candidate in <see cref="m_active"/> under the counter's
/// current value without moving it, so a start that fails (<see cref="AbortGeneration"/>), an adoption
/// (<see cref="TryAdopt"/>, which keeps the generation the running instance already has) and a passive read
/// (<c>Puck.World.WorldInstanceHost.TryLookUpStandingRead</c>, which reads the active table only) leave the next
/// created instance's generation unchanged. Two candidates of different keys pending at once may share a value: every
/// identity compares (instance name, generation) together, and a candidate passes over a value that would give it a name
/// another pending candidate holds. Every later candidate of a key
/// stands past each generation of that key that ran, so no name is reused across a retirement. The counter and the
/// generations a row answers to ride the row's checkpoint slice (<see cref="NextGenerationId"/>,
/// <see cref="DescribeRunning"/>, <see cref="Restore"/>), so a restored host resolves and numbers exactly as the run it
/// was captured from. Generation zero names an instance no generation of this resolver issued (the boot instance, one
/// started by name), which a passive read and an adoption read alike.</para>
/// <para>The key carries two components beyond destination name
/// and scope key: <c>referencedDocument</c>, the destination row's own resolved canonical referenced document
/// identity (the caller canonicalizes; this resolver stays I/O-free), and <c>durability</c> — because a destination
/// name is document-local (two different documents can author a row spelled identically that names two entirely
/// unrelated referenced documents) and durability is not implied by name+scope+document either (an ephemeral and a
/// persisted row can otherwise share all three and still mean two different retention contracts) — see
/// <see cref="m_active"/>'s own remarks for both.</para>
/// <para><b>Generation lifecycle.</b> Ephemeral: the first scoped resolution mints a generation and its instance
/// name; every later resolution against the same key while that instance is still running reuses it;
/// <see cref="NotifyInstanceRetired"/> — called from <c>Puck.World.WorldInstanceHost.TryRetire</c>, which is also
/// <c>Puck.World.WorldInstanceHost.ReapIfEmpty</c>'s own apply path — clears the cache entry the moment the
/// instance actually goes away, so the next scoped resolution mints a genuinely new generation rather than reusing
/// a name nothing answers to. Persisted: the same cache carries a stable entry that is never cleared by
/// <c>ReapIfEmpty</c> (a persisted-lifetime resolution is retained — see
/// <c>Puck.World.WorldInstanceHost.TransferDestination</c>'s own remarks) — only an explicit
/// <c>world.instance.stop</c> clears it, mirroring "an explicit reset ends a generation through the same target
/// decision" (docs/architecture/worlds.md). A screen's observation resolves through this type like a crossing
/// (<c>Puck.World.WorldInstanceHost</c>'s observation door), but releasing its lease never advances a generation here:
/// a closed screen session stops its destination only through <c>ReapIfEmpty</c>, when no other screen observes it and
/// nobody stands in it, and that instance's retirement is what clears an ephemeral entry
/// (<see cref="NotifyInstanceRetired"/>).</para>
/// <para><b>Scope keys never collide across kinds:</b> <c>user:&lt;identity-id&gt;</c>, <c>group:&lt;group-id&gt;</c>,
/// and the fixed <see cref="GlobalScopeKey"/> live in one namespace by construction (an identity id and a group id
/// are both opaque strings a bare prefix cannot confuse for the other kind, and neither can ever equal the fixed
/// global sentinel).</para>
/// <para><b>Cohort coherence.</b> One call resolves one scope key for the whole cohort passed in — never the
/// triggering member's key alone and never a silent split. User scope requires every member to share one identity
/// id (an anonymous member, or a cohort naming more than one identity, refuses by name). Group/named requires every
/// member to hold the same named group's membership. Group/tagged requires every member's own unique tagged
/// membership to resolve to the same group id — zero or multiple tagged memberships for any one member refuses by
/// name, naming the candidates when there is more than one (docs/architecture/worlds.md "Durability, scope and
/// generation").</para>
/// </remarks>
public sealed class WorldSessionResolver {
    /// <summary>The fixed scope key every <see cref="WorldDestinationScope.Global"/> resolution shares.</summary>
    public const string GlobalScopeKey = "global";

    // The kind half of a group-scoped key, "group:<id>".
    private const string GroupScopeKind = "group";

    // One past the highest generation an instance ran under, moved only by NoteRunning and Restore: a function of the
    // order in which instances came to run, never of wall clock, randomness, a failed start or a read. Zero is no
    // generation, so the first is one.
    private ulong m_nextGenerationId = 1UL;

    // (destination name, durability, scope key, RESOLVED REFERENCED DOCUMENT) -> the generation currently active for
    // that key. A Dictionary rather than a per-destination list: lookups are the hot path (every crossing
    // re-resolves), and a destination scoped by many distinct users/groups at once is exactly the case this type
    // exists to keep apart. ReferencedDocument is part of the key because destination NAMES are document-local — two
    // different documents can author a row spelled identically ('home'/global) that names two unrelated referenced
    // documents, so name+scope alone would collide two provably different destinations. Durability is part of the
    // key because an ephemeral and a persisted row can otherwise share name+scope+document while meaning two
    // different retention contracts (ephemeral mints fresh and reaps when empty; persisted retains until an explicit
    // stop) — sharing one cache entry between them would let whichever row resolves first impose its retention rule
    // on the other's traveler.
    private readonly Dictionary<(string Destination, WorldDestinationDurability Durability, string ScopeKey, string ReferencedDocument), Generation> m_active = new();
    // The reverse index NotifyInstanceRetired needs: a caller reports an instance NAME going away (that is what
    // TryRetire/ReapIfEmpty know), never the key(s) that minted it. A HashSet per instance name, not a single key:
    // origin adoption (TryAdopt) can install MORE THAN ONE key against the SAME already-running instance — e.g. two
    // distinct persisted destinations that both resolve to the boot instance's own document — so retirement must
    // clear EVERY key this instance name was ever installed under, not just the last one.
    private readonly Dictionary<string, HashSet<(string Destination, WorldDestinationDurability Durability, string ScopeKey, string ReferencedDocument)>> m_byInstanceName = new(comparer: StringComparer.Ordinal);

    private readonly record struct Generation(ulong GenerationId, string InstanceName);

    /// <summary>One resolved scoped session — the identity docs/architecture/worlds.md's <c>ResolvedWorldSession</c> names,
    /// narrowed to what a same-process caller needs today (no remote authority/session id/epoch yet).</summary>
    /// <param name="DestinationName">The resolved <see cref="WorldDestination.Name"/>.</param>
    /// <param name="ScopeKey">The resolved scope key — <c>user:&lt;id&gt;</c>, <c>group:&lt;id&gt;</c>, or
    /// <see cref="GlobalScopeKey"/>.</param>
    /// <param name="GenerationId">The target-issued generation id — stable across every resolution that reuses this
    /// generation; zero for an adopted instance no generation names.</param>
    /// <param name="InstanceName">The process-local <c>Puck.World.WorldInstanceHost</c> instance name this
    /// generation resolves to — safe to pass straight to
    /// <c>Puck.World.WorldInstanceHost.TransferDestination.Resolved</c>.</param>
    /// <param name="IsNewGeneration">Whether this call installed <paramref name="GenerationId"/> as a candidate no instance
    /// runs under yet — <see langword="false"/> when an already-active generation was reused.</param>
    public readonly record struct Resolved(string DestinationName, string ScopeKey, ulong GenerationId, string InstanceName, bool IsNewGeneration);
    /// <summary>One cohort member <see cref="TryResolve"/> resolves a scope key across — the entering seat's own
    /// principal (for group-membership checks) alongside its currently-seated identity id, if any (for user-scope
    /// checks). Neither field is re-derived by this type: the caller (which already holds the population) reads
    /// both once, live, before calling.</summary>
    /// <param name="Principal">The member's own principal — <see cref="Principal.Seat"/> for a local seat.</param>
    /// <param name="IdentityId">The member's currently-seated owned-identity id, or <see langword="null"/> for an
    /// anonymous seat.</param>
    public readonly record struct CohortMember(Principal Principal, string? IdentityId);

    private static List<string> FindTaggedMemberships(IReadOnlyList<WorldGroup> groups, string tag, Principal principal) {
        var matches = new List<string>();

        foreach (var group in groups) {
            if (
                (group is null) ||
                (group.Tags is not { Count: > 0 } tags)
            ) {
                continue;
            }

            var carriesTag = false;

            foreach (var candidate in tags) {
                if (string.Equals(
                    a: candidate,
                    b: tag,
                    comparisonType: StringComparison.Ordinal
                )) {
                    carriesTag = true;

                    break;
                }
            }

            if (carriesTag && WorldGroup.HoldsLocal(members: group.Members, principal: principal)) {
                matches.Add(item: group.Id);
            }
        }

        return matches;
    }
    private static bool GroupContains(IReadOnlyList<WorldGroup> groups, string groupId, Principal principal) => (
        (WorldGroup.Find(groups: groups, id: groupId) is { } group) &&
        WorldGroup.HoldsLocal(members: group.Members, principal: principal)
    );
    // The shared cache-install half TryResolve and TryAdopt both need: installs the (destination, scope key,
    // referenced document) key against `generation.InstanceName` in BOTH directions — m_active for the ordinary
    // forward lookup, and m_byInstanceName's per-instance key SET for NotifyInstanceRetired's own reverse walk. A
    // set, not an overwrite, because ONE running instance can be the adoption target of MORE THAN ONE key (two
    // persisted destinations both resolving to the boot instance's own document, say) — overwriting would silently
    // lose every earlier key's reverse mapping.
    private void InstallGeneration((string Destination, WorldDestinationDurability Durability, string ScopeKey, string ReferencedDocument) key, Generation generation) {
        m_active[key] = generation;

        if (!m_byInstanceName.TryGetValue(
            key: generation.InstanceName,
            value: out var keys
        )) {
            keys = new HashSet<(string Destination, WorldDestinationDurability Durability, string ScopeKey, string ReferencedDocument)>();
            m_byInstanceName[generation.InstanceName] = keys;
        }

        keys.Add(item: key);
    }
    // The instance name a generation resolves to. Built by construction to be INJECTIVE: two different (destination,
    // scope key) pairs must never mint the identical instance name, or the reverse index (m_byInstanceName) would
    // silently overwrite one entry with the other and NotifyInstanceRetired would clear only one of the two logical
    // cache entries when the shared instance stopped. Every piece this composes from (destination name, scope kind,
    // scope id) goes through ScopedSegment below, which is LENGTH-PREFIXED and therefore self-delimiting — no
    // separator character to pick, so no separator character a value could also contain, and nothing to escape. Two
    // distinct segment SEQUENCES can never encode to the same string regardless of what any one segment contains.
    //
    // Ephemeral carries the generation ordinal as its own trailing ScopedSegment — appended directly, since the
    // segment's own decimal length prefix keeps it unambiguous against whatever precedes it. Successive generations
    // at one (destination, scope key) are never live at the same time (the cache entry for the old one is gone
    // before a new one mints — see NotifyInstanceRetired), but the ordinal keeps every name an instance ran under
    // distinct, which is what makes a stale echo, log line or held (name, generation) identity unambiguous. A candidate
    // whose start failed ran under nothing, so the next candidate of its key may take its name again.
    // Persisted carries none: a persisted destination's identity is the (destination, scope key) pair itself,
    // durable for as long as the row is authored, so its name never needs to change generations at all.
    //
    // Injectivity holds ACROSS the global and scoped arms too: each arm opens with its own fixed, netstring-wrapped
    // KIND segment ("global" or "scoped") before any caller-supplied piece — two different fixed literals can never
    // agree byte-for-byte, so the two arms' whole segment sequences can never collide regardless of what a later
    // segment contains. Every piece of the output is a netstring segment from its first byte; nothing raw or unwrapped
    // appears anywhere in either arm.
    //
    // The destination segment holds the destination's file-backed spelling (GeneratedName.ToFile: a generated
    // 'link$west' is 'link~west'), so the directory an instance starts in never carries a '$'. ToFile is injective
    // over every destination an admitted document names — none carries '~' (TryResolve refuses one) — so the segment
    // keeps two destinations apart exactly as the raw name did.
    private static string MintInstanceName(string destinationName, string scopeKey, ulong generationId, WorldDestinationDurability durability) {
        string scoped;
        var destination = GeneratedName.ToFile(name: destinationName);

        if (string.Equals(
            a: scopeKey,
            b: GlobalScopeKey,
            comparisonType: StringComparison.Ordinal
        )) {
            scoped = $"{ScopedSegment(value: "global")}{ScopedSegment(value: destination)}";
        } else {
            // scopeKey is always exactly "user:<id>" or "group:<id>" here (TryResolveScopeKey's other two cases) —
            // decomposed rather than embedded whole because its own ':' is a character no instance name may ever
            // carry (SafeName's reserved set); the id half is SafeName-sourced, so it is always
            // colon-free, which is what makes finding the one separating colon unambiguous.
            var colon = scopeKey.IndexOf(value: ':');
            var scopeKind = ((colon < 0)
                ? scopeKey
                : scopeKey[..colon]
            );
            var scopeId = ((colon < 0)
                ? string.Empty
                : scopeKey[(colon + 1)..]
            );

            // A group id is a document name, spelled file-backed like the destination; a user scope's id is the
            // owned identity's own id and stands as it is.
            if (string.Equals(
                a: scopeKind,
                b: GroupScopeKind,
                comparisonType: StringComparison.Ordinal
            )) {
                scopeId = GeneratedName.ToFile(name: scopeId);
            }

            scoped = $"{ScopedSegment(value: "scoped")}{ScopedSegment(value: destination)}{ScopedSegment(value: scopeKind)}{ScopedSegment(value: scopeId)}";
        }

        return ((durability == WorldDestinationDurability.Persisted)
            ? scoped
            : $"{scoped}{ScopedSegment(value: generationId.ToString())}"
        );
    }

    /// <summary>Returns the name of the fresh instance a transfer starts for a site: the generated
    /// <c>&lt;site&gt;~&lt;ordinal&gt;</c> (<see cref="GeneratedName.AppendFile"/>), which no instance name an operator
    /// writes can equal, since every such door refuses <see cref="GeneratedName.FileJoiner"/>.</summary>
    /// <param name="site">The site's name.</param>
    /// <param name="ordinal">The site's own draw count, from zero.</param>
    /// <returns>The instance name.</returns>
    public static string FreshInstanceName(string site, int ordinal) => GeneratedName.AppendFile(
        name: site,
        part: ordinal.ToString(provider: CultureInfo.InvariantCulture)
    );

    // One length-prefixed, self-delimiting segment for MintInstanceName's scoped branch: its own decimal length, a
    // single '~' (never ambiguous with the length digits themselves — a digit and '~' can never be confused), then
    // exactly that many characters verbatim. No character this composes from is ever escaped or folded, which is
    // what makes the WHOLE composed name injective in the segment SEQUENCE regardless of what any one segment
    // contains — the classic netstring argument. Every value this wraps (a SafeName's own Value, the fixed
    // "user"/"group" literal, or decimal generation digits) is already free of every character SafeName's own
    // reserved set forbids, so wrapping never introduces one either.
    private static string ScopedSegment(string value) => $"{value.Length}~{value}";
    // Group scope: `named` binds every member to ONE authored group id; `tagged` resolves each member's own UNIQUE
    // membership carrying the tag, then requires the whole cohort to land on the SAME group id (docs/architecture/worlds.md
    // "Group / tagged"). Membership itself reads the world's own `groups` section — LOCAL seats only, per this
    // resolver's own remarks; a remote/foreign membership claim is the federated campaign's job.
    private static bool TryResolveGroupScopeKey(WorldDefinition sourceDefinition, WorldDestination destination, IReadOnlyList<CohortMember> cohort, out string scopeKey, out string reason) {
        scopeKey = string.Empty;

        if (destination.Selector is not { } selector) {
            reason = $"destination '{destination.Name}' declares scope 'group' with no selector — refused at validation, but re-checked here defensively";

            return false;
        }

        var groups = (sourceDefinition.Groups?.Groups ?? []);

        switch (selector) {
            case WorldGroupSelector.Named named: {
                    foreach (var member in cohort) {
                        if (!GroupContains(
                            groups: groups,
                            groupId: named.Group,
                            principal: member.Principal
                        )) {
                            reason = $"{member.Principal.Describe()} is not a member of group '{named.Group}'";

                            return false;
                        }
                    }

                    scopeKey = $"{GroupScopeKind}:{named.Group}";
                    reason = string.Empty;

                    return true;
                }

            case WorldGroupSelector.Tagged tagged: {
                    string? resolvedGroupId = null;

                    foreach (var member in cohort) {
                        var candidates = FindTaggedMemberships(
                            groups: groups,
                            tag: tagged.Tag,
                            principal: member.Principal
                        );

                        if (candidates.Count == 0) {
                            reason = $"{member.Principal.Describe()} holds no membership tagged '{tagged.Tag}'";

                            return false;
                        }

                        if (candidates.Count > 1) {
                            reason = $"{member.Principal.Describe()} holds {candidates.Count} memberships tagged '{tagged.Tag}' ({string.Join(
                                separator: ", ",
                                values: candidates
                            )}) — ambiguous";

                            return false;
                        }

                        var candidateGroupId = candidates[0];

                        if (resolvedGroupId is null) {
                            resolvedGroupId = candidateGroupId;
                        } else if (!string.Equals(
                            a: resolvedGroupId,
                            b: candidateGroupId,
                            comparisonType: StringComparison.Ordinal
                        )) {
                            reason = $"the cohort's tag '{tagged.Tag}' resolves more than one group ('{resolvedGroupId}' and '{candidateGroupId}') for one destination";

                            return false;
                        }
                    }

                    scopeKey = $"{GroupScopeKind}:{resolvedGroupId}";
                    reason = string.Empty;

                    return true;
                }

            default:
                reason = $"destination '{destination.Name}' carries an unrecognized selector kind";

                return false;
        }
    }
    private static bool TryResolveScopeKey(WorldDefinition sourceDefinition, WorldDestination destination, IReadOnlyList<CohortMember> cohort, out string scopeKey, out string reason) {
        switch (destination.Scope) {
            case WorldDestinationScope.User:
                return TryResolveUserScopeKey(
                    cohort: cohort,
                    reason: out reason,
                    scopeKey: out scopeKey
                );

            case WorldDestinationScope.Group:
                return TryResolveGroupScopeKey(
                    cohort: cohort,
                    destination: destination,
                    reason: out reason,
                    scopeKey: out scopeKey,
                    sourceDefinition: sourceDefinition
                );

            default:
                scopeKey = GlobalScopeKey;
                reason = string.Empty;

                return true;
        }
    }
    // User scope: the entering seat's OWN owned-identity world IS the identity (docs/architecture/worlds.md "User resolves
    // locally to the entering seat's owned-identity world"). An anonymous member refuses by name rather than minting
    // one; a cohort spanning more than one identity refuses as a named scope mismatch rather than picking either.
    private static bool TryResolveUserScopeKey(IReadOnlyList<CohortMember> cohort, out string scopeKey, out string reason) {
        scopeKey = string.Empty;

        string? identityId = null;

        foreach (var member in cohort) {
            if (member.IdentityId is not { Length: > 0 } id) {
                reason = $"{member.Principal.Describe()} has no identity — an anonymous seat cannot resolve a user-scoped destination";

                return false;
            }

            if (identityId is null) {
                identityId = id;
            } else if (!string.Equals(
                a: identityId,
                b: id,
                comparisonType: StringComparison.Ordinal
            )) {
                reason = $"the cohort resolves more than one identity ('{identityId}' and '{id}') for one user-scoped destination — a multi-user party into a user-scoped destination is refused rather than picking one";

                return false;
            }
        }

        scopeKey = $"user:{identityId}";
        reason = string.Empty;

        return true;
    }

    /// <summary>Retires a generation whose resolve was never followed by a running instance — the other end of
    /// <see cref="NotifyInstanceRetired"/>'s lifecycle: that method clears a cache entry when a running instance
    /// stops; this one clears a cache entry when the resolve that minted it never got as far as a running instance
    /// in the first place. <see cref="TryResolve"/> installs a generation's cache entry before its caller ever
    /// attempts to start or join the instance it names (idempotence requires that ordering — a second concurrent
    /// resolver reusing the same generation must see it immediately), so every failure path after a resolve that
    /// never reaches a live instance (an unstartable reference document, a stable-named destination's own
    /// name-collision fence) must call this or <c>world.destinations</c> reports a dead active generation forever
    /// and every later resolution against the same (destination, scope key) returns the same dead name rather than
    /// minting a fresh attempt. Delegates to <see cref="NotifyInstanceRetired"/> — the underlying cache removal is
    /// identical either way; only the caller's own reason for invoking it differs, which is why this exists as its
    /// own named entry rather than asking every failure path to call the stop-shaped method by a name that would
    /// misdescribe what actually happened.</summary>
    /// <remarks>This narrows but does not close every race: a refusal that fires before a destination is ever
    /// resolved this drain (the source instance itself vanished, for one) does not abort here, because this
    /// resolver cannot tell from that vantage point whether another pending transfer in the same drain batch,
    /// sharing the identical minted name, is about to legitimately start or join it — aborting on a guess could
    /// retire a generation a sibling transfer is about to make real, which is a worse divergence than the one being
    /// avoided. A generation is only ever aborted here from the one call site that just made a direct, first-hand
    /// attempt to resolve the name and watched it fail.</remarks>
    /// <param name="instanceName">The instance name a resolve minted, whose transfer then failed to ever start or
    /// reuse it.</param>
    public void AbortGeneration(string instanceName) => NotifyInstanceRetired(instanceName: instanceName);
    /// <summary>Gets the generation the next instance to come to run takes: one past the highest generation an instance
    /// ran under, and one before any has. Zero is never a generation.</summary>
    public ulong NextGenerationId => m_nextGenerationId;
    /// <summary>Notes that the instance named <paramref name="instanceName"/> now runs: the one door the generation
    /// counter moves through, past the generation each key of this resolver gives that name. The host calls it wherever
    /// a name comes to answer (a row admitted, a remote authority opened); a name no key gives (the boot instance, an
    /// instance started by name, a hosted activation) moves nothing.</summary>
    /// <param name="instanceName">The instance or remote authority name that now answers.</param>
    public void NoteRunning(string instanceName) {
        var generation = RunningGeneration(instanceName: instanceName);

        if (generation >= m_nextGenerationId) {
            m_nextGenerationId = (generation + 1UL);
        }
    }
    /// <summary>Returns every key this resolver gives the instance named <paramref name="instanceName"/>, with its
    /// generation, ordinal by destination, scope key and document: what the instance's checkpoint slice carries so a
    /// restored host resolves those keys to it again (<see cref="Restore"/>).</summary>
    /// <param name="instanceName">The running instance's name.</param>
    /// <returns>The keys and generations, empty for an instance no key names.</returns>
    public IReadOnlyList<WorldSessionGeneration> DescribeRunning(string instanceName) {
        if (!m_byInstanceName.TryGetValue(key: instanceName, value: out var keys)) {
            return [];
        }

        var rows = new List<WorldSessionGeneration>(capacity: keys.Count);

        foreach (var key in keys) {
            rows.Add(item: new WorldSessionGeneration(
                Destination: key.Destination,
                Durability: key.Durability,
                GenerationId: m_active[key].GenerationId,
                ReferencedDocument: key.ReferencedDocument,
                ScopeKey: key.ScopeKey
            ));
        }
        rows.Sort(comparison: static (a, b) => {
            var order = string.CompareOrdinal(strA: a.Destination, strB: b.Destination);

            if (order == 0) { order = ((int)a.Durability - (int)b.Durability); }
            if (order == 0) { order = string.CompareOrdinal(strA: a.ScopeKey, strB: b.ScopeKey); }
            return ((order == 0)
                ? string.CompareOrdinal(strA: a.ReferencedDocument, strB: b.ReferencedDocument)
                : order);
        });
        return rows;
    }
    /// <summary>Restores what a checkpoint slice of one running instance carried: the keys this resolver gave it, and the
    /// counter as it stood, which only climbs, so restoring several rows' slices leaves it past every generation any of
    /// them ran under. Every key is checked before any is installed.</summary>
    /// <param name="instanceName">The restored instance's name, already admitted.</param>
    /// <param name="generations">The keys and generations <see cref="DescribeRunning"/> captured for it.</param>
    /// <param name="nextGenerationId">The counter <see cref="NextGenerationId"/> captured beside them.</param>
    /// <exception cref="ArgumentException">A key already resolves to another instance, a key repeats, or a generation
    /// stands at or past <paramref name="nextGenerationId"/>, which no running instance's can. Nothing is
    /// installed.</exception>
    public void Restore(string instanceName, IReadOnlyList<WorldSessionGeneration> generations, ulong nextGenerationId) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: instanceName);
        ArgumentNullException.ThrowIfNull(argument: generations);

        var seen = new HashSet<(string Destination, WorldDestinationDurability Durability, string ScopeKey, string ReferencedDocument)>();

        foreach (var row in generations) {
            var key = (row.Destination, row.Durability, row.ScopeKey, row.ReferencedDocument);

            if (
                !seen.Add(item: key) ||
                (row.GenerationId >= nextGenerationId) ||
                (m_active.TryGetValue(key: key, value: out var held) && !string.Equals(a: held.InstanceName, b: instanceName, comparisonType: StringComparison.Ordinal))
            ) {
                throw new ArgumentException(
                    message: $"'{instanceName}' cannot restore destination '{row.Destination}' scope '{row.ScopeKey}' generation {row.GenerationId}: the key repeats, already resolves to another instance, or stands past the restored counter {nextGenerationId}",
                    paramName: nameof(generations)
                );
            }
        }
        foreach (var row in generations) {
            InstallGeneration(
                generation: new Generation(GenerationId: row.GenerationId, InstanceName: instanceName),
                key: (row.Destination, row.Durability, row.ScopeKey, row.ReferencedDocument)
            );
        }
        if (nextGenerationId > m_nextGenerationId) {
            m_nextGenerationId = nextGenerationId;
        }
    }
    // The generation a running instance answers under: the highest a key of this resolver gives its name, or zero for an
    // instance no key names.
    private ulong RunningGeneration(string instanceName) {
        var generation = 0UL;

        if (m_byInstanceName.TryGetValue(key: instanceName, value: out var keys)) {
            foreach (var key in keys) {
                generation = Math.Max(val1: generation, val2: m_active[key].GenerationId);
            }
        }
        return generation;
    }
    /// <summary>Every currently active generation resolved for one destination row — <c>world.destinations</c>'s
    /// read-back of resolution state (docs/architecture/worlds.md, "a decision nothing can echo can only be asserted").
    /// Ordinal by scope key so the echo is stable across calls.</summary>
    /// <param name="destinationName">The destination row's own name.</param>
    /// <param name="durability">The calling row's own durability — part of the filter, on the same terms as
    /// <paramref name="referencedDocument"/>.</param>
    /// <param name="referencedDocument">The calling document's own row's resolved (canonical) referenced document
    /// identity — filters the echo to generations that answer to this row specifically. Required now that the
    /// cache key carries referenced-document identity (see this type's own <c>m_active</c> remarks): without this
    /// filter, two unrelated documents authoring the identical destination name would each see the other's active
    /// generations in their own <c>world.destinations</c> echo — a decision echoed dishonestly is worse than one
    /// not echoed at all.</param>
    /// <returns>Every active (scope key, generation id, instance name) tuple for that destination row, possibly
    /// empty.</returns>
    public IReadOnlyList<(string ScopeKey, ulong GenerationId, string InstanceName)> DescribeActive(string destinationName, WorldDestinationDurability durability, string referencedDocument) {
        var rows = new List<(string ScopeKey, ulong GenerationId, string InstanceName)>();

        foreach (var pair in m_active) {
            if (
                string.Equals(
                a: pair.Key.Destination,
                b: destinationName,
                comparisonType: StringComparison.Ordinal
            ) &&
                (pair.Key.Durability == durability) &&
                string.Equals(
                a: pair.Key.ReferencedDocument,
                b: referencedDocument,
                comparisonType: StringComparison.Ordinal
            )
            ) {
                rows.Add(item: (pair.Key.ScopeKey, pair.Value.GenerationId, pair.Value.InstanceName));
            }
        }

        rows.Sort(comparison: static (a, b) => string.CompareOrdinal(
            strA: a.ScopeKey,
            strB: b.ScopeKey
        ));

        return rows;
    }
    /// <summary>Clears the cache entry an instance name resolved to, if any — called from
    /// <c>Puck.World.WorldInstanceHost.TryRetire</c> (which is also
    /// <c>Puck.World.WorldInstanceHost.ReapIfEmpty</c>'s own apply path) so the NEXT scoped resolution against the
    /// same (destination, scope key) mints a genuinely new generation rather than reusing a name nothing answers to
    /// any more. A no-op for a name this resolver never minted (an instance started through
    /// <c>world.instance.start</c>/<c>world.transfer</c>'s raw forms, or the boot instance).</summary>
    /// <param name="instanceName">The instance name that just stopped.</param>
    public void NotifyInstanceRetired(string instanceName) {
        if (m_byInstanceName.Remove(
            key: instanceName,
            value: out var keys
        )) {
            foreach (var key in keys) {
                m_active.Remove(key: key);
            }
        }
    }
    /// <summary>Installs <paramref name="instanceName"/> as the active generation for (<paramref name="destination"/>,
    /// <paramref name="scopeKey"/>) under the generation that instance already runs under, without minting a generation
    /// or starting anything — the "return means home"
    /// half of docs/architecture/worlds.md's destination/session model: a destination whose resolved document is the same
    /// document a running instance was already started from must resolve to that instance, never mint a second one.
    /// This resolver carries no notion of "running instances" or "boot" at all (it is transport-neutral — see this
    /// type's own remarks); the origin comparison that decides an instance qualifies is entirely
    /// <c>Puck.World.WorldInstanceHost</c>'s own job (it alone holds <c>WorldInstance.SourcePath</c> for every
    /// running instance). What this method owns is only the cache-install half, so an adopted pair joins the same
    /// idempotent bookkeeping <see cref="TryResolve"/> already provides — a later resolution against the identical
    /// pair (through either this method again or ordinary <see cref="TryResolve"/>) reuses the installed generation
    /// rather than re-deciding anything.</summary>
    /// <remarks><b>Precedence (stated explicitly per docs/architecture/worlds.md's own "Refuse-by-name anything
    /// ambiguous"):</b> the resolver's own cache entry for a pair always wins once one exists
    /// (<see cref="TryGetActive"/> is the gate a caller checks first) — origin-matching applies only to a pair's
    /// first resolution, and only for a running instance this resolver did not itself mint (an instance this
    /// resolver minted is already the pair's own cache entry, so adopting it again would be a no-op at best and a
    /// self-collision at worst). In practice that narrows to the boot instance and any instance started outside
    /// this resolver entirely (<c>world.instance.start</c>, <c>world.transfer</c>'s raw forms) —
    /// <c>WorldInstanceHost</c> is expected to refuse by name, before ever calling this, when its own origin scan
    /// finds more than one running instance matching the destination's document (an ambiguous adoption target),
    /// rather than picking one arbitrarily.</remarks>
    /// <param name="destination">The destination row being resolved.</param>
    /// <param name="scopeKey">The scope key already derived for this cohort (see <see cref="TryDeriveScopeKey"/>).</param>
    /// <param name="referencedDocument">The destination's own resolved (canonical) referenced document identity —
    /// the same value the caller threads into <see cref="TryResolve"/>/<see cref="TryGetActive"/> for this pair.</param>
    /// <param name="instanceName">The running instance's own name, proven by the caller to share the destination's
    /// resolved document.</param>
    /// <param name="resolved">The installed generation, on success.</param>
    /// <param name="reason">The refusal reason, naming which rule fired, on failure.</param>
    /// <returns><see langword="true"/> when the adoption installed (or found already installed) a generation.</returns>
    public bool TryAdopt(WorldDestination destination, string scopeKey, string referencedDocument, string instanceName, out Resolved resolved, out string reason) {
        var key = (Destination: destination.Name.Value, Durability: destination.Durability, ScopeKey: scopeKey, ReferencedDocument: referencedDocument);

        if (m_active.TryGetValue(
            key: key,
            value: out var existing
        )) {
            // The resolver's own cache always wins — see this method's own precedence remarks. Reports the existing
            // generation rather than refusing outright, so a caller that skipped the TryGetActive pre-check (or races
            // against one) still gets an honest answer instead of a spurious failure.
            resolved = new Resolved(
                DestinationName: destination.Name.Value,
                ScopeKey: scopeKey,
                GenerationId: existing.GenerationId,
                InstanceName: existing.InstanceName,
                IsNewGeneration: false
            );
            reason = string.Empty;

            return true;
        }

        if (!SafeName.TryParse(
            candidate: instanceName,
            name: out _,
            reason: out var nameReason
        )) {
            resolved = default;
            reason = $"'{instanceName}' is not a safe instance name ({nameReason}) — refused rather than adopted";

            return false;
        }

        // An adopted instance keeps the generation it already runs under: the one a key of this resolver gave it, or
        // zero for one no generation names, which is what a passive read of it reads too. Nothing is minted.
        var generationId = RunningGeneration(instanceName: instanceName);
        var generation = new Generation(
            GenerationId: generationId,
            InstanceName: instanceName
        );

        InstallGeneration(
            generation: generation,
            key: key
        );

        resolved = new Resolved(
            DestinationName: destination.Name.Value,
            ScopeKey: scopeKey,
            GenerationId: generationId,
            InstanceName: instanceName,
            IsNewGeneration: false
        );
        reason = string.Empty;

        return true;
    }
    /// <summary>Re-derives only the scope key a cohort would resolve to against a destination — no cache lookup, no
    /// mint, no side effect. <c>Puck.World.WorldInstanceHost.ApplyTransfer</c>'s own drain-time re-verification
    /// uses this to confirm a frozen resolution's scope key still holds against live membership immediately before
    /// applying it, refusing the whole transfer by name when it no longer matches (membership drift between scan
    /// and drain means the proof <see cref="TryResolve"/> produced at scan time has expired) — never re-resolving
    /// through <see cref="TryResolve"/> itself for this purpose, which would mint a fresh generation as a side
    /// effect of what is meant to be a pure check.</summary>
    /// <param name="sourceDefinition">The cohort's own world document — identical contract to
    /// <see cref="TryResolve"/>'s own parameter.</param>
    /// <param name="destination">The destination row being re-verified.</param>
    /// <param name="cohort">The cohort to re-derive against — every member must agree, exactly like
    /// <see cref="TryResolve"/>. Empty only for a global destination, which no member decides; any other scope
    /// refuses an empty cohort by name.</param>
    /// <param name="scopeKey">The re-derived scope key, on success.</param>
    /// <param name="reason">The refusal reason, naming which rule fired, on failure.</param>
    /// <returns><see langword="true"/> when every cohort member still agrees on one scope key.</returns>
    public bool TryDeriveScopeKey(WorldDefinition sourceDefinition, WorldDestination destination, IReadOnlyList<CohortMember> cohort, out string scopeKey, out string reason) {
        if (
            (cohort.Count == 0) &&
            (destination.Scope != WorldDestinationScope.Global)
        ) {
            scopeKey = string.Empty;
            reason = "the traveling cohort is empty";

            return false;
        }

        return TryResolveScopeKey(
            cohort: cohort,
            destination: destination,
            reason: out reason,
            scopeKey: out scopeKey,
            sourceDefinition: sourceDefinition
        );
    }
    /// <summary>Whether (<paramref name="destinationName"/>, <paramref name="scopeKey"/>) already has an active
    /// generation — a pure read: no mint, no cache write, no side effect (the same shape as
    /// <see cref="TryDeriveScopeKey"/>). The "return means home" seam (docs/architecture/worlds.md, <c>Puck.World.WorldInstanceHost</c>'s
    /// own return-portal resolution) reads this first, before ever attempting an origin match: an already-active
    /// entry always wins, because the resolver's own cache is the authority on which instance a pair's generation
    /// actually names once one exists — an origin match (<see cref="TryAdopt"/>) only ever gets to apply to a pair's
    /// first resolution.</summary>
    /// <param name="destinationName">The destination row's own name.</param>
    /// <param name="durability">The destination row's own durability — part of the key (see this type's own
    /// <c>m_active</c> remarks on why an ephemeral and a persisted row must never share one cache entry).</param>
    /// <param name="scopeKey">The resolved scope key — see <see cref="TryDeriveScopeKey"/>.</param>
    /// <param name="referencedDocument">The destination's own resolved (canonical) referenced document identity —
    /// the same value the caller would thread into <see cref="TryResolve"/>/<see cref="TryAdopt"/> for this pair.</param>
    /// <param name="resolved">The active generation, when one exists.</param>
    /// <returns><see langword="true"/> when an active generation already answers to this key.</returns>
    public bool TryGetActive(string destinationName, WorldDestinationDurability durability, string scopeKey, string referencedDocument, out Resolved resolved) {
        if (m_active.TryGetValue(
            key: (Destination: destinationName, Durability: durability, ScopeKey: scopeKey, ReferencedDocument: referencedDocument),
            value: out var existing
        )) {
            resolved = new Resolved(
                DestinationName: destinationName,
                ScopeKey: scopeKey,
                GenerationId: existing.GenerationId,
                InstanceName: existing.InstanceName,
                IsNewGeneration: false
            );

            return true;
        }

        resolved = default;

        return false;
    }
    /// <summary>Resolves a destination row plus a traveling cohort to a scoped session identity — see this type's own
    /// remarks for the idempotence, lifecycle, and cohort-coherence rules.</summary>
    /// <param name="sourceDefinition">The cohort's own world document — group membership resolves against its
    /// <c>groups</c> section (local seats only; docs/architecture/worlds.md names remote/foreign membership proof as an
    /// open gap).</param>
    /// <param name="destination">The destination row being resolved. Its <see cref="WorldDestination.Scope"/>/
    /// <see cref="WorldDestination.Selector"/> pairing is assumed already validated (see
    /// <see cref="WorldDefinitionValidator"/>) — this method still refuses defensively rather than throwing if that
    /// assumption is ever violated.</param>
    /// <param name="referencedDocument">The destination's own resolved referenced document identity — a canonical
    /// local identity the caller resolved (this resolver stays I/O-free by construction: it never touches a
    /// filesystem, so it cannot canonicalize anything itself). Two different spellings of one underlying document
    /// ("modules/dive.puck" vs "Assets/worlds/modules/dive.puck") must resolve to the identical string here, or they
    /// mint two cache entries for what the host's own instance-reuse fence (<c>Puck.World.WorldInstanceHost.ResolveByStableName</c>'s
    /// name-collision check, <c>TryFindRunningInstanceByOrigin</c>'s origin scan) already treats as one document —
    /// see this type's own <c>m_active</c> remarks.</param>
    /// <param name="cohort">Every member this one resolution must agree for — a single entry for a <c>body</c>
    /// crossing, the source instance's whole active local-seat set for a <c>party</c> crossing, and none for a view that
    /// observes a global destination, which no member decides. Any other scope refuses an empty cohort by name.</param>
    /// <param name="resolved">The resolved session identity, on success.</param>
    /// <param name="reason">The refusal reason, naming which rule fired, on failure.</param>
    /// <returns><see langword="true"/> when every cohort member agrees on one scope key and a generation resolved.</returns>
    public bool TryResolve(WorldDefinition sourceDefinition, WorldDestination destination, string referencedDocument, IReadOnlyList<CohortMember> cohort, out Resolved resolved, out string reason) {
        resolved = default;

        if (
            (cohort.Count == 0) &&
            (destination.Scope != WorldDestinationScope.Global)
        ) {
            reason = "the traveling cohort is empty";

            return false;
        }

        // An admitted document names no destination or group carrying '~' (WorldAuthoredNames refuses one at load); a
        // row that reached here around that door is refused by name rather than spelled, since its file-backed
        // spelling could equal another's.
        if (!GeneratedName.TryValidateDocument(
            name: destination.Name.Value,
            reason: out var destinationReason
        )) {
            reason = $"destination {destinationReason}";

            return false;
        }

        if (!TryResolveScopeKey(
            cohort: cohort,
            destination: destination,
            reason: out reason,
            scopeKey: out var scopeKey,
            sourceDefinition: sourceDefinition
        )) {
            return false;
        }

        if (
            scopeKey.StartsWith(
            comparisonType: StringComparison.Ordinal,
            value: $"{GroupScopeKind}:"
        ) &&
            !GeneratedName.TryValidateDocument(
            name: scopeKey[(GroupScopeKind.Length + 1)..],
            reason: out var groupReason
        )
        ) {
            reason = $"group {groupReason}";

            return false;
        }

        var key = (Destination: destination.Name.Value, Durability: destination.Durability, ScopeKey: scopeKey, ReferencedDocument: referencedDocument);

        if (m_active.TryGetValue(
            key: key,
            value: out var existing
        )) {
            resolved = new Resolved(
                DestinationName: destination.Name.Value,
                ScopeKey: scopeKey,
                GenerationId: existing.GenerationId,
                InstanceName: existing.InstanceName,
                IsNewGeneration: false
            );
            reason = string.Empty;

            return true;
        }

        // A candidate: the generation the instance runs under once it starts (NoteRunning), which moves no counter now.
        // An ephemeral name is told from another key's only by its ordinal when the two keys share a destination name and
        // scope (two documents authoring one name), so a candidate passes over an ordinal whose name another pending
        // candidate holds. A persisted name carries no ordinal and is shared on purpose: the host's name fence refuses
        // the second document.
        var generationId = m_nextGenerationId;
        var instanceName = MintInstanceName(
            destinationName: destination.Name.Value,
            scopeKey: scopeKey,
            generationId: generationId,
            durability: destination.Durability
        );

        while ((destination.Durability == WorldDestinationDurability.Ephemeral) && m_byInstanceName.ContainsKey(key: instanceName)) {
            instanceName = MintInstanceName(
                destinationName: destination.Name.Value,
                scopeKey: scopeKey,
                generationId: ++generationId,
                durability: destination.Durability
            );
        }

        // Defensive, not load-bearing: every component MintInstanceName composed from is ALREADY SafeName-typed
        // or a fixed literal (see that method's own remarks), so this can never actually fire. Refused by name on the
        // impossible case rather than proving it can't happen — the same discipline WorldDestination's own defensive
        // re-check follows for an assumption the validator is supposed to have already enforced.
        if (!SafeName.TryParse(
            candidate: instanceName,
            name: out _,
            reason: out var nameReason
        )) {
            reason = $"the resolved instance name '{instanceName}' is not a safe name ({nameReason}) — refused rather than cached";

            return false;
        }

        var generation = new Generation(
            GenerationId: generationId,
            InstanceName: instanceName
        );

        InstallGeneration(
            generation: generation,
            key: key
        );

        resolved = new Resolved(
            DestinationName: destination.Name.Value,
            ScopeKey: scopeKey,
            GenerationId: generationId,
            InstanceName: instanceName,
            IsNewGeneration: true
        );
        reason = string.Empty;

        return true;
    }
}

/// <summary>One key a <see cref="WorldSessionResolver"/> gives a running instance, with the generation it runs under,
/// as the instance's checkpoint slice carries it (<see cref="WorldSessionResolver.DescribeRunning"/>,
/// <see cref="WorldSessionResolver.Restore"/>).</summary>
/// <param name="Destination">The destination row's name.</param>
/// <param name="Durability">The destination row's durability.</param>
/// <param name="ScopeKey">The resolved scope key.</param>
/// <param name="ReferencedDocument">The destination's canonical referenced document identity.</param>
/// <param name="GenerationId">The generation the instance runs under for this key: zero for an adopted instance no
/// generation of the resolver names.</param>
[WireRecord]
public sealed partial record WorldSessionGeneration(
    [WireSent(Cap = WireLimits.MaxStringBytes)] string Destination,
    [WireSent] WorldDestinationDurability Durability,
    [WireSent(Cap = WireLimits.MaxStringBytes)] string ScopeKey,
    [WireSent(Cap = WireLimits.MaxStringBytes)] string ReferencedDocument,
    [WireSent] ulong GenerationId
);
