using System.Numerics;
using Puck.Abstractions.Cameras;
using Puck.SdfVm.Views;
using Puck.World.Server;

namespace Puck.World.Client;

/// <summary>
/// The window projection's SdfVm-dependent half: maps the viewer's eye through
/// <see cref="WorldWindowProjectionMath.MapPoint"/> (the border pair's isometry — pure, GPU-free, tested directly by
/// <c>WorldWindowProjectionMathLawTests</c>) and fits an <see cref="SdfAsymmetricFrustum"/> against the destination
/// aperture from that mapped position. Split into its own type, separate from the pure isometry math, because this
/// half needs <see cref="SdfAsymmetricFrustum"/> and <see cref="CameraSnapshot"/> — <c>Puck.SdfVm</c> dependencies
/// <c>Puck.World.Protocol</c> (where the isometry lives, reachable by <c>tests/Puck.World.Protocol.Tests</c>) structurally may
/// not carry (see docs/project-map.md's layering rules).
/// </summary>
/// <remarks>
/// The fitted camera shows what a traveller standing at the eye would see through the door: the ray it casts through
/// the image point at the glass's <c>(x, y)</c> is the isometry's image of the ray from the eye through that point of
/// the glass the screen draws (<c>WorldWindowFrustumFitLawTests</c>). The frustum's aperture is the glass itself,
/// mapped axis by axis through the door's isometry, so the image fills exactly the rectangle the screen shows, and the
/// mapped frame keeps the glass's handedness.
/// </remarks>
public static class WorldWindowFrustumFit {

    // The two face frames a window screen's apertures are: the local face that claims the screen index, and the
    // counterpart its portal facet names in the destination, on the route the window's session observes when the face
    // carries routes. On the self route the counterpart is the face itself and the window reflects (`reflects`).
    /// <summary>Maps a predicted crossing through the currently selected route.
    /// Mirrors and unresolved or unmapped destinations make no prediction.</summary>
    /// <param name="local">The world owning the screen.</param>
    /// <param name="destination">The delivered destination.</param>
    /// <param name="screen">The screen index.</param>
    /// <param name="observed">The active route's destination name.</param>
    /// <param name="approach">The arriving seat in local coordinates.</param>
    /// <param name="camera">The mapped eye when resolved.</param>
    /// <returns>Whether the viewer could arrive through this aperture.</returns>
    public static bool TryMapArrival(WorldDefinition local, WorldDefinition destination, int screen, string observed,
        in WorldPortalApproach approach, out CameraSnapshot camera) {
        camera = default;
        if (!TryResolveFrames(local, destination, screen, observed, out var from, out var to, out _, out var mirror) || mirror) { return false; }
        camera = approach.Map(WorldFaceGeometry.FromFrame(from), WorldFaceGeometry.FromFrame(to));
        return true;
    }

    private static bool TryResolveFrames(WorldDefinition local, WorldDefinition destination, int screenIndex, string? observed, out WorldFaceFrame source, out WorldFaceFrame counterpart, out WorldScreenSource? counterpartGlass, out bool reflects) {
        ArgumentNullException.ThrowIfNull(argument: local);
        ArgumentNullException.ThrowIfNull(argument: destination);

        source = default;
        counterpart = default;
        counterpartGlass = null;
        reflects = false;

        if (!WorldFaceCatalog.For(definition: local).TryFindScreen(
            row: out var row,
            screenIndex: screenIndex
        )) {
            return false;
        }

        var face = ((WorldDefinitionRows.FindPlacement(
            placements: local.Placements,
            id: row.PlacementId
        ) is { } placement)
            ? WorldDefinitionRows.FindPlacementFace(
                face: row.FaceName,
                placement: placement
            )
            : null);

        if ((face is not null) && (observed is not null)) {
            face = WorldFaceRouting.To(destination: observed, face: face);
        }

        if (WorldFaceRouting.IsSelf(face: face)) {
            source = row.Frame;
            counterpart = row.Frame;
            counterpartGlass = row.Source;
            reflects = true;

            return true;
        }

        if (
            (face?.Portal is not { Arrival: WorldPortalArrival.Mapped, Counterpart: { } named }) ||
            !WorldPortalCounterpart.TryParse(
                counterpart: named,
                face: out var counterpartFace,
                placementId: out var counterpartPlacement
            ) ||
            !WorldFaceCatalog.For(definition: destination).TryFind(
                faceName: counterpartFace,
                placementId: counterpartPlacement,
                row: out var counterpartRow
            )
        ) {
            return false;
        }

        source = row.Frame;
        counterpart = counterpartRow.Frame;
        counterpartGlass = ((counterpartRow.ScreenIndex >= 0) ? counterpartRow.Source : null);

        return true;
    }

    /// <summary>Returns the glass a screen row draws, as an aperture: its rectangle, and its Normal
    /// <c>Right × Up</c>, toward the side it is seen from.</summary>
    /// <param name="screen">The screen row the window shows on.</param>
    /// <returns>The glass's aperture geometry.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="screen"/> is <see langword="null"/>.</exception>
    public static WorldFaceGeometry Glass(WorldScreen screen) {
        ArgumentNullException.ThrowIfNull(argument: screen);

        Vector3 right = screen.Right;
        Vector3 up = screen.Up;

        return new WorldFaceGeometry(
            HalfHeight: screen.HalfHeight,
            HalfWidth: screen.HalfWidth,
            Normal: Vector3.Normalize(value: Vector3.Cross(
                vector1: right,
                vector2: up
            )),
            Origin: screen.Origin,
            Right: right,
            Up: up
        );
    }
    /// <summary>Returns the display pixels a window's glass spans from the eye its camera was fitted to: the fitted
    /// frustum's height at one metre times the viewer's pixels a metre there. A fit carries the viewer's rays through
    /// the glass unchanged in angle, so the window's image shows the destination at the viewer's own resolution
    /// whatever size the image is rendered at, and its mesh demand measures projected sizes in this height
    /// (<see cref="Puck.SdfVm.SdfViewSnapshot.DemandHeight"/>).</summary>
    /// <param name="fitted">The window's fitted camera.</param>
    /// <param name="viewerPixelsPerMetre">The display pixels a metre covers one metre in front of the viewer
    /// (<see cref="WorldSeatViewports.ViewerPixelsPerMetre"/>).</param>
    /// <returns>The height in display pixels; zero when the viewer's resolution is unknown.</returns>
    public static float ShownHeight(in CameraSnapshot fitted, float viewerPixelsPerMetre) =>
        MathF.Max(x: 0f, y: ((2f * fitted.TanHalfFieldOfView) * viewerPixelsPerMetre));

    /// <summary>Bounds a fitted window by its visible height on the display.
    /// Before a fit or a viewer is available, no ray demands destination detail.</summary>
    public static float DisplayDemand(WorldWindowFit? fit, float viewerPixelsPerMetre, float? displayedHeight) {
        if (fit is not { } window) { return 0f; }
        var height = ShownHeight(window.Camera, viewerPixelsPerMetre);
        return displayedHeight is { } shown ? Math.Clamp(shown, 0f, height) : height;
    }

    /// <summary>Returns the fit a window session renders through, against any viewer: a window inside a world another view
    /// renders fits to the camera that view renders with (a seat's presented there, or a window's one level up), as the
    /// boot world's windows fit to the presentation's viewer (<see cref="WorldSeatViewports.Viewer"/>). The fit's
    /// aperture is the part of the glass the viewer sees (<see cref="WorldPortalVisibility.Window"/>), so a glass that
    /// runs past the viewer's image or reaches its near plane renders only what can be seen.
    /// A transient gap yields <see langword="null"/>, the ordinary session projection for the frame.</summary>
    /// <param name="viewer">Reads the viewer's camera, in the local world's space, or <see langword="null"/> while there is
    /// none.</param>
    /// <param name="local">Reads the local document, whose face catalog seats the screen, or <see langword="null"/>.</param>
    /// <param name="destination">Reads the destination's document, as its session mirror last delivered it.</param>
    /// <param name="screen">Reads the screen row the window shows on, or <see langword="null"/>.</param>
    /// <param name="observed">The destination the window's session observes, which names the route a face that carries
    /// routes shows (<see cref="WorldFaceRouting.To"/>), or <see langword="null"/> for the face's own portal.</param>
    /// <param name="shared">The seat views that read this same window in its source world.</param>
    /// <returns>The fit.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="viewer"/>, <paramref name="local"/>,
    /// <paramref name="destination"/> or <paramref name="screen"/> is <see langword="null"/>.</exception>
    public static Func<WorldWindowFit?> FitFrom(Func<CameraSnapshot?> viewer, Func<WorldDefinition?> local, Func<WorldDefinition> destination, Func<WorldScreen?> screen, string? observed = null, Func<WorldWindowViewers>? shared = null) {
        ArgumentNullException.ThrowIfNull(argument: viewer);
        ArgumentNullException.ThrowIfNull(argument: local);
        ArgumentNullException.ThrowIfNull(argument: destination);
        ArgumentNullException.ThrowIfNull(argument: screen);

        // The apertures the fit last resolved, and what they were resolved from: a document's face catalog carries across
        // state-only changes, so a frame that asks again with the same catalogs, placements and screen index (every frame,
        // and several times a frame) fits against them without resolving again.
        ResolvedApertures? last = null;
        // The latest fit and every input it was made from. The fit is a pure function of the viewer's camera, the screen
        // row, the two documents and the apertures they resolve, so a call that finds the same inputs answers it again: a
        // nested window's viewer is its parent window's fit, read several times a frame by each window below it, and
        // without the answer kept every read would fit the whole chain above it again.
        var gate = new Lock();
        FittedWindow? fitted = null;

        return () => {
            if (
                (local() is not { } document) ||
                (screen() is not { } row) ||
                (viewer() is not { } seen)
            ) {
                return null;
            }

            var target = destination();
            var seats = shared?.Invoke() ?? default;
            var revision = seats.Seats?.Revision ?? 0;

            lock (gate) {
                if ((fitted is { } held) && held.Matches(destination: target, local: document, screen: row, viewer: in seen, seats: seats, revision: revision)) {
                    return held.Fit;
                }
            }

            var apertures = Volatile.Read(location: ref last);

            if ((apertures is null) || !apertures.Matches(destination: target, local: document, screenIndex: row.Index)) {
                apertures = ResolvedApertures.Of(destination: target, local: document, observed: observed, screenIndex: row.Index);
                Volatile.Write(location: ref last, value: apertures);
            }

            var fit = FitFromApertures(apertures, in seen, row, seats);

            lock (gate) { fitted = new FittedWindow(document, target, row, seen, seats, revision, fit); }
            return fit;
        };
    }
    // One fit FitFrom made, with the inputs it was made from: the documents and the row by reference (a revised one is a
    // new object), the viewer's camera by value.
    private readonly record struct FittedWindow(WorldDefinition Local, WorldDefinition Destination, WorldScreen Screen, CameraSnapshot Viewer, WorldWindowViewers Seats, long Revision, WorldWindowFit? Fit) {
        public bool Matches(WorldDefinition local, WorldDefinition destination, WorldScreen screen, in CameraSnapshot viewer, WorldWindowViewers seats, long revision) => (
            Seats == seats && Revision == revision &&
            ReferenceEquals(objA: Local, objB: local) &&
            ReferenceEquals(objA: Destination, objB: destination) &&
            ReferenceEquals(objA: Screen, objB: screen) &&
            Viewer.Equals(other: viewer)
        );
    }
    // A counterpart can carry its own glass. Keep the crop and camera together
    // while moving the pick and render origin just past that return surface.
    private static WorldWindowFit? FitFromApertures(ResolvedApertures apertures, in CameraSnapshot viewer, WorldScreen screen, WorldWindowViewers seats) {
        if (!apertures.Resolved) { return null; }

        var counterpartFrame = apertures.Counterpart;
        var counterpartGlass = apertures.CounterpartGlass;
        var source = WorldFaceGeometry.FromFrame(apertures.Source);
        var counterpart = WorldFaceGeometry.FromFrame(counterpartFrame);
        if (!TryFitWindow(in viewer, screen, source, counterpart, out var fit, seats, apertures.Reflects)) { return null; }
        var camera = fit.Camera;
        var glass = Glass(screen);

        if (counterpartGlass is null) {
            return fit;
        }

        // The camera's rays start on the mapped glass, this far in front of the counterpart's frame along its normal, and
        // run along the normal or against it; the counterpart's own glass spans [back, front] along the same normal.
        // Whichever side the camera looks through from, its rays start past that glass.
        var start = Vector3.Dot(
            vector1: (WorldWindowProjectionMath.MapPoint(
                destination: counterpart,
                point: glass.Origin,
                source: source
            ) - counterpart.Origin),
            vector2: counterpart.Normal
        );

        var (back, front) = WorldPrototypeFacets.GlassSpan(frame: counterpartFrame, source: counterpartGlass);
        var along = Vector3.Dot(
            vector1: camera.Forward,
            vector2: counterpart.Normal
        );
        var past = ((along < 0f)
            ? ((start - (back - GlassClearance)) / -along)
            : (((front + GlassClearance) - start) / MathF.Max(
                x: along,
                y: float.Epsilon
            )));

        if (past > 0f) {
            camera = (camera with { Near = (camera.Near + past) });
        }

        return fit with { Camera = camera };
    }

    /// <summary>Returns the part of a glass a window names, as an aperture: the rectangle whose glass image coordinates
    /// span the window (<see cref="WorldPortalVisibility.Window"/>; <c>u</c> along the glass's right, <c>v</c> down its
    /// up), in the glass's plane and frame.</summary>
    /// <param name="glass">The whole glass (<see cref="Glass"/>).</param>
    /// <param name="window">The window: its left, top, right and bottom, each in [0, 1].</param>
    /// <returns>The part, the whole glass for the whole window.</returns>
    public static WorldFaceGeometry Part(WorldFaceGeometry glass, Vector4 window) {
        if (window == WorldPortalVisibility.WholeWindow) { return glass; }

        var right = Vector3.Normalize(value: glass.Right);
        var up = Vector3.Normalize(value: glass.Up);
        var across = ((window.X + window.Z) - 1f);
        var down = ((window.Y + window.W) - 1f);

        return glass with {
            HalfHeight = (glass.HalfHeight * (window.W - window.Y)),
            HalfWidth = (glass.HalfWidth * (window.Z - window.X)),
            Origin = ((glass.Origin + (right * (glass.HalfWidth * across))) - (up * (glass.HalfHeight * down))),
        };
    }

    /// <summary>How far past the counterpart's own glass a window's rays start, in world units.</summary>
    public const float GlassClearance = 0.01f;

    // A window screen's two face frames as TryResolveFrames resolves them, and everything it reads to do so: the local
    // document's face catalog and placements, the destination's face catalog, and the screen index.
    private sealed record ResolvedApertures(WorldFaceCatalog LocalCatalog, IReadOnlyList<WorldPlacement> LocalPlacements, WorldFaceCatalog DestinationCatalog, int ScreenIndex, bool Resolved, WorldFaceFrame Source, WorldFaceFrame Counterpart, WorldScreenSource? CounterpartGlass, bool Reflects) {
        public bool Matches(WorldDefinition local, WorldDefinition destination, int screenIndex) => (
            (ScreenIndex == screenIndex) &&
            ReferenceEquals(objA: LocalPlacements, objB: local.Placements) &&
            ReferenceEquals(objA: LocalCatalog, objB: WorldFaceCatalog.For(definition: local)) &&
            ReferenceEquals(objA: DestinationCatalog, objB: WorldFaceCatalog.For(definition: destination))
        );
        public static ResolvedApertures Of(WorldDefinition local, WorldDefinition destination, int screenIndex, string? observed) {
            var resolved = TryResolveFrames(
                counterpart: out var counterpart,
                counterpartGlass: out var counterpartGlass,
                destination: destination,
                local: local,
                observed: observed,
                reflects: out var reflects,
                screenIndex: screenIndex,
                source: out var source
            );

            return new(
                Counterpart: counterpart,
                CounterpartGlass: counterpartGlass,
                DestinationCatalog: WorldFaceCatalog.For(definition: destination),
                LocalCatalog: WorldFaceCatalog.For(definition: local),
                LocalPlacements: local.Placements,
                Reflects: reflects,
                Resolved: resolved,
                ScreenIndex: screenIndex,
                Source: source
            );
        }
    }

    /// <summary>Fits one off-axis camera to the union of the visible slivers. The
    /// primary eye supplies the perspective. All readers sample the same snapped rectangle.</summary>
    /// <param name="viewer">The primary viewer in the source world.</param>
    /// <param name="screen">The whole glass, in the source world.</param>
    /// <param name="source">The local aperture.</param>
    /// <param name="destination">The counterpart aperture.</param>
    /// <param name="fit">The projection and the glass rectangle its image spans.</param>
    /// <param name="shared">All seats reading this producer, if shared.</param>
    /// <param name="reflects">Whether the aperture reflects into its own world.</param>
    /// <returns>Whether the eye is sufficiently far from the glass to fit a frustum.</returns>
    public static bool TryFitWindow(in CameraSnapshot viewer, WorldScreen screen, WorldFaceGeometry source, WorldFaceGeometry destination,
        out WorldWindowFit fit, WorldWindowViewers shared = default, bool reflects = false) {
        var window = WorldPortalVisibility.Window(in viewer, screen, shared);
        var aperture = window;
        var localEye = viewer.Position;
        var whole = Glass(screen);
        if (reflects) {
            // Reflect the eye and aperture together. Reversing the image mapping
            // keeps the renderer's winding and its camera basis unchanged.
            var across = Vector3.Normalize(whole.Right);
            localEye -= across * (2f * Vector3.Dot(localEye - whole.Origin, across));
            aperture = new(1f - window.Z, window.Y, 1f - window.X, window.W);
            window = new(window.Z, window.Y, window.X, window.W);
        }
        var glass = Part(whole, aperture);
        var scale = WorldWindowProjectionMath.Scale(
            destination: destination,
            source: source
        );

        if (!SdfAsymmetricFrustum.TryFit(
            eye: WorldWindowProjectionMath.MapPoint(
                destination: destination,
                point: localEye,
                source: source
            ),
            apertureOrigin: WorldWindowProjectionMath.MapPoint(
                destination: destination,
                point: glass.Origin,
                source: source
            ),
            apertureRight: WorldWindowProjectionMath.MapVector(
                destination: destination,
                source: source,
                vector: glass.Right
            ),
            apertureUp: WorldWindowProjectionMath.MapVector(
                destination: destination,
                source: source,
                vector: glass.Up
            ),
            apertureNormal: WorldWindowProjectionMath.MapVector(
                destination: destination,
                source: source,
                vector: glass.Normal
            ),
            apertureHalfWidth: (glass.HalfWidth * scale),
            apertureHalfHeight: (glass.HalfHeight * scale),
            frustum: out var frustum
        )) {
            fit = default;
            return false;
        }

        var camera = frustum.ToCameraSnapshot(eye: WorldWindowProjectionMath.MapPoint(
            destination: destination,
            point: localEye,
            source: source
        ));

        fit = new(camera, window);
        return true;
    }
}
/// <summary>A window session's fit for one frame: the camera it renders through and the part of its glass that camera's
/// image spans (<see cref="WorldPortalVisibility.Window"/>), which the glass maps the image onto
/// (<see cref="Puck.SdfVm.SdfViewSnapshot.ImageWindow"/>).</summary>
/// <param name="Camera">The fitted camera.</param>
/// <param name="Window">The part of the glass the camera's image spans: its left, top, right and bottom in the glass's
/// image coordinates.</param>
public readonly record struct WorldWindowFit(CameraSnapshot Camera, Vector4 Window);
