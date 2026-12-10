using System.Numerics;
using Puck.Abstractions.Gpu;
using Puck.Physics.Motion;
using Puck.World.Protocol;

namespace Puck.World.Client;

/// <summary>
/// A session view's <see cref="IWorldStampSource"/>: the destination's <see cref="WorldSessionMirror"/> read as the
/// world a <see cref="WorldCreationInstances"/> roots its stamps on. A body's pose is the mirror's presented one
/// (<see cref="WorldSessionMirror.PresentedPosition"/>), the pose a camera following the body reads too, so a stamp riding a
/// body stays on it.
/// </summary>
public sealed class WorldSessionStampSource : IWorldStampSource {
    private WorldSessionMirror m_mirror;

    internal void FollowMirror(WorldSessionMirror mirror) {
        m_mirror = mirror;
        m_presented.Clear();
        m_presentedRevision = -1;
        m_alpha = float.NaN;
        m_newMirror = true;
    }

    private bool m_newMirror;

    /// <summary>Initializes a new instance of the <see cref="WorldSessionStampSource"/> class.</summary>
    /// <param name="mirror">The destination's mirror.</param>
    /// <exception cref="ArgumentNullException"><paramref name="mirror"/> is <see langword="null"/>.</exception>
    public WorldSessionStampSource(WorldSessionMirror mirror) {
        ArgumentNullException.ThrowIfNull(argument: mirror);

        m_mirror = mirror;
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
    public float? SolidScale(string placementId) => m_mirror.SolidScale(placementId: placementId);

    /// <summary>Gets what answers <see cref="StaticField"/>: the destination's presentation query field as its scene last
    /// adopted it (<see cref="WorldSessionSceneEmitter.QueryField"/>). <see langword="null"/>, the default, answers
    /// none.</summary>
    public Func<WorldQueryField?>? Field { get; init; }
    /// <inheritdoc/>
    /// <remarks>The destination's presentation query field (<see cref="Field"/>); without one an effector finds no ground
    /// to plant on and holds its authored pose.</remarks>
    public WorldQueryField? StaticField => Field?.Invoke();

    /// <inheritdoc/>
    public WorldEntityAddress EntityAddress(int index) => m_mirror.Address(index: index);
    /// <inheritdoc/>
    public FixedWorldCollider? Collider(int index) => m_mirror.Collider(index: index);
    /// <inheritdoc/>
    public BodyFacts Facts(int index) => m_mirror.Facts(index: index);
    /// <inheritdoc/>
    public bool IsActive(int index) => m_mirror.IsActive(index: index);
    /// <inheritdoc/>
    public void CopyActiveBodies(List<int> bodies) => m_mirror.CopyActiveBodies(bodies: bodies);

    // The source's body journal: its frames, its place in the mirror's delivery journal, the runs and moving bodies one
    // frame reads, and the interpolation alpha the last frame closed at.
    private readonly GpuChangedRows m_bodyChanges = new(stableRows: true);
    private readonly GpuRowCursor m_deliveries = new();
    private readonly GpuUploadRuns m_delivered = new(capacity: GpuRegion.MaxCopyRuns);
    private readonly List<int> m_moving = [];
    private float m_alpha = float.NaN;
    // The bodies a seat presented at its own pose at the presented-pose revision this journal last read.
    private readonly List<int> m_presented = [];
    private int m_presentedRevision;

    /// <inheritdoc/>
    /// <remarks>A journal frame names the bodies the mirror's deliveries changed since the last frame
    /// (<see cref="WorldSessionMirror.CollectBodyChanges"/>), and, when the interpolation alpha moved, every body whose
    /// two endpoints differ (<see cref="WorldSessionMirror.CopyMovingBodies"/>), since its interpolated pose moved with
    /// it.</remarks>
    public GpuRowChanges BodyChanges => m_bodyChanges.Reader;
    /// <inheritdoc/>
    public int EntityCapacity => m_mirror.EntityCapacity;
    /// <inheritdoc/>
    /// <remarks>Reading it closes a journal frame over whatever moved since the last read, so the first consumer of a
    /// frame publishes the changes and the rest read the same serial while nothing moves between them.</remarks>
    public long BodyChangesSerial {
        get {
            var whole = m_mirror.CollectBodyChanges(cursor: m_deliveries, into: m_delivered) || m_newMirror;
            m_newMirror = false;
            var alpha = m_mirror.InterpolationAlpha;

            m_deliveries.Commit();
            m_moving.Clear();
            if (BitConverter.SingleToInt32Bits(value: alpha) != BitConverter.SingleToInt32Bits(value: m_alpha)) {
                m_alpha = alpha;
                m_mirror.CopyMovingBodies(bodies: m_moving);
            }
            // A body a seat presents at its own pose moves on the seat's clock, so a set or withdrawn pose owes its row,
            // the bodies presented before the change as well as after it.
            if (m_mirror.PresentedPoseRevision != m_presentedRevision) {
                m_presentedRevision = m_mirror.PresentedPoseRevision;
                m_moving.AddRange(collection: m_presented);
                m_presented.Clear();
                m_mirror.CopyPresentedPoseBodies(bodies: m_presented);
                m_moving.AddRange(collection: m_presented);
            }
            if (whole || (m_delivered.Count > 0) || (m_moving.Count > 0)) {
                m_bodyChanges.Begin(everything: whole, rows: EntityCapacity);
                if (!whole) {
                    for (var run = 0; (run < m_delivered.Count); run++) {
                        m_bodyChanges.Owe(count: m_delivered.Length(index: run), start: m_delivered.Start(index: run));
                    }
                    foreach (var index in m_moving) {
                        m_bodyChanges.Owe(count: 1, start: index);
                    }
                }
            }

            return m_bodyChanges.Serial;
        }
    }
    /// <inheritdoc/>
    public WorldLook Look(int index) => m_mirror.Look(index: index);
    /// <inheritdoc/>
    public ReadOnlySpan<short> Wears(int index) => m_mirror.Wears(index: index);
    /// <inheritdoc/>
    public int WearsRevision => m_mirror.WearsRevision;
    /// <inheritdoc/>
    public Quaternion Orientation(int index) => m_mirror.PresentedOrientation(index: index);
    /// <inheritdoc/>
    public string? PlacementId(int index) => m_mirror.PlacementId(index: index);
    /// <inheritdoc/>
    public int PoseEpoch(int index) => m_mirror.PoseEpoch(index: index);

    /// <inheritdoc/>
    public WorldPoseCarries Carries => m_mirror.Carries;

    /// <inheritdoc/>
    public Vector3 Position(int index) => m_mirror.PresentedPosition(index: index);
    /// <inheritdoc/>
    public bool TryInhabitantBody(string placementId, out int index) => m_mirror.TryInhabitantBody(
        index: out index,
        placementId: placementId
    );
    /// <inheritdoc/>
    public bool TryCellBody(string row, string? key, out int index) => m_mirror.TryCellBody(
        index: out index,
        key: key,
        row: row
    );
}
