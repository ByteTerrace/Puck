using Puck.Abstractions.Memory;
namespace Puck.World;

/// <summary>
/// One instance's portal-crossing latch: per <c>(placement, face, seat)</c>, whether that body was inside the face's
/// enterable region at the previous scan. A crossing fires on the EDGE into the region, so a body standing in a
/// doorway does not re-fire every step.
/// </summary>
/// <remarks>The latch keys on the region's own point test, never on the swept result: a body that passes fully
/// through in one step ends outside, fires once, and does not latch — so a repeat tunnelling crossing fires again
/// exactly like a repeat walk-through would. Only inside rows are retained; an outside scan removes its row.
/// <para>A scan observes every face for every body, and almost every observation is of a body outside a face it never
/// entered. Each seat's count of inside rows answers that case without hashing the row's key, so a scan pays a set
/// operation only for the seats that hold a latch. The count changes only where the set does, in
/// <see cref="Add"/> and <see cref="Remove"/>.</para></remarks>
public sealed class WorldPortalOccupancy {
    private readonly HashSet<(string PlacementId, string FaceName, int Seat)> m_inside = [];
    // The bodies a destination refused at a face, held from it until they stand clear. Host-side retry state: a
    // checkpoint carries none, so a restored body may ask once more.
    private readonly HashSet<(string PlacementId, string FaceName, int Seat)> m_refused = [];
    // The inside rows and the refusals each seat holds, indexed by seat; a seat past the end holds none.
    private int[] m_seatRows = [];
    private int[] m_seatRefusals = [];

    /// <summary>Captures every inside row in ordinal placement/face/seat order. Snapshot order depends on membership,
    /// never on the set's freed slots or whether the same membership was restored from a checkpoint.</summary>
    public IReadOnlyList<(string PlacementId, string FaceName, int Seat)> Capture() {
        var rows = m_inside.ToArray();
        Array.Sort(rows, static (left, right) => {
            var order = StringComparer.Ordinal.Compare(left.PlacementId, right.PlacementId);
            if (order != 0) { return order; }
            order = StringComparer.Ordinal.Compare(left.FaceName, right.FaceName);
            return order != 0 ? order : left.Seat.CompareTo(right.Seat);
        });
        return rows;
    }
    /// <summary>Drops a body's latch at one face, so its next scan re-arms. An inactive seat carries no stale state
    /// forward: a seat that leaves mid-transit and later rejoins the same slot re-arms rather than firing on its
    /// very first step back.</summary>
    /// <param name="placementId">The face's owning placement id.</param>
    /// <param name="faceName">The declared face name.</param>
    /// <param name="seat">The local seat index.</param>
    public void Forget(string placementId, string faceName, int seat) {
        if (Holds(seat: seat)) { _ = Remove(key: (placementId, faceName, seat)); }
    }
    /// <summary>Reports whether a body is currently latched inside a face's region.</summary>
    /// <param name="placementId">The face's owning placement id.</param>
    /// <param name="faceName">The declared face name.</param>
    /// <param name="seat">The local seat index.</param>
    /// <returns><see langword="true"/> when the body is latched inside.</returns>
    public bool IsInside(string placementId, string faceName, int seat) =>
        (Holds(seat: seat) && m_inside.Contains(item: (placementId, faceName, seat)));
    /// <summary>Reports whether a body holds a latch at any face, which a scan reads before it observes the faces
    /// the body cannot be near: a body that holds none has nothing an outside observation would change.</summary>
    /// <param name="seat">The local seat index.</param>
    /// <returns><see langword="true"/> when the body is latched inside some face.</returns>
    public bool Holds(int seat) => (((uint)seat < (uint)m_seatRows.Length) && (m_seatRows[seat] != 0));
    /// <summary>Records a scan's result for one body at one face and reports whether that face fires.</summary>
    /// <param name="placementId">The face's owning placement id.</param>
    /// <param name="faceName">The declared face name.</param>
    /// <param name="seat">The local seat index.</param>
    /// <param name="inside">Whether the body's current origin lies in the region.</param>
    /// <param name="crossed">Whether the body's swept segment met the region at all.</param>
    /// <returns><see langword="true"/> when this scan is an entry edge.</returns>
    public bool Observe(string placementId, string faceName, int seat, bool inside, bool crossed) {
        // Outside is absence. Observing an unrelated face must not retain a row for every traveller/face pair.
        var wasInside = (inside
            ? !Add(key: (placementId, faceName, seat))
            : (Holds(seat: seat) && Remove(key: (placementId, faceName, seat))));
        return !wasInside && crossed;
    }
    /// <summary>Restores every latched row from a previously captured set, replacing whatever this instance already
    /// holds.</summary>
    public void Restore(IReadOnlyList<(string PlacementId, string FaceName, int Seat)> rows) {
        ArgumentNullException.ThrowIfNull(argument: rows);

        m_inside.Clear();
        m_refused.Clear();
        Array.Clear(array: m_seatRows);
        Array.Clear(array: m_seatRefusals);

        foreach (var row in rows) {
            _ = Add(key: (row.PlacementId, row.FaceName, row.Seat));
        }
    }
    /// <summary>Latches a body as already inside a face's region without firing it — what an ARRIVING traveler owes
    /// the door it lands at. Without it, a mapped pair whose isometry sets a traveler down on its counterpart's own
    /// threshold reads as a fresh entry edge and bounces the traveler straight back.</summary>
    /// <param name="placementId">The face's owning placement id.</param>
    /// <param name="faceName">The declared face name.</param>
    /// <param name="seat">The local seat index.</param>
    public void SeedInside(string placementId, string faceName, int seat) =>
        _ = Add(key: (placementId, faceName, seat));
    /// <summary>Holds a body from a face whose destination refused it for good, until the scan sees it stand clear of the
    /// face and calls <see cref="Release"/>: a body pressed against the glass crosses the region's edge back and forth,
    /// and each entry would otherwise ask the destination again.</summary>
    /// <param name="placementId">The face's owning placement id.</param>
    /// <param name="faceName">The declared face name.</param>
    /// <param name="seat">The body's index.</param>
    public void Refuse(string placementId, string faceName, int seat) {
        if (!m_refused.Add(item: (placementId, faceName, seat)) || (seat < 0)) { return; }
        ArrayCapacity.EnsureLength(array: ref m_seatRefusals, required: (seat + 1));
        m_seatRefusals[seat]++;
    }
    /// <summary>Reports whether a body is held from any face by a refusal, which a scan of the bodies that moved still
    /// visits: a held body standing clear of its face is released by the next scan that sees it.</summary>
    /// <param name="seat">The body's index.</param>
    /// <returns><see langword="true"/> when the body is held from some face.</returns>
    public bool HoldsRefusal(int seat) => (((uint)seat < (uint)m_seatRefusals.Length) && (m_seatRefusals[seat] != 0));
    /// <summary>Reports whether a body is held from a face by a refusal.</summary>
    /// <param name="placementId">The face's owning placement id.</param>
    /// <param name="faceName">The declared face name.</param>
    /// <param name="seat">The body's index.</param>
    /// <returns><see langword="true"/> when the body is held.</returns>
    public bool IsRefused(string placementId, string faceName, int seat) => ((m_refused.Count > 0) && m_refused.Contains(item: (placementId, faceName, seat)));
    /// <summary>Lets a held body try the face again.</summary>
    /// <param name="placementId">The face's owning placement id.</param>
    /// <param name="faceName">The declared face name.</param>
    /// <param name="seat">The body's index.</param>
    public void Release(string placementId, string faceName, int seat) {
        if ((m_refused.Count > 0) && m_refused.Remove(item: (placementId, faceName, seat)) && (seat >= 0)) { m_seatRefusals[seat]--; }
    }

    /// <summary>Makes the changes one partition recorded under one tag, from a place in its record onward, in the order
    /// they were recorded, and answers the place after them: the join of a partitioned scan, on the scan's own thread
    /// once every partition has finished. Merging the partitions tag by tag, each partition in seat order, makes the
    /// changes in the order one thread scanning tag by tag and seat by seat makes them.</summary>
    /// <param name="changes">A partition's record.</param>
    /// <param name="from">The place in the record to start at.</param>
    /// <param name="tag">The tag whose changes are made; the record's tags never decrease.</param>
    /// <returns>The place after the last change made.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="changes"/> is <see langword="null"/>.</exception>
    public int Apply(Changes changes, int from, int tag) {
        ArgumentNullException.ThrowIfNull(argument: changes);

        return changes.ApplyTo(from: from, occupancy: this, tag: tag);
    }

    private bool Add((string PlacementId, string FaceName, int Seat) key) {
        if (!m_inside.Add(item: key)) { return false; }
        if (key.Seat >= 0) {
            ArrayCapacity.EnsureLength(array: ref m_seatRows, required: (key.Seat + 1));
            m_seatRows[key.Seat]++;
        }
        return true;
    }
    private bool Remove((string PlacementId, string FaceName, int Seat) key) {
        if (!m_inside.Remove(item: key)) { return false; }
        if (key.Seat >= 0) { m_seatRows[key.Seat]--; }
        return true;
    }
    // The inside rows a seat holds.
    private int RowsOf(int seat) => ((((uint)seat) < ((uint)m_seatRows.Length)) ? m_seatRows[seat] : 0);

    private enum ChangeKind : byte {
        Add,
        Remove,
        Release,
    }
    private readonly record struct Change(int Tag, ChangeKind Kind, (string PlacementId, string FaceName, int Seat) Key);

    /// <summary>The changes one partition of a partitioned scan makes to the latches of the seats it holds, kept apart
    /// from the occupancy while partitions run at once: every read answers as the occupancy would after the changes
    /// recorded so far, the occupancy itself is only read, and <see cref="Apply"/> makes the changes afterwards, on one
    /// thread, in the order they were recorded. Each change carries its caller's tag (the face a scan observed), so the
    /// records of several partitions merge in the order one thread scanning would make them.</summary>
    /// <remarks>Partitions that run at once hold disjoint seats, so no change one records is a key another reads, and
    /// nothing writes the occupancy until every record is applied. A record is kept from scan to scan and cleared by
    /// <see cref="Begin"/>, so a warm scan allocates nothing.</remarks>
    public sealed class Changes {
        private readonly Dictionary<(string PlacementId, string FaceName, int Seat), bool> m_inside = [];
        private readonly Dictionary<(string PlacementId, string FaceName, int Seat), bool> m_refused = [];
        // Each changed seat's inside rows beyond the occupancy's own count of them.
        private readonly Dictionary<int, int> m_seatRows = [];
        private readonly List<Change> m_record = [];
        private WorldPortalOccupancy? m_occupancy;

        /// <summary>Gets the number of changes recorded since <see cref="Begin"/>.</summary>
        public int Count => m_record.Count;
        private WorldPortalOccupancy Occupancy => (m_occupancy ?? throw new InvalidOperationException(message: "A partition's latch changes were read before they began."));

        /// <summary>Starts a record over an occupancy, which nothing may write until the record is applied.</summary>
        /// <param name="occupancy">The occupancy the reads answer from.</param>
        /// <exception cref="ArgumentNullException"><paramref name="occupancy"/> is <see langword="null"/>.</exception>
        public void Begin(WorldPortalOccupancy occupancy) {
            ArgumentNullException.ThrowIfNull(argument: occupancy);
            m_occupancy = occupancy;
            m_inside.Clear();
            m_refused.Clear();
            m_seatRows.Clear();
            m_record.Clear();
        }
        /// <summary>Reports whether a body holds a latch at any face, as <see cref="WorldPortalOccupancy.Holds"/> would
        /// after the changes recorded so far.</summary>
        /// <param name="seat">The body's index.</param>
        /// <returns><see langword="true"/> when the body is latched inside some face.</returns>
        public bool Holds(int seat) => ((Occupancy.RowsOf(seat: seat) + (m_seatRows.TryGetValue(key: seat, value: out var rows) ? rows : 0)) != 0);
        /// <summary>Reports whether a body is held from a face by a refusal, as
        /// <see cref="WorldPortalOccupancy.IsRefused"/> would after the changes recorded so far.</summary>
        /// <param name="placementId">The face's owning placement id.</param>
        /// <param name="faceName">The declared face name.</param>
        /// <param name="seat">The body's index.</param>
        /// <returns><see langword="true"/> when the body is held.</returns>
        public bool IsRefused(string placementId, string faceName, int seat) =>
            (m_refused.TryGetValue(key: (placementId, faceName, seat), value: out var refused) ? refused : Occupancy.IsRefused(faceName: faceName, placementId: placementId, seat: seat));
        /// <summary>Records a scan's result for one body at one face, as <see cref="WorldPortalOccupancy.Observe"/>
        /// does.</summary>
        /// <param name="placementId">The face's owning placement id.</param>
        /// <param name="faceName">The declared face name.</param>
        /// <param name="seat">The body's index.</param>
        /// <param name="inside">Whether the body's current origin lies in the region.</param>
        /// <param name="crossed">Whether the body's swept segment met the region at all.</param>
        /// <param name="tag">The tag the change carries.</param>
        /// <returns><see langword="true"/> when this scan is an entry edge.</returns>
        public bool Observe(string placementId, string faceName, int seat, bool inside, bool crossed, int tag) {
            var key = (placementId, faceName, seat);
            var wasInside = (inside
                ? !Add(key: key, tag: tag)
                : (Holds(seat: seat) && Remove(key: key, tag: tag)));

            return (!wasInside && crossed);
        }
        /// <summary>Drops a body's latch at one face, as <see cref="WorldPortalOccupancy.Forget"/> does.</summary>
        /// <param name="placementId">The face's owning placement id.</param>
        /// <param name="faceName">The declared face name.</param>
        /// <param name="seat">The body's index.</param>
        /// <param name="tag">The tag the change carries.</param>
        public void Forget(string placementId, string faceName, int seat, int tag) {
            if (Holds(seat: seat)) { _ = Remove(key: (placementId, faceName, seat), tag: tag); }
        }
        /// <summary>Lets a held body try the face again, as <see cref="WorldPortalOccupancy.Release"/> does.</summary>
        /// <param name="placementId">The face's owning placement id.</param>
        /// <param name="faceName">The declared face name.</param>
        /// <param name="seat">The body's index.</param>
        /// <param name="tag">The tag the change carries.</param>
        public void Release(string placementId, string faceName, int seat, int tag) {
            if (!IsRefused(faceName: faceName, placementId: placementId, seat: seat)) {
                return;
            }
            m_refused[(placementId, faceName, seat)] = false;
            m_record.Add(item: new Change(Key: (placementId, faceName, seat), Kind: ChangeKind.Release, Tag: tag));
        }

        // Makes the changes recorded under one tag, from a place onward, on the occupancy they were recorded over
        // (WorldPortalOccupancy.Apply). Each was a change when it was recorded, and no other record touches its seat,
        // so each changes the occupancy as it changed this record's view of it.
        internal int ApplyTo(WorldPortalOccupancy occupancy, int from, int tag) {
            if (!ReferenceEquals(objA: occupancy, objB: m_occupancy)) {
                throw new InvalidOperationException(message: "A partition's latch changes were applied to an occupancy they were not recorded over.");
            }
            while ((from < m_record.Count) && (m_record[from].Tag == tag)) {
                var change = m_record[from++];

                switch (change.Kind) {
                    case ChangeKind.Add:
                        _ = occupancy.Add(key: change.Key);
                        break;
                    case ChangeKind.Remove:
                        _ = occupancy.Remove(key: change.Key);
                        break;
                    default:
                        occupancy.Release(faceName: change.Key.FaceName, placementId: change.Key.PlacementId, seat: change.Key.Seat);
                        break;
                }
            }
            return from;
        }

        private bool IsInside((string PlacementId, string FaceName, int Seat) key) =>
            (m_inside.TryGetValue(key: key, value: out var inside) ? inside : Occupancy.m_inside.Contains(item: key));
        private bool Add((string PlacementId, string FaceName, int Seat) key, int tag) {
            if (IsInside(key: key)) { return false; }
            m_inside[key] = true;
            CountRows(rows: 1, seat: key.Seat);
            m_record.Add(item: new Change(Key: key, Kind: ChangeKind.Add, Tag: tag));
            return true;
        }
        private bool Remove((string PlacementId, string FaceName, int Seat) key, int tag) {
            if (!IsInside(key: key)) { return false; }
            m_inside[key] = false;
            CountRows(rows: -1, seat: key.Seat);
            m_record.Add(item: new Change(Key: key, Kind: ChangeKind.Remove, Tag: tag));
            return true;
        }
        private void CountRows(int seat, int rows) {
            if (seat >= 0) { m_seatRows[seat] = ((m_seatRows.TryGetValue(key: seat, value: out var held) ? held : 0) + rows); }
        }
    }
}
