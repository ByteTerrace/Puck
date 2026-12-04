using Puck.Maths;
using Puck.Physics;

namespace Puck.World.Server;

public sealed partial class WorldPopulation {
    private sealed class BodySpace(FixedSpatialShape[] interior, CompiledPlacementFrame frame) {
        public readonly FixedSpatialShape[] Interior = interior;
        public CompiledPlacementFrame Previous = frame;
        public CompiledPlacementFrame Current = frame;
    }
    private readonly Dictionary<string, BodySpace> m_bodySpaces = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<string, string>? m_spaceMembers;
    private IReadOnlyDictionary<string, CompiledPlacementFrame>? m_bodySpaceFrames;

    private void BindPlacementSpaces(WorldDefinition definition) {
        m_spaceMembers = WorldPlacementFrameCompilation.MovingSpaces(definition);
        m_bodySpaces.Clear();
        m_bodySpaceFrames = definition.PlacementFrames;
        foreach (var placement in definition.Placements) {
            if (m_spaceMembers.GetValueOrDefault(placement.Id) != placement.Id) { continue; }
            var identity = new CompiledPlacementFrame(FixedVector3.Zero, FixedQ4816.Zero, FixedQ4816.One);
            var interior = placement.Spatial?.Where(volume => volume.CarriesBodies).Select(volume => WorldSpatialQueryCompilation.CompileShape(volume.Shape, identity)).ToArray() ?? [];
            m_bodySpaces.Add(placement.Id, new BodySpace(interior, m_bodySpaceFrames[placement.Id]));
        }
    }

    private void MovePlacementSpaces(WorldDefinition definition) {
        if (m_bodySpaces.Count == 0) { return; }
        var frames = definition.PlacementFrames;
        if (ReferenceEquals(frames, m_bodySpaceFrames)) { return; }
        m_bodySpaceFrames = frames;
        var moved = false;
        foreach (var (root, space) in m_bodySpaces) {
            space.Previous = space.Current;
            space.Current = frames[root];
            moved |= space.Previous != space.Current;
        }
        if (!moved) { return; }
        var scaleSlot = WorldBodyStateReads.PlanFor(definition).Scale;
        for (var index = 0; index < m_entries.Length; index++) {
            var entry = m_entries[index];
            if (!entry.Active || entry.Body is not { } body) { continue; }
            if (entry.Admission.PlacementId is { } id && m_spaceMembers!.TryGetValue(id, out var root)) {
                var owner = m_bodySpaces[root];
                if (owner.Previous != owner.Current) {
                    body.TravelWithFrame(owner.Previous, owner.Current);
                    SyncBodyScaleAt(index, scaleSlot, holdGrowthByClearance: false);
                }
                continue;
            }
            foreach (var space in m_bodySpaces.Values) {
                if (space.Previous == space.Current || space.Interior.Length == 0) { continue; }
                var local = space.Previous.ToLocal(body.FixedPosition);
                if (!Array.Exists(space.Interior, shape => shape.Contains(local))) { continue; }
                body.TravelWithFrame(space.Previous, space.Current);
                break;
            }
        }
        if (!m_nets.Panels.IsEmpty) {
            BuildNets(definition);
            if (MovingSolids is { } solids) { solids.Nets = m_nets; }
        }
    }
}
