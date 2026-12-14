using System.Numerics;
using Puck.Maths;
using Puck.Abstractions;

namespace Puck.World;

/// <summary>A placement's canonical world transform, retained in fixed point. Presentation reads the widening
/// getters; surface projection, parent composition and spatial queries retain the same exact fixed values.</summary>
/// <param name="FixedPosition">The world origin.</param>
/// <param name="FixedYawRadians">The world heading about +Y in radians: the whole rotation of a level frame.</param>
/// <param name="FixedScale">The world scale.</param>
/// <param name="FixedTilt">The rotation after the heading, so the frame turns by <c>Ry(heading)·tilt</c>
/// (<see cref="FixedRotation"/>), or <see langword="null"/> for a level frame. A row's own tilt is its
/// <c>Rx(pitch)·Rz(roll)</c>; a frame composed under a tilted parent holds whatever rotation its heading leaves.</param>
public readonly record struct CompiledPlacementFrame(FixedVector3 FixedPosition, FixedQ4816 FixedYawRadians, FixedQ4816 FixedScale, FixedQuaternion? FixedTilt = null) {
    /// <summary>Quantizes authored or presentation inputs once at the frame boundary.</summary>
    /// <param name="Position">The authored origin.</param><param name="YawDegrees">The authored yaw.</param>
    /// <param name="Scale">The authored scale.</param>
    public CompiledPlacementFrame(Vector3 Position, float YawDegrees, float Scale = 1f)
        : this(FixedVector3.FromVector3(value: Position), FixedQ4816.FromDegrees(degrees: (YawDegrees % 360f)), FixedQ4816.FromDouble(value: Scale)) { }

    /// <summary>Gets the presentation widening of the world origin.</summary>
    public Vector3 Position => FixedPosition.ToVector3();
    /// <summary>Gets the presentation heading in degrees.</summary>
    public float YawDegrees => ((float)double.RadiansToDegrees(radians: ((double)FixedYawRadians)));
    /// <summary>Gets the presentation widening of the world scale.</summary>
    public float Scale => ((float)((double)FixedScale));
    /// <summary>Gets whether the frame turns about +Y alone, so its heading is its whole rotation.</summary>
    public bool IsLevel => (FixedTilt is null);
    /// <summary>Gets the deterministic world rotation: the heading, then the tilt.</summary>
    public FixedQuaternion FixedRotation => ((FixedTilt is { } tilt)
        ? (FixedQuaternion.FromAxisAngle(FixedVector3.UnitY, FixedYawRadians) * tilt).Normalize()
        : FixedQuaternion.FromAxisAngle(FixedVector3.UnitY, FixedYawRadians));
    /// <summary>Returns the tilt of a row pitched by <paramref name="pitchDegrees"/> and rolled by
    /// <paramref name="rollDegrees"/> after its yaw, <c>Rx(pitch)·Rz(roll)</c>, or <see langword="null"/> for a level
    /// row.</summary>
    /// <param name="pitchDegrees">The pitch about the row's own +X, degrees.</param>
    /// <param name="rollDegrees">The roll about the row's own +Z, degrees.</param>
    /// <returns>The tilt, or <see langword="null"/> when both are zero.</returns>
    public static FixedQuaternion? TiltOf(float pitchDegrees, float rollDegrees) => (((pitchDegrees == 0f) && (rollDegrees == 0f))
        ? null
        : FixedQuaternion.FromYawPitchRoll(yaw: FixedQ4816.Zero, pitch: FixedQ4816.FromDegrees(degrees: (pitchDegrees % 360f)), roll: FixedQ4816.FromDegrees(degrees: (rollDegrees % 360f))));
    /// <summary>Returns the frame that turns by <paramref name="rotation"/> with heading <paramref name="heading"/>: its
    /// tilt is what the rotation leaves after that heading, and it is level when nothing is left.</summary>
    /// <param name="position">The world origin.</param>
    /// <param name="heading">The heading about +Y, in radians.</param>
    /// <param name="scale">The world scale.</param>
    /// <param name="rotation">The whole rotation.</param>
    /// <returns>The frame.</returns>
    public static CompiledPlacementFrame Turned(FixedVector3 position, FixedQ4816 heading, FixedQ4816 scale, FixedQuaternion rotation) {
        var tilt = (FixedQuaternion.FromAxisAngle(FixedVector3.UnitY, -heading) * rotation).Normalize();

        return new CompiledPlacementFrame(position, heading, scale, ((tilt == FixedQuaternion.Identity) ? null : tilt));
    }
    /// <summary>Returns this frame expressed in <paramref name="parent"/>'s coordinates: its origin, rotation and scale as
    /// a child of that frame would hold them.</summary>
    /// <param name="parent">The containing frame.</param>
    /// <returns>The relative frame.</returns>
    public CompiledPlacementFrame RelativeTo(CompiledPlacementFrame parent) {
        var heading = (FixedYawRadians - parent.FixedYawRadians);
        var position = parent.ToLocal(FixedPosition);
        var scale = (FixedScale / parent.FixedScale);

        return ((IsLevel && parent.IsLevel)
            ? new CompiledPlacementFrame(position, heading, scale)
            : Turned(position: position, heading: heading, scale: scale, rotation: (parent.FixedRotation.Conjugate() * FixedRotation)));
    }
    /// <summary>Returns the presentation yaw, pitch and roll, in degrees, that turn a row by this frame's rotation
    /// (<c>Ry(yaw)·Rx(pitch)·Rz(roll)</c>): the heading and zeros for a level frame.</summary>
    /// <returns>The three angles.</returns>
    public (float Yaw, float Pitch, float Roll) Angles() {
        if (IsLevel) { return (YawDegrees, 0f, 0f); }
        var q = FixedRotation.ToQuaternion();
        var pitch = MathF.Asin(x: Math.Clamp(value: (2f * ((q.W * q.X) - (q.Y * q.Z))), min: -1f, max: 1f));
        var yaw = MathF.Atan2(y: (2f * ((q.X * q.Z) + (q.W * q.Y))), x: (1f - (2f * ((q.X * q.X) + (q.Y * q.Y)))));
        var roll = MathF.Atan2(y: (2f * ((q.X * q.Y) + (q.W * q.Z))), x: (1f - (2f * ((q.X * q.X) + (q.Z * q.Z)))));

        return (float.RadiansToDegrees(radians: yaw), float.RadiansToDegrees(radians: pitch), float.RadiansToDegrees(radians: roll));
    }
    /// <summary>Gets the presentation widening of that same rotation.</summary>
    public Quaternion Rotation => FixedRotation.ToQuaternion();
    /// <summary>Replaces the world origin without narrowing through presentation.</summary>
    /// <param name="position">The new exact origin.</param><returns>The updated frame.</returns>
    public CompiledPlacementFrame WithFixedPosition(FixedVector3 position) => this with { FixedPosition = position };

    /// <summary>Expresses a world point in this placement's coordinates.</summary>
    public FixedVector3 ToLocal(FixedVector3 point) => FixedRotation.RotateInverse(point - FixedPosition) / FixedScale;

    /// <summary>Places a point authored in this frame into the world.</summary>
    public FixedVector3 ToWorld(FixedVector3 point) => FixedPosition + FixedRotation.Rotate(point * FixedScale);

    /// <summary>Places a box authored in this frame into the world.</summary>
    /// <param name="center">The box's centre in this frame.</param>
    /// <param name="rotation">The box's rotation in this frame.</param>
    /// <param name="halfExtents">The box's half-extents in this frame's units.</param>
    /// <returns>The box centred at <see cref="ToWorld"/> of its centre, scaled by the frame and turned by the frame's
    /// rotation after its own.</returns>
    public Puck.Physics.FixedOrientedBox ToWorldBox(FixedVector3 center, FixedQuaternion rotation, FixedVector3 halfExtents) =>
        Puck.Physics.FixedOrientedBox.FromRotation(center: ToWorld(point: center), halfExtents: (halfExtents * FixedScale), rotation: (FixedRotation * rotation));
}
/// <summary>Compiles placement parent chains through one deterministic transform composition: the frame table, the
/// spatial query index and the canonical surface frames all resolve a parent chain through <see cref="Compose"/>
/// and its <see cref="LocalFrame"/>, the one place a dealt child's slot offset meets its displacement.</summary>
public static class WorldPlacementFrameCompilation {
    private static readonly IReadOnlyDictionary<string, CompiledPlacementFrame> Empty = new Dictionary<string, CompiledPlacementFrame>(comparer: StringComparer.Ordinal);

    private sealed record FrameTable(ulong WorldSeed, IReadOnlyDictionary<string, CompiledPlacementFrame> Frames);

    private static readonly CodeDerivedTable<WorldPlacementsSection, FrameTable> Cache = new();

    private sealed record FrameInputs(WorldPlacement[] Live);

    private static readonly CodeDerivedTable<WorldPlacementsSection, FrameInputs> Inputs = new();

    // Reference spellings are immutable even when the values they read move. Share this derivation across every
    // section cache that otherwise retains a resolved frame, without walking all placements on every lookup.
    private static WorldPlacement[] LiveRows(WorldPlacementsSection section) => Inputs.GetValue(section, static rows =>
        new FrameInputs(Live: [.. (rows.Rows ?? []).Where(predicate: IsLive)])).Live;
    internal static bool HasLiveInputs(WorldPlacementsSection section) => (LiveRows(section: section).Length != 0);

    private static readonly CodeDerivedTable<WorldPlacementsSection, IReadOnlyDictionary<string, string>> MovingRoots = new();
    private static readonly Dictionary<string, string> EmptySpaces = new(StringComparer.Ordinal);

    /// <summary>Finds the nearest placement on each parent chain whose translation or uniform scale reads live state.
    /// The membership stands when the values move. Each owner's current transform is in the document's frame table.</summary>
    public static IReadOnlyDictionary<string, string> MovingSpaces(WorldDefinition definition) {
        var section = definition.PlacementRowsSection;
        return section is null ? EmptySpaces : MovingRoots.GetValue(section, static rows =>
            HasLiveInputs(rows) ? new SpaceMembership(rows.Rows ?? []) : EmptySpaces);
    }

    // A holding edit keeps every id and parent edge. Share the placement index and keep
    // only the owner's ordinal plus one per row. A zero marks a stationary chain.
    private sealed class SpaceMembership : IReadOnlyDictionary<string, string> {
        private readonly WorldRowIndex<WorldPlacement, string> m_index;
        private readonly IReadOnlyList<WorldPlacement> m_rows;
        private readonly int[] m_owners;

        public SpaceMembership(IReadOnlyList<WorldPlacement> rows) {
            m_rows = rows;
            m_index = WorldPlacementIndex.ById(placements: rows);
            m_owners = new int[rows.Count];
            for (var row = 0; (row < rows.Count); row++) {
                var owner = row;
                for (var depth = 0; (depth <= m_index.Count); depth++) {
                    var node = rows[owner];
                    if ((node.Position.Reference is not null) || (node.Scale.Reference is not null)) {
                        var slot = row;
                        if ((m_index.Count != rows.Count) && !m_index.TryGetPosition(key: rows[row].Id, position: out slot)) { break; }
                        if (m_owners[slot] == 0) { Count++; }
                        m_owners[slot] = (owner + 1);
                        break;
                    }
                    if ((node.Parent is not { } parent) || !m_index.TryGetPosition(key: parent, position: out owner)) { break; }
                }
            }
        }

        public int Count { get; }
        public IEnumerable<string> Keys => this.Select(static pair => pair.Key);
        public IEnumerable<string> Values => this.Select(static pair => pair.Value);
        public string this[string key] => TryGetValue(key, out var value) ? value : throw new KeyNotFoundException(key);
        public bool ContainsKey(string key) => TryGetValue(key, out _);

        public bool TryGetValue(string key, out string value) {
            if (m_index.TryGetPosition(key, out var slot) && (m_owners[slot] != 0)) {
                value = m_rows[m_owners[slot] - 1].Id;
                return true;
            }
            value = null!;
            return false;
        }

        public IEnumerator<KeyValuePair<string, string>> GetEnumerator() {
            for (var row = 0; (row < m_owners.Length); row++) {
                if (m_owners[row] != 0) {
                    yield return new(m_rows[row].Id, m_rows[m_owners[row] - 1].Id);
                }
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>What one live row's bindings read: its translation, scale and lattice steps.</summary>
    internal readonly record struct LiveReading(FixedVector3 Position, float Scale, bool Finite, Vector3 StepA, Vector3 StepB);

    // Reads the bound values a section's live rows hold now, as LocalFrame and the lattice read them, into held; returns
    // whether held already held them. A frame of the section is a function of these readings and the literal rows.
    internal static bool ReadLive(WorldPlacementsSection section, ref LiveReading[]? held) {
        var live = LiveRows(section: section);
        var standing = ((held is { } known) && (known.Length == live.Length));

        if (!standing) { held = new LiveReading[live.Length]; }
        for (var index = 0; (index < live.Length); index++) {
            var row = live[index];
            var finite = row.Position.IsFinite;
            var lattice = (row.Distribution?.Region as WorldDistributionRegion.Lattice);
            var reading = new LiveReading(Scale: row.Scale.Value, Position: (finite ? row.Position.FixedValue : default), Finite: finite,
                StepA: (lattice?.StepA.Value ?? default), StepB: (lattice?.StepB.Value ?? default));

            if (!held![index].Equals(other: reading)) { held[index] = reading; standing = false; }
        }
        return standing;
    }

    // Whether a row's frame, or a dealt child's slot offset over it, reads a bound value that moves without the row.
    private static bool IsLive(WorldPlacement row) => ((row.Position.Reference is not null) || (row.Scale.Reference is not null) ||
        ((row.Distribution?.Region is WorldDistributionRegion.Lattice lattice) &&
        ((lattice.StepA.Reference is not null) || (lattice.StepB.Reference is not null))));

    /// <summary>Returns a row's local frame in its parent's frame and whether its offset takes the parent's scale. A
    /// dealt child (<see cref="WorldPlacementDeal.IsChild"/>) stands at its slot's fixed-point offset
    /// (<see cref="WorldPlacementDeal.SlotOffset"/>) plus its <see cref="WorldPlacement.Position"/>, which is its
    /// displacement from that slot; it carries its template's scale already and its offsets are metres in the template's
    /// frame, so it inherits no scale. Every other row's local frame is its authored transform, scaled by its parent.
    /// The slot offset never passes through a float, so a child moved to another slot (a recipient's re-deal) stands at
    /// that slot's exact offset plus the same displacement.</summary>
    /// <param name="parent">The row's resolved parent row, or <see langword="null"/> for a root.</param>
    /// <param name="row">The row.</param>
    /// <param name="worldSeed">The world's reroll seed (<c>generation.worldSeed</c>), which a noise region's
    /// offsets read.</param>
    /// <param name="inheritScale">Whether the parent's scale multiplies the local offset and scale.</param>
    /// <returns>The local frame.</returns>
    public static CompiledPlacementFrame LocalFrame(WorldPlacement? parent, WorldPlacement row, ulong worldSeed, out bool inheritScale) {
        ArgumentNullException.ThrowIfNull(argument: row);

        var local = new CompiledPlacementFrame(row.Position.FixedValue,
            FixedQ4816.FromDegrees(degrees: (row.YawDegrees % 360f)), FixedQ4816.FromDouble(value: row.Scale),
            CompiledPlacementFrame.TiltOf(pitchDegrees: row.PitchDegrees, rollDegrees: row.RollDegrees));

        inheritScale = !WorldPlacementDeal.IsChild(parent: parent, placement: row);
        return (inheritScale ? local : local.WithFixedPosition(position: checked((WorldPlacementDeal.SlotOffset(template: parent!, slot: row.DealSlot, worldSeed: worldSeed) + local.FixedPosition))));
    }
    /// <summary>Returns the value a row's <see cref="WorldPlacement.Position"/> holds for it to stand at
    /// <paramref name="localPosition"/> in its parent's frame: the inverse of <see cref="LocalFrame"/>'s position, so a
    /// dealt child's is its displacement from its slot's offset, taken in fixed point.</summary>
    /// <param name="parent">The row's parent row, or <see langword="null"/> for a root.</param>
    /// <param name="row">The row.</param>
    /// <param name="localPosition">The position in the parent's frame, before the parent's scale.</param>
    /// <param name="worldSeed">The world's reroll seed (<c>generation.worldSeed</c>).</param>
    /// <returns>The stored position, in fixed point.</returns>
    public static FixedVector3 StoredPosition(WorldPlacement? parent, WorldPlacement row, FixedVector3 localPosition, ulong worldSeed) {
        ArgumentNullException.ThrowIfNull(argument: row);

        return (WorldPlacementDeal.IsChild(parent: parent, placement: row)
            ? checked((localPosition - WorldPlacementDeal.SlotOffset(template: parent!, slot: row.DealSlot, worldSeed: worldSeed)))
            : localPosition);
    }
    /// <summary>Writes a world-space edit back into the row's exact stored translation, undoing its parent frame
    /// and its dealt slot through <see cref="StoredPosition"/>. Quantizes finite authoring intent once; a non-finite
    /// intent remains invalid for the shared placement validator rather than being clamped into an admissible value.</summary>
    public static WorldPlacement WithWorldPosition(WorldDefinition definition, WorldPlacement row, Vector3 position) {
        if (!VectorFunctions.IsFinite(vector: position)) { return row with { Position = position }; }
        var fixedPosition = FixedVector3.FromVector3(value: position);
        var parent = ((row.Parent is { } id) ? WorldDefinitionRows.FindPlacement(definition.Placements, id) : null);

        if (parent is not null) {
            var frame = WorldDefinitionRows.ResolvedFrame(definition: definition, placement: parent);

            fixedPosition = frame.FixedRotation.RotateInverse(vector: checked((fixedPosition - frame.FixedPosition)));
            fixedPosition /= InheritedScale(frame, parent, !WorldPlacementDeal.IsChild(parent: parent, placement: row));
        }
        return row with { Position = StoredPosition(parent, row, fixedPosition, (definition.Generation?.WorldSeed ?? 0UL)) };
    }
    /// <summary>Composes a child's local transform (<see cref="LocalFrame"/>) over its parent's canonical fixed frame.</summary>
    /// <param name="parentFrame">The already resolved parent frame.</param>
    /// <param name="parent">The parent row.</param>
    /// <param name="child">The child row.</param>
    /// <param name="worldSeed">The world's reroll seed (<c>generation.worldSeed</c>).</param>
    /// <returns>The exact world frame.</returns>
    /// <exception cref="OverflowException">The composition exceeds the fixed-point range.</exception>
    public static CompiledPlacementFrame Compose(CompiledPlacementFrame parentFrame, WorldPlacement parent, WorldPlacement child, ulong worldSeed) =>
        ComposeCore(parentFrame, LocalFrame(parent: parent, row: child, worldSeed: worldSeed, inheritScale: out var inherit), InheritedScale(parentFrame, parent, inherit), null);

    // Dealt children include the template scale in their own row. Their offsets and sizes still follow the outer frame.
    private static FixedQ4816 InheritedScale(CompiledPlacementFrame frame, WorldPlacement parent, bool inherit) =>
        inherit ? frame.FixedScale : WorldPlacementRegion.GroupScale(frame, parent);

    private static CompiledPlacementFrame ComposeCore(CompiledPlacementFrame parent, CompiledPlacementFrame local,
        FixedQ4816 inherited, Func<FixedQ4816, bool>? within) {
        var offset = checked(local.FixedPosition * inherited);
        if (within is not null && !Within(within, offset)) { throw new OverflowException("Placement rotation input exceeds the query range."); }
        var position = checked(parent.FixedPosition + parent.FixedRotation.Rotate(offset));
        var heading = checked(parent.FixedYawRadians + local.FixedYawRadians);
        var scale = checked(local.FixedScale * inherited);

        // Under a level parent the headings add and the child keeps its own tilt; under a tilted one the rotations
        // compose whole and the heading's remainder is the tilt.
        return (parent.IsLevel
            ? new CompiledPlacementFrame(position, heading, scale, local.FixedTilt)
            : CompiledPlacementFrame.Turned(position: position, heading: heading, scale: scale, rotation: (parent.FixedRotation * local.FixedRotation)));
    }
    private static bool Within(Func<FixedQ4816, bool> within, FixedVector3 value) => within(value.X) && within(value.Y) && within(value.Z);

    // A row's resolved frame, held against the row instance with the inputs it was composed from: the seed, the parent
    // row instance and that parent's frame. A row is immutable, so a frame table compiled for another section that
    // holds the same row under the same parent and parent frame carries the frame instead of composing it again (a
    // replica document recomposed after one row moved compiles only the rows whose chain moved). A row or parent with
    // live inputs (IsLive) is neither carried nor held: its frame moves without its instance.
    private sealed record CarriedFrame(ulong WorldSeed, WorldPlacement? Parent, CompiledPlacementFrame ParentFrame, CompiledPlacementFrame Frame);

    private static readonly CodeDerivedTable<WorldPlacement, CarriedFrame> Carried = new();

    private static bool Carries(WorldPlacement row, WorldPlacement? parent) => !IsLive(row: row) && ((parent is null) || !IsLive(row: parent));
    private static bool TryCarried(WorldPlacement row, WorldPlacement? parent, CompiledPlacementFrame parentFrame, ulong worldSeed, out CompiledPlacementFrame frame) {
        if (Carries(row: row, parent: parent) && Carried.TryGetValue(key: row, value: out var held) && (held.WorldSeed == worldSeed) && ReferenceEquals(objA: held.Parent, objB: parent) && (held.ParentFrame == parentFrame)) {
            WorldBootWork.Count(kind: WorldBootWork.PlacementFramesCarried);
            frame = held.Frame;
            return true;
        }
        frame = default;
        return false;
    }
    private static void Carry(WorldPlacement row, WorldPlacement? parent, CompiledPlacementFrame parentFrame, ulong worldSeed, CompiledPlacementFrame frame) {
        WorldBootWork.Count(kind: WorldBootWork.PlacementFramesComposed);
        if (Carries(row: row, parent: parent)) { Carried.AddOrUpdate(key: row, value: new CarriedFrame(WorldSeed: worldSeed, Parent: parent, ParentFrame: parentFrame, Frame: frame)); }
    }

    // The one parent-chain resolver. A caller with a representability envelope (spatial compilation) passes it as
    // within, which every rotation input, resolved position and scale on the chain must satisfy; the general document
    // read keeps best-effort authored roots for malformed chains until validation reports their named error.
    internal static bool TryResolveFrame(WorldPlacement placement, IReadOnlyDictionary<string, WorldPlacement> byId,
        Dictionary<string, CompiledPlacementFrame> frames, HashSet<string> visiting, ulong worldSeed,
        out CompiledPlacementFrame frame, out string reason, Func<FixedQ4816, bool>? within = null) {
        if (frames.TryGetValue(key: placement.Id, value: out frame)) { reason = string.Empty; return true; }
        if (!visiting.Add(item: placement.Id)) { frame = default; reason = $"placement '{placement.Id}' participates in a parent cycle"; return false; }
        try {
            if (placement.Parent is { Length: > 0 } parentId) {
                if (!byId.TryGetValue(key: parentId, value: out var parent) || !parent.HasStaticFrame) {
                    frame = default; reason = $"placement '{placement.Id}' requires a declared static single parent frame '{parentId}'"; return false;
                }
                if (!TryResolveFrame(byId: byId, frame: out var parentFrame, frames: frames, placement: parent, reason: out reason, visiting: visiting, within: within, worldSeed: worldSeed)) {
                    frame = default; return false;
                }
                if ((within is not null) || !TryCarried(frame: out frame, parent: parent, parentFrame: parentFrame, row: placement, worldSeed: worldSeed)) {
                    var local = LocalFrame(inheritScale: out var inherit, parent: parent, row: placement, worldSeed: worldSeed);

                    frame = ComposeCore(inherited: InheritedScale(parentFrame, parent, inherit), local: local, parent: parentFrame, within: within);
                    if (within is null) { Carry(frame: frame, parent: parent, parentFrame: parentFrame, row: placement, worldSeed: worldSeed); }
                }
            } else if ((within is not null) || !TryCarried(frame: out frame, parent: null, parentFrame: default, row: placement, worldSeed: worldSeed)) {
                frame = LocalFrame(inheritScale: out _, parent: null, row: placement, worldSeed: worldSeed);
                if (within is null) { Carry(frame: frame, parent: null, parentFrame: default, row: placement, worldSeed: worldSeed); }
            }
            if ((within is not null) && (!Within(within, frame.FixedPosition) || !within(frame.FixedScale))) {
                frame = default; reason = $"placement '{placement.Id}' transform exceeds the fixed-point query range"; return false;
            }
            frames[placement.Id] = frame;
            reason = string.Empty;
            return true;
        } catch (OverflowException) {
            frame = default; reason = $"placement '{placement.Id}' transform exceeds fixed-point range"; return false;
        } finally { visiting.Remove(item: placement.Id); }
    }

    /// <summary>Compiles rows without retaining a section cache. Invalid parent chains keep their own authored root;
    /// <see cref="TryValidate"/> remains the named refusal door.</summary>
    /// <param name="placements">The authored rows.</param>
    /// <param name="worldSeed">The world's reroll seed (<c>generation.worldSeed</c>), which a dealt child's slot offset
    /// reads under a noise region.</param>
    /// <returns>The world frames.</returns>
    public static IReadOnlyDictionary<string, CompiledPlacementFrame> Compile(IReadOnlyList<WorldPlacement>? placements, ulong worldSeed) {
        if (placements is not { Count: > 0 }) { return Empty; }
        var byId = WorldPlacementIndex.ById(placements: placements);
        var frames = new Dictionary<string, CompiledPlacementFrame>(capacity: placements.Count, comparer: StringComparer.Ordinal);
        var visiting = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var row in placements) {
            if (!TryResolveFrame(row, byId, frames, visiting, worldSeed, out _, out _)) { frames[row.Id] = LocalFrame(inheritScale: out _, parent: null, row: row, worldSeed: worldSeed); }
        }
        return frames;
    }
    /// <summary>Gets a code-aware parent-frame derivation for one immutable placement section under one seed.</summary>
    /// <param name="section">The section, or null.</param>
    /// <param name="worldSeed">The world's reroll seed (<c>generation.worldSeed</c>).</param>
    /// <returns>The shared frame table.</returns>
    public static IReadOnlyDictionary<string, CompiledPlacementFrame> Resolve(WorldPlacementsSection? section, ulong worldSeed) {
        if (section is null) { return Empty; }
        // A bound translation or lattice step changes without replacing its section. Such frames are live views,
        // never immutable-section cache entries.
        if (HasLiveInputs(section: section)) { return Compile(placements: section.Rows, worldSeed: worldSeed); }
        return Cache.GetValue(
            derive: static (held, seed) => new FrameTable(seed, Compile(placements: held.Rows, worldSeed: seed)),
            holds: static (table, _, seed) => (table.WorldSeed == seed),
            key: section,
            state: worldSeed
        ).Frames;
    }
    // A holding-only replacement has the same authored transforms.
    internal static void CarryAcrossHolding(WorldPlacementsSection source, WorldPlacementsSection target) {
        if (Cache.TryGetValue(source, out var table)) { Cache.AddOrUpdate(target, table); }
        if (MovingRoots.TryGetValue(source, out var roots)) { MovingRoots.AddOrUpdate(target, roots); }
        if (Inputs.TryGetValue(source, out var inputs)) { Inputs.AddOrUpdate(target, inputs); }
    }
    /// <summary>Rotates an authored vector through the same fixed rotation used by parent composition.</summary>
    /// <param name="vector">The local vector.</param><param name="degrees">The yaw in degrees.</param>
    /// <returns>The widened fixed result.</returns>
    public static Vector3 RotateY(Vector3 vector, float degrees) => new CompiledPlacementFrame(Vector3.Zero, degrees)
        .FixedRotation.Rotate(FixedVector3.FromVector3(vector)).ToVector3();
    /// <summary>Validates every placement's <see cref="WorldPlacement.Parent"/> chain, refusing BY NAME the first bad
    /// edge found in authored order: an unknown parent, a self-parent, a parent cycle, a distributed/mirrored parent
    /// (an expanded row has no single frame), or a parent that turns or shifts. A parent's scale composes into its
    /// children's offsets and sizes (<see cref="LocalFrame"/>), as an SVG group's does, but a deal template's, which each
    /// of its dealt children carries already.</summary>
    public static bool TryValidate(IReadOnlyList<WorldPlacement>? placements, out string reason) {
        reason = string.Empty;

        if (placements is not { Count: > 0 }) {
            return true;
        }

        var byId = WorldPlacementIndex.ById(placements: placements);

        foreach (var placement in placements) {
            if (placement.Parent is not { Length: > 0 } parentId) {
                continue;
            }

            if (string.Equals(
                a: parentId,
                b: placement.Id,
                comparisonType: StringComparison.Ordinal
            )) {
                reason = $"placement '{placement.Id}' names itself as its own parent.";

                return false;
            }

            if (!byId.TryGetValue(
                key: parentId,
                value: out var parent
            )) {
                reason = $"placement '{placement.Id}' names parent '{parentId}', which is not a declared placement.";

                return false;
            }

            // A dealt template's distribution is the layout its children are dealt over, never an expansion of the
            // template itself, so it stays a single frame to compose against.
            if (
                ((parent.Distribution is not null) && (parent.Deal is null)) ||
                (parent.Mirror is not null)
            ) {
                reason = $"placement '{placement.Id}' names parent '{parentId}', which is distributed/mirrored — a child of an expanded row has no single frame.";

                return false;
            }
            if ((parent.Turn is not null) || (parent.Shift is not null)) {
                reason = $"placement '{placement.Id}' names parent '{parentId}', which turns or shifts — its frame moves with state, and a child composes over a static one.";

                return false;
            }

            var chain = new HashSet<string>(comparer: StringComparer.Ordinal) { placement.Id, parent.Id };
            var current = parent;

            while (current.Parent is { Length: > 0 } nextParentId) {
                if (!byId.TryGetValue(
                    key: nextParentId,
                    value: out var next
                )) {
                    // A dangling further ancestor is reported when THAT row is visited directly by the outer loop.
                    break;
                }

                if (!chain.Add(item: next.Id)) {
                    reason = $"placement '{placement.Id}' participates in a parent cycle through '{next.Id}'.";

                    return false;
                }

                current = next;
            }
        }

        return true;
    }
}
