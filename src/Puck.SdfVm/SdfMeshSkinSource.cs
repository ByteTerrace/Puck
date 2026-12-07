using System.Numerics;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>
/// What a skinned bake group's CPU readings read: its instances' instructions and parts as the program the group was
/// planned from held them, so its influences and its rigid fallback are a function of the geometry that keys its mesh,
/// whatever program the bake carries by the time they run. <see cref="SdfMeshBakeGroup"/> makes one when it seals a dynamic
/// group whose geometry reads a slot besides its own, and <see cref="SdfMeshSkin.Build"/> and
/// <see cref="SdfMeshSkin.Split"/> read nothing else: no program reaches them.
/// <para>The group's subtree projection and parts are taken out of the planned program as the source is made, so the
/// source never holds the program: a group whose mesh the library or the store answers is never baked, so a source that
/// kept the program until its first reading pinned a whole program (tens of megabytes on the large object heap) for
/// every such group of every program version the presentation had planned.</para>
/// </summary>
public sealed class SdfMeshSkinSource {
    private readonly SdfFieldProjection m_projection;
    private readonly SdfInstancePart[] m_parts;

    internal SdfMeshSkinSource(SdfProgram program, SdfMeshBakeGroup group) {
        Group = group;
        m_projection = program.Project(indices: group.InstructionIndices(program: program), rootMode: SdfFieldRootMode.Unculled, sampled: group.Geometry.Sampled);
        m_parts = [.. group.InstanceIndices.SelectMany(selector: instance => program.Instances[instance].Parts)];
    }

    /// <summary>Gets the group whose instances the source holds.</summary>
    public SdfMeshBakeGroup Group { get; }

    /// <summary>Returns the group's field in its own frame, every slot posed as its geometry keys it
    /// (<see cref="SdfMeshAudit.Field"/>), or at the given poses by slot offset.</summary>
    /// <param name="poses">The poses by slot offset from the group's slot, or <see langword="null"/> for the keyed ones.</param>
    /// <returns>The projected field.</returns>
    public SdfFieldProjection Field(IReadOnlyDictionary<int, DynamicTransform>? poses = null) =>
        SdfMeshAudit.FieldOf(group: Group, poses: poses, projection: m_projection);
    /// <summary>Returns each slot's own part of the group (<see cref="SdfMeshAudit.MemberFields"/>), carved by every
    /// carving shape that preceded it whatever slot that shape rides.</summary>
    /// <returns>Each slot and its part's projected field, the group's own slot first.</returns>
    public IReadOnlyList<(int Slot, SdfFieldProjection Field)> MemberFields() =>
        SdfMeshAudit.MemberFieldsOf(group: Group, projection: m_projection);
    /// <summary>Returns the slot each shape instruction of the group rides, in stream order: the slot its chain's last
    /// dynamic transform names since the chain's reset, or the group's own.</summary>
    /// <returns>The slots.</returns>
    public IReadOnlyList<int> ShapeSlots() {
        var walk = SdfMeshAudit.SlotWalk(group: Group, indices: [.. Enumerable.Range(start: 0, count: m_projection.InstructionCount)], instructions: m_projection.Instructions);

        return [.. walk.OrderBy(keySelector: static entry => entry.Key).Select(selector: static entry => entry.Value)];
    }
    /// <summary>Returns the box, in the group's frame, of the parts the group's instances declare on a slot: each part's
    /// box carried through the pose the geometry keys its slot at; the group's box when no part rides the slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The box's corners.</returns>
    public (Vector3 Low, Vector3 High) PartBox(int slot) {
        var low = new Vector3(value: float.MaxValue);
        var high = new Vector3(value: float.MinValue);
        var poses = Group.Geometry.Poses;

        foreach (var part in m_parts) {
            if ((part.Slot != slot) || !poses.TryGetValue(key: part.Slot, value: out var pose)) { continue; }
            var box = SdfMeshBox.OfPart(part: part, pose: pose);
            var reach = box.AxisHalf;

            low = Vector3.Min(value1: low, value2: (box.Center - reach));
            high = Vector3.Max(value1: high, value2: (box.Center + reach));
        }

        return ((low.X <= high.X) ? (low, high) : (Group.Low, Group.High));
    }
}
