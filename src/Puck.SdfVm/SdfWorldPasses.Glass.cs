using System.Numerics;
using Puck.Hosting;

namespace Puck.SdfVm;

// The glass passes of a view (glass-clear, glass, glass-tiles, glass-probes, glass-shade) have work only while a glass
// draw's box meets the view's frustum, which is the glass pass's own selection (SdfMeshCull.Keeps). One decision per
// instance and frame is shared by the five recorders, so they agree: while no glass is in view every one of them skips,
// leaving the glass image unread, since every reader binds the glass tiles only in a frame that sees glass (SdfSkyRecorder,
// SdfResolveRecorder). The sums, the tiles and the glass image are never read on such a frame, and a frame that sees glass
// records all five, the clear, the raster and the tiles pass ahead of the lookup and the shading that read them. The same
// decision bounds the parts of the image the frame's glass can cover, which sizes the view's glass pool (SdfGlassPool):
// it is made as each render is prepared (PrepareRender), and at the first glass recorder of a render no preparation
// reached.
public sealed partial class SdfWorldPasses {
    /// <summary>Returns whether the instance's glass passes have a glass draw to rasterize this frame, deciding it when
    /// nothing has yet. The glass recorders and the readers of the glass tiles read this one answer.</summary>
    /// <param name="instance">The instance's name.</param>
    /// <param name="view">The view the glass recorders follow, whose residency has begun this frame.</param>
    /// <param name="context">The frame being recorded.</param>
    /// <returns><see langword="false"/> when the glass pass keeps no glass draw of the frame's staged list.</returns>
    internal bool GlassSeen(string instance, SdfWorldView view, in FrameContext context) {
        var entry = Refresh(instance: instance);

        if (entry.GlassDecided != m_frame) {
            entry.GlassDecided = m_frame;
            entry.GlassSeen = DecideGlass(entry: entry, view: view, context: in context);
        }

        return entry.GlassSeen;
    }
    /// <summary>Records the extent of the render grid the instance's view records at, which the glass cull's margin is
    /// measured against (<see cref="SdfMeshBox.MarginOf"/>) and the glass pool's bound is counted at. The view's mesh
    /// passes note it each frame they record, whether or not the frame sees glass, so a decision counts the grid the
    /// view renders now.</summary>
    /// <param name="instance">The instance's name.</param>
    /// <param name="width">The pixels across the render grid.</param>
    /// <param name="height">The pixels down the render grid.</param>
    internal void NoteGlassExtent(string instance, uint width, uint height) {
        var entry = Refresh(instance: instance);

        entry.GlassWidth = width;
        entry.GlassHeight = height;
    }
    // Decides a prepared render's glass ahead of its node's frame, for a view of a program with glass; a view whose
    // program holds no glass forgets the decisions its glass left, so a stale bound neither sizes nor skips anything.
    private void PrepareGlass(string instance, in FrameContext context) {
        var entry = Refresh(instance: instance);

        if (entry.View is not { } view) { return; }
        if (view.Residency.Frame?.Program.HasGlass ?? false) {
            _ = GlassSeen(context: in context, instance: instance, view: view);
        } else if (entry.GlassDecided != 0L) {
            entry.GlassDecided = 0L;
            entry.GlassSeen = false;
            entry.Glass.Forget();
        }
    }
    // A view that has recorded no frame yet knows no grid: its cull takes the widest margin, which keeps a superset of
    // the draws any grid keeps, and the pool counts the decision when its first graph is counted (SdfGlassPool.CapacityAt).
    private static bool DecideGlass(Entry entry, SdfWorldView view, in FrameContext context) {
        var residency = view.Residency;
        var frame = residency.Frame;
        var bounds = entry.GlassBounds;

        bounds.Clear();
        if ((frame is null) || (frame.Views.Count == 0)) {
            entry.Glass.Decide(bounds: bounds, height: 0u, whole: true, width: 0u);
            return true;
        }

        var camera = frame.Views[Math.Min(val1: view.View, val2: (frame.Views.Count - 1))].Camera;
        var cull = ((frame.MeshCull == SdfMeshCullLevel.Off)
            ? SdfMeshCull.None
            : SdfMeshCull.Of(camera: camera, far: frame.FarDistance, height: entry.GlassHeight, width: entry.GlassWidth));
        var seen = residency.Staged(context: in context).GlassBounds(bounds: bounds, camera: in camera, cull: in cull, whole: out var whole);

        entry.Glass.Decide(bounds: bounds, height: entry.GlassHeight, whole: whole, width: entry.GlassWidth);
        return seen;
    }

    private sealed partial class Entry {
        public long GlassDecided;
        public bool GlassSeen;
        public uint GlassWidth;
        public uint GlassHeight;
        // The plan the glass tiles pass last wrote arguments for (ShadePlanOf with glass).
        public SdfShadeDispatch? GlassPlan;
        // The view's glass pool, and the parts of the image its latest decision found (DecideGlass's scratch).
        public SdfGlassPool Glass { get; } = new();
        public List<Vector4> GlassBounds { get; } = [];
    }
}
