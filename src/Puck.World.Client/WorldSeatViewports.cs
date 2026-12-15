using System.Numerics;
using Puck.Abstractions.Cameras;
using Puck.Abstractions.Presentation;

namespace Puck.World.Client;

/// <summary>One seat's resolved view for the frame just dressed: the viewport rect it rendered into and the exact
/// camera it rendered with (basis + FOV — enough to unproject a viewport pixel back into a world ray).</summary>
/// <param name="Present">Whether the seat resolved a view this frame (joined and bound to a layout slot).</param>
/// <param name="Region">The seat's viewport rect in normalized frame space.</param>
/// <param name="Camera">The render camera's exact snapshot (editor rig included — the same one the view drew with).</param>
/// <param name="Width">The full frame width, px.</param>
/// <param name="Height">The full frame height, px.</param>
public readonly record struct WorldSeatView(
    bool Present,
    NormalizedRect Region,
    CameraSnapshot Camera,
    uint Width,
    uint Height
) {
    /// <summary>The routed world this eye belongs to, or null for the boot world.</summary>
    public string? RoutedAuthority { get; init; }
    /// <summary>Gets the resolved camera source: seat, framing or override.</summary>
    public string Source { get; init; } = "seat";
    /// <summary>Gets the authored camera name when a named camera supplies the view.</summary>
    public string? CameraName { get; init; }
    /// <summary>Gets the point the render camera was aimed at when it was composed.</summary>
    public Vector3 Target { get; init; }
    /// <summary>Gets the exact rendered producer for this seat, or null until the presenter publishes one.</summary>
    public string? RenderInstance { get; init; }
    /// <summary>Gets whether <see cref="Camera"/> is the seat's own first-person eye, unmoved by anything that takes
    /// the view after it (a framing row such as a terminal's desk view, an engaged screen, a tabletop's board view, a
    /// door): the one case in which the image's centre, the reticle, is where the seat aims, so its mouse points there
    /// rather than at the cursor. Published with the camera it describes, so a cast never pairs one frame's camera with
    /// another view's aim.</summary>
    public bool AimsByEye { get; init; }
    /// <summary>Gets the vertical field of view of <see cref="Camera"/>, in radians: the one reading
    /// <c>world.view.camera</c> and a presentation observation (<c>world.view.trace</c>) both report.</summary>
    public float VerticalFieldOfView => (2f * MathF.Atan(x: Camera.TanHalfFieldOfView));
}
/// <summary>The seats whose eyes lie in one window's source world.</summary>
/// <param name="Seats">The presentation's current viewports.</param>
/// <param name="Authority">The routed authority, or null for the boot world.</param>
public readonly record struct WorldWindowViewers(WorldSeatViewports? Seats, string? Authority = null);

/// <summary>Where a client-pixel pointer position lies relative to one seat's view.</summary>
public enum WorldSeatPointerPlace : byte {
    /// <summary>Inside the seat's viewport rect.</summary>
    Inside,
    /// <summary>The seat resolved no view this frame, or its viewport covers less than a pixel.</summary>
    NoView,
    /// <summary>Outside the seat's viewport rect.</summary>
    OutsideViewport,
}
/// <summary>
/// Every local seat's resolved viewport + camera, published by <c>WorldFramePresenter</c> once per dressed frame
/// — the read seam a pointer consumer needs to turn a cursor pixel into a world ray without re-deriving the layout
/// or the camera (which would fork the frame source's own resolution). Session-only presentation state.
/// </summary>
/// <remarks>Single-threaded by the same contract the overlay stores document: the frame source writes during frame
/// produce, and the cursor feed reads after that frame's cameras and panes are composed, in both windowed and
/// offscreen GPU hosts. Pointer-ray capture reads before the next frame's ticks, so it sees the cameras of the frame
/// on screen under the pointer. These reads and writes share the launcher's presentation thread.</remarks>
public sealed class WorldSeatViewports {
    private readonly WorldSeatView[] m_seats = new WorldSeatView[PlayerRoster.MaxSlots];

    internal ReadOnlySpan<WorldSeatView> Seats => m_seats;
    private long m_revision;
    private int m_present;
    // With one viewer the ordinary camera key already covers every input.
    internal long Revision => m_present > 1 ? m_revision : 0;

    private CameraSnapshot m_firstView;
    private float m_firstViewHeight;
    private bool m_hasFirstView;

    /// <summary>Gets the live OS client-area height, px — 0 until the first frame publishes it.</summary>
    public uint ClientHeight { get; private set; }
    /// <summary>Gets the live OS client-area width, px — 0 until the first frame publishes it.</summary>
    public uint ClientWidth { get; private set; }
    /// <summary>Gets the camera the frame just dressed renders its viewer with, which a window fits its eye to: the
    /// view of the lowest seat slot in the boot world, or, when no seat resolved a view, the camera the frame's first view renders
    /// with (<see cref="PublishFirstView"/>: a fixed-camera slot, or the no-local-seats spectator).
    /// <see langword="null"/> when the frame published neither.</summary>
    public CameraSnapshot? Viewer {
        get {
            foreach (ref readonly var seat in m_seats.AsSpan()) {
                if (seat.Present && seat.RoutedAuthority is null) {
                    return seat.Camera;
                }
            }

            return (m_hasFirstView && m_present == 0
                ? m_firstView
                : null);
        }
    }
    /// <summary>Gets the display pixels a metre covers one metre in front of the <see cref="Viewer"/>: half the pixels
    /// its view is high over the tangent of half its field of view. A window's view is that view carried through its
    /// glass, so it resolves what the viewer does (<see cref="WorldWindowFrustumFit.ShownHeight"/>). Zero when the frame
    /// published no viewer.</summary>
    public float ViewerPixelsPerMetre => PixelsPerMetreOf(null);

    /// <summary>Finds the pixel density of the eye fitting windows in one world.</summary>
    /// <param name="authority">The routed world, or null for the boot world.</param>
    /// <returns>The projected pixels per metre at one metre, or zero without a viewer.</returns>
    public float PixelsPerMetreOf(string? authority) {
        foreach (ref readonly var seat in m_seats.AsSpan()) {
            if (seat.Present && seat.RoutedAuthority == authority) {
                return PixelsPerMetre(camera: seat.Camera, height: (seat.Region.Height * seat.Height));
            }
        }
        return authority is null && m_present == 0 && m_hasFirstView
            ? PixelsPerMetre(camera: in m_firstView, height: m_firstViewHeight)
            : 0f;
    }

    private static float PixelsPerMetre(in CameraSnapshot camera, float height) => ((camera.TanHalfFieldOfView > 0f)
        ? ((height * 0.5f) / camera.TanHalfFieldOfView)
        : 0f);

    /// <summary>Clears every seat's view and the first view — the start of a dress; a seat that resolves no view this
    /// frame stays absent. The client extent is NOT cleared: it is a window fact, not a per-seat one, and the freshest
    /// publication stays valid until the next one lands.</summary>
    public void BeginFrame() {
        m_revision++;
        m_present = 0;
        Array.Clear(array: m_seats);
        m_hasFirstView = false;
    }
    /// <summary>Publishes the camera the frame's first view renders with, the <see cref="Viewer"/> while no seat
    /// resolves a view.</summary>
    /// <param name="camera">The render camera's snapshot, exactly as the view drew with it.</param>
    /// <param name="height">The height of the view's region of the frame, px.</param>
    public void PublishFirstView(in CameraSnapshot camera, float height) {
        m_firstView = camera;
        m_firstViewHeight = height;
        m_hasFirstView = true;
    }
    /// <summary>Publishes one seat's resolved view for this frame.</summary>
    /// <param name="slot">The 0-based seat slot.</param>
    /// <param name="region">The seat's viewport rect in normalized frame space.</param>
    /// <param name="camera">The render camera's snapshot.</param>
    /// <param name="width">The full frame width, px.</param>
    /// <param name="height">The full frame height, px.</param>
    /// <param name="renderInstance">The producer that rendered this view, used by presentation picking.</param>
    /// <param name="aimsByEye">Whether <paramref name="camera"/> is the seat's own first-person eye
    /// (<see cref="WorldSeatView.AimsByEye"/>).</param>
    /// <param name="source">The resolved camera source.</param>
    /// <param name="cameraName">The camera row's name, when named.</param>
    /// <param name="target">The point the resolved camera was aimed at.</param>
    /// <param name="routedAuthority">The authority whose scene shows this seat, or null in the boot world.</param>
    public void Publish(int slot, NormalizedRect region, in CameraSnapshot camera, uint width, uint height, string? renderInstance = null, bool aimsByEye = false, string source = "seat", string? cameraName = null, Vector3 target = default, string? routedAuthority = null) {
        if (((uint)slot) < ((uint)m_seats.Length)) {
            m_revision++;
            if (!m_seats[slot].Present) { m_present++; }
            m_seats[slot] = new WorldSeatView(
                Camera: camera,
                Height: height,
                Present: true,
                Region: region,
                Width: width
            ) { RoutedAuthority = routedAuthority, AimsByEye = aimsByEye, RenderInstance = renderInstance, Source = source, CameraName = cameraName, Target = target };
        }
    }
    /// <summary>Publishes the live OS client-area extent — the space pointer positions arrive in, distinct from the
    /// FIXED frame extent each <see cref="WorldSeatView"/> carries (the presenter stretches the frame over the
    /// client area, so the two diverge the moment the window is resized).</summary>
    /// <param name="width">The client-area width, px.</param>
    /// <param name="height">The client-area height, px.</param>
    public void PublishClientExtent(uint width, uint height) {
        ClientWidth = width;
        ClientHeight = height;
    }
    /// <summary>Locates a pointer position against one seat's view: the one mapping from CLIENT pixels, where pointer
    /// positions arrive, to FRAME pixels, where the viewports and the drawn overlay live, and on to the seat-local
    /// point. The presenter stretches the fixed frame over the whole client area, so the inverse of that scale, per
    /// axis frame over client, is the mapping; before a client extent is published, or while it is zero, the two
    /// spaces are taken as coincident, the boot configuration.</summary>
    /// <param name="view">The seat's view for the frame just dressed.</param>
    /// <param name="position">The pointer position, in client pixels.</param>
    /// <param name="framePosition">The position in frame pixels; the client position unchanged when the seat has no
    /// view.</param>
    /// <param name="local">The position within the seat's viewport rect, <c>x</c> right and <c>y</c> down, each in
    /// <c>[0, 1]</c> across the rect while <see cref="WorldSeatPointerPlace.Inside"/>; zero when the seat has no
    /// view.</param>
    /// <returns>Where the position lies.</returns>
    public WorldSeatPointerPlace Locate(in WorldSeatView view, Vector2 position, out Vector2 framePosition, out Vector2 local) {
        framePosition = position;
        local = Vector2.Zero;

        if (!view.Present) {
            return WorldSeatPointerPlace.NoView;
        }
        if (
            (ClientWidth > 0) &&
            (ClientHeight > 0)
        ) {
            framePosition = new Vector2(
                x: (position.X * (view.Width / ((float)ClientWidth))),
                y: (position.Y * (view.Height / ((float)ClientHeight)))
            );
        }

        var regionWidthPx = (view.Region.Width * view.Width);
        var regionHeightPx = (view.Region.Height * view.Height);

        if (
            (regionWidthPx < 1f) ||
            (regionHeightPx < 1f)
        ) {
            return WorldSeatPointerPlace.NoView;
        }

        local = new Vector2(
            x: ((framePosition.X - (view.Region.X * view.Width)) / regionWidthPx),
            y: ((framePosition.Y - (view.Region.Y * view.Height)) / regionHeightPx)
        );

        return (((local.X < 0f) || (local.X > 1f) || (local.Y < 0f) || (local.Y > 1f))
            ? WorldSeatPointerPlace.OutsideViewport
            : WorldSeatPointerPlace.Inside
        );
    }
    /// <summary>The seat's view for the frame just dressed (absent = <c>Present: false</c>).</summary>
    /// <param name="slot">The 0-based seat slot.</param>
    public WorldSeatView Seat(int slot) {
        return ((((uint)slot) < ((uint)m_seats.Length))
            ? m_seats[slot]
            : default
        );
    }
}
