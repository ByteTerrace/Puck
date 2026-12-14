using Puck.Maths;
using Puck.Physics;
using Puck.SignedDistance;
using Puck.World.Authoring;

namespace Puck.World.Server;

public sealed partial class WorldColliderSet {
    // Carry the sampled pose and size when their source is unchanged, then rebuild the collider at that pose even
    // if the shown creation changed. A response swap can bound both door shapes without losing its carrier sample.
    internal void CarrySamplesFrom(WorldColliderSet? previous) {
        if ((previous is null) || ReferenceEquals(objA: previous, objB: this)) { return; }
        var rows = new WorldAttachedSolidCheckpoint[m_attachedRows.Count];
        var lookup = previous.m_attachedRows.Select(selector: (moving, row) => (moving, row))
            .GroupBy(keySelector: pair => SampleSource(moving: pair.moving)).ToDictionary(group => group.Key, group => group.First().row);

        for (var row = 0; (row < rows.Length); row++) {
            var moving = m_attachedRows[row];

            rows[row] = (!lookup.TryGetValue(key: SampleSource(moving: moving), value: out var old)
                ? new(false, default, FixedQuaternion.Identity, FixedQ4816.Zero) :
                new(previous.m_attachedResolved[old], previous.m_attachedOrigins[old], previous.m_attachedRotations[old], previous.m_attachedScales[old]));
        }
        RestoreAttached(rows: rows);
    }

    private static (string Id, FixedVector3 Origin, FixedQuaternion Rotation, FixedVector3? Reflection, WorldPlacementAttach? Attachment, StateBinding? Size)
        SampleSource(MovingSolidRow moving) => (moving.Placement.Id, moving.Origin, moving.Rotation, moving.ReflectionNormal, moving.Placement.Attach, moving.SizeBinding);

    /// <summary>Captures the sampled carrier transforms, which may precede their current post-rule poses.</summary>
    public WorldAttachedSolidCheckpoint[] CaptureAttached() => Enumerable.Range(0, m_attachedRows.Count)
        .Select(selector: row => new WorldAttachedSolidCheckpoint(m_attachedResolved[row], m_attachedOrigins[row], m_attachedRotations[row], m_attachedScales[row])).ToArray();
    /// <summary>Checks the sampled-solid inventory before population restoration changes any state.</summary>
    public void ValidateAttached(IReadOnlyList<WorldAttachedSolidCheckpoint> rows) {
        if (rows.Count != m_attachedRows.Count) { throw new InvalidOperationException(message: "Checkpoint attached-solid inventory differs from its document."); }
    }
    /// <summary>Reconstructs the last collision sample without consuming the next carrier displacement.</summary>
    public void RestoreAttached(IReadOnlyList<WorldAttachedSolidCheckpoint> rows) {
        ValidateAttached(rows: rows);
        ReposeAttached(rows);
    }

    private void ReposeAttached(IReadOnlyList<WorldAttachedSolidCheckpoint>? rows) {
        m_attachedColliders.Clear(); m_attachedColliderRows.Clear();
        m_movingHoldable.Clear(); m_movingHoldableRows.Clear(); m_movingGripOverrides.Clear();
        m_previousAttachedColliders.Clear(); m_previousAttachedColliderRows.Clear();
        m_previousAttachedSet.Refresh(colliders: []);
        m_previousAttachedSetHolds = 0UL;
        Array.Clear(array: m_previousAttachedResolved);
        Array.Clear(array: m_liveFields);
        m_refreshHash = ProbeHash.Create();
        m_reposed = false;

        // The restored sample is the published content when every row stands where the latest content posed it and no
        // row poses afresh (m_posedRows' invariant): a prediction restores the same sample tick after tick.
        var moved = false;

        for (var row = 0; row < m_attachedRows.Count; row++) {
            if (rows is null) {
                if (m_attachedResolved[row]) {
                    RestoreAttachedRow(row, m_attachedOrigins[row], m_attachedRotations[row], m_attachedScales[row]);
                    m_refreshHash.Add(value: m_attachedScales[row].Value);
                }
                continue;
            }
            var image = rows[row];

            moved |= ((image.Resolved != m_attachedResolved[row]) || (image.Resolved && ((image.Origin != m_attachedOrigins[row]) ||
                (image.Rotation != m_attachedRotations[row]) || (image.Scale != m_attachedScales[row]))));
            m_attachedResolved[row] = image.Resolved;
            m_attachedOrigins[row] = image.Origin;
            m_attachedRotations[row] = image.Rotation;
            m_attachedScales[row] = image.Scale;
            if (image.Resolved) { RestoreAttachedRow(row, image.Origin, image.Rotation, image.Scale); m_refreshHash.Add(value: image.Scale.Value); }
        }
        m_attachedHash = m_refreshHash.Value;
        m_contentRevision++;
        m_attachedMoves = default;
        if (moved || m_reposed || (m_attachedContent == 0UL)) { m_attachedContent = ++m_attachedContentCount; }
        PublishAttached();
        RefreshExcluded();
    }

    // Each attached row's colliders at its latest posing, each with whether bodies meet it and whether a hold takes it,
    // with what they were posed from, and their fold.
    private sealed class PosedRow {
        public readonly List<FixedStaticCollider> Colliders = [];
        public readonly List<byte> Kinds = [];
        public FixedVector3 Origin;
        public FixedQuaternion Rotation;
        public FixedQ4816 Scale;
        public WorldNets.Panel? Panel;
        public int NetRevision;
        public ulong Hash;
        public FixedStaticCollider? LiveField;
        public bool Posed;
        // For a row met from one side (WorldSolid.From): that direction in the world, the furthest its colliders reach
        // along it, and the box that holds them. An empty box for any other row.
        public FixedVector3 SideAxis;
        public FixedQ4816 SideTop;
        public FixedAabb SideBox = FixedAabb.Empty;

        public void EnsureCapacity(int count) {
            Colliders.EnsureCapacity(capacity: (Colliders.Count + count));
            Kinds.EnsureCapacity(capacity: (Kinds.Count + count));
        }

        public void Record(in FixedStaticCollider collider, bool contact, bool holdable) {
            Colliders.Add(item: collider);
            Kinds.Add(item: (byte)((contact ? ContactKind : 0) | (holdable ? HoldableKind : 0)));
        }
    }
    private const byte ContactKind = 1;
    private const byte HoldableKind = 2;
    // The posing being recorded, while RestoreAttachedRow poses a row afresh.
    private PosedRow? m_capturing;
    // Invariant: a row's colliders are a function of its placement and creation (fixed for this set), its origin,
    // rotation and size, and for a net row its net's panel and revision (WorldNets' invariant). PoseAttachedRow is the one
    // door that records a row's colliders, and it replays a row's last posing whenever all of those stand, so a row that
    // stood still since the last refresh costs a copy rather than another emission of its creation.
    private readonly PosedRow[] m_posedRows;

    private void RestoreAttachedRow(int row, FixedVector3 origin, FixedQuaternion rotation, FixedQ4816 scale) {
        m_attachedOrigins[row] = origin; m_attachedRotations[row] = rotation; m_attachedResolved[row] = true; m_attachedScales[row] = scale;
        if (scale <= FixedQ4816.Zero) { return; }
        m_refreshRow = row;

        var posed = m_posedRows[row];
        var panel = ((m_attachedRows[row].Placement.Net is not null) && Nets.TryPanel(id: m_attachedRows[row].Placement.Id, panel: out var found)) ? found : null;
        var revision = (panel?.Net.Revision ?? 0);

        if (posed.Posed && (posed.Origin == origin) && (posed.Rotation == rotation) && (posed.Scale == scale) &&
            ReferenceEquals(objA: posed.Panel, objB: panel) && (posed.NetRevision == revision)) {
            if (panel is not null) {
                var panelColliders = panel.Colliders();
                var panelHoldColliders = panel.HoldColliders();

                EnsureAttachedRoom(contactCount: (panelColliders.Length + posed.Colliders.Count), holdableCount: (panelHoldColliders.Length + posed.Colliders.Count), posedCount: 0);
                foreach (ref readonly var collider in panelColliders) { RecordAttachedCollider(attached: collider, holdable: false, capture: false); }
                foreach (ref readonly var collider in panelHoldColliders) { RecordAttachedCollider(attached: collider, contact: false, capture: false); }
            } else {
                EnsureAttachedRoom(contactCount: posed.Colliders.Count, holdableCount: posed.Colliders.Count, posedCount: 0);
            }
            for (var index = 0; (index < posed.Colliders.Count); index++) {
                var kind = posed.Kinds[index];

                RecordAttachedCollider(attached: posed.Colliders[index], contact: ((kind & ContactKind) != 0), holdable: ((kind & HoldableKind) != 0), capture: false);
            }
            m_liveFields[row] = posed.LiveField;
            m_attachedNetRevisions[row] = revision;
            m_refreshHash.Add(value: posed.Hash);
            return;
        }
        posed.Colliders.Clear();
        posed.Kinds.Clear();
        m_reposed = true;
        m_capturing = posed;
        try {
            PoseAttachedRow(origin: origin, rotation: rotation, row: row, scale: scale);
        } finally {
            m_capturing = null;
        }

        var hash = ProbeHash.Create();

        if (panel is not null) {
            foreach (ref readonly var collider in panel.Colliders()) {
                FoldCollider(collider: collider, hash: ref hash);
                hash.Add(value: ContactKind);
            }
            foreach (ref readonly var collider in panel.HoldColliders()) {
                FoldCollider(collider: collider, hash: ref hash);
                hash.Add(value: HoldableKind);
            }
        }
        for (var index = 0; (index < posed.Colliders.Count); index++) {
            FoldCollider(collider: posed.Colliders[index], hash: ref hash);
            hash.Add(value: posed.Kinds[index]);
        }
        (posed.Origin, posed.Rotation, posed.Scale, posed.Panel, posed.NetRevision) = (origin, rotation, scale, panel, revision);
        (posed.Hash, posed.LiveField, posed.Posed) = (hash.Value, m_liveFields[row], true);
        PoseSide(posed: posed, rotation: rotation, row: row);
        m_refreshHash.Add(value: posed.Hash);
    }
    // A sided row's direction in the world, how far its colliders reach along it and the box that holds them, as
    // PassedSides reads them. A convex collider reaches as far as its support point; a field collider or a half-space,
    // which has no support map, as far as its bounds, so a field met from one side is measured from its frame's box.
    private void PoseSide(int row, PosedRow posed, FixedQuaternion rotation) {
        var ordinal = m_rowSideOrdinals[row];

        if (ordinal < 0) { return; }

        var axis = rotation.Rotate(vector: m_sideDirections[ordinal]);
        var box = FixedAabb.Empty;
        var top = FixedQ4816.MinValue;

        void FoldSide(in FixedStaticCollider collider) {
            var bounds = collider.WorldBox();

            box = box.Enclose(other: in bounds);
            top = FixedQ4816.Max(x: top, y: ((collider.Kind is FixedStaticColliderKind.Field or FixedStaticColliderKind.HalfSpace)
                ? (FixedVector3.Dot(left: bounds.Center, right: axis) + FixedVector3.Dot(left: bounds.Extent, right: FixedVector3.Abs(value: axis)))
                : FixedVector3.Dot(left: collider.SupportPoint(direction: axis), right: axis)));
        }

        if (posed.Panel is { } panel) {
            foreach (ref readonly var collider in panel.Colliders()) { FoldSide(collider: in collider); }
            foreach (ref readonly var collider in panel.HoldColliders()) { FoldSide(collider: in collider); }
        }
        foreach (var collider in posed.Colliders) { FoldSide(collider: in collider); }
        (posed.SideAxis, posed.SideBox, posed.SideTop) = (axis, box, top);
    }
    private static int EstimateRepeatCopies(ShapeDomainOp.Repeat repeat) {
        if (repeat.IsUnbounded) { return 16; }

        var start = (repeat.Start?.Value ?? SdfRepeatRange.OpenStart);
        var stop = (repeat.Stop?.Value ?? SdfRepeatRange.OpenStop);
        var countX = AxisRepeatCount(start: start.X, stop: stop.X);
        var countY = AxisRepeatCount(start: start.Y, stop: stop.Y);
        var countZ = AxisRepeatCount(start: start.Z, stop: stop.Z);
        var product = ((countX * countY) * countZ);

        return (int)Math.Min(val1: SdfDomainExpansion.DefaultCopyBudget, val2: product);
    }

    private static long AxisRepeatCount(float start, float stop) =>
        (((start > -SdfRepeatRange.OpenEnd) && (stop < SdfRepeatRange.OpenEnd) && (stop >= start))
            ? Math.Min(val1: SdfDomainExpansion.DefaultCopyBudget, val2: Math.Max(val1: 1L, val2: (((long)Math.Floor(stop) - (long)Math.Ceiling(start)) + 1L)))
            : 16L);

    private static int EstimatePrimitiveCopies(CreationDocument document) {
        var shapes = document.Shapes;
        if ((shapes is null) || (shapes.Count == 0)) { return 0; }
        var total = 0;

        for (var i = 0; (i < shapes.Count); i++) {
            var shape = shapes[i];

            if (!CreationStampEmitter.EmitsContact(shape: shape)) { continue; }
            var copies = 1;

            if (shape.Domain is { Count: > 0 } ops) {
                for (var j = 0; (j < ops.Count); j++) {
                    copies = ops[j] switch {
                        ShapeDomainOp.Symmetry => Math.Min(val1: SdfDomainExpansion.DefaultCopyBudget, val2: (copies * 2)),
                        ShapeDomainOp.Polar polar => Math.Min(val1: SdfDomainExpansion.DefaultCopyBudget, val2: (copies * (Math.Max(val1: 1, val2: polar.Count) * ((polar.Mirror == true) ? 2 : 1)))),
                        ShapeDomainOp.Repeat repeat => Math.Min(val1: SdfDomainExpansion.DefaultCopyBudget, val2: (copies * EstimateRepeatCopies(repeat: repeat))),
                        _ => Math.Min(val1: SdfDomainExpansion.DefaultCopyBudget, val2: (copies * 4)),
                    };
                }
            }
            total += copies;
        }
        return total;
    }

    private void PoseAttachedRow(int row, FixedVector3 origin, FixedQuaternion rotation, FixedQ4816 scale) {
        var (placement, creation, _, _, reflection) = m_attachedRows[row];

        m_refreshMargin = (FixedQ4816.FromDouble(value: placement.Solid!.Margin) * scale);
        // Before the creation's own colliders, so a field row's early return below keeps them.
        if (placement.Net is { } net) { RecordNetColliders(facet: net, row: row, scale: scale); }
        m_liveFields[row] = PosedAttachedField(origin: origin, rotation: rotation, row: row, scale: scale);
        if (m_fieldContactRows[row]) {
            if (m_liveFields[row] is { } field) {
                EnsureAttachedRoom(contactCount: 1, holdableCount: 1, posedCount: 1);
                RecordAttachedCollider(attached: field);
            }
            return;
        }
        var estimate = EstimatePrimitiveCopies(document: creation.EngineDocument);

        if (estimate > 0) { EnsureAttachedRoom(contactCount: estimate, holdableCount: estimate, posedCount: estimate); }
        CreationStampEmitter.VisitFixedPrimitiveCopies(document: creation.EngineDocument,
            transform: new WorldPosedSolid(Creation: creation, Origin: origin, Placement: placement, Rotation: rotation, Scale: (m_attachedRows[row].FrameScale * scale), ReflectionNormal: reflection).Transform, visitor: m_attachedVisitor);
    }
    private FixedStaticCollider? PosedAttachedField(int row, FixedVector3 origin, FixedQuaternion rotation, FixedQ4816 scale) {
        if ((m_attachedFields[row] is not { } field) || (scale <= FixedQ4816.Zero)) { return null; }
        if (scale != FixedQ4816.One) {
            if (m_scaledAttachedSizes[row] != scale) {
                var scaled = new UniformScaledField(field.Field!.Field, field.Field.Bounds, scale);

                m_scaledAttachedFields[row] = field with {
                    Center = (field.Center * scale),
                    Extent = new FixedVector3(
                        X: ((FixedInterval.FromPoint(value: field.Extent.X) * FixedInterval.FromPoint(value: scale)).Upper + FixedQ4816.Epsilon),
                        Y: ((FixedInterval.FromPoint(value: field.Extent.Y) * FixedInterval.FromPoint(value: scale)).Upper + FixedQ4816.Epsilon),
                        Z: ((FixedInterval.FromPoint(value: field.Extent.Z) * FixedInterval.FromPoint(value: scale)).Upper + FixedQ4816.Epsilon)),
                    Field = new FixedColliderField(scaled, FixedQ4816.Max(x: FixedQ4816.FromRawBits(value: 1), y: (field.Field.GradientStep * scale)), field.Field.Bounded) { Bounds = scaled },
                };
                m_scaledAttachedSizes[row] = scale;
            }
            field = m_scaledAttachedFields[row]!.Value;
        }
        return field with { Center = (origin + rotation.Rotate(vector: field.Center)), Rotation = rotation };
    }
}
