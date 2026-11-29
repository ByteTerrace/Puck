using Puck.Abstractions.Documents;

namespace Puck.State;

/// <summary>A finite unknown whose selected ordinal is written to a state slot.</summary>
/// <param name="Into">The destination integer slot.</param>
/// <param name="Domain">The possible ordinals, represented as a signed 64-bit mask.</param>
/// <param name="From">Optional integer slot holding a live mask to intersect with the declared domain.</param>
public sealed record FiniteUnknown(
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef Into,
    long Domain,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Read)] StateChannelRef? From = null
);

/// <summary>Allowed values of a right unknown indexed by a left unknown's value ordinal.</summary>
/// <param name="Left">The left unknown's ordinal in the solve's variable list.</param>
/// <param name="Right">The right unknown's ordinal in the solve's variable list.</param>
/// <param name="Allowed">One right-value mask per left value; omitted entries support nothing.</param>
public sealed record FiniteRelation(int Left, int Right, IReadOnlyList<long> Allowed);
