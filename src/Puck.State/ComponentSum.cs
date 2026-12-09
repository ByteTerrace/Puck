using Puck.Abstractions.Documents;

namespace Puck.State;

/// <summary>One amount a <see cref="StateTransform.Components"/> sums over each component.</summary>
/// <param name="Of">The keyed Int row of each member's amount, under the member's key; a member with no cell counts
/// zero. Its declared bounds keep a component's sum inside a 64-bit integer at the members row's capacity.</param>
/// <param name="Into">The keyed Int row each component's sum is written into, under its label's key.</param>
/// <param name="Held">An optional keyed Int row each member's amount is copied into as the projection last summed it,
/// under the member's key, so a rule reading a member's share reads amounts consistent with the totals beside them.</param>
public sealed record ComponentSum(
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] StateChannelRef Of,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef Into,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef? Held = null
);
