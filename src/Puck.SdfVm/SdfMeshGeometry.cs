using System.IO.Hashing;
using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions;
using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>The geometry a baked mesh group was sampled from (<see cref="SdfMeshGeometryBuilder"/>): whether it bakes in a
/// dynamic slot's frame, and a 128-bit hash of what determines its surface there.</summary>
/// <param name="Dynamic">Whether the group bakes in its slot's frame rather than in world space.</param>
/// <param name="Hash">The hash of the group's geometry.</param>
public readonly record struct SdfMeshGeometry(bool Dynamic, UInt128 Hash);
/// <summary>
/// Hashes what determines a bake group's surface, independent of where its program and its frame place it, so one body
/// carried by two worlds' programs, or by one world's program before and after a rebuild, hashes alike
/// (<see cref="SdfMeshLibrary"/>):
/// <list type="bullet">
/// <item>each instruction's fields, a side-table entry's values (<see cref="SdfProgram.SideTableValues"/>) in place of the
/// offset its program packed the entry at, and a sampled instruction's snapshot (<see cref="SdfSampledSet"/>) in place of
/// its field's handle;</item>
/// <item>an instance's shapes' materials by their place among the group's materials (<see cref="Materials"/>), since a
/// program numbers its palette in the order its emitters register materials;</item>
/// <item>each instance's bound, which clips what the bake samples. For a world-axis offset on a dynamic bound, the
/// geometry also keys the exact turn that carries the offset back into the bake frame;</item>
/// <item>a dynamic instance's transform into its own slot by that role rather than the slot's number, which each program
/// assigns;</item>
/// <item>a transform into any other slot by that slot's pose in the group's frame (its own slot's, in that slot's own
/// units (<see cref="DynamicTransform.Scale"/>), so a body drawn at another size keys its geometry alike; or world
/// space), rounded to <see cref="PositionSteps"/> and <see cref="OrientationSteps"/>, and, under a slot of the group's own, by
/// that slot's offset from it, which names the member a vertex of the mesh rides (<see cref="SdfMesh.Members"/>). The bake samples such an instruction
/// through that slot's transform in the frame, so the shapes of a stamp-pool blend group, each riding its own slot inside
/// the group's instance, take their places and turns from the frame's transforms rather than from the
/// instructions;</item>
/// <item>a transform into an operand's slot (<see cref="SdfInstanceRange.Operands"/>) by its offset from the group's
/// slot and, once the group's tier is known (<see cref="AppendOperands"/>), by its pose in the group's frame snapped to
/// a step of that tier's cell, in the geometry and its form alike: an operand is a cutter no vertex rides, so the
/// mesh is a function of where it stands;</item>
/// <item>the lanes (<see cref="DynamicTransform.Lanes"/>) a lane erosion or a morph reads from the slot its chain
/// rides.</item>
/// </list>
/// The rounded poses and lanes it hashes are kept (<see cref="Poses"/>), as are the snapshots (<see cref="Sampled"/>), and
/// the bake samples the group through them rather than through the frame it dispatches in, so a mesh is a function of its
/// geometry alone.
/// </summary>
/// <param name="dynamic">Whether the group bakes in its slot's frame.</param>
public sealed class SdfMeshGeometryBuilder(bool dynamic) {
    /// <summary>The steps a metre a slot's position, and a lane's value, rounds to: a millimetre, finer than any baked
    /// cell, and coarse enough that one rest pose composed under two roots rounds alike.</summary>
    public const float PositionSteps = 1024f;
    /// <summary>The steps a unit a slot's orientation quaternion's components round to.</summary>
    public const float OrientationSteps = 16384f;

    // What a transform's slot lane hashes as: the group's own slot, any other, whose pose is hashed beside it, or an
    // operand's, whose snapped pose AppendOperands hashes.
    private const float OwnSlot = -1f;
    private const float OperandSlot = -3f;
    private const float OtherSlot = -2f;
    // The bytes before each fact's payload: its kind, then the payload's length in bytes.
    private const int FactHeaderBytes = (sizeof(byte) + sizeof(int));
    // The bounds on the hashers sealed builders keep for later ones: every group of a plan takes two, a program restart
    // plans thousands, and the pool keeps as many as the most builders that were alive at once, within these bounds.
    private const int MinSpareHashers = 8192;
    private const int MaxSpareHashers = (1 << 16);

    private static readonly System.Collections.Concurrent.ConcurrentQueue<XxHash128> SpareHashers = new();

    private static int SpareHasherCount;
    // The hashers builders hold now, and the most they ever held at once.
    private static int OutstandingHashers;
    private static int MostOutstandingHashers;

    private XxHash128? m_hash = RentHasher();
    // Everything m_hash takes but the poses of the slots skin members ride.
    private XxHash128? m_form = RentHasher();

    // The geometry and form Seal fixed.
    private UInt128 m_sealedHash;
    private UInt128 m_sealedForm;

    private readonly List<int> m_materials = [];

    // Whether a point of the field can read a material m_materials does not hold (MaterialsClosed).
    private bool m_materialsOpen;
    // Made by the first kept pose: most static groups keep none.
    private SortedDictionary<int, DynamicTransform>? m_poses;
    // Made by the first sampled instruction: each handle the group reads, with the snapshot its geometry hashed.
    private SortedDictionary<int, SdfSampledSnapshot>? m_sampled;

    private static readonly IReadOnlyDictionary<int, SdfSampledSnapshot> NoSampled = new Dictionary<int, SdfSampledSnapshot>();
    private static readonly IReadOnlyDictionary<int, DynamicTransform> NoPoses = new Dictionary<int, DynamicTransform>();
    // The slot the chain being appended rides, whose lanes a lane erosion reads; -1 under none.
    private int m_chainSlot = -1;
    // The slots whose lanes an appended instruction reads (AppendLanes), the only lanes StagePoseRows stages; null under
    // none.
    private HashSet<int>? m_laneSlots;
    // Whether an instance's world-axis bound offset keyed the turn into the group's frame (BoundTurn), the only case the
    // kernel's staged turn changes a sample.
    private bool m_keysBoundTurn;

    private bool m_restPoseSkin;

    /// <summary>Gets whether this group freezes its delta-frame slots at authored rest.</summary>
    public bool RestPoseSkin { get; private set; }

    // The group's own slot, -1 for a group in world space.
    private int m_ownSlot = -1;

    // The operands the instance being appended declares, each slot with the reach of its cutters from the slot's origin
    // in that slot's units; null under none.
    private Dictionary<int, float>? m_instanceOperands;
    // Each operand slot the appended instructions read, with its cutters' reach, until AppendOperands keys its pose.
    private SortedDictionary<int, float>? m_operandReads;

    // Each operand AppendOperands keyed: its slot, and the steps and rounded pose its geometry hashed.
    private int[] m_operandSlots = [];
    private OperandKey[] m_operandKeys = [];

    /// <summary>Gets whether an appended instruction reads an operand's slot (<see cref="SdfInstanceRange.Operands"/>),
    /// so the geometry depends on where that slot stands in the frame.</summary>
    public bool ReadsOperands => (m_operandReads is not null);

    /// <summary>Keys each operand the appended instructions read at its slot's pose in the group's frame, in the group's
    /// units, snapped to the group's step: a position to <paramref name="cell"/>, and an orientation to the turn that moves
    /// the farthest point of the operand's cutters from its slot's origin by about one cell. The snapped pose joins the
    /// geometry and its form and is kept with the poses the bake samples through (<see cref="Poses"/>), so the mesh shows
    /// the cut where the operand stood, at most one step behind it. Call once, after the last append and before
    /// <see cref="Seal"/>; a geometry reading no operand appends nothing.</summary>
    /// <param name="cell">The group's step, in the group's units: its tier's cell (<see cref="SdfMeshTier.Cell"/>);
    /// positive.</param>
    /// <param name="transforms">The frame's dynamic transforms the instances were appended from.</param>
    /// <exception cref="ArgumentNullException"><paramref name="transforms"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="cell"/> is not positive.</exception>
    public void AppendOperands(float cell, IReadOnlyList<DynamicTransform> transforms) {
        ArgumentNullException.ThrowIfNull(argument: transforms);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: cell);

        if (m_operandReads is null) { return; }

        m_operandSlots = new int[m_operandReads.Count];
        m_operandKeys = new OperandKey[m_operandReads.Count];

        var at = 0;

        foreach (var (slot, reach) in m_operandReads) {
            var key = KeyOf(cell: cell, pose: out var pose, reach: reach, slot: slot, transforms: transforms);

            Keep(orientationSteps: key.OrientationSteps, pose: pose, positionSteps: key.PositionSteps, slot: slot, transforms: transforms);
            m_operandSlots[at] = slot;
            m_operandKeys[at++] = key;
        }
    }
    // An operand's key at a step: its slot's pose in the group's frame snapped to the cell, and the steps it snapped to.
    private OperandKey KeyOf(int slot, float reach, float cell, IReadOnlyList<DynamicTransform> transforms, out Pose pose) {
        var positionSteps = (1f / cell);
        var orientationSteps = Math.Clamp(max: OrientationSteps, min: 1f, value: ((2f * reach) / cell));

        pose = RelativePose(orientationSteps: orientationSteps, ownSlot: m_ownSlot, positionSteps: positionSteps, slot: slot, transforms: transforms);
        return new OperandKey(offset: (slot - m_ownSlot), orientationSteps: orientationSteps, pose: pose, positionSteps: positionSteps);
    }

    // The digests of the two streams as Seal found them, before the tail joined: everything appended but the operands'
    // snapped poses, the tier and the staged poses, which Tail hashes over the digest. A group's key at another tier is
    // therefore its head with another tail (FormAt, GeometryAt), with no instruction hashed again.
    private UInt128 m_headHash;
    private UInt128 m_headForm;
    // The tier AppendTier took, and the rows StagePoseRows staged; none and empty under neither.
    private int? m_tier;
    private Vector4[] m_stagedRows = [];

    // The key of a head with its tail: the operands' keys, the tier and the staged pose rows, in that order, each a fact.
    // The one definition a sealed geometry, its form and their keys at another tier share.
    private static UInt128 Tail(XxHash128 hasher, UInt128 head, ReadOnlySpan<OperandKey> operands, int? tier, ReadOnlySpan<Vector4> rows) {
        AppendFact(fact: Fact.Head, hasher: hasher, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<UInt128>(reference: in head)));
        foreach (ref readonly var key in operands) {
            AppendFact(fact: Fact.OperandPose, hasher: hasher, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<OperandKey>(reference: in key)));
        }
        if (tier is { } held) { AppendFact(fact: Fact.Tier, hasher: hasher, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<int>(reference: in held))); }
        if (!rows.IsEmpty) { AppendFact(fact: Fact.StagedPoses, hasher: hasher, source: MemoryMarshal.AsBytes(span: rows)); }
        return hasher.GetCurrentHashAsUInt128();
    }
    /// <summary>Returns the form the sealed geometry would have at another tier (<see cref="Form"/>): the same shapes
    /// with each operand keyed where it snaps at that tier's cell. It hashes the operands' keys and the tier over the
    /// form's head, so its cost is the operands', never the instructions'.</summary>
    /// <param name="tier">The tier, as <see cref="AppendTier"/> takes it.</param>
    /// <param name="cell">The tier's cell in the group's units, as <see cref="AppendOperands"/> takes it; positive.</param>
    /// <param name="transforms">The frame's dynamic transforms the operands are keyed at.</param>
    /// <returns>The form.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="transforms"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="cell"/> is not positive.</exception>
    /// <exception cref="InvalidOperationException">The geometry is not sealed.</exception>
    public UInt128 FormAt(int tier, float cell, IReadOnlyList<DynamicTransform> transforms) {
        ArgumentNullException.ThrowIfNull(argument: transforms);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: cell);
        if (m_hash is not null) { throw new InvalidOperationException(message: "Only a sealed geometry answers its form at another tier."); }

        var operands = ((m_operandReads is { Count: > 0 } reads) ? new OperandKey[reads.Count] : []);

        if (m_operandReads is not null) {
            var at = 0;

            foreach (var (slot, reach) in m_operandReads) { operands[at++] = KeyOf(cell: cell, pose: out _, reach: reach, slot: slot, transforms: transforms); }
        }

        var hasher = RentHasher();

        try {
            return Tail(hasher: hasher, head: m_headForm, operands: operands, rows: [], tier: tier);
        } finally { ReturnHasher(hasher: hasher); }
    }
    /// <summary>Returns the geometry a sealed builder that reads no operand would have at another tier
    /// (<see cref="Geometry"/>): its head with that tier and the pose rows it staged, none of which the tier moves.</summary>
    /// <param name="tier">The tier, as <see cref="AppendTier"/> takes it.</param>
    /// <returns>The geometry.</returns>
    /// <exception cref="InvalidOperationException">The geometry is not sealed, or reads an operand, whose snapped pose
    /// and staged row move with the tier's cell.</exception>
    public SdfMeshGeometry GeometryAt(int tier) {
        if ((m_hash is not null) || ReadsOperands) { throw new InvalidOperationException(message: "Only a sealed geometry that reads no operand answers its geometry at another tier."); }

        var hasher = RentHasher();

        try {
            return new SdfMeshGeometry(Dynamic: dynamic, Hash: Tail(hasher: hasher, head: m_headHash, operands: [], rows: m_stagedRows, tier: tier));
        } finally { ReturnHasher(hasher: hasher); }
    }
    /// <summary>Returns whether every operand the geometry keyed (<see cref="AppendOperands"/>) still snaps to the pose it
    /// keyed at a frame's transforms: one snap and compare an operand, the door the bake plans a group again by when one
    /// moves a step.</summary>
    /// <param name="transforms">The frame's dynamic transforms.</param>
    /// <returns><see langword="true"/> when the geometry reads no operand or each stands at its keyed step.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="transforms"/> is <see langword="null"/>.</exception>
    public bool OperandsMatch(IReadOnlyList<DynamicTransform> transforms) {
        ArgumentNullException.ThrowIfNull(argument: transforms);

        for (var at = 0; (at < m_operandSlots.Length); at++) {
            var key = m_operandKeys[at];
            var pose = RelativePose(orientationSteps: key.OrientationSteps, ownSlot: m_ownSlot, positionSteps: key.PositionSteps, slot: m_operandSlots[at], transforms: transforms);

            if (!key.Holds(pose: pose)) { return false; }
        }

        return true;
    }
    /// <summary>Returns a signature of where every operand the geometry keyed (<see cref="AppendOperands"/>) snaps at a
    /// frame's transforms, at the keys' own steps: equal signatures on successive frames say the operands stand still.
    /// Presentation only; zero for a geometry reading no operand.</summary>
    /// <param name="transforms">The frame's dynamic transforms.</param>
    /// <returns>The signature.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="transforms"/> is <see langword="null"/>.</exception>
    public ulong OperandSignature(IReadOnlyList<DynamicTransform> transforms) {
        ArgumentNullException.ThrowIfNull(argument: transforms);
        if (m_operandSlots.Length == 0) { return 0UL; }

        var hash = ProbeHash.Create();

        for (var at = 0; (at < m_operandSlots.Length); at++) {
            var key = m_operandKeys[at];
            var pose = RelativePose(orientationSteps: key.OrientationSteps, ownSlot: m_ownSlot, positionSteps: key.PositionSteps, slot: m_operandSlots[at], transforms: transforms);

            hash.Add(values: MemoryMarshal.AsBytes(span: new ReadOnlySpan<Pose>(reference: in pose)));
        }

        return hash.Value;
    }

    /// <summary>Gets each operand slot the geometry keyed (<see cref="AppendOperands"/>), ascending, with its pose in the
    /// group's frame as snapped and the cell its position snapped to.</summary>
    public IEnumerable<(int Slot, DynamicTransform Pose, float Cell)> Operands {
        get {
            for (var at = 0; (at < m_operandSlots.Length); at++) {
                if ((m_poses is not null) && m_poses.TryGetValue(key: m_operandSlots[at], value: out var pose)) {
                    yield return (m_operandSlots[at], pose, (1f / m_operandKeys[at].PositionSteps));
                }
            }
        }
    }

    /// <summary>Fixes the geometry and form, which <see cref="Geometry"/> and <see cref="Form"/> then answer: what was
    /// appended, with the operands' snapped poses (<see cref="AppendOperands"/>), the tier (<see cref="AppendTier"/>) and,
    /// for the geometry, the staged pose rows (<see cref="StagePoseRows"/>) hashed over it. It hands the hashers they
    /// were taken with to the builders made after it. Nothing is appended after it; a second call does nothing.</summary>
    public void Seal() {
        if ((m_hash is not { } hash) || (m_form is not { } form)) {
            return;
        }

        m_headHash = hash.GetCurrentHashAsUInt128();
        m_headForm = form.GetCurrentHashAsUInt128();
        hash.Reset();
        form.Reset();
        // The form leaves out the staged rows: they hold the poses of the slots skin members ride.
        m_sealedHash = Tail(hasher: hash, head: m_headHash, operands: m_operandKeys, rows: m_stagedRows, tier: m_tier);
        m_sealedForm = Tail(hasher: form, head: m_headForm, operands: m_operandKeys, rows: [], tier: m_tier);
        m_hash = null;
        m_form = null;
        ReturnHasher(hasher: hash);
        ReturnHasher(hasher: form);
    }

    private static XxHash128 RentHasher() {
        // The most builders alive at once, as a plan holds every group's builder until it seals them all, sizes the spares
        // the pool keeps, so the next plan rents its hashers rather than allocating them.
        _ = InterlockedPeak.Raise(location: ref MostOutstandingHashers, value: Interlocked.Increment(location: ref OutstandingHashers));
        if (SpareHashers.TryDequeue(result: out var hasher)) {
            _ = Interlocked.Decrement(location: ref SpareHasherCount);

            return hasher;
        }

        return new XxHash128();
    }
    private static void ReturnHasher(XxHash128 hasher) {
        _ = Interlocked.Decrement(location: ref OutstandingHashers);
        if (Interlocked.Increment(location: ref SpareHasherCount) > Math.Clamp(value: Volatile.Read(location: ref MostOutstandingHashers), min: MinSpareHashers, max: MaxSpareHashers)) {
            _ = Interlocked.Decrement(location: ref SpareHasherCount);

            return;
        }

        hasher.Reset();
        SpareHashers.Enqueue(item: hasher);
    }
    // The geometry's hasher, which only an unsealed builder holds.
    private XxHash128 Hashing() => (m_hash ?? throw new InvalidOperationException(message: "A sealed geometry takes no more appends."));
    // Appends one fact to a hasher as its kind, its payload's length and the payload: every append into the geometry
    // goes through here, so the stream is prefix-free and no two different sequences of facts hash alike (a reach whose
    // bits spell another fact's payload included).
    private static void AppendFact(XxHash128 hasher, Fact fact, ReadOnlySpan<byte> source) {
        Span<byte> header = stackalloc byte[FactHeaderBytes];

        header[0] = ((byte)fact);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(destination: header[1..], value: source.Length);
        hasher.Append(source: header);
        hasher.Append(source: source);
    }
    // Appends a fact to the geometry alone: a skin member slot's pose, which the form leaves out.
    private void HashGeometry(Fact fact, ReadOnlySpan<byte> source) => AppendFact(fact: fact, hasher: Hashing(), source: source);

    /// <summary>Gets the materials the appended instances' shapes carry, in the order the geometry numbers them.</summary>
    public IReadOnlyList<int> Materials => m_materials;
    /// <summary>Gets whether every point of the geometry's field reads one of <see cref="Materials"/>: no shape was
    /// appended from the world's segments (<see cref="AppendInstruction"/>), whose materials the geometry does not number,
    /// and no unhandled render warp adds an unrecorded stride to the materials after it (instances' polar repeats,
    /// wallpaper folds and cell jitters close all reachable variant materials into <see cref="Materials"/>).</summary>
    public bool MaterialsClosed => !m_materialsOpen;
    /// <summary>Gets each slot the appended instructions read, with its pose in the group's frame and its lanes as the
    /// geometry hashed them, rounded: the group's own slot at the identity, any other slot where it stood in the frame the
    /// geometry was appended from. A slot the frame held no transform for is absent.</summary>
    public IReadOnlyDictionary<int, DynamicTransform> Poses => (((IReadOnlyDictionary<int, DynamicTransform>?)m_poses) ?? NoPoses);

    /// <summary>Stages the rows the bake kernel reads in place of the frame's transforms, which <see cref="Seal"/> hashes
    /// into the geometry, which therefore keys every row a lattice of the group reads beside the program: first the turn from world axes into
    /// the group's frame where an instance's world-axis bound offset reads it (the geometry keyed that turn), the identity
    /// otherwise; then, from the lowest kept slot (<see cref="PoseSlots"/>), three rows a slot as the dynamic-transform
    /// table lays one out: its position, its orientation, and its lanes where an appended instruction reads them, zero
    /// otherwise. A slot between two kept ones holds the identity. Call once, after the last append, operands and tier
    /// included, and before <see cref="Seal"/>.</summary>
    /// <param name="first">Receives the slot the rows' second row starts at, or -1 when no slot is kept.</param>
    /// <returns>The rows; empty when no slot is kept.</returns>
    public Vector4[] StagePoseRows(out int first) {
        var (low, high) = PoseSlots;

        first = low;
        if (low < 0) { return []; }

        var rows = new Vector4[(1 + (3 * ((high - low) + 1)))];
        var turn = (m_keysBoundTurn ? BoundTurn : Quaternion.Identity);

        rows[0] = new Vector4(w: turn.W, x: turn.X, y: turn.Y, z: turn.Z);
        for (var row = 2; (row < rows.Length); row += 3) { rows[row] = new Vector4(w: 1f, x: 0f, y: 0f, z: 0f); }
        foreach (var (slot, pose) in m_poses!) {
            var row = (1 + (3 * (slot - low)));

            rows[row] = new Vector4(value: pose.Position, w: 0f);
            rows[(row + 1)] = new Vector4(x: pose.Orientation.X, y: pose.Orientation.Y, z: pose.Orientation.Z, w: pose.Orientation.W);
            rows[(row + 2)] = (((m_laneSlots is { } read) && read.Contains(item: slot)) ? pose.Lanes : Vector4.Zero);
        }
        _ = Hashing();
        m_stagedRows = rows;

        return rows;
    }

    /// <summary>Gets each sampled field the appended instructions read, by its handle in the program
    /// (<see cref="SdfProgram.SampledFields"/>), with the snapshot the geometry hashed, which the bake samples the group
    /// through.</summary>
    public IReadOnlyDictionary<int, SdfSampledSnapshot> Sampled => (((IReadOnlyDictionary<int, SdfSampledSnapshot>?)m_sampled) ?? NoSampled);
    /// <summary>Gets whether an appended instruction samples a field, so the geometry depends on the frame's sampled
    /// set.</summary>
    public bool ReadsSampled => (m_sampled is not null);

    /// <summary>Returns whether every snapshot the geometry hashed is the one a set holds at its handle.</summary>
    /// <param name="sampled">The set.</param>
    /// <returns><see langword="true"/> when the geometry reads no field or reads the set's snapshots.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="sampled"/> is <see langword="null"/>.</exception>
    public bool SampledMatches(SdfSampledSet sampled) {
        ArgumentNullException.ThrowIfNull(argument: sampled);

        if (m_sampled is null) { return true; }
        foreach (var (handle, snapshot) in m_sampled) {
            if ((handle >= sampled.Count) || !ReferenceEquals(objA: sampled[handle], objB: snapshot)) { return false; }
        }
        return true;
    }

    /// <summary>Gets the lowest and highest slot <see cref="Poses"/> holds, or <c>(-1, -1)</c> while it holds none.</summary>
    public (int First, int Last) PoseSlots => ((m_poses is null) ? (-1, -1) : (m_firstPose, m_lastPose));

    // The lowest and highest slot m_poses holds.
    private int m_firstPose = int.MaxValue;
    private int m_lastPose = int.MinValue;

    /// <summary>Gets the turn from world axes into the group's frame, as the frame the geometry was appended from held it:
    /// the inverse of its own slot's orientation, the identity for a group in world space. A dynamic bound's center is
    /// an offset along world axes from its slot, which the bake turns by it into the group's frame.</summary>
    public Quaternion BoundTurn { get; private set; } = Quaternion.Identity;

    /// <summary>Gets whether an appended instruction reads a dynamic slot, so the geometry depends on the frame's
    /// transforms.</summary>
    public bool ReadsSlots { get; private set; }
    /// <summary>Gets every input the appended instructions read, each instruction asked with its shape and blend
    /// (<see cref="SdfFieldOps.ResourcesOf(SdfInstruction)"/>): the closure the geometry keys, which a reader that sees
    /// fewer inputs than the bake kernel (the bake's interval bounds) is admitted against, so a morph pop's slot lanes,
    /// which its op alone does not name, are never missed.</summary>
    public SdfFieldResource Resources { get; private set; }
    /// <summary>Gets whether an appended shape samples a glyph. Such a group's geometry holds the content identity of the
    /// atlas pixels the glyphs sample (<see cref="SdfProgram.GlyphAtlas"/>), and the group uses a tighter crease and
    /// material-edge error budget at every distance to protect counters and thin strokes while simplifying face
    /// interiors.</summary>
    public bool ContainsGlyph { get; private set; }
    /// <summary>Gets the thinnest stroke the group's glyphs are taken to have, in units of a glyph's distance scale
    /// (<see cref="SdfProgram.GlyphStroke"/>), which the geometry holds; zero for a group with no glyph.</summary>
    public float GlyphStroke { get; private set; }
    /// <summary>Gets the geometry: once sealed, everything appended with the operands' snapped poses, the tier and the
    /// staged pose rows hashed over it (<see cref="GeometryAt"/> answers another tier's); before <see cref="Seal"/>, what
    /// was appended so far without them.</summary>
    public SdfMeshGeometry Geometry => new(Dynamic: dynamic, Hash: ((m_hash is { } hash) ? hash.GetCurrentHashAsUInt128() : m_sealedHash));
    /// <summary>Gets the form: the geometry without the poses of the slots besides the group's own that skin members
    /// ride; an operand's snapped pose stays in it. Once sealed it is the shape (what was appended, which the form answers
    /// before <see cref="Seal"/>) with the operands' snapped poses and the tier hashed over it, so <see cref="FormAt"/>
    /// answers another tier's. Two groups of one form are one creation's shapes standing in different relative poses,
    /// whose skinned mesh carries each member through its own slot (<see cref="SdfMesh.Members"/>).</summary>
    public UInt128 Form => ((m_form is { } form) ? form.GetCurrentHashAsUInt128() : m_sealedForm);

    /// <summary>Appends one instance of a program: its instructions, each shape's material by its place among the
    /// group's materials, each other slot it reads by that slot's pose in the instance's frame, and its bound.</summary>
    /// <param name="program">The program.</param>
    /// <param name="instance">The instance's index in <see cref="SdfProgram.Instances"/>.</param>
    /// <param name="transforms">The frame's dynamic transforms, which the bake samples the instance through.</param>
    /// <param name="sampled">The frame's sampled set, whose snapshots the bake samples the instance's sampled fields
    /// through.</param>
    /// <exception cref="ArgumentNullException"><paramref name="program"/>, <paramref name="transforms"/> or
    /// <paramref name="sampled"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="instance"/> names no instance.</exception>
    public void AppendInstance(SdfProgram program, int instance, IReadOnlyList<DynamicTransform> transforms, SdfSampledSet sampled) {
        ArgumentNullException.ThrowIfNull(argument: program);
        ArgumentNullException.ThrowIfNull(argument: transforms);
        ArgumentNullException.ThrowIfNull(argument: sampled);

        var range = program.Instances[instance];

        m_restPoseSkin = range.RestPoseSkin;
        RestPoseSkin |= range.RestPoseSkin;
        if (range.RestPoseSkin) { Hash(fact: Fact.RestPoseSkin, source: [1]); }
        var bound = new Vector4(value: range.Center, w: range.Radius);
        var count = (range.End - range.First);
        var ownSlot = (range.IsDynamic ? range.Slot : -1);

        Hash(fact: Fact.Bound, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<Vector4>(reference: in bound)));
        Hash(fact: Fact.Count, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<int>(reference: in count)));
        // A declared detail refines the lattice, so the mesh depends on it.
        if (range.Detail > 0f) {
            var detail = range.Detail;

            Hash(fact: Fact.Detail, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<float>(reference: in detail)));
        }
        // So does the box a static union refines for the instance.
        if (!range.IsDynamic && (range.Box is { } box)) {
            var low = box.Low;
            var high = box.High;

            Hash(fact: Fact.BoxLow, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<Vector3>(reference: in low)));
            Hash(fact: Fact.BoxHigh, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<Vector3>(reference: in high)));
        }
        // So does a box fitted to the surface, which the bake contours over without searching it.
        if (range.Fitted) { Hash(fact: Fact.Fitted, source: [1]); }
        if (!range.SiblingFaces.IsEmpty) { Hash(Fact.SiblingFaces, MemoryMarshal.AsBytes(range.SiblingFaces.Span)); }
        // So do a static instance's glyphs, every cell of whose box the bake refines at their detail.
        if (!range.IsDynamic && (range.Glyphs is { } glyphs)) {
            Hash(fact: Fact.Glyphs, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<SdfGlyphSpan>(reference: in glyphs)));
        }
        // So do the parts an instance declares, each by its slot's offset from the instance's own so one creation's
        // shapes key alike on every body that wears it.
        foreach (var part in range.Parts) {
            var words = new PartWords(ownSlot: ownSlot, part: part);

            Hash(fact: Fact.Part, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<PartWords>(reference: in words)));
        }
        m_chainSlot = -1;
        m_instanceOperands = null;
        // The bake carries each sample into the group's frame through its own slot, which is that frame.
        if (ownSlot >= 0) {
            m_ownSlot = ownSlot;
            foreach (var operand in range.Operands) {
                var reach = Vector3.Max(value1: Vector3.Abs(value: operand.Low), value2: Vector3.Abs(value: operand.High)).Length();

                m_instanceOperands ??= [];
                m_instanceOperands[operand.Slot] = MathF.Max(x: reach, y: m_instanceOperands.GetValueOrDefault(key: operand.Slot));
            }
            Keep(orientationSteps: OrientationSteps, pose: Pose.Identity, positionSteps: PositionSteps, slot: ownSlot, transforms: transforms);
            BoundTurn = BoundTurnOf(slot: ownSlot, transforms: transforms);
            if (range.Center != Vector3.Zero) {
                if (range.BoundInSlotFrame) {
                    Hash(fact: Fact.SlotLocalBound, source: []);
                } else {
                    var boundTurn = BoundTurn;

                    m_keysBoundTurn = true;
                    Hash(fact: Fact.BoundTurn, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<Quaternion>(reference: in boundTurn)));
                }
            }
        }

        var recolor = new PositionalRecolorReach();

        for (var index = range.First; (index < range.End); index++) {
            var instruction = program.Instructions[index];

            recolor.Advance(instruction: in instruction);
            if (instruction.Op == SdfOp.ShapeBlend) {
                var material = ((int)instruction.Material);
                var place = RegisterMaterial(material: material);
                var variants = recolor.VariantsOf(shape: in instruction);

                for (var step = 1L; (step <= variants); step++) {
                    var variantPlace = RegisterMaterial(material: checked((int)(material + (step * recolor.Stride))));

                    Hash(fact: Fact.MaterialVariant, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<int>(reference: in variantPlace)));
                }
                instruction = (instruction with { Material = ((uint)place) });
            }
            Append(
                index: index,
                instruction: instruction,
                ownSlot: ownSlot,
                program: program,
                sampled: sampled,
                trackOpenMaterials: (instruction.Op is not (SdfOp.CellJitter or SdfOp.RepeatPolar or SdfOp.WallpaperFold)),
                transforms: transforms
            );
        }
    }

    private int RegisterMaterial(int material) {
        var place = m_materials.IndexOf(item: material);

        if (place < 0) {
            place = m_materials.Count;
            m_materials.Add(item: material);
        }

        return place;
    }

    /// <summary>Appends the reach a group's box is clamped to: a group whose bound passes the frame's far distance, or the
    /// group of the segments no instance owns, bakes over a box that reach wide, so the same instructions under another
    /// reach mesh another surface.</summary>
    /// <param name="reach">The reach, in world units.</param>
    public void AppendReach(float reach) => Hash(fact: Fact.Reach, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<float>(reference: in reach)));
    /// <summary>Appends that the group bakes as glass: its shapes all carry glass materials, so its mesh lands whole and
    /// uncollapsed (<see cref="SdfMeshBakeGroup.Glass"/>), and the same shapes opaque key another geometry. Which
    /// materials are glass is the one material fact beside their places that shapes a mesh.</summary>
    public void AppendGlass() => Hash(fact: Fact.Glass, source: []);
    /// <summary>Appends the tier the group bakes at (<see cref="SdfMeshTier"/>), which floors every spacing its refinement
    /// aims for, so each tier of a geometry is its own mesh and its own cache entry. Every sealed group appends one
    /// (<see cref="SdfMeshBakeGroup.Seal"/>).</summary>
    /// <param name="tier">The tier, from zero to <see cref="SdfMeshTier.Last"/>.</param>
    public void AppendTier(int tier) {
        _ = Hashing();
        m_tier = tier;
    }
    /// <summary>Appends the steps a dynamic group's slot scale moves the bake's metre spacings by
    /// (<see cref="SdfMeshTier.ScaleSteps"/>), which set its lattice's least and fine cells and its finest tier in its own
    /// units, to the geometry and its form. A group whose steps are zero appends none.</summary>
    /// <param name="steps">The steps.</param>
    public void AppendScaleSteps(int steps) => Hash(fact: Fact.ScaleSteps, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<int>(reference: in steps)));
    /// <summary>Appends one instruction of a program as it stands, its material included, with the world-space pose of a
    /// slot it reads.</summary>
    /// <param name="program">The program.</param>
    /// <param name="index">The instruction's index in <see cref="SdfProgram.Instructions"/>.</param>
    /// <param name="transforms">The frame's dynamic transforms, which the bake samples the instruction through.</param>
    /// <param name="sampled">The frame's sampled set, whose snapshot the bake samples a sampled instruction through.</param>
    /// <exception cref="ArgumentNullException"><paramref name="program"/>, <paramref name="transforms"/> or
    /// <paramref name="sampled"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> names no instruction.</exception>
    public void AppendInstruction(SdfProgram program, int index, IReadOnlyList<DynamicTransform> transforms, SdfSampledSet sampled) {
        ArgumentNullException.ThrowIfNull(argument: program);
        ArgumentNullException.ThrowIfNull(argument: transforms);
        ArgumentNullException.ThrowIfNull(argument: sampled);

        var instruction = program.Instructions[index];

        m_materialsOpen |= (instruction.Op == SdfOp.ShapeBlend);
        Append(index: index, instruction: instruction, ownSlot: -1, program: program, sampled: sampled, trackOpenMaterials: true, transforms: transforms);
    }

    // Appends an instruction: a transform into the group's own slot by that role and into another slot with that slot's
    // pose in the group's frame, a lane erosion with the lanes it reads, a side-table entry's values for its offset, and a
    // sampled field's snapshot for its handle.
    private void Append(SdfProgram program, int index, SdfInstruction instruction, int ownSlot, IReadOnlyList<DynamicTransform> transforms, SdfSampledSet sampled, bool trackOpenMaterials = true) {
        // A glyph's instruction holds its cell's UVs; the pixels under them are the program's one bound atlas, keyed once a
        // group by their content, and so is the stroke the bake's lettering stroke rule takes its glyphs to have.
        var resources = SdfFieldOps.ResourcesOf(instruction: instruction);

        Resources |= resources;
        if (trackOpenMaterials) {
            m_materialsOpen |= SdfFieldOps.TexturesMaterials(instruction: instruction);
        }

        if ((instruction.Op == SdfOp.ShapeBlend) && (program.ShapeStepScaleAt(instructionIndex: index) is < 1f and var scale)) {
            Hash(fact: Fact.ShapeStepScale, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<float>(reference: in scale)));
        }
        if (((resources & SdfFieldResource.GlyphAtlas) != 0) && !ContainsGlyph) {
            var atlas = program.GlyphAtlas;
            var stroke = program.GlyphStroke;

            ContainsGlyph = true;
            GlyphStroke = stroke;
            Hash(fact: Fact.GlyphAtlas, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<ulong>(reference: in atlas)));
            Hash(fact: Fact.GlyphStroke, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<float>(reference: in stroke)));
        }
        if ((resources & SdfFieldResource.ResetSlot) != 0) { m_chainSlot = -1; }
        if ((resources & SdfFieldResource.DynamicSlot) != 0) {
            var slot = ((int)instruction.Data0.X);

            m_chainSlot = slot;
            ReadsSlots = true;
            if (slot == ownSlot) {
                instruction = (instruction with { Data0 = (instruction.Data0 with { X = OwnSlot }) });
                Keep(orientationSteps: OrientationSteps, pose: Pose.Identity, positionSteps: PositionSteps, slot: slot, transforms: transforms);
            } else if ((m_instanceOperands is { } operands) && operands.TryGetValue(key: slot, value: out var reach)) {
                // An operand's pose waits for the group's tier, whose cell it snaps to (AppendOperands); a rest-pose
                // skin never freezes it.
                var offset = (slot - ownSlot);

                instruction = (instruction with { Data0 = (instruction.Data0 with { X = OperandSlot }) });
                Hash(fact: Fact.OperandOffset, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<int>(reference: in offset)));
                m_operandReads ??= [];
                m_operandReads[slot] = MathF.Max(x: reach, y: m_operandReads.GetValueOrDefault(key: slot));
            } else {
                var pose = (m_restPoseSkin ? Pose.Identity : RelativePose(orientationSteps: OrientationSteps, ownSlot: ownSlot, positionSteps: PositionSteps, slot: slot, transforms: transforms));
                var offset = ((ownSlot >= 0) ? (slot - ownSlot) : 0);

                instruction = (instruction with { Data0 = (instruction.Data0 with { X = OtherSlot }) });
                HashGeometry(fact: Fact.OtherPose, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<Pose>(reference: in pose)));
                Hash(fact: Fact.MemberOffset, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<int>(reference: in offset)));
                Keep(orientationSteps: OrientationSteps, pose: pose, positionSteps: PositionSteps, slot: slot, transforms: transforms);
            }
        }
        if ((resources & SdfFieldResource.SlotLanes) != 0) { AppendLanes(transforms: transforms); }

        if ((resources & SdfFieldResource.SampledHandle) != 0) {
            var handle = ((int)BitConverter.SingleToUInt32Bits(value: instruction.Data1.Z));
            var snapshot = sampled[handle];
            var count = snapshot.Count;

            (m_sampled ??= [])[handle] = snapshot;
            instruction = instruction with { Data1 = instruction.Data1 with { Z = 0f } };
            Hash(fact: Fact.SampledCount, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<int>(reference: in count)));
            Hash(fact: Fact.SampledValues, source: MemoryMarshal.AsBytes(span: snapshot.Values));
        }

        var table = (((resources & SdfFieldResource.SideTable) != 0)
            ? program.SideTableValues(instructionIndex: index)
            : []);

        if (!table.IsEmpty) {
            instruction = instruction with { Data0 = instruction.Data0 with { X = 0f } };
            Hash(fact: Fact.SideTable, source: MemoryMarshal.AsBytes(span: table));
        }

        var words = new SdfInstructionWords(instruction: instruction);

        Hash(fact: Fact.Instruction, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<SdfInstructionWords>(reference: in words)));
    }
    // Appends a fact to the geometry and its form.
    private void Hash(Fact fact, ReadOnlySpan<byte> source) {
        AppendFact(fact: fact, hasher: Hashing(), source: source);
        AppendFact(fact: fact, hasher: m_form!, source: source);
    }
    // Appends the lanes of the slot the chain rides, which a lane erosion or a morph reads; zero under none.
    private void AppendLanes(IReadOnlyList<DynamicTransform> transforms) {
        if (m_chainSlot >= 0) { (m_laneSlots ??= []).Add(item: m_chainSlot); }

        var lanes = new Rounded4(steps: PositionSteps, value: (((m_chainSlot >= 0) && (m_chainSlot < transforms.Count)) ? transforms[m_chainSlot].Lanes : Vector4.Zero));

        Hash(fact: Fact.Lanes, source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<Rounded4>(reference: in lanes)));
    }
    // Keeps a slot's rounded pose as the bake reads it: its position, its orientation, renormalized in double precision
    // so the same rounded components always turn alike, and its lanes rounded as AppendLanes rounds them; the steps are
    // the ones the pose was rounded to. A missing slot is left out.
    private void Keep(int slot, Pose pose, float positionSteps, float orientationSteps, IReadOnlyList<DynamicTransform> transforms) {
        if ((pose == Pose.Missing) || (slot < 0) || (slot >= transforms.Count) || (m_poses?.ContainsKey(key: slot) ?? false)) { return; }

        var turn = pose.Orientation.Value(steps: orientationSteps);
        var length = Math.Sqrt(d: (((((double)turn.X) * turn.X) + (((double)turn.Y) * turn.Y)) + ((((double)turn.Z) * turn.Z) + (((double)turn.W) * turn.W))));
        var orientation = ((length > 0d)
            ? new Quaternion(w: ((float)(turn.W / length)), x: ((float)(turn.X / length)), y: ((float)(turn.Y / length)), z: ((float)(turn.Z / length)))
            : Quaternion.Identity);
        var position = pose.Position.Value(steps: positionSteps);

        var lanes = new Rounded4(steps: PositionSteps, value: transforms[slot].Lanes);

        (m_poses ??= []).Add(key: slot, value: new DynamicTransform(Lanes: lanes.Value(steps: PositionSteps), Orientation: orientation, Position: new Vector3(x: position.X, y: position.Y, z: position.Z)));
        m_firstPose = Math.Min(val1: m_firstPose, val2: slot);
        m_lastPose = Math.Max(val1: m_lastPose, val2: slot);
    }
    // A slot's pose in the frame of the group's own slot (world space under none), in that slot's own units
    // (DynamicTransform.Scale), rounded: where a sample the bake carries into the group's frame lands in that slot's
    // frame. A slot the frame holds no transform for is Missing.
    private static Pose RelativePose(int ownSlot, int slot, float positionSteps, float orientationSteps, IReadOnlyList<DynamicTransform> transforms) {
        if ((slot < 0) || (slot >= transforms.Count) || (ownSlot >= transforms.Count)) { return Pose.Missing; }

        var (framePosition, frameOrientation) = ((ownSlot < 0) ? (Vector3.Zero, Quaternion.Identity) : PoseOf(transform: transforms[ownSlot]));
        var frameScale = ((ownSlot < 0) ? 1f : UnitsOf(transform: transforms[ownSlot]));

        var (position, orientation) = PoseOf(transform: transforms[slot]);
        var inverse = Quaternion.Inverse(value: frameOrientation);
        var relative = Quaternion.Normalize(value: (inverse * orientation));

        // q and -q turn alike.
        if (relative.W < 0f) { relative = Quaternion.Negate(value: relative); }

        return new Pose(
            Orientation: new Rounded4(steps: orientationSteps, value: new Vector4(w: relative.W, x: relative.X, y: relative.Y, z: relative.Z)),
            Position: new Rounded4(steps: positionSteps, value: new Vector4(value: (Vector3.Transform(rotation: inverse, value: (position - framePosition)) / frameScale), w: 0f))
        );
    }

    /// <summary>Returns a transform's position and orientation, an unset orientation read as the identity: the one reading of
    /// a slot's pose the bake, its audit and the demand carry share.</summary>
    /// <param name="transform">The slot's transform.</param>
    /// <returns>The position, and the orientation with <see langword="default"/> read as <see cref="Quaternion.Identity"/>.</returns>
    public static (Vector3 Position, Quaternion Orientation) PoseOf(DynamicTransform transform) =>
        (transform.Position, ((transform.Orientation == default) ? Quaternion.Identity : transform.Orientation));

    // Both the planner's lattice and the shader's world-axis bound offsets use this turn.
    internal static Quaternion BoundTurnOf(int slot, IReadOnlyList<DynamicTransform> transforms) =>
        ((slot < transforms.Count) ? Quaternion.Inverse(value: PoseOf(transform: transforms[slot]).Orientation) : Quaternion.Identity);

    /// <summary>Returns the world units one unit of a slot's own geometry spans (<see cref="DynamicTransform.Scale"/>),
    /// one for a scale that is not finite and positive: what the bake divides another slot's offset from a group's slot
    /// by, and what the group's draws scale its mesh by.</summary>
    /// <param name="transform">The slot's transform.</param>
    /// <returns>The scale.</returns>
    public static float UnitsOf(DynamicTransform transform) => ((float.IsFinite(f: transform.Scale) && (transform.Scale > 0f)) ? transform.Scale : 1f);

    // What each fact appended to the geometry hash is; its tag leads its payload (AppendFact).
    private enum Fact : byte {
        RestPoseSkin = 255,
        Bound = 1,
        Count,
        Detail,
        BoxLow,
        BoxHigh,
        Reach,
        Glass,
        OtherPose,
        MemberOffset,
        Lanes,
        SampledCount,
        SampledValues,
        SideTable,
        Instruction,
        Part,
        Tier,
        Fitted,
        GlyphAtlas,
        Glyphs,
        BoundTurn,
        SlotLocalBound,
        OperandOffset,
        OperandPose,
        GlyphStroke,
        ShapeStepScale,
        ScaleSteps,
        MaterialVariant,
        StagedPoses,
        Head,
        SiblingFaces,
    }
    // An operand's key as the bytes the geometry hashes: its slot's offset from the group's own, the steps its pose
    // rounds to, and that pose rounded.
    [StructLayout(LayoutKind.Sequential)]
    private readonly struct OperandKey(int offset, float positionSteps, float orientationSteps, Pose pose) {
        private readonly int m_offset = offset;
        private readonly Pose m_pose = pose;

        public float PositionSteps { get; } = positionSteps;
        public float OrientationSteps { get; } = orientationSteps;

        // Whether a pose rounded at this key's steps is the one it holds, compared by its rounded components.
        public bool Holds(Pose pose) => Bitwise.Equal(left: in m_pose, right: in pose);
    }
    // A declared part's fields as the bytes the geometry hashes: its slot as an offset from the instance's own.
    [StructLayout(LayoutKind.Sequential)]
    private readonly struct PartWords(SdfInstancePart part, int ownSlot) {
        private readonly int m_slot = (part.Slot - ownSlot);
        private readonly Vector3 m_low = part.Low;
        private readonly Vector3 m_high = part.High;
        private readonly float m_detail = part.Detail;
    }
    // A vector's components rounded to steps a unit; a component no int holds rounds to int.MinValue.
    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Rounded4(Vector4 value, float steps) {
        private readonly int m_x = Round(steps: steps, value: value.X);
        private readonly int m_y = Round(steps: steps, value: value.Y);
        private readonly int m_z = Round(steps: steps, value: value.Z);
        private readonly int m_w = Round(steps: steps, value: value.W);

        public static Rounded4 Missing => new(steps: 1f, value: new Vector4(value: float.NaN));

        // The rounded components back in units of the steps they were rounded to.
        public Vector4 Value(float steps) => new(w: (m_w / steps), x: (m_x / steps), y: (m_y / steps), z: (m_z / steps));

        private static int Round(float value, float steps) {
            var scaled = Math.Round(mode: MidpointRounding.ToEven, value: (((double)value) * steps));

            return ((double.IsFinite(d: scaled) && (Math.Abs(value: scaled) < int.MaxValue)) ? (int)scaled : int.MinValue);
        }
    }
    // A slot's rounded pose in the group's frame.
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Pose(Rounded4 Position, Rounded4 Orientation) {
        public static Pose Identity => new(Orientation: new Rounded4(steps: OrientationSteps, value: new Vector4(w: 1f, x: 0f, y: 0f, z: 0f)), Position: default);
        public static Pose Missing => new(Orientation: Rounded4.Missing, Position: Rounded4.Missing);
    }
}
