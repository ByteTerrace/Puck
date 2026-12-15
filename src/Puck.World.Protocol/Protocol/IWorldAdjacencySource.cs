using System.Numerics;
using Puck.Abstractions.Gpu;
using Puck.Maths;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>
/// The runtime counterpart to <see cref="IWorldNeighbourResolver"/>: <see cref="IWorldNeighbourResolver"/> proves an
/// adjacency envelope once at document-load time. This seam reads the neighbour's published ground and entity
/// content. <c>Puck.World.Server</c> (a
/// body's contact resolution) and <c>Puck.World</c>'s render composition both consume the ONE resolution an
/// implementation produces, so a border's geometry and the ground a body stands on can never disagree.
/// </summary>
/// <remarks>Injected, never resolved by reaching into a sibling instance directly (<c>WorldServer.Adjacencies</c>
/// exposes the latest published projections) — the composition root's implementation is expected to reach
/// the neighbour over the SAME wire-shaped path an ordinary session screen already observes a destination through
/// (<c>WorldServer.AttachSink</c>), so the answer is data that could equally have arrived over a real network
/// connection, never a same-process shortcut into the neighbour's live server objects.</remarks>
public interface IWorldAdjacencySource {
    /// <summary>Acquires the current coherent projection image. The reader releases it after its last entity read.</summary>
    WorldAdjacencyRead Visuals();
}

/// <summary>A reader's hold on the projections and their entity images.</summary>
public readonly struct WorldAdjacencyRead : IDisposable {
    // Copies of a hold share its lifetime. Each independent Retain opens its own slot.
    // Slots belong to one image and have a new odd generation on every use, so disposing
    // an old copy cannot release a later reader. Only a new peak reader count grows the list.
    private sealed class Slot {
        public long Generation;
        public Slot? Next;
    }
    private sealed class Image(IReadOnlyList<WorldAdjacencyProjection> projections, Action? release) {
        public readonly IReadOnlyList<WorldAdjacencyProjection> Projections = projections;
        public readonly Action? Release = release;
        public readonly Lock Gate = new();
        public Slot? Spare;
        public int Readers;
    }
    private readonly Image m_image;
    private readonly Slot m_slot;
    private readonly long m_generation;

    /// <summary>Creates the first hold on a projection image, with an optional action returning its storage.</summary>
    /// <param name="projections">The direct and corner projections that share this publication.</param>
    /// <param name="release">Returns storage after the last reader releases it.</param>
    public WorldAdjacencyRead(IReadOnlyList<WorldAdjacencyProjection> projections, Action? release = null)
        : this(new Image(projections, release)) { }

    // Before publication or under the image gate.
    private WorldAdjacencyRead(Image image) {
        m_image = image;
        m_slot = image.Spare ?? new Slot();
        image.Spare = m_slot.Next;
        m_slot.Next = null;
        m_generation = ++m_slot.Generation;
        image.Readers++;
    }

    private Image Held => m_slot is not null && Volatile.Read(ref m_slot.Generation) == m_generation
        ? m_image : throw new ObjectDisposedException(nameof(WorldAdjacencyRead));

    /// <summary>Gets the projections while this hold is open.</summary>
    public IReadOnlyList<WorldAdjacencyProjection> Projections => Held.Projections;

    /// <summary>Gets a separate hold while the caller still owns this one.</summary>
    public WorldAdjacencyRead Retain() {
        lock (Held.Gate) { return new(Held); }
    }

    /// <summary>Reads the published neighbour for one authored adjacency.</summary>
    /// <param name="adjacencyName">The authored adjacency name.</param>
    /// <returns>The neighbour from this image, or null when its link is closed.</returns>
    public IWorldAdjacencyNeighbour? Find(string adjacencyName) {
        var projections = Projections;
        for (var index = 0; index < projections.Count; index++) {
            var projection = projections[index];
            if (projection.Direct && string.Equals(projection.Name, adjacencyName, StringComparison.Ordinal)) {
                return projection.Neighbour;
            }
        }
        return null;
    }

    /// <summary>Releases this reader's hold and returns the image when the last hold closes.</summary>
    public void Dispose() {
        if (m_image is null) { return; }
        lock (m_image.Gate) {
            if (m_slot.Generation != m_generation) { return; }
            Volatile.Write(ref m_slot.Generation, m_generation + 1);
            m_slot.Next = m_image.Spare;
            m_image.Spare = m_slot;
            if (--m_image.Readers != 0) { return; }
        }
        m_image.Release?.Invoke();
    }
}
/// <summary>One neighbour-to-source mapping stage.</summary>
/// <param name="Neighbour">The counterpart face's frame, in the neighbour's own coordinates.</param>
/// <param name="Source">The source face's frame, in the coordinates this stage's input is expressed in.</param>
/// <param name="OverlapDepth">The compiler-derived overlap depth for this stage.</param>
/// <param name="OwnershipThreshold">The threshold <see cref="Source"/> hands ownership over at
/// (<see cref="WorldAdjacencyPolicy.OwnershipThreshold"/>), derived from the document that authors it. Contact's
/// lateral aperture expands by it exactly as <see cref="WorldAdjacencyRegion.Sweep(WorldFaceFrame, Puck.Maths.FixedVector3, Puck.Maths.FixedVector3, FixedQ4816)"/>'s does, so no point ownership
/// claims is outside every contact band.</param>
public readonly record struct WorldAdjacencyFramePair(WorldFaceFrame Neighbour, WorldFaceFrame Source, FixedQ4816 OverlapDepth, FixedQ4816 OwnershipThreshold);
/// <summary>One direct or compiler-derived corner projection.</summary>
public sealed record WorldAdjacencyProjection(string Name, IWorldAdjacencyNeighbour Neighbour, IReadOnlyList<WorldAdjacencyFramePair> Path, FixedQ4816 OverlapDepth, bool Direct);
/// <summary>
/// One resolved adjacent authority: its delivered definition, per-tick entity image, and counterpart frame. A Server-side contact resolver additionally narrows to
/// <c>IWorldAdjacencyNeighbourContact</c> for the compiled solid field this project cannot name.
/// </summary>
public interface IWorldAdjacencyNeighbour {
    /// <summary>Gets the authority identity this link settled on: the identity stamped on the first delivered image
    /// it exposed, kept across observation replacements for the authored link's lifetime so a neighbour cannot claim
    /// another identity per image. Cross-authority
    /// settlement (<c>WorldCrossAuthoritySettlement</c>) reads it.</summary>
    string Authority { get; }
    /// <summary>Gets the neighbour's live delivered definition.</summary>
    WorldDefinition Definition { get; }
    /// <summary>Gets the monotonic delivery counter behind <see cref="Definition"/> — the render composition's own
    /// rebuild-watch component, so a live neighbour edit is reflected exactly like a local one.</summary>
    int DefinitionRevision { get; }
    /// <summary>Gets the counterpart face's own derived frame, in the NEIGHBOUR's own local coordinate space — the
    /// SAME per-revision derivation (<see cref="WorldFaceCatalog"/>) the portal trigger, the arrival isometry, and
    /// rendering all read for this face.</summary>
    WorldFaceFrame CounterpartFrame { get; }
    /// <summary>The latest delivered simulation tick.</summary>
    ulong SnapshotTick { get; }
    /// <summary>The delivered entity-set/palette revision.</summary>
    int SnapshotRevision { get; }
    /// <summary>The presentation fraction through the delivered snapshot interval, derived from that neighbour's
    /// own clock rather than the observing world's tick rate.</summary>
    /// <param name="clock">The observing frame's clock.</param>
    /// <returns>The fraction through the pinned interval.</returns>
    float Fraction(Puck.World.Client.WorldPresentationClock clock);
    /// <summary>The maximum addressable entity slots in the delivered image.</summary>
    int EntityCapacity { get; }

    /// <summary>Whether a delivered entity slot is active.</summary>
    bool IsEntityActive(int index);
    /// <summary>Gets the active entity slots, those <see cref="IsEntityActive"/> answers for, in ascending order, so a
    /// reader that visits each active entity never asks every slot of <see cref="EntityCapacity"/>. The default asks
    /// every slot.</summary>
    IReadOnlyList<int> ActiveEntities {
        get {
            var active = new List<int>();

            for (var index = 0; (index < EntityCapacity); index++) {
                if (IsEntityActive(index: index)) { active.Add(item: index); }
            }

            return active;
        }
    }
    /// <summary>Collects the entity slots whose delivered entry (its activity, address, pose epoch, placement, endpoints,
    /// color, look, rig, collider or contact) changed since a cursor last committed, through the link's journal across
    /// the images it published, so a reader keeps what it derived from the rest. The caller commits the cursor once it
    /// has consumed the runs, on the one thread it reads it from.</summary>
    /// <param name="cursor">The reader's cursor.</param>
    /// <param name="into">The runs of slots, cleared first.</param>
    /// <returns><see langword="true"/> when every slot may have changed: the first collection, another link, a window
    /// the journal no longer holds, or a neighbour that keeps no journal, as the default does.</returns>
    bool CollectEntityChanges(GpuRowCursor cursor, GpuUploadRuns into) {
        ArgumentNullException.ThrowIfNull(argument: cursor);

        return cursor.Collect(force: true, into: into, reader: null, revision: 0L, rows: EntityCapacity, table: this, through: 0L);
    }
    /// <summary>The durable address of a delivered entity slot.</summary>
    WorldEntityAddress EntityAddress(int index);
    /// <summary>The pose epoch of a delivered entity slot: it moves each time the entity becomes active or teleports,
    /// the two discontinuities a snapshot declares, so a presentation that follows the pose cuts there.</summary>
    int PoseEpoch(int index);
    /// <summary>Gets the authored placement identity from the same delivered entity image as its pose, or null
    /// for a body without a placement.</summary>
    string? PlacementId(int index);
    Vector3 PreviousPosition(int index);
    Quaternion PreviousOrientation(int index);
    Vector3 CurrentPosition(int index);
    Quaternion CurrentOrientation(int index);
    Vector3 BodyColor(int index);
    WorldLook Look(int index);
    /// <summary>The attachment cases the delivered entity's look composes it with (<see cref="EntitySnapshot.Wears"/>):
    /// one case index per choice of the look, -1 for none; empty for a look with no choices, or from a neighbour that
    /// delivers none, whose bodies wear their look's creation alone.</summary>
    ReadOnlySpan<short> Wears(int index) => default;
    /// <summary>The authored collider currently worn by the delivered entity, or null for a volumeless kit.</summary>
    FixedWorldCollider? Collider(int index);
    /// <summary>The authored dynamic-body contact mode worn by the delivered entity.</summary>
    WorldBodyContactMode BodyContact(int index);
}
