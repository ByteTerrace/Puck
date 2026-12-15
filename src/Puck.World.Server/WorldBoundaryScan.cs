using System.Diagnostics;
using System.Runtime.InteropServices;

using Puck.Abstractions.Collections;
using Puck.Abstractions.Jobs;
using Puck.Hosting.Jobs;
using Puck.Maths;
using Puck.World.Server;

namespace Puck.World;

/// <summary>Selects the bodies an instance's boundary scan (its seam and portal faces, <c>WorldInstanceHost</c>'s
/// <c>ScanInstanceBoundaries</c>) visits on a tick, the bodies whose answer at a face can differ from the one the last
/// scan gave, and observes its portal faces for them.</summary>
/// <remarks><para>A face's answer for a body is a function of the body's swept segment (its previous and current scan
/// origins), whether it can travel, the face, the instance's portal latches and refusals, the seats a queued crossing
/// holds and the body's retained arrival border. A body whose segment and travel stand, that holds no latch, refusal,
/// pending continuum or arrival border, and that the last scan found past no face (neither inside nor crossed) answers
/// outside every face again, which changes nothing, so the scan passes it by. A body at rest beyond a face answers
/// crossed on every scan, which the crossing hold (<c>HeldCrossingSeats</c>) relies on, so a body found past a face is
/// visited on the next scan too.</para>
/// <para>Every body is visited after anything else an answer reads may have moved: a new definition (its faces) or
/// population, a capacity change, a tick at or before the last scanned one (a rewind, a seek back, a first scan), and a
/// hold released since the last scan. A forward jump (several steps between scans, a restore ahead) needs none: what it
/// moved is compared slot by slot, and a restored latch or border selects its body. The portal scan adds its own: a door that opened or closed and an arrival
/// latch seeded since. The selection reads each slot's travel and segment once, so a tick costs a pass over the slots
/// and a face test only for the bodies selected.</para>
/// <para>The selection, the seam sweep and the portal observation run in fixed partitions of
/// <see cref="PartitionSeats"/> consecutive seats, forked as <see cref="JobClass.Tick"/> jobs, whichever thread runs
/// one. The invariant: the selection, the seam hits, the arrival borders, the latches and the entry edges a scan leaves
/// are the same at any worker count, and the same as one thread scanning face by face and seat by seat. What enforces
/// it: a partition reads the population, the bodies, the latches and the arrival borders, which nothing writes while it
/// runs, and writes only its own seats' slots (of the selection, of <see cref="Candidates"/>) and its own record: the
/// borders its sweep released and its latch changes (<see cref="WorldPortalOccupancy.Changes"/>), each a view that
/// answers its reads of its own seats, the bodies it found past a face and its entry edges. The join merges the records
/// face by face, each partition's in seat order, which is the serial scan's order, and only then do the borders and the
/// occupancy change.</para></remarks>
internal sealed class WorldBoundaryScan {
    /// <summary>The seats one scan partition holds: a run of this many consecutive seats.</summary>
    public const int PartitionSeats = 32;
    // How many jobs a fork hands out per worker, so a slow job leaves others to balance against.
    private const int JobsPerWorker = 2;

    private FixedVector3[] m_from = [];
    private FixedVector3[] m_to = [];
    private bool[] m_traveller = [];
    private int[] m_seats = [];
    private int m_count;
    private int[] m_all = [];
    private readonly MarkedIndexSet m_found = new();
    private readonly HashSet<int> m_held = [];
    private List<WorldAdjacencyFaceHit>?[] m_candidates = [];
    private object? m_definition;
    private object? m_population;
    private ulong m_tick;
    private long m_closures = -1;

    // The partitions by ordinal, kept from scan to scan, and the ones the fork in progress runs, in ascending order.
    private ScanPartition?[] m_partitions = [];
    private readonly List<ScanPartition> m_forked = [];
    private ScanRun? m_run;
    // What the fork in progress reads: the scanned instance, whether the selection visits every body and whether any
    // arrival border is retained, or the faces observed and the seats observed at them.
    private WorldInstance? m_instance;
    private bool m_every;
    private bool m_borders;
    private IReadOnlyList<PortalFaceView> m_faces = [];
    private WorldOwnershipFace[] m_ownershipFaces = [];
    private IReadOnlyDictionary<int, ulong>? m_seamHeld;
    private int[] m_observed = [];
    // The entry edges the latest observation found, in face then seat order.
    private readonly List<PortalFire> m_fires = [];

    /// <summary>One portal face a scan observes: its placement and face names, its aperture, and whether its door stands
    /// closed this tick.</summary>
    /// <param name="PlacementId">The face's owning placement id.</param>
    /// <param name="FaceName">The declared face name.</param>
    /// <param name="Aperture">The face's enterable region.</param>
    /// <param name="Closed">Whether the face's door stands closed.</param>
    public readonly record struct PortalFaceView(string PlacementId, string FaceName, WorldFaceAperture Aperture, bool Closed);
    /// <summary>One entry edge a portal observation found: a body whose latch at a face fired.</summary>
    /// <param name="Face">The face's place in the observed faces.</param>
    /// <param name="Seat">The body's index.</param>
    /// <param name="Mirrored">Whether the face's destination refused the body for good and it has not stood clear since.</param>
    /// <param name="Crossing">The body's swept segment against the face.</param>
    public readonly record struct PortalFire(int Face, int Seat, bool Mirrored, WorldFaceCrossing Crossing);

    /// <summary>Gets the bodies <see cref="Select"/> chose, in ascending order.</summary>
    public ReadOnlySpan<int> Seats => m_seats.AsSpan(start: 0, length: m_count);
    /// <summary>The seats held for this scan only, refilled from the live transfer queues before selection.
    /// Kept separate from the previous scan's seats so a release selects the body again.</summary>
    public Dictionary<int, ulong> CrossingHolds { get; } = [];
    /// <summary>Gets the seam sweep's per-body hits, reused across scans; the scan clears the entries it filled.</summary>
    public List<WorldAdjacencyFaceHit>?[] Candidates => m_candidates;

    /// <summary>Chooses the bodies this tick's scan visits and forgets which ones the last scan found past a face.</summary>
    /// <param name="instance">The scanned instance.</param>
    /// <param name="jobs">The pool the selection's partitions fork across, or <see langword="null"/> to run them on the
    /// calling thread; the selection is the same either way.</param>
    /// <returns><see langword="true"/> when every body is visited.</returns>
    public bool Select(WorldInstance instance, JobPool? jobs) {
        var held = CrossingHolds;
        var server = instance.Server;
        var population = server.Population;
        var capacity = population.Capacity;
        var tick = instance.CompletedTicks;
        var released = false;

        foreach (var seat in m_held) { released |= !held.ContainsKey(key: seat); }
        var all = (released || !ReferenceEquals(objA: m_definition, objB: server.Configuration) || !ReferenceEquals(objA: m_population, objB: population) ||
            (m_traveller.Length != capacity) || (tick <= m_tick));

        if (m_traveller.Length != capacity) {
            m_from = new FixedVector3[capacity];
            m_to = new FixedVector3[capacity];
            m_traveller = new bool[capacity];
            m_seats = new int[capacity];
            m_candidates = new List<WorldAdjacencyFaceHit>?[capacity];
        }

        // Each partition writes its seats' slots and, from its first seat on, the seats it chose; the join closes the
        // gaps, partitions in ascending order.
        var partitions = PartitionRuns.Count(count: capacity, run: PartitionSeats);

        m_forked.Clear();
        for (var ordinal = 0; (ordinal < partitions); ordinal++) {
            var partition = PartitionOf(ordinal: ordinal, partitions: partitions);
            var (start, end) = PartitionRuns.Of(count: capacity, partition: ordinal, run: PartitionSeats);

            partition.Start = start;
            partition.Count = (end - start);
            m_forked.Add(item: partition);
        }
        m_instance = instance;
        m_every = all;
        m_borders = (server.TransferArrivalBorders != 0);
        try {
            Fork(jobs: jobs, phase: ScanPhase.Select);
        } finally {
            m_instance = null;
        }
        m_count = 0;
        foreach (var partition in m_forked) {
            m_seats.AsSpan(start: partition.Start, length: partition.Picked).CopyTo(destination: m_seats.AsSpan(start: m_count));
            m_count += partition.Picked;
        }
        m_found.Clear();
        m_held.Clear();
        foreach (var (seat, _) in held) { _ = m_held.Add(item: seat); }
        m_definition = server.Configuration;
        m_population = population;
        m_tick = tick;

        return all;
    }
    /// <summary>Gets every body of a population of <paramref name="capacity"/> slots, in ascending order: what the
    /// portal scan visits when a door moved or an arrival latch was seeded since the last scan.</summary>
    /// <param name="capacity">The population's capacity.</param>
    /// <returns>The slots 0 through <paramref name="capacity"/> less one.</returns>
    public ReadOnlySpan<int> All(int capacity) {
        if (m_all.Length < capacity) {
            var all = new int[capacity];
            for (var seat = 0; (seat < capacity); seat++) { all[seat] = seat; }
            m_all = all;
        }
        return m_all.AsSpan(start: 0, length: capacity);
    }
    /// <summary>Observes every portal face for the bodies this scan visits: moves the instance's latches, marks the
    /// bodies found inside or past a face for the next scan, and hands back the entry edges, face by face and within a
    /// face seat by seat, however many workers observed them.</summary>
    /// <param name="instance">The scanned instance, whose population and latches are read.</param>
    /// <param name="faces">The portal faces, in the document's order.</param>
    /// <param name="every">Whether every body is observed (<see cref="All"/>) rather than the ones
    /// <see cref="Select"/> chose.</param>
    /// <param name="jobs">The pool the observation's partitions fork across, or <see langword="null"/> to run them on
    /// the calling thread; the result is the same either way.</param>
    /// <returns>The entry edges, valid until the next observation.</returns>
    public ReadOnlySpan<PortalFire> ObservePortals(WorldInstance instance, IReadOnlyList<PortalFaceView> faces, bool every, JobPool? jobs) {
        m_fires.Clear();
        if (faces.Count == 0) {
            return [];
        }

        var capacity = instance.Server.Population.Capacity;
        var occupancy = instance.PortalOccupancy;

        if (every) { _ = All(capacity: capacity); }
        CutObserved(capacity: capacity, count: (every ? capacity : m_count), seats: (every ? m_all : m_seats));
        foreach (var partition in m_forked) {
            partition.Occupancy.Begin(occupancy: occupancy);
            partition.Found.Clear();
            partition.Fires.Clear();
        }
        m_instance = instance;
        m_faces = faces;
        try {
            Fork(jobs: jobs, phase: ScanPhase.Observe);
        } finally {
            m_instance = null;
            m_faces = [];
        }

        // The join: face by face, each partition's latch changes and entry edges, in seat order.
        foreach (var partition in m_forked) {
            partition.ChangePlace = 0;
            partition.FirePlace = 0;
        }
        for (var face = 0; (face < faces.Count); face++) {
            foreach (var partition in m_forked) {
                partition.ChangePlace = occupancy.Apply(changes: partition.Occupancy, from: partition.ChangePlace, tag: face);
                while ((partition.FirePlace < partition.Fires.Count) && (partition.Fires[partition.FirePlace].Face == face)) {
                    m_fires.Add(item: partition.Fires[partition.FirePlace++]);
                }
            }
        }
        foreach (var partition in m_forked) {
            foreach (var seat in partition.Found) { Found(seat: seat); }
        }
        return CollectionsMarshal.AsSpan(list: m_fires);
    }
    /// <summary>Collects every ownership face the steps of the bodies <see cref="Select"/> chose crossed into
    /// <see cref="Candidates"/>, as <c>WorldAdjacencyOwnership.Sweep</c> does for them, and releases the arrival borders
    /// the sweep finds stepped past, face by face and within a face seat by seat, however many workers swept them.</summary>
    /// <param name="instance">The scanned instance.</param>
    /// <param name="held">The seats a queued or in-flight crossing holds, which the sweep passes by.</param>
    /// <param name="jobs">The pool the sweep's partitions fork across, or <see langword="null"/> to run them on the
    /// calling thread; the result is the same either way.</param>
    public void SweepSeams(WorldInstance instance, IReadOnlyDictionary<int, ulong> held, JobPool? jobs) {
        var server = instance.Server;

        if (server.Definition.Adjacencies is not { Count: > 0 }) {
            return;
        }
        m_ownershipFaces = WorldAdjacencyPolicy.OwnershipFaces(definition: server.Definition);
        CutObserved(capacity: server.Population.Capacity, count: m_count, seats: m_seats);
        foreach (var partition in m_forked) { partition.Borders.Begin(server: server); }
        m_instance = instance;
        m_seamHeld = held;
        try {
            Fork(jobs: jobs, phase: ScanPhase.Seams);
        } finally {
            m_instance = null;
            m_seamHeld = null;
        }

        // The join: face by face, each partition's border releases, in seat order.
        foreach (var partition in m_forked) { partition.ReleasePlace = 0; }
        for (var face = 0; (face < m_ownershipFaces.Length); face++) {
            foreach (var partition in m_forked) {
                var releases = partition.Borders.Record;

                while ((partition.ReleasePlace < releases.Count) && (releases[partition.ReleasePlace].Tag == face)) {
                    var (_, seat, border) = releases[partition.ReleasePlace++];

                    _ = server.ClearTransferArrivalBorder(bodyIndex: seat, expectedBorder: border);
                }
            }
        }
        m_ownershipFaces = [];
    }
    /// <summary>Reports whether a door opened or closed since the last scan, and records the closures' revision.</summary>
    /// <param name="revision">The population's portal closures' revision (<see cref="WorldPortalClosures.Revision"/>).</param>
    /// <returns><see langword="true"/> when the revision moved since the last scan read it.</returns>
    public bool ClosuresMoved(long revision) {
        var moved = (revision != m_closures);
        m_closures = revision;
        return moved;
    }
    /// <summary>Records that a body answered inside or crossed at a face, so the next scan visits it.</summary>
    /// <param name="seat">The body's index.</param>
    public void Found(int seat) => _ = m_found.Add(index: seat);

    private ScanPartition PartitionOf(int ordinal, int partitions) {
        if (m_partitions.Length < partitions) { Array.Resize(array: ref m_partitions, newSize: partitions); }
        return (m_partitions[ordinal] ??= new ScanPartition());
    }
    // Cuts ascending seats into the partitions their seats fall in, each partition's seats one run of them, as the fork's
    // partitions; the partitions read the seats from the array.
    private void CutObserved(int[] seats, int count, int capacity) {
        var partitions = PartitionRuns.Count(count: capacity, run: PartitionSeats);
        var current = default(ScanPartition);
        var currentOrdinal = -1;

        m_observed = seats;
        m_forked.Clear();
        for (var at = 0; (at < count); at++) {
            var ordinal = (seats[at] / PartitionSeats);

            if (ordinal != currentOrdinal) {
                if (ordinal < currentOrdinal) {
                    throw new InvalidOperationException(message: "a boundary scan's seats are not in ascending order.");
                }
                current = PartitionOf(ordinal: ordinal, partitions: partitions);
                current.Start = at;
                current.Count = 0;
                currentOrdinal = ordinal;
                m_forked.Add(item: current);
            }
            current!.Count++;
        }
    }
    // One fork of a phase over the partitions, cut into a few jobs by their measured weights; with no pool, a serial one,
    // or partitions too light to pay for a second job, every partition runs here in order. Either way each partition
    // runs once and writes only what it owns.
    private void Fork(JobPool? jobs, ScanPhase phase) {
        if (m_forked.Count == 0) {
            return;
        }

        var run = (m_run ??= new ScanRun(owner: this));

        run.Phase = phase;
        WorldTickWork.Process.Add(amount: m_forked.Count, kind: WorldTickWork.ScanPartitions);
        if ((jobs is null) || jobs.Serial || (run.PlanByCost(jobs: (jobs.Workers.Count * JobsPerWorker)) <= 1)) {
            run.Jobs.Whole(partitions: m_forked.Count);
            run.Run(partition: 0);
            WorldTickWork.Process.Add(amount: 1L, kind: WorldTickWork.ScanSerial);
        } else {
            jobs.Fork(body: run, jobClass: JobClass.Tick, partitions: run.Jobs.Count);

            var seats = 0L;

            foreach (var partition in m_forked) { seats += partition.Count; }
            WorldTickWork.Process.Add(amount: 1L, kind: WorldTickWork.ScanForks);
            WorldTickWork.Process.Add(amount: seats, kind: WorldTickWork.ScanForkedSeats);
        }
    }
    // One partition's share of the selection: whether each of its seats is visited, from what the seat's body, latches,
    // continuum and arrival border show now and what the last scan saw of it.
    private void SelectPartition(ScanPartition partition) {
        var instance = m_instance!;
        var server = instance.Server;
        var population = server.Population;
        var occupancy = instance.PortalOccupancy;
        var picked = 0;

        for (var seat = partition.Start; (seat < (partition.Start + partition.Count)); seat++) {
            var traveller = WorldAdjacencyOwnership.TryTraveller(body: out var body, index: seat, population: population);
            var (from, to) = (traveller ? (body!.FixedPreviousPosition, body.FixedPosition) : default);
            var visit = (m_every || (traveller != m_traveller[seat]) || (from != m_from[seat]) || (to != m_to[seat]) ||
                m_found.Contains(index: seat) || occupancy.Holds(seat: seat) || occupancy.HoldsRefusal(seat: seat) ||
                (traveller && (body!.PendingContinuum is not null)) || (m_borders && server.TryTransferArrivalBorder(bodyIndex: seat, border: out _)));

            m_traveller[seat] = traveller;
            m_from[seat] = from;
            m_to[seat] = to;
            if (visit) { m_seats[(partition.Start + picked++)] = seat; }
        }
        partition.Picked = picked;
    }
    // One partition's share of the seam sweep: every ownership face, in order, against each of its seats, in order, the
    // arrival borders read through the partition's own view of them.
    private void SweepPartition(ScanPartition partition) {
        var population = m_instance!.Server.Population;
        var seats = m_observed.AsSpan(start: partition.Start, length: partition.Count);

        for (var face = 0; (face < m_ownershipFaces.Length); face++) {
            WorldAdjacencyOwnership.SweepFace(borders: partition.Borders, candidates: m_candidates, face: in m_ownershipFaces[face], held: m_seamHeld,
                pendingOnly: false, population: population, seats: seats, tag: face);
        }
    }
    // One partition's share of the portal observation: every face, in order, against each of its seats, in order.
    private void ObservePartition(ScanPartition partition) {
        var population = m_instance!.Server.Population;
        var seats = m_observed.AsSpan(start: partition.Start, length: partition.Count);

        for (var face = 0; (face < m_faces.Count); face++) {
            ObservePortalFace(face: face, faces: m_faces, partition: partition, population: population, seats: seats);
        }
    }
    // One portal face against a partition's seats. The face's geometry is the shared per-revision derivation
    // (WorldFaceCatalog), the same frame rendering draws and arrival maps through, so a rotated or shape-offset door
    // triggers exactly where it is drawn. The region test sweeps the segment from the body's previous scan origin
    // (WorldBody.FixedPreviousPosition) to its current one, so no speed, rate, or motion program can tunnel a body
    // through a face between two samples.
    //
    // A body whose segment's bounds miss the face's bounds grown by the segment (WorldFaceAperture.Box.Reaches) can
    // neither end inside the face nor cross it, so it takes the outside observation without the region test, and only a
    // body that holds a latch somewhere is observed at all: the scan costs a bounds compare per body and face, and a
    // region test only near a face. A door standing closed reads every body as outside it, so a body that stands in it
    // when it closes keeps the side it is on and a body walking into it meets the frame alone. A body the face's
    // destination refused for good asks again only once it has stood a body's radius clear of the face, so one walk into
    // the glass is one attempt however often its origin crosses the region's edge; until then the face is a mirror for
    // it. A latched body is always among the seats observed.
    private static void ObservePortalFace(ScanPartition partition, int face, ReadOnlySpan<int> seats, WorldPopulation population, IReadOnlyList<PortalFaceView> faces) {
        var view = faces[face];
        var (placementId, faceName, aperture) = (view.PlacementId, view.FaceName, view.Aperture);
        var bounds = ((aperture is WorldFaceAperture.Box box) ? box.Bounds : FixedAabb.Everywhere);
        var occupancy = partition.Occupancy;

        if (view.Closed) {
            foreach (var seat in seats) {
                if (occupancy.Holds(seat: seat)) {
                    _ = occupancy.Observe(crossed: false, faceName: faceName, inside: false, placementId: placementId, seat: seat, tag: face);
                }
            }
            return;
        }
        foreach (var seat in seats) {
            if (!WorldAdjacencyOwnership.TryTraveller(body: out var body, index: seat, population: population)) {
                occupancy.Forget(faceName: faceName, placementId: placementId, seat: seat, tag: face);
                occupancy.Release(faceName: faceName, placementId: placementId, seat: seat, tag: face);
                continue;
            }

            var from = body.FixedPreviousPosition;
            var to = body.FixedPosition;
            var mirrored = false;

            if (occupancy.IsRefused(faceName: faceName, placementId: placementId, seat: seat)) {
                if (bounds.Grow(margin: body.BroadphaseRadius).Contains(point: to)) {
                    mirrored = true;
                } else {
                    occupancy.Release(faceName: faceName, placementId: placementId, seat: seat, tag: face);
                }
            }
            if (!WorldFaceAperture.Box.Reaches(bounds: in bounds, from: in from, to: in to)) {
                if (occupancy.Holds(seat: seat)) {
                    _ = occupancy.Observe(crossed: false, faceName: faceName, inside: false, placementId: placementId, seat: seat, tag: face);
                }
                continue;
            }

            var crossing = WorldFaceRegion.Sweep(aperture: aperture, from: from, to: to);

            if (crossing.Inside || crossing.Crossed) { partition.Found.Add(item: seat); }
            if (occupancy.Observe(crossed: crossing.Crossed, faceName: faceName, inside: crossing.Inside, placementId: placementId, seat: seat, tag: face)) {
                partition.Fires.Add(item: new PortalFire(Crossing: crossing, Face: face, Mirrored: mirrored, Seat: seat));
            }
        }
    }

    // The partitioned phases of a scan.
    private enum ScanPhase : byte {
        Select,
        Seams,
        Observe,
    }
    // A partition's view of the instance's arrival borders: the authority's own, less the ones the partition's sweep
    // released, which it records, tagged by face, for the join to release in the order one thread sweeping would. The
    // authority's borders are only read while the partitions run.
    private sealed class BorderReleases : WorldAdjacencyOwnership.IArrivalBorders {
        private WorldServer? m_server;
        private readonly HashSet<int> m_released = [];

        public readonly List<(int Tag, int Seat, string Border)> Record = [];

        public void Begin(WorldServer server) {
            m_server = server;
            m_released.Clear();
            Record.Clear();
        }
        public bool TryBorder(int seat, out string border) {
            if (m_released.Contains(item: seat)) {
                border = string.Empty;
                return false;
            }
            return m_server!.TryTransferArrivalBorder(bodyIndex: seat, border: out border);
        }
        public void Release(int seat, string border, int tag) {
            if (m_released.Add(item: seat)) { Record.Add(item: (tag, seat, border)); }
        }
    }
    // One partition's share of a scan: its run of the phase's seats (the seats themselves for the selection, a run of
    // the observed seats for the observation), and what it records. Kept from scan to scan, so a warm scan allocates
    // nothing.
    private sealed class ScanPartition {
        public int Start;
        public int Count;
        // The seats the selection chose, written from the partition's first seat on.
        public int Picked;
        public readonly BorderReleases Borders = new();
        public readonly WorldPortalOccupancy.Changes Occupancy = new();
        public readonly List<int> Found = [];
        public readonly List<PortalFire> Fires = [];
        // Where the join has merged the partition's records to.
        public int ReleasePlace;
        public int ChangePlace;
        public int FirePlace;
        // The Stopwatch ticks the partition's latest run of each phase took: the weight the next fork cuts its jobs by. A
        // scheduling reading only.
        public long SelectTicks;
        public long SeamTicks;
        public long ObserveTicks;

        public ref long Ticks(ScanPhase phase) {
            switch (phase) {
                case ScanPhase.Select:
                    return ref SelectTicks;
                case ScanPhase.Seams:
                    return ref SeamTicks;
                default:
                    return ref ObserveTicks;
            }
        }
    }
    // The work of one fork: which phase runs, and the jobs it hands out.
    private sealed class ScanRun(WorldBoundaryScan owner) : IJobPartitions {
        public ScanPhase Phase;
        public readonly PartitionJobs Jobs = new();

        public void Run(int partition) {
            var partitions = owner.m_forked;

            for (var at = Jobs.Start(job: partition); (at < Jobs.End(job: partition)); at++) {
                var scan = partitions[at];
                var started = Stopwatch.GetTimestamp();

                switch (Phase) {
                    case ScanPhase.Select:
                        owner.SelectPartition(partition: scan);
                        break;
                    case ScanPhase.Seams:
                        owner.SweepPartition(partition: scan);
                        break;
                    default:
                        owner.ObservePartition(partition: scan);
                        break;
                }
                scan.Ticks(phase: Phase) = (Stopwatch.GetTimestamp() - started);
            }
        }
        // Cuts the fork's partitions into jobs by each one's latest measured run of the phase; answers how many.
        public int PlanByCost(int jobs) {
            var partitions = owner.m_forked;
            var weights = Jobs.Weights(partitions: partitions.Count);

            for (var at = 0; (at < partitions.Count); at++) { weights[at] = partitions[at].Ticks(phase: Phase); }
            return Jobs.Cut(jobs: jobs, partitions: partitions.Count);
        }
    }
}
