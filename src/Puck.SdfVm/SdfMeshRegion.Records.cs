using System.Numerics;
using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.SdfVm;

// The draw records and look entries (SdfMeshRecord's two layouts): their one writer each, and the one CPU reader of a
// draw's world box, which mirrors sdfSelectionBox.
public static partial class SdfMeshRegion {
    /// <summary>The bytes of one look entry (<see cref="SdfMeshRecord.EntryWords"/> words).</summary>
    public const int EntryBytes = (SdfMeshRecord.EntryWords * sizeof(uint));
    /// <summary>The most look entries one residency holds: as many as it holds draws.</summary>
    public const int MaxEntries = MaxDraws;

    /// <summary>Packs a row that draws nothing: zero words, so its entry word names no entry.</summary>
    /// <param name="record">Exactly one draw record.</param>
    public static void WriteAbsent(Span<uint> record) => record[..SdfMeshRecord.DrawWords].Clear();

    /// <summary>Writes one draw's record, as <see cref="WriteRecordIncremental"/> writes a record it retains.</summary>
    /// <param name="draw">The draw without its look (<see cref="SdfMeshDraw.WithoutLook"/>, or a draw holding its own
    /// look): its material word is the record's.</param>
    /// <param name="entry">The look entry the draw names, at least zero.</param>
    /// <param name="mesh">The mesh its look draws, which says whether it is skinned and static; <see langword="null"/>
    /// for a look with none standing.</param>
    /// <param name="generation">The draw's nonzero generation (<see cref="SdfMeshRecord.GenerationWord"/>).</param>
    /// <param name="record">The record's words; at least <see cref="SdfMeshRecord.DrawWords"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="generation"/> is zero, or <paramref name="entry"/> is
    /// negative.</exception>
    public static void WriteRecord(in SdfMeshDraw draw, int entry, SdfMesh? mesh, uint generation, Span<uint> record) =>
        _ = WriteRecordCore(draw: in draw, entry: entry, generation: generation, mesh: mesh, record: record, retained: false);
    /// <summary>Updates a retained record, writing only words whose inputs changed. The record must hold the full packing
    /// of the draw it held before; a skinned draw keeps the bound its tables last wrote (<see cref="WriteSkinBound"/>)
    /// while it stays skinned.</summary>
    /// <param name="draw">The draw without its look.</param>
    /// <param name="entry">The look entry the draw names, at least zero.</param>
    /// <param name="mesh">The mesh its look draws, or <see langword="null"/>.</param>
    /// <param name="generation">The draw's nonzero generation.</param>
    /// <param name="record">The retained record, updated in place.</param>
    /// <returns>The words assigned and the words that changed.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="generation"/> is zero, or <paramref name="entry"/> is
    /// negative.</exception>
    public static SdfMeshDrawPacking WriteRecordIncremental(in SdfMeshDraw draw, int entry, SdfMesh? mesh, uint generation, Span<uint> record) =>
        WriteRecordCore(draw: in draw, entry: entry, generation: generation, mesh: mesh, record: record, retained: true);
    /// <summary>Updates a retained record whose draw differs from the one it holds in its matrix alone
    /// (<see cref="SdfMeshDrawDifference.Matrix"/>): its pose words and the winding its selection flags hold, the only
    /// words such a draw changes.</summary>
    /// <param name="draw">The current draw.</param>
    /// <param name="record">The retained record, updated in place.</param>
    /// <returns>The words assigned and the words that changed.</returns>
    public static SdfMeshDrawPacking WriteRecordPose(in SdfMeshDraw draw, Span<uint> record) {
        record = record[..SdfMeshRecord.DrawWords];
        Span<uint> writer = stackalloc uint[SdfMeshRecord.DrawWords];
        var rides = draw.RidesSlot;

        record.CopyTo(destination: writer);
        WritePoseWords(matrix: (rides ? default : draw.FixedPlacement), record: writer, rides: rides, scale: draw.SlotScale);
        writer[SdfMeshRecord.SelectionFlagsWord] = ((writer[SdfMeshRecord.SelectionFlagsWord] & ~SdfMeshRecord.WindingFlag) | (draw.KeepsWinding ? SdfMeshRecord.WindingFlag : 0u));
        return Commit(next: writer, record: record, retained: true);
    }
    // The facts of a look's mesh a record's words are written from (WriteRecordCore), packed so two looks that write a
    // record alike compare equal: whether there is a mesh and whether it has members (skinned: the bound words, the skin
    // bound, unboxed and slot box flags), and whether it has vertex members (SdfMeshDraw.StaticWith: the dynamic flag). A
    // change of look between two meshes that differ here writes its records again (SdfWorldTables.NoteEntryRows); a new
    // mesh fact WriteRecordCore reads is added here, or that change of look leaves its records stale.
    internal static int RecordFacetsOf(SdfMesh? mesh) =>
        ((mesh is null) ? 0 : (1 | (mesh.Members.IsEmpty ? 0 : 2) | (mesh.VertexMembers.IsEmpty ? 0 : 4)));
    // Takes a packed record into the retained one: the words that differ by exact bits, so a signed zero or a NaN
    // payload change is a change, or every word of a record packed whole.
    private static SdfMeshDrawPacking Commit(ReadOnlySpan<uint> next, Span<uint> record, bool retained) {
        var changed = (retained ? BitWords.DifferenceMask(left: next, right: record) : (ulong.MaxValue >> (64 - SdfMeshRecord.DrawWords)));

        next.CopyTo(destination: record);
        return new(ChangedWords: changed, PackedWords: System.Numerics.BitOperations.PopCount(value: changed));
    }

    // Full and retained packing share one writer: every word is written into a packed record on the stack, then the words
    // that differ are taken into the retained one (Commit).
    private static SdfMeshDrawPacking WriteRecordCore(in SdfMeshDraw draw, int entry, SdfMesh? mesh, uint generation, Span<uint> record, bool retained) {
        if (generation == 0) { throw new ArgumentOutOfRangeException(paramName: nameof(generation), message: "A staged record's generation is nonzero."); }
        ArgumentOutOfRangeException.ThrowIfNegative(value: entry);

        record = record[..SdfMeshRecord.DrawWords];
        var carry = draw.CarryRotation;
        var shift = draw.CarryTranslation;
        var clip = draw.ClipPlane;
        Span<uint> writer = stackalloc uint[SdfMeshRecord.DrawWords];
        // What the record reads of its look's mesh is RecordFacetsOf's, no more.
        var skinned = ((mesh is not null) && !mesh.Members.IsEmpty);
        var rides = draw.RidesSlot;
        var held = (retained ? record[SdfMeshRecord.SelectionFlagsWord] : 0u);
        // A skinned draw keeps the placed bound and its unboxed bit its tables wrote while it stays skinned; any other
        // holds its deformation's growth, which its look's object box takes before its placement.
        var keepsBound = (retained && skinned && ((held & SdfMeshRecord.SkinBoundFlag) != 0u));

        if (keepsBound) { record.Slice(start: SdfMeshRecord.BoundWord, length: SdfMeshRecord.BoundWords).CopyTo(destination: writer[SdfMeshRecord.BoundWord..]); }
        WritePoseWords(matrix: (rides ? default : draw.FixedPlacement), record: writer, rides: rides, scale: draw.SlotScale);
        writer[SdfMeshRecord.MaterialWord] = unchecked((uint)draw.Material);
        writer[SdfMeshRecord.EntryWord] = checked(((uint)entry) + 1u);
        writer[SdfMeshRecord.FlagsWord] =
            (draw.UsesRootMaterialFrame ? 0u : SdfMeshRecord.WorldMaterialFlag) | ((clip == default) ? 0u : SdfMeshRecord.ClipFlag) |
            ((draw.Bend.Distance > 0f) ? SdfMeshRecord.BendFlag : 0u) | (draw.Thin.Thins ? SdfMeshRecord.ThinFlag : 0u) |
            ((draw.ObjectKey & SdfMeshRecord.ObjectKeyMask) << SdfMeshRecord.ObjectKeyShift);
        writer[SdfMeshRecord.FrameSlotWord] = unchecked((uint)(draw.FrameSlot ?? SdfProgram.NoDynamicTransformSlot));
        writer[SdfMeshRecord.CarryRotationWord] = BitConverter.SingleToUInt32Bits(value: carry.X);
        writer[(SdfMeshRecord.CarryRotationWord + 1)] = BitConverter.SingleToUInt32Bits(value: carry.Y);
        writer[(SdfMeshRecord.CarryRotationWord + 2)] = BitConverter.SingleToUInt32Bits(value: carry.Z);
        writer[(SdfMeshRecord.CarryRotationWord + 3)] = BitConverter.SingleToUInt32Bits(value: carry.W);
        writer[SdfMeshRecord.CarryTranslationWord] = BitConverter.SingleToUInt32Bits(value: shift.X);
        writer[(SdfMeshRecord.CarryTranslationWord + 1)] = BitConverter.SingleToUInt32Bits(value: shift.Y);
        writer[(SdfMeshRecord.CarryTranslationWord + 2)] = BitConverter.SingleToUInt32Bits(value: shift.Z);
        writer[SdfMeshRecord.CarryScaleWord] = BitConverter.SingleToUInt32Bits(value: draw.CarryScale);
        writer[SdfMeshRecord.ClipPlaneWord] = BitConverter.SingleToUInt32Bits(value: clip.X);
        writer[(SdfMeshRecord.ClipPlaneWord + 1)] = BitConverter.SingleToUInt32Bits(value: clip.Y);
        writer[(SdfMeshRecord.ClipPlaneWord + 2)] = BitConverter.SingleToUInt32Bits(value: clip.Z);
        writer[(SdfMeshRecord.ClipPlaneWord + 3)] = BitConverter.SingleToUInt32Bits(value: clip.W);
        writer[SdfMeshRecord.DisplacementWord] = ((draw.Displacement is { } displacement) ? ((uint)displacement.Handle) : SdfFrameSampled.None);
        writer[SdfMeshRecord.EdgeKeyWord] = (draw.EdgeKey & SdfMeshRecord.ObjectKeyMask);
        writer[SdfMeshRecord.BendWord] = (uint)draw.Bend.Material;
        writer[(SdfMeshRecord.BendWord + 1)] = BitConverter.SingleToUInt32Bits(value: draw.Bend.Height);
        writer[(SdfMeshRecord.BendWord + 2)] = BitConverter.SingleToUInt32Bits(value: draw.Bend.Distance);
        writer[SdfMeshRecord.ThinWord] = VectorFunctions.PackUnorm2x16(uv: new Vector2(x: draw.Thin.Rank, y: draw.Thin.Shrink));
        writer[(SdfMeshRecord.ThinWord + 1)] = (BitConverter.HalfToUInt16Bits(value: (Half)draw.Thin.Near) | ((uint)BitConverter.HalfToUInt16Bits(value: (Half)draw.Thin.Far) << 16));
        writer[SdfMeshRecord.GenerationWord] = generation;
        if (!skinned) {
            var growth = ((draw.Displacement is { } displaced) ? displaced.Source.Growth : SdfDisplacementGrowth.None);

            writer[SdfMeshRecord.GrowWord] = BitConverter.SingleToUInt32Bits(value: growth.Grow);
            WriteVector(writer: writer, word: SdfMeshRecord.JoinLowWord, value: growth.JoinLow);
            WriteVector(writer: writer, word: SdfMeshRecord.JoinHighWord, value: growth.JoinHigh);
        }
        // A pose-only staging can change the matrix but none of the conditions below. Classify
        // once per draw so both camera and shadow rasterization can bypass the general vertex path.
        var affineOnly = draw.FrameSlot is null && !skinned && draw.Displacement is null &&
            draw.Bend.Distance == 0f && !draw.Thin.Thins && clip == default &&
            carry == System.Numerics.Quaternion.Identity && draw.CarryScale == 1f && shift == default;

        writer[SdfMeshRecord.SelectionFlagsWord] =
            (affineOnly ? SdfMeshRecord.AffineOnlyFlag : 0u) |
            (skinned ? ((keepsBound ? (held & SdfMeshRecord.UnboxedFlag) : SdfMeshRecord.UnboxedFlag) | SdfMeshRecord.SkinBoundFlag) : 0u) |
            (draw.Glass ? SdfMeshRecord.GlassFlag : 0u) | (draw.KeepsWinding ? SdfMeshRecord.WindingFlag : 0u) |
            (draw.StaticWith(mesh: mesh) ? 0u : SdfMeshRecord.DynamicFlag) | ((rides && !skinned) ? SdfMeshRecord.SlotBoxFlag : 0u) |
            (draw.CastsNoShadow || draw.FarOverlay ? SdfMeshRecord.NoShadowFlag : 0u) | (draw.Preview ? SdfMeshRecord.PreviewFlag : 0u) |
            (draw.FarOverlay ? SdfMeshRecord.FarOverlayFlag : 0u) |
            (((uint)draw.Audience) << SdfMeshRecord.AudienceShift);
        return Commit(next: writer, record: record, retained: retained);

        static void WriteVector(Span<uint> writer, int word, Vector3 value) {
            writer[word] = BitConverter.SingleToUInt32Bits(value: value.X);
            writer[(word + 1)] = BitConverter.SingleToUInt32Bits(value: value.Y);
            writer[(word + 2)] = BitConverter.SingleToUInt32Bits(value: value.Z);
        }
    }

    /// <summary>Writes a skinned draw's placed world bound into its record's bound words, as <see cref="ReadBox"/> reads
    /// it: the box's center, half axes and stretch, or the unboxed flag for a draw no host box bounds, which every pass
    /// draws. A skinned draw's tables write it whenever its members move.</summary>
    /// <param name="record">The record, <see cref="SdfMeshRecord.DrawWords"/> words.</param>
    /// <param name="box">The box, or <see langword="null"/> for none.</param>
    public static void WriteSkinBound(Span<uint> record, in SdfMeshBox? box) {
        ref var flags = ref record[SdfMeshRecord.SelectionFlagsWord];

        if (box is not { } bounded) {
            flags |= SdfMeshRecord.UnboxedFlag;
            return;
        }
        var bound = record.Slice(start: SdfMeshRecord.BoundWord, length: SdfMeshRecord.BoundWords);

        Write(bound: bound, at: 0, value: bounded.Center);
        Write(bound: bound, at: 3, value: bounded.HalfX);
        Write(bound: bound, at: 6, value: bounded.HalfY);
        Write(bound: bound, at: 9, value: bounded.HalfZ);
        bound[12] = BitConverter.SingleToUInt32Bits(value: bounded.Stretch);
        flags &= ~SdfMeshRecord.UnboxedFlag;

        static void Write(Span<uint> bound, int at, Vector3 value) {
            bound[at] = BitConverter.SingleToUInt32Bits(value: value.X);
            bound[(at + 1)] = BitConverter.SingleToUInt32Bits(value: value.Y);
            bound[(at + 2)] = BitConverter.SingleToUInt32Bits(value: value.Z);
        }
    }

    /// <summary>Writes one look entry's words: a slot past its look's pieces as empty, a piece whose mesh does not stand
    /// as absent, and any other as the mesh's words at its placement, its flags, the look's material, the entry's
    /// generation, the mesh's box and the band.</summary>
    /// <param name="entry">The look the entry holds.</param>
    /// <param name="stands">Whether the entry's mesh stands in the mesh region, read under the store's gate in the
    /// staging that writes the entry.</param>
    /// <param name="placement">Where the mesh lies in the region, read in the same staging.</param>
    /// <param name="generation">The entry's nonzero generation, written when it shows its mesh.</param>
    /// <param name="words">The entry's words; at least <see cref="SdfMeshRecord.EntryWords"/>.</param>
    /// <exception cref="ArgumentException">The mesh's levels exceed the indirect identity's level field.</exception>
    public static void WriteEntry(in SdfMeshEntry entry, bool stands, SdfMeshRegionMesh placement, uint generation, Span<uint> words) {
        words = words[..SdfMeshRecord.EntryWords];
        words.Clear();
        if (entry.Mesh is not { } mesh) {
            words[SdfMeshRecord.EntryFlagsWord] = SdfMeshRecord.EntryEmptyFlag;
            return;
        }
        if (!stands) { return; }
        var levels = mesh.Levels.Count;

        if (levels >= (1 << (32 - SdfKernelInterfaces.MeshLevelShift))) {
            throw new ArgumentException(message: "The mesh's levels exceed the indirect draw identity's level field.", paramName: nameof(entry));
        }
        words[SdfMeshRecord.EntryIndexWord] = ((uint)placement.IndexWord);
        words[SdfMeshRecord.EntryIndexCountWord] = ((uint)placement.IndexCount);
        words[SdfMeshRecord.EntryVertexWord] = ((uint)placement.VertexWord);
        words[SdfMeshRecord.EntryTriangleMaterialWord] = ((uint)placement.MaterialWord);
        words[SdfMeshRecord.EntrySkinWord] = ((uint)placement.SkinWord);
        words[SdfMeshRecord.EntryLevelTableWord] = ((uint)(placement.IndexWord + (3 * mesh.LevelledTriangleCount)));
        words[(SdfMeshRecord.EntryLevelTableWord + 1)] = ((uint)levels);
        words[SdfMeshRecord.EntryFlagsWord] =
            (mesh.HasNormals ? SdfMeshRecord.NormalsFlag : 0u) | (mesh.HasTriangleMaterials ? SdfMeshRecord.MaterialsFlag : 0u) |
            (mesh.VertexMembers.IsEmpty ? 0u : SdfMeshRecord.SkinFlag) | (mesh.Encloses ? SdfMeshRecord.EntryEnclosesFlag : 0u) | SdfMeshRecord.EntryShowsFlag;
        words[SdfMeshRecord.EntryMaterialWord] = unchecked((uint)entry.Material);
        words[SdfMeshRecord.EntryGenerationWord] = generation;
        words[SdfMeshRecord.EntryLowWord] = BitConverter.SingleToUInt32Bits(value: mesh.PositionLow.X);
        words[(SdfMeshRecord.EntryLowWord + 1)] = BitConverter.SingleToUInt32Bits(value: mesh.PositionLow.Y);
        words[(SdfMeshRecord.EntryLowWord + 2)] = BitConverter.SingleToUInt32Bits(value: mesh.PositionLow.Z);
        words[SdfMeshRecord.EntryHighWord] = BitConverter.SingleToUInt32Bits(value: mesh.PositionHigh.X);
        words[(SdfMeshRecord.EntryHighWord + 1)] = BitConverter.SingleToUInt32Bits(value: mesh.PositionHigh.Y);
        words[(SdfMeshRecord.EntryHighWord + 2)] = BitConverter.SingleToUInt32Bits(value: mesh.PositionHigh.Z);
        entry.Band.Write(words: words.Slice(start: SdfMeshRecord.EntryBandWord, length: SdfMeshRecord.BandWords));
    }
    /// <summary>Returns whether an entry's words show a mesh (<see cref="SdfMeshRecord.EntryShowsFlag"/>).</summary>
    /// <param name="entry">The entry's words, <see cref="SdfMeshRecord.EntryWords"/> of them, or none for an entry past
    /// the table, which shows nothing.</param>
    /// <returns><see langword="true"/> when a draw naming the entry draws.</returns>
    public static bool Shows(ReadOnlySpan<uint> entry) =>
        ((entry.Length >= SdfMeshRecord.EntryWords) && ((entry[SdfMeshRecord.EntryFlagsWord] & SdfMeshRecord.EntryShowsFlag) != 0u));
    /// <summary>Returns the look entry a record names, or -1 for a record that names none.</summary>
    /// <param name="record">The record, <see cref="SdfMeshRecord.DrawWords"/> words.</param>
    /// <returns>The entry's index, or -1.</returns>
    public static int EntryOf(ReadOnlySpan<uint> record) => unchecked(((int)record[SdfMeshRecord.EntryWord]) - 1);

    /// <summary>Returns whether a packed record's draw casts a shadow: every record but one carrying
    /// <see cref="SdfMeshRecord.NoShadowFlag"/>, the flag the shadow drawings' selection reads.</summary>
    /// <param name="record">The record, <see cref="SdfMeshRecord.DrawWords"/> words that a write of this type packed.</param>
    /// <returns><see langword="false"/> for a draw no shadow drawing selects.</returns>
    public static bool CastsShadow(ReadOnlySpan<uint> record) => ((record[SdfMeshRecord.SelectionFlagsWord] & SdfMeshRecord.NoShadowFlag) == 0u);

    /// <summary>Returns whether a shadow drawing's switch between own and neutral-only audiences changes a
    /// record's eligibility. A draw tagged for some other audience is excluded in both cases.</summary>
    /// <param name="record">A packed draw record.</param>
    /// <returns>True for an own-only caster.</returns>
    public static bool CastsForOwnOnly(ReadOnlySpan<uint> record) =>
        CastsShadow(record) && (((record[SdfMeshRecord.SelectionFlagsWord] >> SdfMeshRecord.AudienceShift) & byte.MaxValue) == SdfMeshAudience.Own);

    /// <summary>Reads back what a packed record and the entry it names say of its draw: whether a pass may draw it at
    /// all, the world box it is selected by, and whether it is glass. The box is the entry's object box grown by the
    /// record's bound words and its bend, then placed by its pose and carry (<see cref="SdfMeshBox.Ridden"/> for a draw
    /// riding its frame slot, its matrix for any other), or a skinned draw's placed bound: the one CPU definition of a
    /// draw's box, which <c>sdfSelectionBox</c> mirrors, so a reader judges a draw by the same box every pass selects it
    /// by under the same transforms.</summary>
    /// <param name="record">The record, <see cref="SdfMeshRecord.DrawWords"/> words.</param>
    /// <param name="entry">The entry the record names (<see cref="EntryOf"/>), or none for an entry past the table.</param>
    /// <param name="transforms">The frame's dynamic transforms, as the region's transform rows hold them.</param>
    /// <param name="box">The draw's box, or <see langword="null"/> for a draw no host box bounds, which every pass
    /// draws, and for a slot outside <paramref name="transforms"/>.</param>
    /// <param name="glass">Whether the draw is glass (<see cref="SdfMeshDraw.Glass"/>).</param>
    /// <returns><see langword="false"/> for a record that names no entry or names one that shows nothing, which no pass
    /// draws.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="transforms"/> is <see langword="null"/>.</exception>
    public static bool ReadBox(ReadOnlySpan<uint> record, ReadOnlySpan<uint> entry, IReadOnlyList<DynamicTransform> transforms, out SdfMeshBox? box, out bool glass) {
        ArgumentNullException.ThrowIfNull(argument: transforms);
        var flags = record[SdfMeshRecord.SelectionFlagsWord];

        glass = ((flags & SdfMeshRecord.GlassFlag) != 0u);
        box = null;
        if ((EntryOf(record: record) < 0) || !Shows(entry: entry)) { return false; }
        if ((flags & SdfMeshRecord.UnboxedFlag) != 0u) { return true; }
        if ((flags & SdfMeshRecord.SkinBoundFlag) != 0u) {
            box = new SdfMeshBox(Center: Vector(words: record, word: SdfMeshRecord.BoundWord), HalfX: Vector(words: record, word: (SdfMeshRecord.BoundWord + 3)),
                HalfY: Vector(words: record, word: (SdfMeshRecord.BoundWord + 6)), HalfZ: Vector(words: record, word: (SdfMeshRecord.BoundWord + 9))) {
                Stretch = Float(words: record, word: (SdfMeshRecord.BoundWord + 12)),
            };
            return true;
        }
        var local = LocalOf(record: record, entry: entry);

        if ((flags & SdfMeshRecord.SlotBoxFlag) != 0u) {
            var slot = unchecked((int)record[SdfMeshRecord.FrameSlotWord]);

            if ((slot >= 0) && (slot < transforms.Count)) { box = local.Carry.Place(center: local.Center, half: local.Half, scale: local.Scale, transform: transforms[slot]); }
            return true;
        }
        box = SdfMeshBox.Placed(center: local.Center, half: local.Half, rowX: Vector(words: record, word: 0), rowY: Vector(words: record, word: 3), rowZ: Vector(words: record, word: 6),
            origin: Vector(words: record, word: 9), carryRotation: local.Carry.Rotation, carryTranslation: local.Carry.Translation, carryScale: local.Carry.Scale);
        return true;
    }

    internal readonly record struct SelectionCarry(Quaternion Rotation, Vector3 Translation, float Scale) {
        public SdfMeshBox Place(Vector3 center, Vector3 half, float scale, in DynamicTransform transform) => SdfMeshBox.Ridden(
            center: center, half: half, slot: transform, scale: scale,
            carryRotation: Rotation, carryTranslation: Translation, carryScale: Scale
        );
    }
    internal readonly record struct SlotSelection(Vector3 Center, Vector3 Half, float Scale, SelectionCarry Carry);

    // The object box of a record's draw riding its frame slot, before the slot's pose, its scale and its carry: what the
    // motion slots join per carry. False for a record whose draw does not ride its slot by its box, or shows nothing.
    internal static bool TryReadSlotBox(ReadOnlySpan<uint> record, ReadOnlySpan<uint> entry, out SlotSelection local) {
        var flags = record[SdfMeshRecord.SelectionFlagsWord];

        if (((flags & (SdfMeshRecord.SlotBoxFlag | SdfMeshRecord.UnboxedFlag | SdfMeshRecord.SkinBoundFlag)) != SdfMeshRecord.SlotBoxFlag) ||
            (EntryOf(record: record) < 0) || !Shows(entry: entry)) {
            local = default;
            return false;
        }
        local = LocalOf(record: record, entry: entry);
        return true;
    }
    // The entry's object box grown by the record's deformation and bend (SdfMeshBox.ObjectBox), with the record's scale
    // and carry.
    private static SlotSelection LocalOf(ReadOnlySpan<uint> record, ReadOnlySpan<uint> entry) {
        var growth = new SdfDisplacementGrowth(Grow: Float(words: record, word: SdfMeshRecord.GrowWord), JoinLow: Vector(words: record, word: SdfMeshRecord.JoinLowWord),
            JoinHigh: Vector(words: record, word: SdfMeshRecord.JoinHighWord));
        var (center, half) = SdfMeshBox.ObjectBox(bend: Float(words: record, word: (SdfMeshRecord.BendWord + 2)), growth: growth,
            high: Vector(words: entry, word: SdfMeshRecord.EntryHighWord), low: Vector(words: entry, word: SdfMeshRecord.EntryLowWord));

        return new(Center: center, Half: half, Scale: Float(words: record, word: SdfMeshRecord.ScaleWord), Carry: new(
            Rotation: new(Float(words: record, word: SdfMeshRecord.CarryRotationWord), Float(words: record, word: (SdfMeshRecord.CarryRotationWord + 1)),
                Float(words: record, word: (SdfMeshRecord.CarryRotationWord + 2)), Float(words: record, word: (SdfMeshRecord.CarryRotationWord + 3))),
            Translation: Vector(words: record, word: SdfMeshRecord.CarryTranslationWord),
            Scale: Float(words: record, word: SdfMeshRecord.CarryScaleWord)));
    }
    private static float Float(ReadOnlySpan<uint> words, int word) => BitConverter.UInt32BitsToSingle(value: words[word]);
    private static Vector3 Vector(ReadOnlySpan<uint> words, int word) => new(x: Float(words: words, word: word), y: Float(words: words, word: (word + 1)), z: Float(words: words, word: (word + 2)));
}
/// <summary>The CPU work of updating one retained record, independently of device upload deltas.</summary>
/// <param name="PackedWords">The record words assigned; retained equal words are not assigned.</param>
/// <param name="ChangedWords">One bit per word that changed in the retained record.</param>
public readonly record struct SdfMeshDrawPacking(int PackedWords, ulong ChangedWords);
