using System.Numerics;
using Puck.Maths;

namespace Puck.SignedDistance;

/// <summary>The support of a surface edit. A missing side (an insertion or
/// removal) contributes the empty box. A side with no finite proof contributes
/// everywhere. The caller supplies the reach of its own probes.</summary>
public static class SdfEditReach {
    public static FixedAabb Padded(in FixedAabb before, in FixedAabb after, FixedQ4816 padding) {
        ArgumentOutOfRangeException.ThrowIfNegative(padding.Value);
        var box = before.Enclose(after);
        return box.IsEmpty ? FixedAabb.Empty : box.Grow(padding);
    }

    // Round the lower and upper ends outwards, including the error of
    // converting the centre and half extent separately to fixed point.
    public static FixedAabb Bounds(Vector3 center, Vector3 extent) {
        if (!float.IsFinite(center.LengthSquared()) || !float.IsFinite(extent.LengthSquared()) ||
            Vector3.Min(extent, Vector3.Zero) != Vector3.Zero ||
            (Vector3.Abs(center) + extent).Length() >= (1L << 46)) { return FixedAabb.Everywhere; }
        return FixedAabb.FromCenter(FixedVector3.FromVector3(center), FixedVector3.FromVector3(extent)).Grow(FixedQ4816.Epsilon);
    }

    /// <summary>Bounds changed occupancy and surface material in a hard union
    /// of sealed instances. Distances in free space can change farther away.
    /// A cache of exact distances must also certify its retained answers.</summary>
    public static FixedAabb Between(SdfProgram before, SdfProgram after, FixedQ4816 padding) {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentOutOfRangeException.ThrowIfNegative(padding.Value);
        if (ReferenceEquals(before, after)) { return FixedAabb.Empty; }
        if (!Indexed(before) || !Indexed(after) || !SameRoot(before, after)) { return FixedAabb.Everywhere; }
        if (before.FieldKey == after.FieldKey) { return FixedAabb.Empty; }
        var oldCount = before.Instances.Count;
        var newCount = after.Instances.Count;
        var oldBox = FixedAabb.Empty;
        var newBox = FixedAabb.Empty;
        // Keep stream order. A permutation can change the material at a tie.
        // Equal suffixes can shift by the number of inserted or removed rows.
        var common = Math.Min(oldCount, newCount);
        var suffix = 0;
        if (oldCount != newCount) {
            while (suffix < common && Matches(oldCount - suffix - 1, newCount - suffix - 1)) { suffix++; }
        }
        for (var i = 0; i < Math.Max(oldCount, newCount) - suffix; i++) {
            if (i < common - suffix && Matches(i, i)) { continue; }
            if (i < oldCount - suffix) { oldBox = oldBox.Enclose(Of(before, i)); }
            if (i < newCount - suffix) { newBox = newBox.Enclose(Of(after, i)); }
        }
        return Padded(oldBox, newBox, padding);

        bool Matches(int left, int right) =>
            before.PartKeys[before.Instructions.Count + left] == after.PartKeys[after.Instructions.Count + right] &&
            before.Instances[left].Center == after.Instances[right].Center &&
            before.InstanceBoundRadius(left) == after.InstanceBoundRadius(right);

        // A world can have a common prefix of ungrouped shapes (for
        // example solid screens). An edit to it or interleaving a root
        // with moved instances has no local certificate.
        static bool SameRoot(SdfProgram left, SdfProgram right) {
            var count = left.WorldInstructionCount;
            if (count != right.WorldInstructionCount) { return false; }
            if (count == 0) { return true; }
            if ((left.Instances.Count > 0 && left.Instances[0].First != count) ||
                (right.Instances.Count > 0 && right.Instances[0].First != count)) { return false; }
            for (var row = 0; row < count; row++) {
                if (left.PartKeys[row] != right.PartKeys[row]) { return false; }
            }
            return true;
        }

        static bool Indexed(SdfProgram program) =>
            program.SampledFields.Count == 0 && program.ComposesByHardUnion(parts: false) &&
            program.PartKeys.Count == program.Instructions.Count + program.Instances.Count;

        static FixedAabb Of(SdfProgram program, int index) {
            var instance = program.Instances[index];
            if (instance.IsDynamic || program.IsUnmaskable(instance)) { return FixedAabb.Everywhere; }
            return Bounds(instance.Center, new Vector3(program.InstanceBoundRadius(index)));
        }
    }
}
