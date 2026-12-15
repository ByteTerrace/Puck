using System.Numerics;
using Puck.Abstractions.Gpu;
using Puck.Physics.Motion;
using Puck.World.Protocol;

namespace Puck.World.Client;

/// <summary>
/// A session view's <see cref="IWorldStampSource"/>: the destination's <see cref="WorldSessionMirror"/> read as the
/// world a <see cref="WorldCreationInstances"/> roots its stamps on. A body's pose is the mirror's presented one: the pose a
/// seat presents it at (<see cref="WorldSessionMirror.TryPresentedPose"/>) when one does, else its delivered endpoints
/// blended by the delivery's interpolation alpha, the pose a camera following the body reads too, so a stamp riding a body
/// stays on it.
/// </summary>
/// <remarks>The mirror is written by its delivering thread (the destination's step thread, or a remote stream's socket
/// task) while a presentation reads it, so a read per body and per property of the live mirror can compose one frame from
/// two deliveries. Every body this source answers for in a frame is read instead from one coherent copy of the mirror's
/// body table, taken as the frame opens (<see cref="Present"/>, through
/// <see cref="WorldSessionMirror.CaptureBodyImage"/>) with the alpha its endpoints are blended by, so a frame's poses,
/// activity, looks, cases, facts and inhabitants all come from one delivery. The body journal
/// (<see cref="BodyChanges"/>) names the bodies that copy changed from the one before, every moving body while the alpha
/// moves, and the bodies a seat's presented pose moved. The copy replaced by a frame is kept one frame more before it is
/// released, so a reader still finishing the frame before reads what it began with.</remarks>
public sealed class WorldSessionStampSource : IWorldStampSource {
    private WorldSessionMirror m_mirror;
    // The body image the frame reads, its blend alpha, and the image the frame before read, released at the next frame.
    private WorldSessionMirror.BodyImage? m_image;
    private WorldSessionMirror.BodyImage? m_retired;
    private float m_alpha = float.NaN;
    // The highest extent of any image read: the source's slot count, which never shrinks, so a body that left past a
    // shorter image's extent is still a row of the journal.
    private int m_capacity;
    // The bodies m_image leaves moving (its endpoints differ), found once per image.
    private readonly List<int> m_imageMoving = [];
    private WorldSessionMirror.BodyImage? m_movingOf;
    // The mirror's delivered-cases revision as the last frame opened, and this source's own, which moves with it a frame
    // later at most: a reader that composes cases asks again only once the image it reads them from may carry new ones.
    private int m_mirrorWearsRevision;
    private int m_wearsRevision;
    // Whether a scene opens this source's frames (Present), so a read of the journal's serial opens none itself.
    private bool m_driven;
    private bool m_newMirror;
    // The lowest active inhabitant of each placement in the image the frame reads, built at the first question.
    private readonly Lock m_inhabitantGate = new();
    private readonly Dictionary<string, int> m_inhabitants = new(comparer: StringComparer.Ordinal);
    private WorldSessionMirror.BodyImage? m_inhabitantsOf;

    internal void FollowMirror(WorldSessionMirror mirror) {
        m_mirror = mirror;
        m_presentedBodies.Clear();
        m_presentedRevision = -1;
        m_alpha = float.NaN;
        m_newMirror = true;
        // Another mirror's image is no base for this one's (its publication and journal numbers mean nothing here).
        m_retired?.Release();
        m_retired = m_image;
        m_image = null;
        m_movingOf = null;
        m_mirrorWearsRevision = mirror.WearsRevision;
        m_wearsRevision++;
    }

    /// <summary>Initializes a new instance of the <see cref="WorldSessionStampSource"/> class.</summary>
    /// <param name="mirror">The destination's mirror.</param>
    /// <exception cref="ArgumentNullException"><paramref name="mirror"/> is <see langword="null"/>.</exception>
    public WorldSessionStampSource(WorldSessionMirror mirror) {
        ArgumentNullException.ThrowIfNull(argument: mirror);

        m_mirror = mirror;
        m_mirrorWearsRevision = mirror.WearsRevision;
    }

    /// <summary>Gets or sets what answers <see cref="SeatGuess"/>: the presenting client's guess for the world this source
    /// presents (<see cref="WorldClient.SeatGuessAt"/>), set only for the scene a seat may be presented in; a session
    /// screen's source leaves it <see langword="null"/> and offers none.</summary>
    public Func<IWorldSeatGuess?>? Guess { get; set; }
    /// <inheritdoc/>
    public IWorldSeatGuess? SeatGuess => Guess?.Invoke();
    /// <inheritdoc/>
    public WorldDefinition Definition => m_mirror.Definition;
    /// <inheritdoc/>
    public WorldStateMirror StateMirror => m_mirror.FollowState();

    /// <inheritdoc/>
    public float? SolidScale(string placementId) => m_mirror.SolidScale(placementId: placementId, alpha: Alpha);

    /// <summary>Gets what answers <see cref="StaticField"/>: the destination's presentation query field as its scene last
    /// adopted it (<see cref="WorldSessionSceneEmitter.QueryField"/>). <see langword="null"/>, the default, answers
    /// none.</summary>
    public Func<WorldFieldRead>? Field { get; init; }
    /// <inheritdoc/>
    /// <remarks>The destination's presentation query field (<see cref="Field"/>); without one an effector finds no ground
    /// to plant on and holds its authored pose.</remarks>
    public WorldFieldRead StaticField => Field?.Invoke() ?? default;

    /// <summary>Opens a frame: takes the mirror's latest complete body image, the one every body read answers from until
    /// the next frame opens, and the alpha its endpoints are blended by, and closes a journal frame over what moved since
    /// the last one opened. A scene opens one as it prepares each frame, on the thread that presents it, and from then on
    /// only it opens this source's frames; a source no one opens frames on opens one each time its journal's serial is
    /// read, and before its first body read.</summary>
    /// <param name="clock">The host clock for this frame, or null for a complete offline image.</param>
    public void Present(WorldPresentationClock? clock = null) {
        m_driven = true;
        Open(clock);
    }
    private void Open(WorldPresentationClock? clock = null) {
        // The cases revision first: the image captured after it carries at least the cases it counts.
        var mirrorWears = m_mirror.WearsRevision;
        var held = m_image;
        var image = m_mirror.CaptureBodyImage(previous: held);
        var whole = m_newMirror;

        m_newMirror = false;
        if (!ReferenceEquals(objA: image, objB: held)) {
            // An image captured over none, or over another authority's, can differ at every slot.
            whole |= image.Changed.IsDefault;
            m_capacity = Math.Max(val1: m_capacity, val2: image.Extent);
            m_retired?.Release();
            m_retired = held;
            Volatile.Write(location: ref m_image, value: image);
        }
        // The cases the mirror delivered by the revision read before the capture are in the image now, so a reader
        // asked again reads them.
        if (mirrorWears != m_mirrorWearsRevision) {
            m_mirrorWearsRevision = mirrorWears;
            m_wearsRevision++;
        }

        var alpha = clock is null ? 1f : image.Fraction(clock);

        m_moving.Clear();
        if (BitConverter.SingleToInt32Bits(value: alpha) != BitConverter.SingleToInt32Bits(value: m_alpha)) {
            Volatile.Write(location: ref m_alpha, value: alpha);
            m_moving.AddRange(collection: MovingOf(image: image));
        }
        // A body a seat presents at its own pose moves on the seat's clock, so a set or withdrawn pose owes its row,
        // the bodies presented before the change as well as after it.
        if (m_mirror.PresentedPoseRevision != m_presentedRevision) {
            m_presentedRevision = m_mirror.PresentedPoseRevision;
            m_moving.AddRange(collection: m_presentedBodies);
            m_presentedBodies.Clear();
            m_mirror.CopyPresentedPoseBodies(bodies: m_presentedBodies);
            m_moving.AddRange(collection: m_presentedBodies);
        }

        var changed = ((!ReferenceEquals(objA: image, objB: held) && !image.Changed.IsDefault) ? image.Changed : []);

        if (whole || (changed.Length > 0) || (m_moving.Count > 0)) {
            m_bodyChanges.Begin(everything: whole, rows: m_capacity);
            if (!whole) {
                foreach (var index in changed) {
                    m_bodyChanges.Owe(count: 1, start: index);
                }
                foreach (var index in m_moving) {
                    if (index < m_capacity) { m_bodyChanges.Owe(count: 1, start: index); }
                }
            }
        }
    }
    // The bodies an image leaves moving, whose interpolated pose moves with the alpha: found once an image.
    private List<int> MovingOf(WorldSessionMirror.BodyImage image) {
        if (ReferenceEquals(objA: m_movingOf, objB: image)) {
            return m_imageMoving;
        }

        m_imageMoving.Clear();
        foreach (var index in image.Active) {
            ref readonly var body = ref image.Entry(index: index, expectedVersion: image.Version);

            if ((body.PreviousPosition != body.CurrentPosition) || (body.PreviousOrientation != body.CurrentOrientation)) {
                m_imageMoving.Add(item: index);
            }
        }
        m_movingOf = image;

        return m_imageMoving;
    }
    // The image the frame reads; one is taken here only before any frame opened.
    private WorldSessionMirror.BodyImage Image {
        get {
            if (Volatile.Read(location: ref m_image) is { } image) {
                return image;
            }
            lock (m_inhabitantGate) {
                if (m_image is null) { Open(); }

                return m_image!;
            }
        }
    }
    // The body a slot holds in the frame's image, or false for a slot past its extent.
    private bool TryBody(int index, out WorldSessionMirror.Body body) {
        var image = Image;

        if (((uint)index) >= ((uint)image.Extent)) {
            body = default;

            return false;
        }
        body = image.Entry(index: index, expectedVersion: image.Version);

        return true;
    }

    /// <inheritdoc/>
    public WorldEntityAddress EntityAddress(int index) => (TryBody(index: index, body: out var body)
        ? body.Address
        : new WorldEntityAddress(Authority: Image.Authority, Index: index, Generation: 0));
    /// <inheritdoc/>
    public FixedWorldCollider? Collider(int index) => (TryBody(index: index, body: out var body) ? body.Collider : null);
    /// <inheritdoc/>
    public BodyFacts Facts(int index) => (TryBody(index: index, body: out var body) ? body.Facts : default);
    /// <inheritdoc/>
    public bool IsActive(int index) => (TryBody(index: index, body: out var body) && body.Active);
    /// <inheritdoc/>
    public void CopyActiveBodies(List<int> bodies) {
        ArgumentNullException.ThrowIfNull(argument: bodies);

        foreach (var index in Image.Active) {
            bodies.Add(item: index);
        }
    }

    // The source's body journal: its frames, the bodies one frame owes for its alpha or a seat's presented pose, and the
    // bodies a seat presented at its own pose at the presented-pose revision this journal last read.
    private readonly GpuChangedRows m_bodyChanges = new(stableRows: true);
    private readonly List<int> m_moving = [];
    private readonly List<int> m_presentedBodies = [];
    private int m_presentedRevision;

    /// <inheritdoc/>
    /// <remarks>A journal frame names the bodies whose slot in the frame's image differs from the frame before's
    /// (<see cref="WorldSessionMirror.BodyImage.Changed"/>), and, when the interpolation alpha moved, every body whose two
    /// endpoints differ, since its interpolated pose moved with it.</remarks>
    public GpuRowChanges BodyChanges => m_bodyChanges.Reader;
    /// <inheritdoc/>
    public int EntityCapacity => Math.Max(val1: m_capacity, val2: Image.Extent);
    /// <inheritdoc/>
    /// <remarks>On a source a scene opens frames on (<see cref="Present"/>) every consumer of a frame reads that frame's
    /// serial. On any other, reading it opens a frame over whatever moved since the last read, so the first consumer of a
    /// frame publishes the changes and the rest read the same serial while nothing moves between them.</remarks>
    public long BodyChangesSerial {
        get {
            if (!m_driven) { Open(); }

            return m_bodyChanges.Serial;
        }
    }
    /// <inheritdoc/>
    public WorldLook Look(int index) => (TryBody(index: index, body: out var body)
        ? body.Look
        : WorldDefinitionRows.ResolveLook(index: 0, rows: Image.Definition.Looks));
    /// <inheritdoc/>
    public ReadOnlySpan<short> Wears(int index) => (TryBody(index: index, body: out var body) ? body.Wears.Span : []);
    /// <inheritdoc/>
    public int WearsRevision => m_wearsRevision;
    /// <inheritdoc/>
    public Quaternion Orientation(int index) {
        if (m_mirror.TryPresentedPose(index: index, pose: out var shown)) {
            return shown.Orientation;
        }

        return (TryBody(index: index, body: out var body)
            ? WorldPoseInterpolation.Orientation(alpha: Alpha, current: body.CurrentOrientation, previous: body.PreviousOrientation)
            : Quaternion.Identity);
    }
    /// <inheritdoc/>
    public string? PlacementId(int index) => (TryBody(index: index, body: out var body) ? body.PlacementId : null);
    /// <inheritdoc/>
    public int PoseEpoch(int index) => (TryBody(index: index, body: out var body) ? body.PoseEpoch : 0);

    /// <inheritdoc/>
    public WorldBodyTravel? Travel(int index) =>
        !m_mirror.TryPresentedPose(index, out _) && TryBody(index, out var body) && body.Active
            ? body.Travel.At(body.CurrentPosition - body.PreviousPosition, Alpha)
            : null;

    /// <inheritdoc/>
    public WorldPoseCarries Carries => m_mirror.Carries;

    /// <inheritdoc/>
    public Vector3 Position(int index) {
        if (m_mirror.TryPresentedPose(index: index, pose: out var shown)) {
            return shown.Position;
        }

        return (TryBody(index: index, body: out var body)
            ? WorldPoseInterpolation.Position(alpha: Alpha, current: body.CurrentPosition, previous: body.PreviousPosition)
            : Vector3.Zero);
    }
    // The alpha the frame's image is blended by: read with the image, so the frame's every pose blends alike.
    private float Alpha {
        get {
            _ = Image;
            var alpha = Volatile.Read(location: ref m_alpha);

            return (float.IsNaN(f: alpha) ? 1f : alpha);
        }
    }
    /// <inheritdoc/>
    /// <remarks>The lowest active body the frame's image names as the placement's inhabitant.</remarks>
    public bool TryInhabitantBody(string placementId, out int index) {
        ArgumentNullException.ThrowIfNull(argument: placementId);

        var image = Image;

        lock (m_inhabitantGate) {
            if (!ReferenceEquals(objA: m_inhabitantsOf, objB: image)) {
                m_inhabitants.Clear();
                foreach (var slot in image.Active) {
                    if (image.Entry(index: slot, expectedVersion: image.Version).PlacementId is { } inhabited) {
                        _ = m_inhabitants.TryAdd(key: inhabited, value: slot);
                    }
                }
                m_inhabitantsOf = image;
            }

            if (m_inhabitants.TryGetValue(key: placementId, value: out index)) {
                return true;
            }
        }

        index = -1;

        return false;
    }
    /// <inheritdoc/>
    public bool TryCellBody(string row, string? key, out int index) => m_mirror.TryCellBody(
        index: out index,
        key: key,
        row: row
    );
}
