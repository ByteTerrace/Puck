using System.Numerics;
using Puck.Commands;
using Puck.Maths;
using Puck.World.Client;
using Puck.World.Server;

namespace Puck.World;

/// <summary>Answers where a seat aims, for the editor: the ray through the seat's pointer when it is over the seat's view,
/// otherwise through the middle of the view, cast through the camera the view last presented
/// (<see cref="WorldSeatViewports"/>, <see cref="SourceRay.Through"/>); and the surface a ray meets in the world the seat
/// is presented in: the scene of the world it crossed into (<see cref="WorldFramePresenter.TrySeatScene"/>,
/// <see cref="WorldRoutedScene.TrySurface(int, SourceRay, out FixedVector3, out Vector3)"/>), else the client's static
/// field (<see cref="WorldClient.StaticField"/>) out to the world's far distance. The aim and the surface the placement
/// verbs read are in the frame of the world the seat edits: a seat presented across an adjacency is carried through the
/// adjacency's isometry (<see cref="WorldAdjacencyPath"/>), the one its crossing and its rendering use, and a seat whose
/// view nothing relates to the world it edits aims at nothing. A host with no pointer (offscreen) aims every seat through
/// the middle of its view. Presentation only.</summary>
/// <param name="viewports">The per-seat views the presentation publishes.</param>
/// <param name="client">The client whose static field the ray marches for a seat presented here.</param>
/// <param name="pointer">The pointer store, or <see langword="null"/> for a host without one.</param>
/// <param name="presenter">Resolves the presenter whose routed scenes answer for a seat presented elsewhere, or
/// <see langword="null"/> for a host that presents every seat here. Resolved when a query runs, since the presenter holds
/// the editor seats this pointer answers for.</param>
/// <param name="continuum">Relates the frame each seat is presented in to the world it edits, or
/// <see langword="null"/> for a host whose seats are always presented in the world they edit.</param>
public sealed class WorldEditorPointer(WorldSeatViewports viewports, WorldClient client, WorldPointer? pointer = null, Func<WorldFramePresenter>? presenter = null, WorldContinuum? continuum = null) {
    private static readonly Vector2 Middle = new(value: 0.5f);

    // How many of a seat's latest casts are remembered: an aim's landing takes two a frame (its aim and the drop beneath
    // its column, WorldAimEvaluation.Solve) and a wall's clearance one more.
    private const int RememberedCasts = 4;

    // Each seat's latest casts through a static field and what they met. A published field never changes
    // (WorldClient.PublishStaticField replaces it), so the same ray through the same field meets the same surface: a
    // seat that holds its view still marches no ray, and its preview costs the frame nothing.
    private readonly (WorldQueryField? Field, Vector3 Origin, Vector3 Direction, float MaxDistance, WorldEditorPointerHit? Hit)[] m_casts =
        new (WorldQueryField?, Vector3, Vector3, float, WorldEditorPointerHit?)[PlayerRoster.MaxSlots * RememberedCasts];
    private readonly int[] m_castNext = new int[PlayerRoster.MaxSlots];

    // A ray's hit in a field, from the seat's remembered casts or marched and remembered. Guarded: the presentation
    // and a placement verb's admission both ask.
    private WorldEditorPointerHit? Remembered(int slot, WorldQueryField field, WorldEditorRay ray, float maxDistance) {
        if ((uint)slot >= (uint)m_castNext.Length) {
            return Cast(direction: ray.Direction, field: field, maxDistance: maxDistance, origin: ray.Origin);
        }

        var first = (slot * RememberedCasts);

        lock (m_casts) {
            for (var index = first; (index < (first + RememberedCasts)); index++) {
                ref readonly var cast = ref m_casts[index];

                if (ReferenceEquals(objA: cast.Field, objB: field) && (cast.Origin == ray.Origin) && (cast.Direction == ray.Direction) && (cast.MaxDistance == maxDistance)) {
                    return cast.Hit;
                }
            }
        }

        var hit = Cast(direction: ray.Direction, field: field, maxDistance: maxDistance, origin: ray.Origin);

        lock (m_casts) {
            m_casts[first + m_castNext[slot]] = (field, ray.Origin, ray.Direction, maxDistance, hit);
            m_castNext[slot] = ((m_castNext[slot] + 1) % RememberedCasts);
        }

        return hit;
    }

    private WorldEditorRay? Through(int slot, bool pointerOnly) {
        var view = viewports.Seat(slot: slot);

        if (!view.Present) {
            return null;
        }

        var image = Middle;
        var overView = (
            (pointer is { } store) &&
            store.HasPosition(slot: slot) &&
            (viewports.Locate(
                framePosition: out _,
                local: out image,
                position: store.Position(slot: slot),
                view: in view
            ) == WorldSeatPointerPlace.Inside)
        );

        if (!overView) {
            if (pointerOnly) {
                return null;
            }

            image = Middle;
        }

        var ray = SourceRay.Through(
            camera: view.Camera,
            image: FixedVector2.FromVector2(value: image)
        );

        return new WorldEditorRay(
            Direction: Vector3.Normalize(value: ray.Direction.ToVector3()),
            Origin: ray.Origin.ToVector3()
        );
    }
    // The surface a ray in the frame the seat is presented in meets there: the scene of the world the seat crossed into,
    // else the client's static field, which carries every adjacency the boot frame draws; nothing for a seat whose frame
    // nothing relates to the world it is routed to.
    private WorldEditorPointerHit? PresentedSurface(int slot, WorldEditorRay ray, float maxDistance) {
        if ((presenter?.Invoke() is { } frames) && frames.TrySeatScene(index: out var view, scene: out var scene, slot: slot)) {
            if (!scene.TrySurface(
                normal: out var normal,
                point: out var point,
                ray: new SourceRay(
                    Direction: FixedVector3.FromVector3(value: ray.Direction),
                    Origin: FixedVector3.FromVector3(value: ray.Origin)
                ),
                view: view
            )) { return null; }
            using var sceneRead = scene.QueryField();
            return new WorldEditorPointerHit(
                Normal: normal,
                Placement: sceneRead.Field is { } routed ? OwnerOf(direction: ray.Direction, field: routed, normal: normal, point: point.ToVector3()) : null,
                Point: point.ToVector3());
        }

        if ((continuum is { } frameOf) && !frameOf.TryEditingPath(path: out _, slot: slot)) {
            return null;
        }

        using var fieldRead = client.StaticField;
        return ((fieldRead.Field is { } field)
            ? Remembered(
                field: field,
                maxDistance: maxDistance,
                ray: ray,
                slot: slot
            )
            : null);
    }
    // The adjacency path from the frame a seat is presented in to the world it edits, or null when they are one frame;
    // false when nothing relates them.
    private bool TryEditingPath(int slot, out IReadOnlyList<WorldAdjacencyFramePair>? path) {
        path = null;

        return ((continuum is not { } frameOf) || frameOf.TryEditingPath(path: out path, slot: slot));
    }

    /// <summary>Returns the ray a seat aims along, in the frame of the world it edits: through its pointer when the
    /// pointer is over its view, otherwise through the middle of its view, carried across the adjacency the seat is
    /// presented through, if any (<see cref="WorldContinuum.TryEditingPath"/>).</summary>
    /// <param name="slot">The seat, zero-based.</param>
    /// <returns>The ray, or <see langword="null"/> when the seat presents no view, or nothing relates its view to the
    /// world it edits.</returns>
    public WorldEditorRay? Aim(int slot) => IntoEditingFrame(
        ray: Through(pointerOnly: false, slot: slot),
        slot: slot
    );

    // A ray through the seat's view carried into the frame of the world it edits, or null when there is none or nothing
    // relates the two frames.
    private WorldEditorRay? IntoEditingFrame(int slot, WorldEditorRay? ray) {
        if (
            (ray is not { } presented) ||
            !TryEditingPath(path: out var path, slot: slot)
        ) {
            return null;
        }

        return ((path is null)
            ? presented
            : new WorldEditorRay(
                Direction: Vector3.Normalize(value: WorldAdjacencyPath.MapVectorIntoNeighbour(path: path, value: FixedVector3.FromVector3(value: presented.Direction)).ToVector3()),
                Origin: WorldAdjacencyPath.MapPointIntoNeighbour(path: path, value: FixedVector3.FromVector3(value: presented.Origin)).ToVector3()
            ));
    }

    /// <summary>Gives a set of editor seats this host's aim and pointer probes.</summary>
    /// <param name="seats">The editor seats.</param>
    /// <returns>The same editor seats.</returns>
    public WorldEditorSeats Attach(WorldEditorSeats seats) {
        ArgumentNullException.ThrowIfNull(argument: seats);

        seats.AimProbe = Aim;
        seats.SurfaceProbe = Surface;

        return seats;
    }
    /// <summary>Returns the surface under a seat's pointer in the frame of the world it edits, where its grid's plane and
    /// lattice are composed, or <see langword="null"/> for none.</summary>
    /// <param name="slot">The seat, zero-based.</param>
    /// <returns>The hit, its normal the field's gradient there, or zero where the field gives none.</returns>
    public WorldEditorPointerHit? Probe(int slot) => ((IntoEditingFrame(ray: Through(pointerOnly: true, slot: slot), slot: slot) is { } ray)
        ? Surface(
            maxDistance: WorldRenderFarDistance.Resolve(defaults: client.Definition.Render),
            ray: ray,
            slot: slot
        )
        : null);
    /// <summary>Returns where a ray in the frame of the world a seat edits first meets that world's solid surfaces, in
    /// that frame, or <see langword="null"/> when it meets nothing within the distance, that world has no queryable
    /// field here, or nothing relates the seat's view to it. A seat presented across an adjacency casts through the boot
    /// frame that draws the destination and carries the hit back through the same isometry.</summary>
    /// <param name="slot">The seat, zero-based.</param>
    /// <param name="ray">The ray, in the edited world's coordinates.</param>
    /// <param name="maxDistance">The farthest the ray reaches, in world units, for a seat presented in the boot frame; a
    /// crossed seat's scene bounds the ray by its own frame's far distance.</param>
    /// <returns>The hit, its normal the field's gradient there, or zero where the field gives none.</returns>
    public WorldEditorPointerHit? Surface(int slot, WorldEditorRay ray, float maxDistance) {
        if (!TryEditingPath(path: out var path, slot: slot)) {
            return null;
        }

        if (path is null) {
            return PresentedSurface(
                maxDistance: maxDistance,
                ray: ray,
                slot: slot
            );
        }

        var presented = PresentedSurface(
            maxDistance: maxDistance,
            ray: new WorldEditorRay(
                Direction: WorldAdjacencyPath.MapVectorIntoSource(path: path, value: FixedVector3.FromVector3(value: ray.Direction)).ToVector3(),
                Origin: WorldAdjacencyPath.MapPointIntoSource(path: path, value: FixedVector3.FromVector3(value: ray.Origin)).ToVector3()
            ),
            slot: slot
        );

        // A hit across an adjacency names no placement: the field that answered presents the frame the seat is drawn in,
        // whose placements are not the edited world's.
        return ((presented is { } hit)
            ? new WorldEditorPointerHit(
                Normal: WorldAdjacencyPath.MapVectorIntoNeighbour(path: path, value: FixedVector3.FromVector3(value: hit.Normal)).ToVector3(),
                Point: WorldAdjacencyPath.MapPointIntoNeighbour(path: path, value: FixedVector3.FromVector3(value: hit.Point)).ToVector3()
            )
            : null);
    }
    /// <summary>Returns where a ray meets a static field, or <see langword="null"/> when it meets nothing within the
    /// distance.</summary>
    /// <param name="field">The field.</param>
    /// <param name="origin">The ray's origin, in world space.</param>
    /// <param name="direction">The ray's direction.</param>
    /// <param name="maxDistance">The farthest the ray reaches, in world units.</param>
    /// <returns>The hit, its normal the field's gradient there, or zero where the field gives none.</returns>
    public static WorldEditorPointerHit? Cast(WorldQueryField field, Vector3 origin, Vector3 direction, float maxDistance) {
        ArgumentNullException.ThrowIfNull(argument: field);

        if (!field.Raycast(
            dir: FixedVector3.FromVector3(value: direction),
            hit: out var hit,
            maxDist: FixedQ4816.FromDouble(value: maxDistance),
            origin: FixedPosition.FromLocal(local: FixedVector3.FromVector3(value: origin))
        )) {
            return null;
        }

        var normal = WorldFieldSurface.NormalAt(field: field, point: hit.Point);
        var point = hit.Point.ToRenderRelative(origin: FixedPosition.Zero);

        return new WorldEditorPointerHit(Normal: normal, Placement: OwnerOf(direction: direction, field: field, normal: normal, point: point), Point: point);
    }

    // How far inside the surface a ray met the point that names the surface's placement lies, in world units: a hit lies
    // on the surface to within the field's march tolerance.
    private const float OwnerInset = 0.01f;

    // The placement whose solid a surface point belongs to: the field's answer just inside the surface, along the
    // normal, or along the ray where the field gives no normal.
    private static string? OwnerOf(WorldQueryField field, Vector3 point, Vector3 normal, Vector3 direction) {
        var inward = ((normal.LengthSquared() > 0f) ? -Vector3.Normalize(value: normal) : Vector3.Normalize(value: direction));

        return field.PlacementAt(position: FixedPosition.FromLocal(local: FixedVector3.FromVector3(value: (point + (inward * OwnerInset)))));
    }
}
