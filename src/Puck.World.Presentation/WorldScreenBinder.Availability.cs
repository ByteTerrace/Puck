using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Abstractions.Presentation;
using Puck.Hosting;
using Puck.SdfVm;
using Puck.World.Client;
using Puck.World.Protocol;

namespace Puck.World;

public sealed partial class WorldScreenBinder {
    // One gated instance in the ordinal access cache: a session feed, an infinity layer, or both (nested camera owner),
    // and the route its view was last given.
    private readonly record struct AccessBinding(int Index, SessionFeed? Feed, InfinityEntry? Infinity, RouteCache Route);

    // A view's route as last built and the spans it was built from. The route is a function of those spans alone, so a
    // frame whose spans did not move reuses it and builds no label.
    private sealed class RouteCache {
        private List<DeliverySpan> m_spans = [];
        private List<DeliverySpan> m_next = [];
        private DeliveryLabel m_route;

        // The list the frame's walk fills, empty.
        public List<DeliverySpan> Next {
            get {
                m_next.Clear();
                return m_next;
            }
        }

        // The route of the spans the walk just filled into Next.
        public DeliveryLabel Settle() {
            // A span is compared by reference: it has no value equality.
            if (!m_route.IsClassified || !((ReadOnlySpan<DeliverySpan>)CollectionsMarshal.AsSpan(list: m_next)).SequenceEqual(other: CollectionsMarshal.AsSpan(list: m_spans), comparer: null)) {
                (m_spans, m_next) = (m_next, m_spans);
                m_route = DeliveryLabel.Of(spans: CollectionsMarshal.AsSpan(list: m_spans));
            }
            return m_route;
        }
    }

    private readonly RouteCache m_queryRoute = new();

    private RenderGraphInstanceSet? m_accessCacheSet;
    private int m_accessCacheVersion = -1;
    private int m_accessBindingsVersion;
    private WorldViewAccess[] m_accessBase = [];
    private AccessBinding[] m_accessGated = [];

    /// <inheritdoc/>
    /// <remarks>Reads the access each session along the view's chain settled this frame
    /// (<see cref="WorldSessionRoute.Access"/>, settled in <see cref="Publish"/>): a session view, a nested camera or
    /// child of one and an infinity layer are available only while every session they are seen through may observe,
    /// under a route of every one's span. A retired generated observation is withheld.</remarks>
    public WorldViewAccess AccessOf(string view) => (GateOf(view: view, feed: out var feed, infinity: out var infinity) switch {
        ViewGate.Gated => Access(feed: feed, infinity: infinity, route: m_queryRoute),
        ViewGate.Retired => WorldViewAccess.Withheld,
        _ => WorldViewAccess.Open,
    });
    // What gates a view by name: a session view, an infinity layer, or a nested camera's level, through the feed and the
    // layer it is seen through; a retired generated observation, which no session shows any more; or nothing.
    private ViewGate GateOf(string view, out SessionFeed? feed, out InfinityEntry? infinity) {
        (feed, infinity) = (null, null);
        if (SessionFeedOf(view) is { } session) {
            feed = session;
            return ViewGate.Gated;
        }
        if (m_infinityOutputs.TryGetValue(view, out var output)) {
            infinity = output.Entry;
            return ViewGate.Gated;
        }
        if (NestedCameraLevel(view) is { } level && m_nestedOwners.TryGetValue(level, out var owner)) {
            (feed, infinity) = (owner.Feed, owner.Infinity);
            return ViewGate.Gated;
        }
        // Historical package entries can outlive the view roster. A retired generated observation is not a new
        // unnamed host view, and the session it showed is gone. Recognize the minted path grammar, not arbitrary
        // prefixes (for example its environment buffer is a different instance and is not an observation image).
        return (ObservationName(view) ? ViewGate.Retired : ViewGate.Open);
    }

    private enum ViewGate : byte { Open, Gated, Retired }
    /// <inheritdoc/>
    public void ReadAccess(RenderGraphInstanceSet set, Span<WorldViewAccess> access) {
        EnsureFeeds();

        var count = set.Instances.Count;

        if (!ReferenceEquals(objA: set, objB: m_accessCacheSet) || (m_accessCacheVersion != m_accessBindingsVersion)) {
            RebuildAccessBindings(set: set);
        }

        m_accessBase.AsSpan(start: 0, length: count).CopyTo(destination: access);

        var gated = m_accessGated;

        for (var position = 0; (position < gated.Length); position++) {
            var slot = gated[position];

            access[slot.Index] = Access(feed: slot.Feed, infinity: slot.Infinity, route: slot.Route);
        }
    }
    private void RebuildAccessBindings(RenderGraphInstanceSet set) {
        var instances = set.Instances;
        var count = instances.Count;

        if (m_accessBase.Length != count) {
            m_accessBase = new WorldViewAccess[count];
        }

        List<AccessBinding>? gated = null;

        for (var index = 0; (index < count); index++) {
            var view = instances[index].Name;

            if (SessionFeedOf(name: view) is { } feed) {
                m_accessBase[index] = WorldViewAccess.Open;
                (gated ??= []).Add(item: new AccessBinding(Feed: feed, Index: index, Infinity: null, Route: new RouteCache()));
            } else if (m_infinityOutputs.TryGetValue(key: view, value: out var infinity)) {
                m_accessBase[index] = WorldViewAccess.Open;
                (gated ??= []).Add(item: new AccessBinding(Feed: null, Index: index, Infinity: infinity.Entry, Route: new RouteCache()));
            } else if ((NestedCameraLevel(name: view) is { } level) && m_nestedOwners.TryGetValue(key: level, value: out var owner)) {
                m_accessBase[index] = WorldViewAccess.Open;
                if ((owner.Feed is not null) || (owner.Infinity is not null)) {
                    (gated ??= []).Add(item: new AccessBinding(Feed: owner.Feed, Index: index, Infinity: owner.Infinity, Route: new RouteCache()));
                }
            } else {
                m_accessBase[index] = (ObservationName(name: view) ? WorldViewAccess.Withheld : WorldViewAccess.Open);
            }
        }

        m_accessGated = ((gated is null) ? [] : [.. gated]);
        m_accessCacheSet = set;
        m_accessCacheVersion = m_accessBindingsVersion;
    }
    private void SetInfinityOutput(string name, InfinityOutput output) {
        if (!m_infinityOutputs.TryGetValue(key: name, value: out var existing) || !ReferenceEquals(objA: existing.Entry, objB: output.Entry)) {
            m_accessBindingsVersion++;
        }
        m_infinityOutputs[name] = output;
    }
    private void ClearInfinityOutputs() {
        if (m_infinityOutputs.Count != 0) {
            m_infinityOutputs.Clear();
            m_accessBindingsVersion++;
        }
    }
    // Whether a view by name is available, as AccessOf answers it, without building the route it would be given.
    private bool Available(string view) => (GateOf(view: view, feed: out var feed, infinity: out var infinity) switch {
        ViewGate.Gated => Available(feed: feed, infinity: infinity),
        ViewGate.Retired => false,
        _ => true,
    });
    private static bool ObservationName(string name) {
        ReadOnlySpan<char> path;
        if (GeneratedName.TryStripHead(name, WorldViewNames.SessionHead, out var session)) {
            path = session;
            if (!TakeOrdinal(ref path)) { return false; }
        } else if (GeneratedName.TryStripHead(name, WorldViewNames.RoutedHead, out var routed)) {
            path = routed;
            var split = path.IndexOf(GeneratedName.Joiner);
            if (split != 16 || !ulong.TryParse(path[..split], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _)) { return false; }
            path = path[(split + 1)..];
        } else if (GeneratedName.TryStripHead(name, WorldViewNames.SkyPart, out var sky)) {
            path = sky;
            var split = path.IndexOf(GeneratedName.Joiner);
            if (split < 0) { return !path.IsEmpty; }
            if (split == 0) { return false; }
            path = path[(split + 1)..];
        } else { return false; }
        while (!path.IsEmpty) {
            var split = path.IndexOf(GeneratedName.Joiner);
            if (split > 0 && path[..split].SequenceEqual(WorldViewNames.CameraPart)) {
                var leaf = path[(split + 1)..];
                return !leaf.IsEmpty && !leaf.Contains(GeneratedName.Joiner);
            }
            if (split > 0 && path[..split].SequenceEqual(WorldViewNames.SkyPart)) {
                path = path[(split + 1)..];
                split = path.IndexOf(GeneratedName.Joiner);
                if (split < 0) { return !path.IsEmpty; }
                if (split == 0) { return false; }
                path = path[(split + 1)..];
                continue;
            }
            if (!TakeOrdinal(ref path)) { return false; }
        }
        return true;
    }
    private static bool TakeOrdinal(ref ReadOnlySpan<char> path) {
        var split = path.IndexOf(GeneratedName.Joiner);
        var ordinal = ((split < 0) ? path : path[..split]);
        if (ordinal.IsEmpty || (ordinal.Length > 1 && ordinal[0] == '0') || !int.TryParse(ordinal, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < 0) { return false; }
        path = ((split < 0) ? [] : path[(split + 1)..]);
        return split < 0 || !path.IsEmpty;
    }
    // A view's access through a session feed's chain and an infinity layer: available only while every session and layer
    // it is seen through may observe and every span on its route is still open, under the route of every one's viewer
    // span and the delivery span of every mirror it reads (an ended span while any may not observe). A view whose route
    // already ended is unavailable, so its node pauses rather than rendering pictures no reader may be given. A view gated
    // by neither is open.
    private WorldViewAccess Access(SessionFeed? feed, InfinityEntry? infinity, RouteCache route) {
        var spans = route.Next;
        var available = true;
        var latch = DeliveryLatch.Capture();

        WalkRoute(available: ref available, feed: feed, infinity: infinity, latch: in latch, spans: spans);
        if (spans.Count == 0 && feed is null && infinity is null) {
            return WorldViewAccess.Open;
        }
        available &= FramesShared(feed: feed, infinity: infinity);
        if (available && spans.Count == 0) { return WorldViewAccess.Open; }

        return new WorldViewAccess(
            Available: available,
            Route: (available ? route.Settle() : DeliveryLabel.Of(span: DeliverySpan.Ended))
        );
    }
    private bool Available(SessionFeed? feed, InfinityEntry? infinity = null) {
        var available = true;
        var latch = DeliveryLatch.Capture();

        WalkRoute(available: ref available, feed: feed, infinity: infinity, latch: in latch, spans: null);
        return (available && FramesShared(feed: feed, infinity: infinity));
    }
    // The frame door: a view drawn from a residency another stream feeds (the World's own for a home view, a routed
    // scene's for a window) is available only while every frame that residency may draw this frame is covered by the
    // proof each session it is seen through draws it under.
    //
    // Invariant: a scene is drawn for a viewer only while a proof issued in the stream generation and timeline of the
    // frame being drawn covers it. Each frame names the deliveries its content was composed from (WorldFrameDelivery,
    // stamped by WorldFrameStamper as it is dressed): the span of the stream that fed it, whose generation a restored
    // checkpoint moves (a cut of every stream, the next timeline of the authority's own fan-out), and its ticks. This
    // checks that stamp against the proof the collect copied (WorldSceneShare), for the frame the residency captured this
    // frame and the one its tables hold, either of which its views may draw. It is the one place a shared picture is
    // admitted: the graph host pauses a view it refuses, and every resolution of a session view reads availability first
    // (TryResolveView, ResolveInstanceView, SessionResidencyOf). The verdict is taken once a frame, after capturing the
    // residency's frame for it.
    private bool FramesShared(SessionFeed? feed, InfinityEntry? infinity) {
        for (var current = feed; current is not null; current = current.ParentFeed) {
            if (ResidencyOfFeed(current.RegistrationName) is { PressureFallback: true }) { return false; }
            if ((current.Home || (current.Route.Window is not null)) && !FrameShared(feed: current)) { return false; }
            if (!InfinityFramesShared(current.ParentInfinity)) { return false; }
        }
        return InfinityFramesShared(infinity);
    }

    private bool InfinityFramesShared(InfinityEntry? entry) {
        if (entry is null) { return true; }
        if (entry.Endpoint is null) { return entry.Residency is not { PressureFallback: true }; }
        return FrameShared(ref entry.FrameSharedAt, ref entry.FrameShared, feed: null, infinity: entry);
    }

    private bool CoversInfinityFrames(InfinityEntry entry) {
        if (entry.Hosted?.Observation?.Proof is not { SharesAuthority: true } proof ||
            !ReferenceEquals(entry.Endpoint, WholeEndpointOf(entry.Hosted)) ||
            InfinityResidencyOf(entry) is not { PressureFallback: false } residency) { return false; }
        if (m_hasFrameContext) { _ = residency.HostFrame(context: in m_frameContext); }
        if (entry.Far is not null && !ReferenceEquals(entry.Endpoint, InfinityEndpointOf(entry.Planned, entry.Hosted, entry.Far))) { return false; }
        if (!Covers(residency.CapturedFrame)) { return false; }
        if (Covers(residency.PackedFrame)) { return true; }
        // No withheld view prepares its residency. Ask for the covered capture to replace the stale tables.
        residency.RefusePackedFrame();
        return false;

        bool Covers(SdfFrame? frame) {
            if (frame is null) { return true; }
            if (frame.Settings.Delivery is not WorldFrameDelivery delivery || !proof.Names(frame: delivery) || !proof.CoversWhole(frame: delivery)) { return false; }
            if (entry.Far is not { } product) { return true; }
            if (!WorldRoutedScene.CanOverlayProduct(frame)) { return false; }
            foreach (var window in entry.Windows.Values) {
                if (!window.DrawsProduct(frame, product)) { return false; }
            }
            return true;
        }
    }

    private bool m_bindingFrame;

    private bool FrameShared(SessionFeed feed) =>
        FrameShared(ref feed.FrameSharedAt, ref feed.FrameShared, feed, infinity: null);

    private bool FrameShared(ref long at, ref bool shared, SessionFeed? feed, InfinityEntry? infinity) {
        // A capture can ask about its own availability while it fits views. Only the outer verdict may publish.
        if (m_bindingFrame || at == m_frameSerial) { return shared; }
        m_bindingFrame = true;
        try {
            shared = feed is not null ? CoversDrawnFrames(feed) : CoversInfinityFrames(infinity!);
            at = m_frameSerial;
            return shared;
        } finally {
            m_bindingFrame = false;
        }
    }
    // Whether the proofs a routed feed draws under cover every frame its residency may draw this frame: the feed's own,
    // from its first delivery for a window joined to its world's endpoint or its own world's frame, from the start of
    // the run of content-sharing proofs for a home view drawn for an audience; and, for a scene shared with other
    // sessions, the feed's and its lead's, from the delivery each proved this scene identity.
    private bool CoversDrawnFrames(SessionFeed feed) {
        feed.JudgedShare = null;
        feed.JudgedLead = null;
        feed.JudgedFrame = default;
        feed.JudgedPacked = default;
        if (SharedProofOf(feed: feed) is not { } share) { return Refuse(reason: "no proof"); }
        feed.JudgedShare = share;
        var lead = ((feed.SharedLead is { } led) ? SharedProofOf(feed: led) : null);
        if ((feed.SharedLead is not null) && (lead is null)) { return Refuse(reason: "no lead proof"); }
        feed.JudgedLead = lead;
        if (DrawnResidencyOf(feed: feed) is not { } residency) { return Refuse(reason: "no residency"); }
        if (m_hasFrameContext) { _ = residency.HostFrame(context: in m_frameContext); }
        feed.DoorRefusal = null;
        feed.JudgedFrame = Judge(frame: residency.CapturedFrame);
        if (!feed.JudgedFrame.Covered) { return false; }
        feed.JudgedPacked = Judge(frame: residency.PackedFrame);
        if (!feed.JudgedPacked.Covered) {
            // The captured frame may be drawn and the one the tables hold may not: the view stays withheld, and the
            // residency, which no withheld view prepares, owes the preparation that packs the captured frame in its place.
            // The next verdict judges what that preparation packed before any view records it.
            residency.RefusePackedFrame();
        }
        return feed.JudgedPacked.Covered;

        bool Refuse(string reason) {
            feed.DoorRefusal = reason;
            return false;
        }
        FrameJudgement Judge(SdfFrame? frame) {
            if (frame is null) { return new FrameJudgement(Judged: true, Present: false, Covered: true); }
            var delivery = (frame.Settings.Delivery as WorldFrameDelivery);
            // A frame is drawn only from the deliveries a proof it is judged by is about: the feed's own stream, or a
            // shared scene's lead's.
            var covered = ((lead is { } scene)
                ? ((share.Names(frame: delivery) || scene.Names(frame: delivery)) && share.Covers(frame: delivery) && scene.Covers(frame: delivery))
                : (share.Names(frame: delivery) && share.CoversWhole(frame: delivery)));
            return ((delivery is null)
                ? new FrameJudgement(Judged: true, Present: true, Covered: covered)
                : new FrameJudgement(Judged: true, Present: true, Covered: covered, Stamped: true, Stream: delivery.Stream,
                    Generation: delivery.Generation, First: delivery.First, Last: delivery.Last, Revision: delivery.Revision, Lags: delivery.Lags));
        }
    }
    // One drawable frame as the frame door judged it: whether it was judged (the door stops at the first frame it
    // refuses), whether the residency held one, its stamp's values as they stood (WorldFrameDelivery), and the verdict.
    private readonly record struct FrameJudgement(bool Judged, bool Present, bool Covered, bool Stamped = false, ulong Stream = 0UL,
        long Generation = 0L, ulong First = 0UL, ulong Last = 0UL, long Revision = 0L, bool Lags = false) {
        public void Describe(StringBuilder builder, string name) {
            _ = builder.Append(value: ' ').Append(value: name).Append(value: '=');
            if (!Judged) { _ = builder.Append(value: "unjudged"); return; }
            if (!Present) { _ = builder.Append(value: "none"); return; }
            if (Stamped) {
                _ = builder.Append(provider: CultureInfo.InvariantCulture, handler: $"stream:{Stream},gen:{Generation},ticks:{First}..{Last},rev:{Revision}");
                if (Lags) { _ = builder.Append(value: ",lag"); }
            } else {
                _ = builder.Append(value: "unstamped");
            }
            _ = builder.Append(value: (Covered ? ",covered" : ",refused"));
        }
    }
    private static void DescribeShare(StringBuilder builder, string name, WorldSceneShare share) => _ = builder.Append(
        provider: CultureInfo.InvariantCulture,
        handler: $" {name}=stream:{share.Stream},gen:{share.Generation},timeline:{((share.Timeline is { } timeline) ? timeline.ToString(provider: CultureInfo.InvariantCulture) : "none")},ticks:{share.Start.Tick}..{((share.End is { } end) ? end.ToString(provider: CultureInfo.InvariantCulture) : "open")},from:{share.Start.Record}/{share.Start.Own},content-from:{share.ContentStart.Tick}@{share.ContentStart.Record}/{share.ContentStart.Own},shares:{(share.SharesAuthority ? "authority" : (share.SharesContent ? "content" : "none"))}"
    );
    /// <summary>Reads back the frame door's last verdict on a session-sourced screen's shared residency: the frame it was
    /// taken on, the proof and any shared scene's lead proof it judged against (stream, generation, timeline, range, and the
    /// records of its stream and of the fan-out it holds from), and each frame the residency may draw (<c>frame</c>,
    /// captured this frame, and <c>packed</c>, the one its tables hold) with its stamp (stream, generation, first and last
    /// tick, image revision and the lag mark) and whether the proofs covered
    /// it. A session that draws a residency of its own is not judged by the door and reads <c>own</c>, or <c>far</c> for a
    /// window drawing its world's far product and <c>far-waits</c> for one waiting on the store for it.</summary>
    /// <param name="index">The engine screen-surface index.</param>
    /// <returns>The readout, or <see langword="null"/> when the index carries no session projection.</returns>
    public string? DescribeFrameDoor(int index) {
        if (!m_slots.TryGetValue(key: index, value: out var slot) || (slot.Session is not { } feed)) { return null; }
        if (!feed.Home && (feed.Route.Window is null)) {
            return feed.FarDraw switch {
                FarWindow.Product => "door=far",
                FarWindow.Waits => "door=far-waits",
                _ => "door=own",
            };
        }
        if (feed.FrameSharedAt < 0L) { return "door=unjudged"; }
        var builder = new StringBuilder();
        _ = builder.Append(provider: CultureInfo.InvariantCulture, handler: $"door={(feed.FrameShared ? "covered" : "refused")}@frame:{feed.FrameSharedAt}");
        if (feed.DoorRefusal is { } refusal) { _ = builder.Append(value: '(').Append(value: refusal).Append(value: ')'); }
        if (feed.JudgedShare is { } share) { DescribeShare(builder: builder, name: "proof", share: share); }
        if (feed.JudgedLead is { } lead) { DescribeShare(builder: builder, name: "lead", share: lead); }
        if (feed.DoorRefusal is null) {
            feed.JudgedFrame.Describe(builder: builder, name: "frame");
            feed.JudgedPacked.Describe(builder: builder, name: "packed");
        }
        return builder.ToString();
    }
    // The residency a routed feed's views draw from: the World's own for a home view, its window's scene's otherwise,
    // made here when its views have not resolved it yet; null while there is none to draw.
    private SdfWorldResidency? DrawnResidencyOf(SessionFeed feed) {
        if ((ViewHost is not { IsReleased: false } host) || (m_viewPipelines is null)) { return null; }
        if (feed.Home) { return host; }
        if ((feed.Route.Window is not { } window) || (Presenter is not { } presenter) || !presenter.Presents(scene: window.Scene)) { return null; }
        var residency = RoutedResidencyOf(host: host, scene: window.Scene);
        return (residency.IsReleased ? null : residency);
    }
    // Visits every session and layer a view is seen through, from the leaf up.
    private static void WalkRoute(SessionFeed? feed, InfinityEntry? infinity, in DeliveryLatch latch, List<DeliverySpan>? spans, ref bool available) {
        for (var current = feed; current is not null; current = current.ParentFeed) {
            Visit(access: current.Route.Access, available: ref available, latch: in latch, mirror: current.Mirror, spans: spans);
            if (current.ParentInfinity is { } parent) {
                Visit(access: parent.Access, available: ref available, latch: in latch, mirror: parent.Hosted?.Mirror, spans: spans);
            }
        }
        if (infinity is not null) {
            Visit(access: infinity.Access, available: ref available, latch: in latch, mirror: infinity.Hosted?.Mirror, spans: spans);
        }
    }
    private static void Visit(WorldViewerAccess access, WorldSessionMirror? mirror, in DeliveryLatch latch, List<DeliverySpan>? spans, ref bool available) {
        var span = access.Span;
        var mirrorSpan = mirror?.DeliverySpan;

        available &= (
            (access.Level != WorldSessionAccess.None) &&
            latch.IsCurrent(span: span) &&
            ((mirrorSpan is null) || latch.IsCurrent(span: mirrorSpan))
        );
        if (spans is null) {
            return;
        }
        spans.Add(item: span);
        if (mirrorSpan is not null) {
            spans.Add(item: mirrorSpan);
        }
    }
    // What a viewer's own residency may render: the install side of its access.
    //
    // Invariant: a residency that renders a session's mirror for its viewer holds nothing delivered under wider access
    // than the viewer has now. Mirror is the widest access the mirror's current content may have been delivered under
    // (a delivery seen between two settles is charged to the wider of the two), and Source the widest the residency's
    // frame source holds, which only grows while the source lives. The binder enforces it in two places: the settle
    // (SettleSessionRoutes) releases a source whose content is wider than an available viewer's access now, with the
    // residency and every job it submitted, so nothing they finish installs into what the viewer reads; and the one
    // door that makes a source (SessionResidencyOf, InfinityResidencyOf) makes none while the mirror holds wider content,
    // so the next one is made only from a delivery received under the narrower access. A viewer that may see nothing
    // keeps its source: nothing renders it then, and it is judged again when access returns.
    //
    // A source that composes its world's far product (SdfFarProduct) holds that world's whole static scene, whatever the
    // viewer's mirror holds, so it is charged as content delivered under Everything (ChargeOf): none is made for a viewer
    // its authority does not prove is handed the whole scene, and the settle releases one the moment its viewer's access
    // narrows. This is the door every far product passes to be drawn for a viewer, sky layer and window alike.
    private sealed class ContentAccess(WorldSessionMirror mirror, WorldSessionAccess level) {
        private DeliveryMark m_seen = DeliveryMark.Of(mirror: mirror);
        private WorldSessionAccess m_settled = level;

        public WorldSessionAccess Mirror { get; private set; } = level;
        public WorldSessionAccess Source { get; private set; }

        // Settles the frame's access; true when the source must go.
        public bool Settle(WorldSessionMirror delivered, WorldSessionAccess access, bool holdsSource) {
            var seen = DeliveryMark.Of(mirror: delivered);

            if (seen != m_seen) {
                // A delivery inside one span may have been made under the wider of the two settles' access. A span that
                // moved (a cut, a close, a new stream) withdrew the mirror and primed it again under the stream's access
                // then, so what it holds now was delivered under the narrower access this settle reads.
                Mirror = (((m_settled > access) && !seen.MovedSpan(earlier: m_seen)) ? m_settled : access);
                m_seen = seen;
            }
            m_settled = access;
            if (!holdsSource) {
                Source = WorldSessionAccess.None;
                return false;
            }
            if (Mirror > Source) { Source = Mirror; }
            return ((access != WorldSessionAccess.None) && (access < Source));
        }
        // Whether a source may be made now for a viewer with this access, one composing a far product (product) or the
        // mirror.
        public bool MayMake(WorldSessionAccess access, bool product) => (ChargeOf(product: product) <= access);
        public void Made(bool product) => Source = ChargeOf(product: product);

        private WorldSessionAccess ChargeOf(bool product) => (product ? WorldSessionAccess.Everything : Mirror);
    }
    // A mirror's deliveries so far: the definitions, snapshots and state deliveries it applied, one of which moves with
    // every delivery, and the span its ingress holds.
    private readonly record struct DeliveryMark(long Definitions, long Snapshots, long States, ulong Stream, long Generation, bool Closed) {
        public static DeliveryMark Of(WorldSessionMirror mirror) {
            var span = mirror.Span;
            var applied = mirror.DeliveryWork;

            return new(Definitions: applied.Definitions, Snapshots: applied.Snapshots, States: applied.States, Stream: span.Stream, Generation: span.Generation, Closed: span.Closed);
        }
        // Whether the mirror's span moved since an earlier mark: its stream, its generation or its close.
        public bool MovedSpan(DeliveryMark earlier) => (Stream != earlier.Stream) || (Generation != earlier.Generation) || (Closed != earlier.Closed);
    }
    // A new session's route and a new infinity layer's access, settled from their observation as they are made, so a
    // view resolved before the next frame settles them reads the access they start with.
    private static WorldSessionRoute SettledRoute(WorldObservationAdmission? observation) {
        var route = new WorldSessionRoute();

        _ = route.SettleAccess(access: AccessOf(observation: observation), admission: observation?.Token);
        return route;
    }
    private static WorldViewerAccess SettledAccess(WorldObservedSession? hosted, WorldSessionAccess ownerAccess) {
        var access = new WorldViewerAccess();

        _ = access.Settle(admission: hosted?.Observation?.Token, level: InheritedAccess(hosted, ownerAccess));
        return access;
    }
    private static WorldSessionAccess InheritedAccess(WorldObservedSession? hosted, WorldSessionAccess ownerAccess) =>
        LayerAccessOf(hosted) is var access && access < ownerAccess ? access : ownerAccess;
    // An infinity layer with no hosted session shows its own world's sky, which no session gates.
    private static WorldSessionAccess LayerAccessOf(WorldObservedSession? hosted) => ((hosted is null)
        ? WorldSessionAccess.Everything
        : AccessOf(observation: hosted.Observation));
    // The access an observation gives its viewer now: everything its world holds, what it discloses, or nothing.
    private static WorldSessionAccess AccessOf(WorldObservationAdmission? observation) => ((observation is not { Ended: false, CanObserve: true })
        ? WorldSessionAccess.None
        : ((observation.Proof is { SharesAuthority: true })
            ? WorldSessionAccess.Everything
            : WorldSessionAccess.Disclosed));
    // Whether a viewer with this access may be shown its world's far product, or have one named or built from what it is
    // delivered: only one its authority proves is handed the world's whole scene, since the product holds every static
    // placement of the world, which a session handed less may not be shown. A viewer handed less draws its world as its
    // own session delivers it, as any view does.
    private static bool SeesWhole(WorldSessionAccess access) => (access == WorldSessionAccess.Everything);
}
