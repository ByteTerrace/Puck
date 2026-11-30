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

/// <summary>Specializes a finite solve to a minimum-cost assignment: every variable takes a distinct target, and the
/// total of their additive integer costs is minimal.</summary>
/// <param name="Costs">One target-cost vector per variable.</param>
/// <param name="OpenTargets">The scalar integer mask of currently open targets.</param>
/// <param name="Checkpoint">An optional rule-owned text slot for the authoritative matching certificate.</param>
/// <param name="CheckOnly">Check the chosen slots for legality without changing them.</param>
/// <param name="Work">An optional integer slot recording successful solver work, excluding verification.</param>
public sealed record AssignmentModel(
    IReadOnlyList<IReadOnlyList<int>> Costs,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Read)] StateChannelRef OpenTargets,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef? Checkpoint = null,
    bool CheckOnly = false,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef? Work = null
);

/// <summary>Chooses one item per group under a shared nonnegative capacity and additive integer value (the
/// multiple-choice knapsack).</summary>
/// <param name="Weights">Per-group weights indexed by item ordinal.</param>
/// <param name="Values">Per-group values in the same order.</param>
/// <param name="Capacity">The current integer capacity slot.</param>
/// <param name="CheckOnly">Validate the saved choices without changing them.</param>
public sealed record KnapsackModel(
    IReadOnlyList<IReadOnlyList<int>> Weights,
    IReadOnlyList<IReadOnlyList<int>> Values,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Read)] StateChannelRef Capacity,
    bool CheckOnly = false
);
