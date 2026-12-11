using Puck.Abstractions.Gpu;

namespace Puck.SdfVm;

/// <summary>What a posed-vertices buffer holds as a whole, which the <see cref="GpuStandingRing{TInputs}"/> keeps per
/// buffer: every posed row posed for the revisions current at <see cref="Rows"/> (<see cref="SdfMeshPosedRows.Serial"/>).
/// Two equal stamps mean every row the buffer holds stands, so an upload whose stamp a buffer holds dispatches nothing;
/// a buffer that holds an older stamp is brought current row by row (<see cref="SdfMeshPosedRows.PlanJobs"/>).
/// <para>
/// Invariant: the serial moves whenever any posed row's inputs move, since each such move gives the row a fresh revision
/// from the same counter, so equal stamps hold the same vertices. While standing meshes' words are in transit
/// (<see cref="Moving"/>) a stamp equals no other, so no buffer posed then counts as current afterwards.
/// </para>
/// </summary>
/// <param name="Rows">The posed rows' latest revision.</param>
/// <param name="Moving">Zero, or a value no other stamp takes while standing meshes' words are in transit
/// (<c>SdfMeshRegionStore.OwesStandingCopies</c>): a move's copy may reach the queue after a pose that reads the record
/// naming the new words, so the rows posed then are posed again once the transit ends.</param>
public readonly record struct SdfPoseStanding(ulong Rows, long Moving = 0L);
