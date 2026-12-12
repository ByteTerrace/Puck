using Puck.Maths;
using Puck.Physics;

namespace Puck.World.Server;

/// <summary>The owner rule and the surface source ids of the rigid contacts, in one place.</summary>
internal static class WorldRigidContacts {
    /// <summary>The partner index naming the static contact field.</summary>
    internal const int Surface = -1;
    /// <summary>The source id of a body's walkable surface contact.</summary>
    internal const int GroundSource = 0;
    /// <summary>The source id of a body's non-walkable surface contact.</summary>
    internal const int ObstructionSource = 1;

    /// <summary>The owner rule, the one place it is stated: of a pair with a rigid side, the lower index owns a pair of
    /// two rigid bodies, and the rigid side owns a pair with a locomotion (kit) body. Every reader of a pair's contact
    /// (contact generation, the resting-contact test, support, checkpoint validation) asks here, so they can never
    /// disagree about which body holds the manifold.</summary>
    /// <param name="left">One side's population index.</param>
    /// <param name="leftRigid">Whether that side is rigid.</param>
    /// <param name="right">The other side's population index.</param>
    /// <param name="rightRigid">Whether that side is rigid.</param>
    /// <returns>The owning side and its partner.</returns>
    internal static (int Owner, int Partner) Owner(int left, bool leftRigid, int right, bool rightRigid) =>
        ((leftRigid && rightRigid)
            ? (Math.Min(val1: left, val2: right), Math.Max(val1: left, val2: right))
            : (leftRigid ? (left, right) : (right, left)));
    /// <summary>Whether the owner is its manifold's A side: it is against a rigid partner (the pair's lower index is A,
    /// and the normal runs from B toward A), and the B side against the static field or a kit body, which is A.</summary>
    /// <param name="partnerRigid">Whether the partner is a rigid body.</param>
    /// <returns><see langword="true"/> when the owner is the A side.</returns>
    internal static bool OwnerIsA(bool partnerRigid) => partnerRigid;
}
/// <summary>One occupied manifold slot of a contact a rigid body owns: the partner, the slot's index within the pair's
/// manifold and the slot's persistent state. A body's table of these, ascending by partner then slot, is the one store
/// of its contacts (<see cref="BodyContactsSection"/>): a step loads a pair's manifold from it and writes back what the
/// solve left, so the table is the step's warm start and the checkpoint's image alike.</summary>
/// <param name="Partner">The partner's population index, or -1 for the static field.</param>
/// <param name="Slot">The slot's index within the pair's manifold.</param>
/// <param name="SourceId">The slot's source identity.</param>
/// <param name="FeatureId">The slot's feature identity.</param>
/// <param name="AnchorA">The contact point relative to the pair's A body's centre of mass, world axes.</param>
/// <param name="AnchorB">The contact point relative to the pair's B body's centre of mass, world axes.</param>
/// <param name="Normal">The unit contact normal, from A toward B.</param>
/// <param name="NormalImpulseRaw">The accumulated normal impulse raw, at Q48.16.</param>
/// <param name="FrictionImpulse">The accumulated friction impulse, world axes.</param>
/// <param name="IdleSteps">The associations the slot has missed since it was last claimed.</param>
[Puck.Networking.WireRecord]
public readonly partial record struct WorldRigidContactSlot([Puck.Networking.WireSent] int Partner, [Puck.Networking.WireSent] int Slot,
    [Puck.Networking.WireSent] int SourceId, [Puck.Networking.WireSent] int FeatureId, [Puck.Networking.WireSent] FixedVector3 AnchorA,
    [Puck.Networking.WireSent] FixedVector3 AnchorB, [Puck.Networking.WireSent] FixedVector3 Normal, [Puck.Networking.WireSent] long NormalImpulseRaw,
    [Puck.Networking.WireSent] FixedVector3 FrictionImpulse, [Puck.Networking.WireSent] int IdleSteps) {
    // The stored state of an occupied slot.
    internal static WorldRigidContactSlot Of(int partner, int slot, in FixedPairManifoldSlot state) => new(
        AnchorA: state.AnchorA,
        AnchorB: state.AnchorB,
        FeatureId: state.FeatureId,
        FrictionImpulse: state.FrictionImpulse,
        IdleSteps: state.IdleSteps,
        Normal: state.Normal,
        NormalImpulseRaw: state.NormalImpulseRaw,
        Partner: partner,
        Slot: slot,
        SourceId: state.SourceId
    );
    // Writes the stored state into a manifold slot, every solver field of the slot cleared: the step derives them.
    internal void LoadInto(ref FixedPairManifoldSlot slot) {
        slot = default;
        slot.Occupied = true;
        slot.SourceId = SourceId;
        slot.FeatureId = FeatureId;
        slot.AnchorA = AnchorA;
        slot.AnchorB = AnchorB;
        slot.Normal = Normal;
        slot.NormalImpulseRaw = NormalImpulseRaw;
        slot.FrictionImpulse = FrictionImpulse;
        slot.IdleSteps = IdleSteps;
    }
}
/// <summary>The distinct partners of a body's stored contacts, ascending (the surface first).</summary>
internal ref struct WorldRigidContactPartners {
    private readonly ReadOnlySpan<WorldRigidContactSlot> m_slots;
    private int m_next;

    internal WorldRigidContactPartners(ReadOnlySpan<WorldRigidContactSlot> slots) {
        m_slots = slots;
        m_next = 0;
        Current = 0;
    }

    /// <summary>Gets the partner the enumerator stands on.</summary>
    public int Current { get; private set; }

    /// <summary>Returns the enumerator itself, so a <see langword="foreach"/> takes it.</summary>
    /// <returns>The enumerator.</returns>
    public readonly WorldRigidContactPartners GetEnumerator() => this;
    /// <summary>Moves to the next distinct partner.</summary>
    /// <returns><see langword="false"/> past the last.</returns>
    public bool MoveNext() {
        if (m_next >= m_slots.Length) { return false; }
        Current = m_slots[m_next].Partner;
        while ((m_next < m_slots.Length) && (m_slots[m_next].Partner == Current)) { m_next++; }
        return true;
    }
}
public sealed partial class WorldBody {
    // The contacts this body owns: every occupied manifold slot, ascending by partner (the surface first) then slot.
    // It owns every surface contact, every contact with a locomotion body, and every contact with a rigid body of higher
    // index. The table is the contacts' one store, behind its holder like every other section of the body.
    private readonly VersionedArray<WorldRigidContactSlot> m_contacts;

    /// <summary>Gets the stored slots of the contacts this body owns, ascending by partner then slot.</summary>
    internal ReadOnlySpan<WorldRigidContactSlot> RigidContactSlots => m_contacts.Read;
    /// <summary>Gets the distinct partners of the contacts this body owns, ascending.</summary>
    internal WorldRigidContactPartners RigidContactPartners => new(slots: m_contacts.Read);

    /// <summary>Returns whether this body owns an occupied contact with a partner.</summary>
    /// <param name="partner">The partner's population index, or <see cref="WorldRigidContacts.Surface"/>.</param>
    /// <returns><see langword="true"/> when a slot of the pair is stored.</returns>
    internal bool HasRigidContact(int partner) => (RigidContactRange(partner: partner).Count > 0);
    // The stored slots of one partner: where they start and how many there are.
    private (int Start, int Count) RigidContactRange(int partner) {
        var slots = m_contacts.Read;
        var start = 0;

        while ((start < slots.Length) && (slots[start].Partner < partner)) { start++; }

        var end = start;

        while ((end < slots.Length) && (slots[end].Partner == partner)) { end++; }
        return (start, (end - start));
    }
    /// <summary>Loads the stored slots of the contact with a partner into a manifold, every other slot empty.</summary>
    /// <param name="partner">The partner.</param>
    /// <param name="manifold">The manifold the step solves the pair with.</param>
    internal void LoadRigidContact(int partner, ref FixedRigidManifold manifold) {
        var (start, count) = RigidContactRange(partner: partner);
        var slots = m_contacts.Read.Slice(start: start, length: count);

        manifold.Slots.Clear();
        foreach (ref readonly var slot in slots) {
            slot.LoadInto(slot: ref manifold.Slots[slot.Slot]);
        }
    }
    /// <summary>Stores the occupied slots a step's manifold holds as the contact with a partner, replacing what was
    /// stored. A contact whose slots are unchanged writes nothing.</summary>
    /// <param name="partner">The partner.</param>
    /// <param name="manifold">The manifold the step associated and solved.</param>
    /// <returns>Whether any slot of the contact is stored.</returns>
    internal bool StoreRigidContact(int partner, ref FixedRigidManifold manifold) {
        Span<WorldRigidContactSlot> stored = stackalloc WorldRigidContactSlot[FixedPairManifoldSlotTable.Capacity];
        var count = 0;

        for (var index = 0; (index < FixedPairManifoldSlotTable.Capacity); index++) {
            ref readonly var slot = ref manifold.Slots[index];

            if (slot.Occupied) { stored[count++] = WorldRigidContactSlot.Of(partner: partner, slot: index, state: in slot); }
        }
        ReplaceRigidContactRange(partner: partner, slots: stored[..count]);
        return (count > 0);
    }
    /// <summary>Releases the contact this body owns with a partner.</summary>
    /// <param name="partner">The partner.</param>
    internal void ReleaseRigidContact(int partner) => ReplaceRigidContactRange(partner: partner, slots: []);
    /// <summary>Releases every contact this body owns.</summary>
    internal void ReleaseRigidContacts() {
        if (m_contacts.Count != 0) { _ = m_contacts.Resize(count: 0); }
    }
    /// <summary>Replaces every stored contact slot with captured ones, ascending by partner then slot.</summary>
    /// <param name="slots">The captured slots.</param>
    internal void RestoreRigidContactSlots(ReadOnlySpan<WorldRigidContactSlot> slots) {
        if (!m_contacts.Read.SequenceEqual(other: slots)) { slots.CopyTo(destination: m_contacts.Resize(count: slots.Length)); }
    }
    // Replaces one partner's run of the table, keeping the table's order; a run already equal writes nothing.
    private void ReplaceRigidContactRange(int partner, ReadOnlySpan<WorldRigidContactSlot> slots) {
        var (start, count) = RigidContactRange(partner: partner);

        if (m_contacts.Read.Slice(start: start, length: count).SequenceEqual(other: slots)) {
            return;
        }
        if (count == slots.Length) {
            slots.CopyTo(destination: m_contacts.Write.Slice(start: start, length: count));
            return;
        }

        var current = m_contacts.Read;
        var table = new WorldRigidContactSlot[(current.Length - count) + slots.Length];

        current[..start].CopyTo(destination: table);
        slots.CopyTo(destination: table.AsSpan(start: start));
        current[(start + count)..].CopyTo(destination: table.AsSpan(start: (start + slots.Length)));
        table.CopyTo(destination: m_contacts.Resize(count: table.Length));
    }
}
