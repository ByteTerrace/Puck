using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Cameras;

namespace Puck.SdfVm;

public enum SdfDisplayDemandKind : byte {
    Rendered,
    Anticipated,
}

/// <summary>A camera mapped into the delivered scene, with its display scale and reach.</summary>
public readonly record struct SdfDisplayObserver(CameraSnapshot Camera, float PixelHeight, float FarDistance,
    SdfDisplayDemandKind Kind, int View, object? Source, long CutRevision, byte Audience, bool ReadsShadows, long CameraRevision = 0L) {
    /// <summary>Pixels a metre covers one metre from the eye. With distance, this gives scene work its priority.</summary>
    public float Priority => MathF.Max(1f, PixelHeight) * 0.5f / Camera.TanHalfFieldOfView;
}

/// <summary>The immutable demand of a scene capture.</summary>
public sealed class SdfDisplayDemand {
    public static SdfDisplayDemand Empty { get; } = new([], 0, 0, 0L);
    public ImmutableArray<SdfDisplayObserver> Observers { get; }
    /// <summary>The number of locally rendered observers, which precede the anticipated ones.</summary>
    public int RenderedCount { get; }
    /// <summary>The highest projected density in the first available observer kind, with ties in capture order.</summary>
    internal int PrimaryIndex { get; }
    /// <summary>Advances when a reader camera moves, changes reach, appears or leaves. Display scale changes can publish
    /// a new snapshot at the same camera revision.</summary>
    public long CameraRevision { get; }

    // Reach is radial, including behind the eye. A predicted camera must not
    // displace the occupied view, and unknown bounds stay in the set.
    internal float DistanceTo(Vector3 center, Vector3 half) {
        if (RenderedCount == 0) { return 0f; }
        var squared = float.PositiveInfinity;
        for (var i = 0; i < RenderedCount; i++) {
            var delta = Vector3.Abs(Observers[i].Camera.Position - center) - half;
            squared = MathF.Min(squared, Vector3.Max(delta, Vector3.Zero).LengthSquared());
        }
        return MathF.Sqrt(squared);
    }

    /// <summary>Whether a view index in this frame reaches a display.</summary>
    public bool Reads(int view) {
        foreach (var observer in Observers) {
            if (observer.Kind != SdfDisplayDemandKind.Rendered || observer.View > view) { break; }
            if (observer.View == view) { return true; }
        }
        return false;
    }

    private SdfDisplayDemand(ImmutableArray<SdfDisplayObserver> observers, int renderedCount, int primaryIndex, long cameraRevision) =>
        (Observers, RenderedCount, PrimaryIndex, CameraRevision) = (observers, renderedCount, primaryIndex, cameraRevision);

    public static SdfDisplayDemand Capture(IReadOnlyList<SdfViewSnapshot> views, uint height) =>
        Capture(views, height, sceneFar: float.PositiveInfinity, Empty, anticipated: []);

    public static SdfDisplayDemand Capture(SdfFrame frame, uint height, SdfDisplayDemand? previous = null) =>
        Capture(frame.Views, height, frame.FarDistance, previous ?? Empty, frame.Content.AnticipatedViews);

    /// <summary>Whether a view changed cuts without its new camera already
    /// supplying demand through an earlier rendered or anticipated view.</summary>
    public bool UnpredictedCutFrom(SdfDisplayDemand previous) {
        if (ReferenceEquals(previous, this) || previous.RenderedCount == 0) { return false; }
        for (var i = 0; i < RenderedCount; i++) {
            var next = Observers[i];
            var predicted = false;
            foreach (var prior in previous.Observers) {
                if (SameView(prior, next) && prior.CutRevision == next.CutRevision ||
                    prior.Camera == next.Camera && prior.PixelHeight >= next.PixelHeight &&
                    prior.FarDistance >= next.FarDistance && prior.Audience == next.Audience) {
                    predicted = true;
                    break;
                }
            }
            if (!predicted) { return true; }
        }
        return false;
    }

    private static bool SameView(SdfDisplayObserver left, SdfDisplayObserver right) =>
        left.Kind == right.Kind && left.View == right.View && ReferenceEquals(left.Source, right.Source);

    private static SdfDisplayDemand Capture(IReadOnlyList<SdfViewSnapshot> views, uint height, float sceneFar,
        SdfDisplayDemand previous, IReadOnlyList<SdfViewSnapshot> anticipated) {
        var held = previous.Observers;
        SdfDisplayObserver[]? changed = null;
        var camerasMoved = false;
        var count = 0;

        Read(views, SdfDisplayDemandKind.Rendered);
        var rendered = count;
        Read(anticipated, SdfDisplayDemandKind.Anticipated);

        if (changed is null && count == held.Length) { return previous; }
        // A bake can still be reading the preceding demand. Publish a detached array and never write it again.
        var observers = ((changed is null) ? held[..count] : ImmutableCollectionsMarshal.AsImmutableArray(changed));
        var primary = 0;
        for (var i = 1; i < observers.Length && observers[i].Kind == observers[0].Kind; i++) {
            if (observers[i].Priority > observers[primary].Priority) { primary = i; }
        }
        return new(observers, rendered, primary,
            previous.CameraRevision + (camerasMoved || count != held.Length ? 1 : 0));

        static bool Displays(in SdfViewSnapshot view) =>
            (view.HasDisplayDemand && (view.Camera.TanHalfFieldOfView > 0f) && float.IsFinite(view.Camera.Position.X));

        static int Count(IReadOnlyList<SdfViewSnapshot> source) {
            var total = 0;

            for (var i = 0; i < source.Count; i++) {
                if (Displays(source[i])) { total++; }
            }
            return total;
        }
        void Read(IReadOnlyList<SdfViewSnapshot> views, SdfDisplayDemandKind kind) {
            for (var index = 0; index < views.Count; index++) {
                var view = views[index];
                if (!Displays(in view)) { continue; }
                Add(new(view.Camera, view.DetailHeight(height), view.FarDistanceOf(sceneFar), kind,
                    index, view.Source, view.CutRevision, view.Audience, view.ReadsShadows));
            }
        }
        void Add(SdfDisplayObserver observer) {
            if (count >= held.Length || !SameView(observer, held[count]) || observer.Camera != held[count].Camera ||
                observer.FarDistance != held[count].FarDistance) { camerasMoved = true; }
            var prior = count < held.Length ? held[count] : default;
            if (!SameView(observer, prior)) {
                foreach (var found in held) {
                    if (!SameView(observer, found)) { continue; }
                    prior = found;
                    break;
                }
            }
            // A footprint is measured by the pixels it covers. Keep subpixel changes relative to the last accepted
            // height on the same view and cut. A larger resize or a newly visible view publishes immediately.
            if (SameView(observer, prior) && observer.CutRevision == prior.CutRevision &&
                MathF.Abs(observer.PixelHeight - prior.PixelHeight) < 1f) {
                observer = observer with { PixelHeight = prior.PixelHeight };
            }
            observer = observer with {
                CameraRevision = SameView(observer, prior) && prior.Camera == observer.Camera && prior.FarDistance == observer.FarDistance
                    ? prior.CameraRevision : previous.CameraRevision + 1,
            };
            if (changed is null && (count >= held.Length || observer != held[count] || !ReferenceEquals(observer.Source, held[count].Source))) {
                changed = new SdfDisplayObserver[Count(views) + Count(anticipated)];
                held.AsSpan()[..count].CopyTo(changed);
            }
            if (changed is not null) { changed[count] = observer; }
            count++;
        }
    }
}
