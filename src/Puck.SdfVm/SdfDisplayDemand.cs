using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Cameras;
using Puck.SignedDistance;

namespace Puck.SdfVm;

public enum SdfDisplayDemandKind : byte {
    Rendered,
    Anticipated,
    /// <summary>A seat expected through a mapped window, with no current render slot.</summary>
    Arrival,
}

/// <summary>A camera mapped into the delivered scene, with its display scale and reach.</summary>
public readonly record struct SdfDisplayObserver(CameraSnapshot Camera, float PixelHeight, float FarDistance,
    SdfDisplayDemandKind Kind, int View, object? Source, long CutRevision, byte Audience, bool ReadsShadows, long CameraRevision = 0L) {
    /// <summary>Pixels a metre covers one metre from the eye. With distance, this gives scene work its priority.</summary>
    public float Priority => MathF.Max(1f, PixelHeight) * 0.5f / Camera.TanHalfFieldOfView;
    internal ulong LightingReader { get; init; }
}

/// <summary>The immutable demand of a scene capture.</summary>
public sealed class SdfDisplayDemand {
    public static SdfDisplayDemand Empty { get; } = new([], 0, 0, 0L);
    public ImmutableArray<SdfDisplayObserver> Observers { get; }
    /// <summary>The number of locally rendered observers, which precede the anticipated ones.</summary>
    public int RenderedCount { get; }
    internal IReadOnlyList<ISdfResidencyArea>? Areas { get; private init; }
    internal bool HasArrival {
        get {
            for (var index = RenderedCount; index < Observers.Length; index++) {
                if (Observers[index].Kind == SdfDisplayDemandKind.Arrival) { return true; }
            }
            return false;
        }
    }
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

    public static SdfDisplayDemand Capture(SdfFrame frame, uint height, SdfDisplayDemand? previous = null, IReadOnlyList<SdfViewSnapshot>? arrivals = null) =>
        Capture(frame.Views, height, frame.FarDistance, previous ?? Empty, frame.Content.AnticipatedViews, frame.Settings.ResidencyAreas, arrivals);

    // Only the light volume consumes this combined snapshot. Preserve the rendered
    // prefix so every eye receives a camera sample, including cuts on a follower.
    internal static SdfDisplayDemand WithReaders(SdfDisplayDemand own, List<(ulong Id, SdfDisplayDemand Demand)> readers, SdfDisplayDemand? previous) {
        if (readers.Count == 0) { return own; }
        var count = own.Observers.Length;
        foreach (var reader in readers) { count += reader.Demand.Observers.Length; }
        var index = 0;
        var held = previous?.Observers ?? [];
        var changed = count == held.Length ? null : new SdfDisplayObserver[count];
        AppendKind(rendered: true);
        var rendered = index;
        AppendKind(rendered: false);
        if (changed is null && previous is not null) { return previous; }
        var primary = own.RenderedCount > 0 || rendered == 0 ? own.PrimaryIndex : 0;
        return new(ImmutableCollectionsMarshal.AsImmutableArray(changed!), rendered, primary,
            Math.Max(own.CameraRevision, previous?.CameraRevision ?? 0L) + 1);

        void AppendKind(bool rendered) {
            Copy(0, own, rendered);
            foreach (var reader in readers) { Copy(reader.Id, reader.Demand, rendered); }
        }

        void Copy(ulong id, SdfDisplayDemand demand, bool rendered) {
            var start = rendered ? 0 : demand.RenderedCount;
            var end = rendered ? demand.RenderedCount : demand.Observers.Length;
            for (var i = start; i < end; i++) { Append(demand.Observers[i] with { LightingReader = id }); }
        }

        void Append(SdfDisplayObserver observer) {
            if (changed is null && (held[index] != observer || !ReferenceEquals(held[index].Source, observer.Source))) {
                changed = new SdfDisplayObserver[count];
                held.AsSpan(0, index).CopyTo(changed);
            }
            if (changed is not null) { changed[index] = observer; }
            index++;
        }
    }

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
        SdfDisplayDemand previous, IReadOnlyList<SdfViewSnapshot> anticipated, IReadOnlyList<ISdfResidencyArea>? areas = null, IReadOnlyList<SdfViewSnapshot>? arrivals = null) {
        var held = previous.Observers;
        SdfDisplayObserver[]? changed = null;
        var camerasMoved = false;
        var hasMotion = false;
        var count = 0;

        Read(views, SdfDisplayDemandKind.Rendered);
        var rendered = count;
        Read(anticipated, SdfDisplayDemandKind.Anticipated);
        if (hasMotion) { Read(views, SdfDisplayDemandKind.Anticipated, anticipated.Count, advance: true); }
        if (arrivals is not null) { Read(arrivals, SdfDisplayDemandKind.Arrival, anticipated.Count); }

        if (changed is null && count == held.Length && ReferenceEquals(areas, previous.Areas)) { return previous; }
        // A bake can still be reading the preceding demand. Publish a detached array and never write it again.
        var observers = ((changed is null) ? held[..count] : ImmutableCollectionsMarshal.AsImmutableArray(changed));
        var primary = 0;
        for (var i = 1; i < observers.Length && observers[i].Kind == observers[0].Kind; i++) {
            if (observers[i].Priority > observers[primary].Priority) { primary = i; }
        }
        return new(observers, rendered, primary,
            previous.CameraRevision + (camerasMoved || count != held.Length ? 1 : 0)) { Areas = areas };

        // A product is already settled. Its camera reads neither the live world's detail nor its light volume.
        // Keep each remaining observer's original view index below, including gaps left by product readers.
        static bool Displays(in SdfViewSnapshot view) =>
            (view.FarOverlay is null && view.HasDisplayDemand && (view.Camera.TanHalfFieldOfView > 0f) && float.IsFinite(view.Camera.Position.X));

        static int Count(IReadOnlyList<SdfViewSnapshot> source, bool includeMotion = false) {
            var total = 0;

            for (var i = 0; i < source.Count; i++) {
                if (Displays(source[i])) { total += includeMotion && source[i].DemandLead != default ? 2 : 1; }
            }
            return total;
        }
        void Read(IReadOnlyList<SdfViewSnapshot> views, SdfDisplayDemandKind kind, int first = 0, bool advance = false) {
            for (var index = 0; index < views.Count; index++) {
                var view = views[index];
                if (!Displays(in view)) { continue; }
                var camera = view.Camera;
                if (advance) {
                    if (view.DemandLead == default) { continue; }
                    camera = new CameraSnapshot(camera.Position + view.DemandLead, camera.Right, camera.Up, camera.Forward,
                        camera.TanHalfFieldOfView, camera.AspectRatio) { FrustumOffset = camera.FrustumOffset, Near = camera.Near };
                } else if (kind == SdfDisplayDemandKind.Rendered && view.DemandLead != default) { hasMotion = true; }
                Add(new(camera, view.DetailHeight(height), view.FarDistanceOf(sceneFar), kind,
                    first + index, view.Source, view.CutRevision, view.Audience, view.ReadsShadows));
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
                changed = new SdfDisplayObserver[Count(views, includeMotion: true) + Count(anticipated) + (arrivals is null ? 0 : Count(arrivals))];
                held.AsSpan()[..count].CopyTo(changed);
            }
            if (changed is not null) { changed[count] = observer; }
            count++;
        }
    }
}
