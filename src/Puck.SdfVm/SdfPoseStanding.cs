using Puck.Abstractions.Gpu;

namespace Puck.SdfVm;

/// <summary>Everything the pose kernel reads (<c>passes/sdf-mesh-pose.comp.hlsl</c>), as the revisions the tables already
/// keep for them, taken when an upload records its posing. The posed vertices are a function of these alone, so a buffer
/// that holds the vertices of the same values is what a new dispatch would write, and the upload skips the dispatch
/// (<see cref="GpuStandingRing{TInputs}"/> keeps which buffer holds which).
/// <para>
/// Invariant: two stamps are equal only if the kernel would write the same vertices. Each revision moves whenever its
/// bytes do (<see cref="Puck.Abstractions.Gpu.GpuRegion.ContentRevision"/> for the regions, the tables' own revisions
/// for the transforms, the sampled values and the program, which each region write already compares bytes for), and a
/// replaced buffer is a different object. Where a posed mesh's vertices, indices and members lie is its draw's record's,
/// so a posed mesh that moves, lands or is replaced moves <see cref="Records"/>; a mesh landing or moving elsewhere in the
/// store, which no posed draw reads, moves nothing. The tables enforce the rest: a stamp is kept only once the upload that
/// recorded it was published, and while standing meshes' words are in transit (<see cref="Moving"/>) the stamp equals no
/// other, so the first stamp after the transit differs from every stamp taken during it.
/// </para>
/// </summary>
/// <param name="Program">The program revision (<c>SdfWorldTables</c>' program words, which the kernel's set binds).</param>
/// <param name="Transforms">The revision of the posed draws and the transform rows they read: it moves with a posed draw's
/// slots and with a change to a row one reads (a skin's members, a draw riding a slot, an overlay row replacing one), and
/// stands for a transform no posed draw reads.</param>
/// <param name="Sampled">The displacements' revision: a height field's heights and a sheet's node offsets, and which
/// displacements the table holds. The form bands the table also carries do not move it.</param>
/// <param name="Records">The revision of the posed draws' records: it moves when a posed draw's record words change or a
/// draw begins to be posed, and stands for the records of draws the kernel does not pose.</param>
/// <param name="Table">The pose table's content revision: the draws' first vertices, the jobs and each set's overlay.</param>
/// <param name="Store">The mesh store's buffer.</param>
/// <param name="Pipeline">The pose kernel's pipeline handle, which a shader reload replaces.</param>
/// <param name="Sets">The pose sets one dispatch each runs for.</param>
/// <param name="Draws">The staged draws the pushed index names.</param>
/// <param name="Moving">Zero, or a value no other stamp takes while standing meshes' words are in transit
/// (<c>SdfMeshRegionStore.OwesStandingCopies</c>): a move's copy may reach the queue after a pose that reads the record
/// naming the new words, so the vertices are posed again once the transit ends.</param>
public readonly record struct SdfPoseStanding(
    ulong Program,
    ulong Transforms,
    ulong Sampled,
    ulong Records,
    long Table,
    IGpuBuffer? Store,
    nint Pipeline,
    int Sets,
    uint Draws,
    long Moving = 0L
) {
    /// <summary>Names each input that differs from <paramref name="held"/> in <paramref name="moves"/> as
    /// <c>pose.&lt;input&gt;</c>, so <c>world.cadence status</c> says what made a dispatch run.</summary>
    /// <param name="held">The inputs a buffer holds the vertices of.</param>
    /// <param name="moves">The residency's change ledger.</param>
    public void NoteMoves(in SdfPoseStanding held, SdfCadenceMoves moves) {
        ArgumentNullException.ThrowIfNull(argument: moves);
        if (Program != held.Program) { moves.Note(input: "pose.program"); }
        if (Transforms != held.Transforms) { moves.Note(input: "pose.slots"); }
        if (Sampled != held.Sampled) { moves.Note(input: "pose.displacements"); }
        if (Records != held.Records) { moves.Note(input: "pose.records"); }
        if (Table != held.Table) { moves.Note(input: "pose.table"); }
        if (Moving != held.Moving) { moves.Note(input: "pose.moving"); }
        if (!ReferenceEquals(objA: Store, objB: held.Store) || (Pipeline != held.Pipeline)) { moves.Note(input: "pose.buffers"); }
        if ((Sets != held.Sets) || (Draws != held.Draws)) { moves.Note(input: "pose.layout"); }
    }
}
