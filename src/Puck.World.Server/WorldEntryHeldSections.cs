using System.Collections.Immutable;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>A population slot's admission behind one record holder: how its occupant was admitted, the grant
/// templates its admission installed, and the revocations inferred against them. Every field is immutable, so a change
/// replaces the value through the holder's write side. The checkpoint's form is <see cref="EntryAdmissionSection"/>.</summary>
/// <param name="Facts">How the occupant was admitted.</param>
/// <param name="GrantTemplates">The grant templates the admission installed.</param>
/// <param name="RevokedKeys">The explicit runtime revocations, in the order they were inferred.</param>
internal readonly record struct EntryAdmissionHeld(
    WorldAdmissionFacts Facts,
    ImmutableArray<WorldAdmissionGrant> GrantTemplates,
    ImmutableArray<EntryRevokedGrant> RevokedKeys
) : IVersionedSection {
    /// <summary>An empty slot's admission.</summary>
    public static EntryAdmissionHeld Empty => new(Facts: WorldAdmissionFacts.Empty, GrantTemplates: [], RevokedKeys: []);
}

/// <summary>One revoked grant: a capability over a subject.</summary>
/// <param name="Capability">The capability.</param>
/// <param name="Subject">The subject.</param>
internal readonly record struct EntryRevokedGrant(WorldCapability Capability, GrantSubject Subject);
