using System.Collections.Immutable;
using Puck.Abstractions.Cameras;

namespace Puck.SdfVm;

public enum SdfDisplayDemandKind : byte {
    Rendered,
    Borrowed,
    Anticipated,
}

/// <summary>A camera mapped into the delivered scene, at the height its display readers can resolve.</summary>
public readonly record struct SdfDisplayObserver(CameraSnapshot Camera, float PixelHeight, SdfDisplayDemandKind Kind,
    object? Source, long CutRevision, byte Audience, bool ReadsShadows);

/// <summary>The display demand published by one scene capture. Consumers can keep this value across captures.</summary>
public sealed class SdfDisplayDemand {
    public static SdfDisplayDemand Empty { get; } = new(observers: []);
    public ImmutableArray<SdfDisplayObserver> Observers { get; }

    private SdfDisplayDemand(ImmutableArray<SdfDisplayObserver> observers) => Observers = observers;

    public static SdfDisplayDemand Capture(SdfFrame frame, uint height, SdfDisplayDemand? previous = null) {
        var held = (previous ?? Empty).Observers;
        ImmutableArray<SdfDisplayObserver>.Builder? changed = null;
        var count = 0;

        Read(frame.Views, SdfDisplayDemandKind.Rendered);
        Read(frame.Content.DemandViews, SdfDisplayDemandKind.Borrowed);
        Read(frame.Content.AnticipatedViews, SdfDisplayDemandKind.Anticipated);

        if (count == 0) { return Empty; }
        if (changed is not null) { return new(observers: changed.ToImmutable()); }
        return count == held.Length ? previous! : new(observers: held[..count]);

        void Read(IReadOnlyList<SdfViewSnapshot> views, SdfDisplayDemandKind kind) {
            for (var index = 0; index < views.Count; index++) {
                var view = views[index];
                if (!view.HasDisplayDemand || !(view.Camera.TanHalfFieldOfView > 0f) || !float.IsFinite(view.Camera.Position.X)) { continue; }
                var observer = new SdfDisplayObserver(view.Camera, view.DetailHeight(height), kind, view.Source, view.CutRevision,
                    view.Audience, view.ReadsShadows);

                if (changed is null && (count >= held.Length || observer != held[count] || !ReferenceEquals(observer.Source, held[count].Source))) {
                    changed = ImmutableArray.CreateBuilder<SdfDisplayObserver>();
                    changed.AddRange(held.AsSpan()[..count]);
                }
                changed?.Add(observer);
                count++;
            }
        }
    }
}
