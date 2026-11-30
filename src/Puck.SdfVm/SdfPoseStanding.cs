using Puck.Abstractions.Gpu;

namespace Puck.SdfVm;

/// <summary>Everything the pose kernel reads (<c>passes/sdf-mesh-pose.comp.hlsl</c>) and the buffer it writes, as the
/// revisions the tables already keep for them, taken when an upload records its posing. A ring slot's posed vertices are
/// a function of these alone, so a slot whose last posing read the same values holds the vertices a new dispatch would
/// write, and the upload skips the dispatch.
/// <para>
/// Invariant: two stamps are equal only if the kernel would write the same vertices. Each revision moves whenever its
/// bytes do (<see cref="Puck.Abstractions.Gpu.GpuRegion.ContentRevision"/> for the regions, the tables' own revisions
/// for the transforms, the sampled values and the program, which each region write already compares bytes for), a
/// replaced buffer is a different object, and a stamp that names no posed buffer never stands. The tables enforce the
/// rest: a slot's stamp is kept only once the upload that recorded it was published, so an upload that never reached the
/// queue leaves the slot's earlier stamp, and a landing mesh in flight (whose words no record names yet) never stands.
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
/// <param name="Placement">The mesh store's placement version: where each mesh's vertices, indices and members lie.</param>
/// <param name="Store">The mesh store's buffer.</param>
/// <param name="Posed">The ring slot's posed-vertex buffer the dispatches write.</param>
/// <param name="Pipeline">The pose kernel's pipeline handle, which a shader reload replaces.</param>
/// <param name="Sets">The pose sets one dispatch each runs for.</param>
/// <param name="Draws">The staged draws the pushed index names.</param>
public readonly record struct SdfPoseStanding(
    ulong Program,
    ulong Transforms,
    ulong Sampled,
    ulong Records,
    long Table,
    long Placement,
    IGpuBuffer? Store,
    IGpuBuffer? Posed,
    nint Pipeline,
    int Sets,
    uint Draws
) {
    /// <summary>Returns whether a dispatch under this stamp would write what the slot already holds, the slot's posed
    /// vertices having last been posed under <paramref name="posed"/>.</summary>
    /// <param name="posed">The stamp of the slot's last published posing.</param>
    /// <returns><see langword="true"/> when the slot's posed vertices stand for these inputs.</returns>
    public bool Stands(in SdfPoseStanding posed) => ((Posed is not null) && Equals(other: posed));

    /// <summary>Names each input that differs from <paramref name="posed"/> in <see cref="SdfCadenceMoves"/> as
    /// <c>pose.&lt;input&gt;</c>, so <c>world.cadence status</c> says what made a dispatch run. A slot never posed names
    /// <c>pose.first</c>.</summary>
    /// <param name="posed">The stamp of the slot's last published posing.</param>
    public void NoteMoves(in SdfPoseStanding posed) {
        if (posed.Posed is null) { SdfCadenceMoves.Note(input: "pose.first"); return; }
        if (Program != posed.Program) { SdfCadenceMoves.Note(input: "pose.program"); }
        if (Transforms != posed.Transforms) { SdfCadenceMoves.Note(input: "pose.slots"); }
        if (Sampled != posed.Sampled) { SdfCadenceMoves.Note(input: "pose.displacements"); }
        if (Records != posed.Records) { SdfCadenceMoves.Note(input: "pose.records"); }
        if (Table != posed.Table) { SdfCadenceMoves.Note(input: "pose.table"); }
        if (Placement != posed.Placement) { SdfCadenceMoves.Note(input: "pose.placement"); }
        if (!ReferenceEquals(objA: Store, objB: posed.Store) || !ReferenceEquals(objA: Posed, objB: posed.Posed) || (Pipeline != posed.Pipeline)) { SdfCadenceMoves.Note(input: "pose.buffers"); }
        if ((Sets != posed.Sets) || (Draws != posed.Draws)) { SdfCadenceMoves.Note(input: "pose.layout"); }
    }
}
