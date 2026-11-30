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
/// <param name="Optimum">An optional integer slot receiving the minimum total cost of a successful solve.</param>
/// <param name="Variant">An optional integer slot read to step to another equally good assignment: the solver's answer
/// is turned that many times along a cycle or path of edges its certificate proves tight, turn <c>k</c> the first such
/// change from source <c>k</c> (modulo the source count) onward, in source and target order. Turns are a deterministic sequence, not a ranking, and can come back round; 0
/// (the default) is the solver's own answer, and an answer with no equal is unchanged by any number. The turns share
/// the solve's budget.</param>
/// <param name="Alternatives">An optional integer slot receiving 1 when another assignment reaches the same least
/// cost and 0 when the published one is the only one.</param>
public sealed record AssignmentModel(
    IReadOnlyList<IReadOnlyList<int>> Costs,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Read)] StateChannelRef OpenTargets,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef? Checkpoint = null,
    bool CheckOnly = false,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef? Work = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef? Optimum = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Read)] StateChannelRef? Variant = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef? Alternatives = null
);

/// <summary>Counts every assignment a compatibility solve admits, by searching on past each one it finds; written
/// beside a solve's answer, so a solve that finds none records only its verdict.</summary>
/// <param name="Into">The integer slot receiving the count: exact when the search finished, otherwise how many it
/// found before its budget ran out, a lower bound.</param>
/// <param name="Budget">The work units the count may spend, the same units as the solve's own budget and apart from
/// it: counting can cost exponentially more than finding one answer.</param>
/// <param name="Exact">An optional integer slot receiving 1 when the count is exact and 0 when it is a lower bound.</param>
public sealed record FiniteCount(
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef Into,
    int Budget,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef? Exact = null
);

/// <summary>Chooses one item per group under a shared nonnegative capacity and additive integer value (the
/// multiple-choice knapsack).</summary>
/// <param name="Weights">Per-group weights indexed by item ordinal.</param>
/// <param name="Values">Per-group values in the same order.</param>
/// <param name="Capacity">The current integer capacity slot.</param>
/// <param name="CheckOnly">Validate the saved choices without changing them.</param>
/// <param name="Optimum">An optional integer slot receiving the maximum total value of a successful solve.</param>
/// <param name="Ties">An optional integer slot receiving how many different choices reach that maximum (clamped at the
/// largest integer), so an author learns whether the answer is the only best one.</param>
/// <param name="Variant">An optional integer slot read to pick among the equally good choices: choice <c>n</c> in item
/// order, counted from 0 (the default, and the lowest item numbers), taken modulo the tie count, so any draw selects one.</param>
public sealed record KnapsackModel(
    IReadOnlyList<IReadOnlyList<int>> Weights,
    IReadOnlyList<IReadOnlyList<int>> Values,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Read)] StateChannelRef Capacity,
    bool CheckOnly = false,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef? Optimum = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef? Ties = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Read)] StateChannelRef? Variant = null
);
