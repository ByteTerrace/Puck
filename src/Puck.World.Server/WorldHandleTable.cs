using Puck.Commands;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>
/// A per-(principal, capability) handle table — the host-side, pure projection of <see cref="WorldGrants"/> for one
/// principal outside the trust boundary. A handle resolves a designation — the <see cref="GrantSubject"/> a slot
/// names — never a decision: the caller must still call <see cref="WorldGrants.Allows"/> before acting on what it
/// resolves to, because <see cref="WorldGrants.Allows"/> carries the exclusivity override and a cached decision
/// would go stale the moment another principal exclusively reserves the same subject. Resolving only the
/// designation costs nothing to keep correct and loses none of the security property — a guest still cannot name
/// what it was not handed.
/// </summary>
/// <remarks>
/// <para><b>Only a principal outside the trust boundary gets one.</b> The constructor refuses every
/// <see cref="PrincipalKind"/> but the two untrusted kinds, <see cref="PrincipalKind.Addon"/> and
/// <see cref="PrincipalKind.Peer"/> (the socket transport that admits peers, <see cref="WorldPeerHost"/>, lives in this
/// same project) — a fully-trusted <see cref="PrincipalKind.Console"/> or a locally-trusted
/// <see cref="PrincipalKind.Seat"/> could grant itself anything, so handing either a handle table is ceremony, not
/// security; both keep naming subjects directly.</para>
/// <para><b>Host-side, never guest-writable.</b> Only an index (and, once channels carry one, its generation) is ever
/// meant to cross to a guest. Guest memory is guest-writable and the guest runs between every host write and host
/// read, so a table living in guest memory would be a table the guest can rewrite — bounds checks constrain where it
/// writes, never what an index means. This table lives here instead, and the host alone resolves an index against
/// it.</para>
/// <para><b>A pure projection — no independent write path.</b> This type never mutates <see cref="WorldGrants"/> and
/// carries no state <see cref="WorldGrants"/> does not already have; it only re-derives its slots from
/// <see cref="WorldGrants.ProjectSubjects"/> whenever <see cref="WorldGrants.Revision"/> or
/// <see cref="WorldGrants.InhabitantVersion"/> has moved since its last rebuild. <c>world.grant</c>/<c>world.revoke</c>
/// (and the engagement-route helpers that touch the same per-principal storage) change what is held, and a census that
/// seats a placement's inhabitant at another body changes which body an <c>inhabitant:&lt;placement&gt;</c> row
/// designates; a cleared or moved slot is what this table becomes on the next resolve after one, never an edit made
/// here.</para>
/// <para><b>Slots carry a generation.</b> A rebuild re-projects in a deterministic order (see
/// <see cref="WorldGrants.ProjectSubjects"/>) — never <see cref="HashSet{T}"/> enumeration order, which is a
/// free-list/insertion-history artifact not stable across a rebuild that ends at an identical subject set — so the
/// same index can name a different subject after a rebuild if the held set shrank, grew, or simply re-sorted
/// differently. <see cref="TryMint"/> stamps the slot's current generation into the returned <see cref="WorldHandle"/>;
/// <see cref="TryResolve"/> refuses a handle whose generation no longer matches the slot's — a revoked grant is
/// exactly this case, and it must resolve to nothing rather than whatever now happens to occupy the same index. The
/// generation counter is monotonic for the table's lifetime and never reused, so a stale handle can never
/// coincidentally match a newly-minted one at the same index. A guest keeps minted handles in its memory, which an
/// authority checkpoint carries, so the slots and the counter ride the grants checkpoint too
/// (<see cref="WorldHandleTableCheckpoint"/>): a restored guest's handle resolves exactly as it did live.</para>
/// <para><b>A rebuild is triggered by any grant-table write, but a generation only moves for an index whose
/// designation actually changed.</b> <see cref="WorldGrants.Revision"/> is process-global — bumped by every
/// principal's grant, revoke, engagement route, and revoke miss — so a table for one (principal, capability) rebuilds
/// on a write that touches a completely different principal, or a different capability of the same one. Re-minting a
/// fresh generation at every index regardless would invalidate every live handle on any unrelated write, which
/// defeats "revocation is a cleared slot" by making an unrelated grant indistinguishable from a revocation. So a
/// rebuild compares each index's newly-projected subject against what that index named before: unchanged, it keeps
/// the old generation (a live handle survives an unrelated write); changed, it mints a fresh one (the only case that
/// should invalidate anything). This is also what makes <see cref="TryResolve"/>'s generation check load-bearing for a
/// caller that caches a handle across ticks instead of minting fresh every time — see
/// <c>Client.PlayerRoster.DriveTarget</c>.</para>
/// </remarks>
public sealed class WorldHandleTable {
    private readonly record struct Slot(GrantSubject Subject, int Generation);

    private readonly WorldCapability m_capability;
    private readonly WorldGrants m_grants;
    private readonly Principal m_principal;

    // -1 so the very first EnsureFresh() always rebuilds, even against a fresh WorldGrants whose own Revision starts
    // at 0 — an untouched table must never answer as though it already reflects a grant that has not been projected
    // yet.
    private int m_builtAtRevision = -1;
    // The inhabitant table version the slots were projected at (WorldGrants.InhabitantVersion): an inhabitant row
    // resolves to whichever body inhabits its placement now, so a census move re-projects as a grant write does. Not
    // checkpointed: a restored table re-projects once, keeping every generation whose subject is unchanged.
    private ulong m_builtAtInhabitants = ulong.MaxValue;
    private int m_nextGeneration;
    private Slot[] m_slots = [];

    /// <summary>Builds a handle table over <paramref name="principal"/>'s <paramref name="capability"/> subjects,
    /// projected from <paramref name="grants"/>. The projection is computed lazily, on first use.</summary>
    /// <param name="grants">The authoritative grant table this table projects.</param>
    /// <param name="principal">The principal the table is for — <see cref="PrincipalKind.Addon"/> or
    /// <see cref="PrincipalKind.Peer"/> only (see the type's own remarks).</param>
    /// <param name="capability">The capability the table designates handles over.</param>
    /// <exception cref="ArgumentNullException"><paramref name="grants"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="principal"/> is inside the trust boundary (Console or
    /// Seat).</exception>
    public WorldHandleTable(WorldGrants grants, Principal principal, WorldCapability capability) {
        ArgumentNullException.ThrowIfNull(argument: grants);

        if (principal.Kind is not (PrincipalKind.Addon or PrincipalKind.Peer)) {
            throw new ArgumentException(
                message: $"a handle table is only for a principal outside the trust boundary (addon or peer) — {principal.Describe()} could grant itself anything, so it keeps naming subjects directly (docs/game/design.md)",
                paramName: nameof(principal)
            );
        }

        m_grants = grants;
        m_principal = principal;
        m_capability = capability;
    }

    private void EnsureFresh() {
        if ((m_builtAtRevision == m_grants.Revision) && (m_builtAtInhabitants == m_grants.InhabitantVersion)) {
            return;
        }

        var projected = m_grants.ProjectSubjects(
            capability: m_capability,
            principal: m_principal
        );
        var next = new Slot[projected.Length];

        for (var index = 0; (index < projected.Length); index++) {
            var subject = projected[index];
            // Keep the OUTGOING slot's generation when this index still names the IDENTICAL subject it named before —
            // the common case, since WorldGrants.Revision is process-global (bumped by every principal's grant and
            // revoke) while a rebuild it triggers here often reprojects to the exact
            // same array for THIS principal/capability. Minting fresh regardless would invalidate every live handle of
            // every principal on any unrelated write — "revocation is a cleared slot, O(1), immediate" would otherwise
            // become "every write clears every slot of every principal". Only an index whose designation actually
            // changed (a new subject arrived, or an earlier removal/insertion shifted what this index means) mints a
            // fresh generation — a stale WorldHandle from before that change can then never coincidentally match
            // whatever now sits at the same index, exactly the property TryResolve depends on.
            var generation = (((((uint)index) < ((uint)m_slots.Length)) && (m_slots[index].Subject == subject))
                ? m_slots[index].Generation
                : m_nextGeneration++
            );

            next[index] = new Slot(
                Generation: generation,
                Subject: subject
            );
        }

        m_slots = next;
        m_builtAtRevision = m_grants.Revision;
        m_builtAtInhabitants = m_grants.InhabitantVersion;
    }

    /// <summary>Captures this table as it stands, its slots, generation counter and the grant revision it was built
    /// at, without rebuilding it first.</summary>
    /// <returns>The table's checkpoint.</returns>
    internal WorldHandleTableCheckpoint Capture() => new(
        BuiltAtRevision: m_builtAtRevision,
        Capability: m_capability,
        NextGeneration: m_nextGeneration,
        Principal: m_principal,
        Slots: [.. m_slots.Select(selector: static slot => (slot.Subject, slot.Generation))]
    );
    /// <summary>Rebuilds a table from its checkpoint over a restored grant table.</summary>
    /// <param name="grants">The restored grant table the table projects.</param>
    /// <param name="checkpoint">The captured table.</param>
    /// <returns>The restored table.</returns>
    /// <exception cref="ArgumentException"><paramref name="checkpoint"/> names a principal inside the trust boundary, or
    /// a slot generation that is negative or not below its generation counter.</exception>
    internal static WorldHandleTable Restore(WorldGrants grants, WorldHandleTableCheckpoint checkpoint) {
        var table = new WorldHandleTable(
            capability: checkpoint.Capability,
            grants: grants,
            principal: checkpoint.Principal
        );

        foreach (var (_, generation) in checkpoint.Slots) {
            if ((generation < 0) || (generation >= checkpoint.NextGeneration)) {
                throw new ArgumentException(message: $"handle table {checkpoint.Principal.Describe()} {checkpoint.Capability} holds generation {generation} outside its counter {checkpoint.NextGeneration}", paramName: nameof(checkpoint));
            }
        }

        table.m_slots = [.. checkpoint.Slots.Select(selector: static slot => new Slot(Generation: slot.Generation, Subject: slot.Subject))];
        table.m_nextGeneration = checkpoint.NextGeneration;
        table.m_builtAtRevision = checkpoint.BuiltAtRevision;

        return table;
    }

    /// <summary>Mints a handle for slot <paramref name="index"/> as the table stands right now (rebuilding first if
    /// the grants changed). Call this fresh every time the caller wants "whatever this slot designates today" rather
    /// than caching the result across a rebuild — index 0 is the lowest subject the principal holds this capability
    /// over, ordered by <see cref="WorldGrants.ProjectSubjects"/>'s deterministic sort.
    /// <para>Every projected slot names one instance of a capability's domain — a body, a screen, a section, or a
    /// profile: <see cref="WorldGrants.ProjectSubjects"/> projects exactly that positive kind set (see its
    /// <c>IsProjectable</c>) and withholds every other kind by default, so a table never has a slot designating "the
    /// whole domain" regardless of what the principal holds — the positive statement is what makes the guarantee hold
    /// for kinds nobody has invented yet. That still says nothing about which per-instance kind a slot carries, and
    /// callers must not assume a particular one: a Drive table only ever projects
    /// <see cref="GrantSubjectKind.Body"/> today because the grant door (<c>IsLegitimateSubject</c>) admits no other
    /// concrete shape for Drive, not because of anything this type enforces — a caller that needs a particular kind
    /// must check it after resolving.</para></summary>
    /// <param name="index">The 0-based slot index.</param>
    /// <param name="handle">The minted handle, stamped with the slot's current generation.</param>
    /// <returns><see langword="true"/> when the index names a live slot.</returns>
    public bool TryMint(int index, out WorldHandle handle) {
        EnsureFresh();

        if (((uint)index) >= ((uint)m_slots.Length)) {
            handle = default;

            return false;
        }

        handle = new WorldHandle(
            Index: index,
            Generation: m_slots[index].Generation,
            TablePrincipal: m_principal,
            TableCapability: m_capability
        );

        return true;
    }
    /// <summary>Mints a handle over the slot that currently designates <paramref name="subject"/>, as the table
    /// stands right now (rebuilding first if the grants changed) — the mint-by-requested-subject shape: the caller
    /// names what it wants materialized and the table finds its own position, so no caller ever re-derives the
    /// projection (or allocates one) to locate a slot.</summary>
    /// <param name="subject">The subject to mint over.</param>
    /// <param name="handle">The minted handle, when a slot designates <paramref name="subject"/>.</param>
    /// <returns><see langword="true"/> when a slot currently designates the subject.</returns>
    public bool TryMintFor(GrantSubject subject, out WorldHandle handle) {
        EnsureFresh();

        for (var index = 0; (index < m_slots.Length); ++index) {
            if (m_slots[index].Subject == subject) {
                handle = new WorldHandle(
                    Index: index,
                    Generation: m_slots[index].Generation,
                    TablePrincipal: m_principal,
                    TableCapability: m_capability
                );

                return true;
            }
        }

        handle = default;

        return false;
    }
    /// <summary>Resolves <paramref name="handle"/> to the <see cref="GrantSubject"/> it designated at mint time.
    /// Fails — the caller's own attribution decides how loudly — when <paramref name="handle"/> was not minted by
    /// this table (its stamped <see cref="WorldHandle.TablePrincipal"/>/<see cref="WorldHandle.TableCapability"/> do
    /// not match this table's own — see <see cref="WorldHandle"/>'s own remarks on why cross-table collision is
    /// otherwise guaranteed, not coincidental), when the index is out of range, or when a rebuild since minting
    /// repacked or cleared the slot (a revoked grant is exactly this case): a cleared slot resolves to nothing, never
    /// to whatever now occupies the same index. This tells the caller only what the handle designates; the caller must
    /// still call <see cref="WorldGrants.Allows"/> before acting on it (see the type's own remarks).</summary>
    /// <param name="handle">The handle to resolve.</param>
    /// <param name="subject">The designated subject, when resolution succeeds.</param>
    /// <returns><see langword="true"/> when the handle still designates a live slot of this table.</returns>
    public bool TryResolve(WorldHandle handle, out GrantSubject subject) {
        if (
            (handle.TablePrincipal != m_principal) ||
            (handle.TableCapability != m_capability)
        ) {
            subject = default;

            return false;
        }

        EnsureFresh();

        if (
            (((uint)handle.Index) >= ((uint)m_slots.Length)) ||
            (m_slots[handle.Index].Generation != handle.Generation)
        ) {
            subject = default;

            return false;
        }

        subject = m_slots[handle.Index].Subject;

        return true;
    }
}
