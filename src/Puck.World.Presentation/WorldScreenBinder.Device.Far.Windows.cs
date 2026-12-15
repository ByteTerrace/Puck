using System.Collections.Frozen;
using Puck.SdfVm;
using Puck.World.Client;

namespace Puck.World;

// A window seen small draws its world's far product (SdfFarProduct) rather than the world itself: a window whose session
// authors farProductBelow, and would join its world's scene (its authority proves it is handed that world's whole
// scene), draws the product while its glass spans fewer display pixels than that, and joins the scene once it spans
// more. The product is the one the world's sky views draw, kept by world (FarProductOf), so a window never derives a
// second one, and a window wanting it is one more reader PublishFarProducts gathers. The glass is measured as the
// window's mesh demand measures it (WindowDemandOf) over the whole glass rather than the part the viewer sees
// (GlassSpanOf), so turning away from a door does not switch it, and with hysteresis (FarReturnShare), so a viewer
// standing at the threshold does not switch it every frame.
//
// Invariant: a window below its threshold holds no residency of the world it shows, once the store has answered for
// that world's version. Enforced at FarWindowOf, the one place a window's route is decided between the product and the
// world, which SettleSessionRoutes reads before it joins or shares any scene: a window drawing the product, or waiting
// for the store, joins none and shares none, its own residency composes the product alone (OwnSourceOf), and its
// world's screens are not opened beneath it (ReconcileFeed). Where it stops: while the store misses the world's current
// version and no sky layer fitted to a camera draws the world whole to derive it (FarSkyDraws), the window draws the
// world whole, so the product is derived from the residency it joins (FarSourceOf), once per store.
public sealed partial class WorldScreenBinder {
    // The share of its threshold a window drawing its world whole must shrink under before it draws the product again.
    private const float FarReturnShare = 0.75f;

    // The prototypes the dresser of a view drawing a far product holds (a window's here, a sky layer's in CreateInfinity):
    // none, so it dresses the frame with the world's sky, lights and exposure and emits nothing of it.
    private static readonly IReadOnlySet<string> FarDresserPrototypes = FrozenSet<string>.Empty;

    // What a window draws of its world this frame.
    private enum FarWindow : byte {
        // The world itself: the scene it joins, the one it shares, or a residency of its own.
        Whole,
        // The world's far product, from a residency of its own that holds none of the world.
        Product,
        // Nothing, while the store is read for the world's product.
        Waits,
    }

    // What a window that would join its world's scene draws instead, by its glass's span: the world while it spans its
    // threshold, else the world's current product, else nothing while the store has not answered for the world's
    // version. A version the store answered without a product is drawn whole, and so is one the store missed while no
    // sky layer draws the world whole to derive it or is fitted to (FarSkyDraws): its residency is then the product's one
    // source. A window whose session is handed less than its world's whole scene never switches (SeesWhole).
    private FarWindow FarWindowOf(SessionFeed feed) {
        if ((feed.FarBelow is not { } below) || !SeesWhole(access: feed.Route.Access.Level)) { return FarWindow.Whole; }
        if (GlassSpanOf(feed: feed) is > 0f and var span) {
            feed.FarHeld = (span < (feed.FarHeld ? below : (below * FarReturnShare)));
        }
        if (!feed.FarHeld) { return FarWindow.Whole; }
        if (FarProductOf(instance: feed.InstanceName, mirror: feed.Mirror) is not null) { return FarWindow.Product; }

        var version = feed.Mirror.Document.Version;

        return ((m_farProducts.GetValueOrDefault(key: feed.InstanceName) is { } state)
            && ((state.BuiltFor == version) || ((state.MissedFor == version) && !FarSkyDraws(instance: feed.InstanceName))))
            ? FarWindow.Whole
            : FarWindow.Waits;
    }
    // The display pixels a window's whole glass spans from its viewer: what its fitted frustum spans (WindowDemandOf)
    // over the share of the glass's height the fit's window covers, so a glass partly out of the viewer's image measures
    // as all of it; zero while the window has no fit.
    private float GlassSpanOf(SessionFeed feed) => ((feed.WindowFit?.Invoke() is { } fit)
        ? (WindowDemandOf(feed: feed, fitted: fit.Camera) / MathF.Max(x: (fit.Window.W - fit.Window.Y), y: WorldPortalVisibility.WindowStep))
        : 0f);
    // Settles what a window draws this frame. Its own frame source goes when it was built to draw another product, or the
    // world while the window draws a product, so it neither keeps a product's claim nor draws what the window no longer
    // shows (ReconcileViewResidencies then releases its residency).
    private static void SettleFar(SessionFeed feed, FarWindow draw, SdfFarProduct? far) {
        // Each route is told once, as it changes, as a sky view's is.
        if ((feed.FarDraw != draw) && (feed.FarBelow is not null)) {
            var how = draw switch {
                FarWindow.Product => "from its far product",
                FarWindow.Waits => "nothing until its far product is built",
                _ => "whole",
            };

            Console.Out.WriteLine(value: $"[world.far: window {feed.RegistrationName} shows '{feed.InstanceName}' {how}]");
        }
        feed.FarDraw = draw;
        feed.Far = far;
        if ((feed.FrameSource is not null) && !ReferenceEquals(objA: feed.SourceFar, objB: far)) {
            WithdrawOwnSource(feed: feed);
        }
    }
    // Whether a window draws its own frame source this frame: a window waiting on the store draws nothing.
    private static bool DrawsOwn(SessionFeed feed) => (feed.FarDraw != FarWindow.Waits);
    // Whether any window's own frame source draws a product.
    private bool WindowDraws(SdfFarProduct product) {
        foreach (var feed in m_feeds) {
            if (ReferenceEquals(objA: feed.SourceFar, objB: product)) { return true; }
        }
        return false;
    }
    // Adds the worlds the windows want the products of to the frame's wants: a window joined to its world's scene names
    // its own session, whose proof finds that scene's residency as the product's source (FarSourceOf).
    private void WantWindowFarProducts() {
        EnsureFeeds();
        foreach (var feed in m_feeds) {
            if (!feed.FarWants || !SeesWhole(AccessOf(feed.Observation))) { continue; }
            if (feed.Route.Window is not null) {
                m_farWanted[feed.InstanceName] = feed.Hosted;
            } else {
                _ = m_farWanted.TryAdd(key: feed.InstanceName, value: feed.Hosted);
            }
        }
    }
}
