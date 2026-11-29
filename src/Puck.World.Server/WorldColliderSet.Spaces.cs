using Puck.Physics;

namespace Puck.World.Server;

public sealed partial class WorldColliderSet {
    private sealed record SpaceRange(WorldPlacement? Placement, string Root, FixedStaticCollider[] Colliders, WorldDiagnosticCollider[] Diagnostics, int First, int FirstHoldable) {
        public CompiledPlacementFrame Frame;

        public void Place(CompiledPlacementFrame frame, FixedStaticCollider[] colliders, WorldDiagnosticCollider[] diagnostics,
            FixedStaticCollider[] holdable) {
            var rotation = frame.FixedRotation;
            for (var i = 0; i < Colliders.Length; i++) {
                var collider = Colliders[i].Placed(frame.FixedPosition, rotation, frame.FixedScale);
                colliders[First + i] = collider;
                diagnostics[First + i] = Diagnostics[i] with { Collider = collider };
                if (FirstHoldable >= 0) { holdable[FirstHoldable + i] = collider; }
            }
            Frame = frame;
        }
    }

    private List<SpaceRange> m_spaceRanges = [];
    private IReadOnlyDictionary<string, CompiledPlacementFrame>? m_spaceTable;

    private bool RefreshRigidColliders(IReadOnlyDictionary<string, CompiledPlacementFrame> frames) {
        FixedStaticCollider[]? colliders = null;
        FixedStaticCollider[]? holdable = null;
        WorldDiagnosticCollider[]? diagnostics = null;
        foreach (var range in m_spaceRanges) {
            var frame = frames[range.Root];
            if (range.Frame == frame) { continue; }
            colliders ??= [.. m_colliders];
            holdable ??= m_holdable.Set.Colliders.ToArray();
            diagnostics ??= [.. DiagnosticColliders];
            range.Place(frame, colliders, diagnostics, holdable);
        }
        if (colliders is null) { return false; }
        // Navigation readers retain the complete old snapshot until they finish.
        m_static = new FixedStaticContactField(colliders: colliders, solver: m_solver);
        m_holdable = holdable!.AsSpan().SequenceEqual(colliders) ? m_static : new FixedStaticContactField(colliders: holdable!, solver: m_solver);
        m_colliders = colliders;
        DiagnosticColliders = diagnostics!;
        return true;
    }
}
