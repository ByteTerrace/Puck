using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.SignedDistance;

namespace Puck.SdfVm;

// The frame's sampled table (sdfFrameSampled, SdfFrameSampled's layout): the sampled values the render passes read as they
// draw and the frame's form bands, written from the frame's program, sampled set and bands into a region like every other
// table, which owes only the words that moved. A form band's draw rows are named after the frame's draws are staged
// (PackFormBandRows), so they name the rows the kernels read this frame. A displacement's entry holds its values this frame and the frame the tables last packed, so a change owes
// its changed values once as this frame's and once more, the frame after, as the previous frame's, and a still
// displacement owes nothing. The mesh bake never reads it: a bake job samples only the snapshots its groups hashed, from its
// own table.
public sealed partial class SdfWorldTables {
    private const int FrameSampledRegionIndex = 11;

    private readonly GpuRegion m_frameSampledRegion;
    // The program and set the table was last packed from, each displacement's values it holds as this frame's, whether a
    // field moved in that pack, and the words of its next write.
    private SdfProgram? m_frameSampledProgram;
    private SdfSampledSet? m_frameSampledSet;

    private uint[] m_displacementOffsets = [];
    private SdfSampledSnapshot?[] m_displacementCurrent = [];
    private SdfSampledSnapshot?[] m_displacementPrevious = [];

    private int m_displacementsEnd;
    private bool m_frameSampledMoving;

    private uint[] m_frameSampledWords = [];

    // One more each time a pack moved a word of the table: the cadence signature folds it as geometry, so a frame whose
    // displacements moved renders.
    private ulong m_frameSampledRevision;
    // Whether the latest pack moved what the pose kernel reads of each displacement handle (its entry word, header and
    // this frame's values), which the form bands and the previous frame's copies of the values are not.
    private bool[] m_displacementMoved = [];
    // The columns a moved height field's heights moved in (EveryColumn for any other moved displacement), so a row drawn
    // through it over columns that stood poses nothing.
    private (int X0, int Z0, int X1, int Z1)[] m_displacementColumns = [];
    // The form bands the table was last packed from, their live part sorted by first slot, the word they start at and
    // how many there are, whether their draw rows are still owed this frame, and the rows each names.
    private IReadOnlyList<SdfFormBand>? m_frameSampledBands;
    private SdfFormBand[] m_formBandScratch = [];
    // Each scratch band's key: its first slot, or its displacement's handle for one keyed by a displacement.
    private int[] m_formBandKeys = [];
    private int m_formBandBase;
    private int m_formBandCount;
    private int m_formBandSlotCount;
    private bool m_formBandRowsOwed;
    private long m_formBandDrawRevision;

    private uint[] m_formBandRows = [];
    private int[] m_formBandRowCounts = [];

    // The particle emitters the table was last packed from, and the live ones among them in the table's order.
    private IReadOnlyList<SdfParticleEmitter>? m_frameSampledParticles;

    private readonly List<SdfParticleEmitter> m_particleEmitters = [];

    private int m_sampledEmitterBase;
    // Each live emitter's particles as the sampled table numbers them, with the program they shade with, and the distinct
    // identities of those programs, which the particle pass dispatches by and pins (SdfSkyRecorder.DispatchParticles).
    private readonly List<SdfParticleRun> m_particleRuns = [];
    private readonly List<string> m_particleIdentities = [];
    /// <summary>Gets each live emitter's particles as the frame's sampled table numbers them, in emitter order, with the
    /// program they shade with.</summary>
    internal IReadOnlyList<SdfParticleRun> ParticleRuns => m_particleRuns;
    /// <summary>Gets the distinct identities of the programs the emitters' particles shade with.</summary>
    internal IReadOnlyList<string> ParticleIdentities => m_particleIdentities;
    // The shading tail's particle bindings the emitter section was written with (m_particleShadeRevision).
    private int m_sampledParticleShadeRevision = -1;
    private IReadOnlyList<SdfShadeField>? m_frameSampledFields;
    private int m_shadeFieldBase;
    private int m_shadeCellWords;

    private readonly ShadeFieldCursor?[] m_shadeCursors = new ShadeFieldCursor?[SdfFrameSampled.MaxFields];
    private readonly GpuUploadRuns m_shadeRuns = new(capacity: GpuRegion.MaxCopyRuns);

    private IReadOnlyList<uint>? m_frameSampledLaneKeys;

    /// <summary>Gets the words changed by the latest frame's sampled pack, before coalescing its upload runs.</summary>
    public int FrameSampledMovedWords { get; private set; }
    /// <summary>Gets the motes the latest packed frame's form bands generate together (<see cref="SdfFormBand.MoteCount"/>,
    /// at most <see cref="SdfFormBand.MaxMotes"/>), which the particle pass dispatches one invocation each after the emitters' particles; zero when no form is
    /// changing.</summary>
    public int FormMoteTotal { get; private set; }
    /// <summary>Gets the particles the latest packed frame's emitters generate together in a view (at most
    /// <see cref="SdfParticleEmitter.MaxParticles"/>), which the particle pass dispatches one invocation each; zero when
    /// the frame carries no live emitter.</summary>
    public int ParticleTotal { get; private set; }
    /// <summary>Gets the latest packed frame's live particle emitters, in the order the table holds them.</summary>
    public IReadOnlyList<SdfParticleEmitter> ParticleEmitters => m_particleEmitters;
    /// <summary>Gets the words every pack of the frame's sampled table has moved, and how many packs moved any: their
    /// quotient is the words a moving frame owes.</summary>
    public (long Words, long Packs) FrameSampledMoved { get; private set; }

    /// <summary>Describes the frame's sampled table: its words, and the words its packs moved (<see cref="FrameSampledMoved"/>,
    /// the latest pack's last).</summary>
    /// <returns>One line.</returns>
    public string DescribeFrameSampled() => string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
        handler: $"frame-sampled words={(m_frameSampledRegion.ShadowBytes / sizeof(uint))} displacements={(m_frameSampledProgram?.Displacements.Count ?? 0)} form-bands={m_formBandCount} motes={FormMoteTotal} emitters={m_particleEmitters.Count} particles={ParticleTotal} shade-fields={(m_frameSampledFields?.Count ?? 0)} moved-words={FrameSampledMoved.Words} moving-packs={FrameSampledMoved.Packs} last-moved={FrameSampledMovedWords}");

    // Immutable frame inputs carry their revision by reference. A relocated section is refreshed at its new address.
    // Live fields instead collect their own cell windows while their source and journal are locked together.
    private void PackFrameSampled(SdfFrame frame) {
        var program = frame.Program;
        var programMoved = !ReferenceEquals(objA: program, objB: m_frameSampledProgram);
        var bandsMoved = (programMoved || !ReferenceEquals(objA: frame.FormBands, objB: m_frameSampledBands));
        var particlesMoved = !ReferenceEquals(objA: frame.Particles, objB: m_frameSampledParticles);
        var fieldsMoved = !ReferenceEquals(objA: frame.ShadeFields, objB: m_frameSampledFields);
        var lanesMoved = !ReferenceEquals(objA: frame.LaneKeys, objB: m_frameSampledLaneKeys);
        var fieldCount = Math.Min(val1: frame.ShadeFields.Count, val2: SdfFrameSampled.MaxFields);

        FrameSampledMovedWords = 0;
        if (programMoved) { ShapeDisplacements(program: program); }
        if (bandsMoved) { m_formBandCount = SortFormBands(bands: frame.FormBands, program: program, slotBands: out m_formBandSlotCount); }
        if (particlesMoved) {
            m_particleEmitters.Clear();
            for (var index = 0; ((index < frame.Particles.Count) && (m_particleEmitters.Count < SdfParticleEmitter.MaxEmitters)); index++) {
                if (frame.Particles[index].IsLive) { m_particleEmitters.Add(item: frame.Particles[index]); }
            }
        }

        var bandBase = m_displacementsEnd;
        var bandWords = (m_formBandCount * SdfFrameSampled.BandWords);
        var emitterBase = checked((bandBase + bandWords));
        var emitterWords = (m_particleEmitters.Count * SdfFrameSampled.EmitterWords);
        var fieldBase = checked((emitterBase + emitterWords));
        var fieldWords = ((fieldCount == 0) ? 0 : checked((1 + (fieldCount * SdfFrameSampled.FieldHeaderWords))));

        if (fieldsMoved) {
            m_shadeCellWords = 0;
            for (var index = 0; (index < fieldCount); index++) {
                m_shadeCellWords = checked((m_shadeCellWords + frame.ShadeFields[index].CellCount));
                m_shadeCursors[index] ??= new ShadeFieldCursor();
            }
            Array.Clear(array: m_shadeCursors, index: fieldCount, length: (m_shadeCursors.Length - fieldCount));
        }
        var words = checked(((fieldBase + fieldWords) + m_shadeCellWords));

        if ((((long)words) * sizeof(uint)) > m_frameSampledRegion.ShadowBytes) {
            Retire(replaced: m_frameSampledRegion.Grow(byteCount: (sizeof(uint) * GpuCapacity.Grown(current: (m_frameSampledRegion.ShadowBytes / sizeof(uint)),
                required: words, ceiling: (m_frameSampledRegion.MostBytes / sizeof(uint)), divisor: 2))), carryingRegion: m_frameSampledRegion);
            m_bindingRevision++;
        }

        var moved = 0;

        if (programMoved || !ReferenceEquals(objA: frame.Sampled, objB: m_frameSampledSet) || m_frameSampledMoving) {
            moved += PackDisplacements(frame: frame, programMoved: programMoved);
        }
        if (bandsMoved || (bandBase != m_formBandBase)) {
            var scratch = SampledScratch(words: bandWords);

            FormMoteTotal = ((int)PackFormBands(count: m_formBandCount, words: scratch));
            moved += WriteSampled(word: bandBase, words: scratch);
            m_formBandRowsOwed = (m_formBandCount > 0);
        }
        if (particlesMoved || (emitterBase != m_sampledEmitterBase) || (m_particleShadeRevision != m_sampledParticleShadeRevision)) {
            var scratch = SampledScratch(words: emitterWords);

            ParticleTotal = 0;
            m_particleRuns.Clear();
            m_particleIdentities.Clear();
            for (var index = 0; (index < m_particleEmitters.Count); index++) {
                var emitter = m_particleEmitters[index];
                var count = Math.Clamp(value: emitter.Count, min: 0, max: (SdfParticleEmitter.MaxParticles - ParticleTotal));

                emitter.Write(words: scratch.Slice(length: SdfFrameSampled.EmitterWords, start: (index * SdfFrameSampled.EmitterWords)),
                    count: count, first: ParticleTotal, shade: ParticleShadeBindingOf(emitter: emitter));
                if (count > 0) { m_particleRuns.Add(item: new SdfParticleRun(First: ParticleTotal, Count: count, Program: emitter.Program)); }
                if ((emitter.Program is { } shade) && !m_particleIdentities.Contains(item: shade.Identity)) { m_particleIdentities.Add(item: shade.Identity); }
                ParticleTotal += count;
            }
            moved += WriteSampled(word: emitterBase, words: scratch);
            m_sampledParticleShadeRevision = m_particleShadeRevision;
        }
        if (fieldCount > 0) {
            moved += PackShadeFields(fields: frame.ShadeFields, count: fieldCount, start: fieldBase, headerWords: fieldWords,
                headersMoved: (fieldsMoved || (fieldBase != m_shadeFieldBase)));
        }
        if (bandsMoved || particlesMoved || fieldsMoved || lanesMoved || (bandBase != m_formBandBase)) {
            Span<uint> header = stackalloc uint[SdfFrameSampled.TableHeaderWords];

            header[SdfFrameSampled.TableBandCountWord] = ((uint)m_formBandCount);
            header[SdfFrameSampled.TableBandBaseWord] = ((uint)bandBase);
            header[SdfFrameSampled.TableMoteTotalWord] = ((uint)FormMoteTotal);
            header[SdfFrameSampled.TableSlotBandCountWord] = ((uint)m_formBandSlotCount);
            header[SdfFrameSampled.TableEmitterCountWord] = ((uint)m_particleEmitters.Count);
            header[SdfFrameSampled.TableEmitterBaseWord] = ((uint)emitterBase);
            header[SdfFrameSampled.TableParticleTotalWord] = ((uint)ParticleTotal);
            header[SdfFrameSampled.TableFieldBaseWord] = ((fieldCount == 0) ? 0u : (uint)fieldBase);
            for (var lane = 0; (lane < SdfFrameSampled.LaneKeyWords); lane++) {
                header[(SdfFrameSampled.TableLaneKeysWord + lane)] = ((lane < frame.LaneKeys.Count) ? frame.LaneKeys[lane] : 0u);
            }
            moved += WriteSampled(word: 0, words: header);
        }

        FrameSampledMovedWords = moved;
        if (moved > 0) {
            m_frameSampledRevision++;
            FrameSampledMoved = ((FrameSampledMoved.Words + moved), (FrameSampledMoved.Packs + 1));
        }

        m_frameSampledProgram = program;
        m_frameSampledSet = frame.Sampled;
        m_frameSampledBands = frame.FormBands;
        m_frameSampledParticles = frame.Particles;
        m_frameSampledFields = frame.ShadeFields;
        m_frameSampledLaneKeys = frame.LaneKeys;
        m_formBandBase = bandBase;
        m_sampledEmitterBase = emitterBase;
        m_shadeFieldBase = fieldBase;
    }
    private Span<uint> SampledScratch(int words) {
        ArrayCapacity.EnsureLength(array: ref m_frameSampledWords, required: words);
        return m_frameSampledWords.AsSpan(length: words, start: 0);
    }
    private int WriteSampled(int word, ReadOnlySpan<uint> words) =>
        m_frameSampledRegion.WriteCount(offset: (((long)word) * sizeof(uint)), bytes: MemoryMarshal.AsBytes(span: words));
    // A program gives each distinct displacement one handle. Multiple draw bindings can share that entry.
    private void ShapeDisplacements(SdfProgram program) {
        var count = program.SampledFields.Count;

        m_displacementOffsets = new uint[count];
        m_displacementCurrent = new SdfSampledSnapshot?[count];
        m_displacementPrevious = new SdfSampledSnapshot?[count];
        m_displacementMoved = new bool[count];
        m_displacementColumns = new (int, int, int, int)[count];
        Array.Fill(array: m_displacementOffsets, value: SdfFrameSampled.None);
        var word = (SdfFrameSampled.TableHeaderWords + count);

        foreach (var binding in program.Displacements) {
            if (m_displacementOffsets[binding.Handle] != SdfFrameSampled.None) { continue; }
            m_displacementOffsets[binding.Handle] = ((uint)word);
            word = checked(((word + SdfFrameSampled.HeaderWords) + (2 * binding.Displacement.Values.Count)));
        }
        m_displacementsEnd = word;
    }
    // Packs the displacements' entries and notes, per handle, whether anything the pose kernel reads of it moved: its entry
    // word, its header or its values this frame (m_displacementMoved), so only the rows drawn through a moved handle pose
    // again and move where they stand (NoteDisplacedRows).
    private int PackDisplacements(SdfFrame frame, bool programMoved) {
        var moved = 0;
        var anyMoved = false;
        var catchingUp = false;
        var nextHandle = 0;

        m_displacementMoved.AsSpan().Clear();
        if (programMoved) {
            // The entry words as the table held them, compared before they are written so each handle knows its own.
            var held = MemoryMarshal.Cast<byte, uint>(span: m_frameSampledRegion.ContentsAt(offset: (((long)SdfFrameSampled.TableHeaderWords) * sizeof(uint)),
                length: (m_displacementOffsets.Length * sizeof(uint))));

            for (var handle = 0; (handle < m_displacementOffsets.Length); handle++) {
                m_displacementMoved[handle] = ((handle >= held.Length) || (held[handle] != m_displacementOffsets[handle]));
            }
            moved += WriteSampled(word: SdfFrameSampled.TableHeaderWords, words: m_displacementOffsets);
        }
        foreach (var binding in frame.Program.Displacements) {
            var handle = binding.Handle;

            if (handle < nextHandle) { continue; }
            nextHandle = (handle + 1);
            var word = ((int)m_displacementOffsets[handle]);

            if (programMoved) {
                var header = SampledScratch(words: SdfFrameSampled.HeaderWords);

                binding.Displacement.WriteHeader(header: header);

                var changed = WriteSampled(word: word, words: header);

                moved += changed;
                m_displacementMoved[handle] |= (changed != 0);
            }
            var now = frame.Sampled[handle];
            var before = (m_displacementCurrent[handle] ?? now);
            var valuesWord = (word + SdfFrameSampled.HeaderWords);

            if (m_displacementMoved[handle]) { m_displacementColumns[handle] = EveryColumn; }
            if (!ReferenceEquals(objA: now, objB: m_displacementCurrent[handle])) {
                var values = MemoryMarshal.Cast<float, uint>(span: now.Values);
                // A height field whose entry stood names the columns whose heights moved, so only the rows over them pose.
                var columns = ((!m_displacementMoved[handle] && (binding.Displacement is SdfHeightField field) && ((field.Width * field.Depth) == values.Length))
                    ? ChangedColumns(field: field, values: values, word: valuesWord)
                    : EveryColumn);
                var changed = WriteSampled(word: valuesWord, words: values);

                moved += changed;
                if (changed != 0) {
                    m_displacementColumns[handle] = (m_displacementMoved[handle] ? EveryColumn : columns);
                    m_displacementMoved[handle] = true;
                }
            }
            if (!ReferenceEquals(objA: before, objB: m_displacementPrevious[handle])) {
                moved += WriteSampled(word: (valuesWord + now.Values.Length), words: MemoryMarshal.Cast<float, uint>(span: before.Values));
            }
            m_displacementCurrent[handle] = now;
            m_displacementPrevious[handle] = before;
            catchingUp |= !ReferenceEquals(objA: before, objB: now);
            anyMoved |= m_displacementMoved[handle];
        }
        m_frameSampledMoving = catchingUp;
        if (anyMoved) { NoteDisplacedRows(); }
        return moved;
    }

    // The columns of every height field, and of a displacement whose moved values name no columns.
    private static readonly (int X0, int Z0, int X1, int Z1) EveryColumn = (int.MinValue, int.MinValue, int.MaxValue, int.MaxValue);

    // The least rectangle of a height field's columns whose new heights differ from the words the table holds, read before
    // they are written; an empty one (X1 below X0) when none differs.
    private (int X0, int Z0, int X1, int Z1) ChangedColumns(SdfHeightField field, ReadOnlySpan<uint> values, int word) {
        var held = MemoryMarshal.Cast<byte, uint>(span: m_frameSampledRegion.ContentsAt(offset: (((long)word) * sizeof(uint)), length: (values.Length * sizeof(uint))));
        var width = field.Width;
        var (x0, z0, x1, z1) = (int.MaxValue, int.MaxValue, -1, -1);

        for (var z = 0; (z < field.Depth); z++) {
            var now = values.Slice(start: (z * width), length: width);
            var was = held.Slice(start: (z * width), length: width);

            if (now.SequenceEqual(other: was)) { continue; }
            var first = now.CommonPrefixLength(other: was);
            var last = (width - 1);

            while ((last > first) && (now[last] == was[last])) { last--; }
            (x0, z0, x1, z1) = (Math.Min(val1: x0, val2: first), Math.Min(val1: z0, val2: z), Math.Max(val1: x1, val2: last), z);
        }
        return (x0, z0, x1, z1);
    }
    // Whether a displaced row reads any of a height field's columns in a rectangle: the columns its mesh's box samples
    // (sdfMeshHeightAt: the two column centres about each point, clamped onto the lattice), widened by one each way.
    private static bool ReadsColumns(SdfHeightField field, SdfMesh mesh, (int X0, int Z0, int X1, int Z1) columns) {
        if (columns == EveryColumn) { return true; }

        var low = mesh.PositionLow;
        var high = mesh.PositionHigh;
        var x0 = Math.Max(val1: 0, val2: (ColumnOf(at: low.X, origin: field.Origin.X, cell: field.Cell, count: field.Width) - 1));
        var x1 = Math.Min(val1: (field.Width - 1), val2: (ColumnOf(at: high.X, origin: field.Origin.X, cell: field.Cell, count: field.Width) + 1));
        var z0 = Math.Max(val1: 0, val2: (ColumnOf(at: low.Z, origin: field.Origin.Z, cell: field.Cell, count: field.Depth) - 1));
        var z1 = Math.Min(val1: (field.Depth - 1), val2: (ColumnOf(at: high.Z, origin: field.Origin.Z, cell: field.Cell, count: field.Depth) + 1));

        return ((x0 <= columns.X1) && (columns.X0 <= x1) && (z0 <= columns.Z1) && (columns.Z0 <= z1));

        static int ColumnOf(float at, float origin, float cell, int count) {
            var place = Math.Floor(d: ((((double)at) - origin) / cell));

            return (int)Math.Clamp(value: (double.IsFinite(d: place) ? place : 0d), min: 0d, max: (count - 1d));
        }
    }

    private sealed class ShadeFieldCursor {
        public readonly GpuRowCursor Rows = new();

        public SdfShadeField? Field;
        public int Word;
    }

    private int PackShadeFields(IReadOnlyList<SdfShadeField> fields, int count, int start, int headerWords, bool headersMoved) {
        var moved = 0;
        var valueWord = (start + headerWords);

        if (headersMoved) {
            var headers = SampledScratch(words: headerWords);

            headers[0] = ((uint)count);
            for (var index = 0; (index < count); index++) {
                var field = fields[index];

                field.WriteHeader(header: headers.Slice(length: SdfFrameSampled.FieldHeaderWords, start: (1 + (index * SdfFrameSampled.FieldHeaderWords))),
                    valuesWord: valueWord);
                valueWord += field.CellCount;
            }
            moved += WriteSampled(word: start, words: headers);
            valueWord = (start + headerWords);
        }

        for (var index = 0; (index < count); index++) {
            var field = fields[index];
            var cursor = m_shadeCursors[index]!;
            var source = field.Values;
            using var read = source.EnterRead();
            var revision = source.Revision;
            var relocated = ((cursor.Word != valueWord) || !ReferenceEquals(objA: cursor.Field, objB: field));

            if (relocated || (revision != cursor.Rows.Serial)) {
                _ = cursor.Rows.Collect(reader: source.Changes, through: revision, table: field, rows: field.CellCount,
                    revision: revision, into: m_shadeRuns, force: relocated);
                var values = MemoryMarshal.Cast<float, uint>(span: source.Values);

                for (var run = 0; (run < m_shadeRuns.Count); run++) {
                    var cell = m_shadeRuns.Start(index: run);

                    moved += WriteSampled(word: (valueWord + cell), words: values.Slice(start: cell, length: m_shadeRuns.Length(index: run)));
                }
                cursor.Rows.Commit();
                cursor.Field = field;
                cursor.Word = valueWord;
            }
            valueWord += field.CellCount;
        }
        return moved;
    }
    // Copies the frame's live form bands into the scratch, at most SdfFormBand.MaxBands of them: the bands keyed by slots
    // first, in the order of their first slots, the order the kernels search them in (sdfFormBandOf), then the bands keyed
    // by a displacement the frame's program holds, each with that displacement's handle (sdfFormBandOfDisplacement).
    // Returns how many, and how many lead keyed by slots.
    private int SortFormBands(IReadOnlyList<SdfFormBand> bands, SdfProgram program, out int slotBands) {
        var most = Math.Min(val1: bands.Count, val2: SdfFormBand.MaxBands);

        if (m_formBandScratch.Length < most) {
            m_formBandScratch = new SdfFormBand[most];
            m_formBandKeys = new int[most];
        }

        var count = 0;

        for (var index = 0; ((index < bands.Count) && (count < SdfFormBand.MaxBands)); index++) {
            if (bands[index].IsLive && (bands[index].Displacement is null)) { m_formBandScratch[count++] = bands[index]; }
        }
        m_formBandScratch.AsSpan(start: 0, length: count).Sort(comparison: static (left, right) => left.FirstSlot.CompareTo(value: right.FirstSlot));
        for (var index = 0; (index < count); index++) { m_formBandKeys[index] = m_formBandScratch[index].FirstSlot; }
        slotBands = count;
        for (var index = 0; ((index < bands.Count) && (count < SdfFormBand.MaxBands)); index++) {
            if (!bands[index].IsLive || (bands[index].Displacement is not { } displacement) || (HandleOf(displacement: displacement, program: program) is not { } handle)) { continue; }
            m_formBandKeys[count] = handle;
            m_formBandScratch[count++] = bands[index];
        }
        return count;
    }
    // The handle a displacement's draws carry in a program, or null for one the program does not draw through.
    private static int? HandleOf(SignedDistance.SdfDisplacement displacement, SdfProgram program) {
        foreach (var binding in program.Displacements) {
            if (ReferenceEquals(objA: binding.Displacement, objB: displacement)) { return binding.Handle; }
        }
        return null;
    }
    // Writes the sorted form bands' words (SdfFrameSampled's band layout), each band's first mote counted among those
    // before it and its count cut to what SdfFormBand.MaxMotes leaves; their draw rows wait for the frame's staged draws
    // (PackFormBandRows). Returns the motes the bands generate together.
    private uint PackFormBands(Span<uint> words, int count) {
        var motes = 0;

        for (var index = 0; (index < count); index++) {
            ref readonly var band = ref m_formBandScratch[index];
            var record = words.Slice(start: (index * SdfFrameSampled.BandWords), length: SdfFrameSampled.BandWords);
            var moteCount = Math.Clamp(value: band.MoteCount, min: 0, max: (SdfFormBand.MaxMotes - motes));
            var axis = Vector3.Normalize(value: band.Axis);

            record.Clear();
            record[SdfFrameSampled.BandFirstSlotWord] = (uint)m_formBandKeys[index];
            record[SdfFrameSampled.BandSlotCountWord] = ((band.Displacement is null) ? (uint)band.SlotCount : 1u);
            record[SdfFrameSampled.BandFlagsWord] = (band.Side switch {
                SdfFormBandSide.Swept => SdfFrameSampled.BandSweptFlag,
                SdfFormBandSide.Whole => SdfFrameSampled.BandWholeFlag,
                _ => 0u,
            } | (band.Parted ? SdfFrameSampled.BandPartedFlag : 0u) | ((band.Displacement is null) ? 0u : SdfFrameSampled.BandDisplacedFlag) |
                (band.Radial ? SdfFrameSampled.BandRadialFlag : 0u));
            record[SdfFrameSampled.BandSeedWord] = band.Seed;
            SdfProgram.WriteVector4(words: record, baseIndex: SdfFrameSampled.BandOriginWord, x: band.Origin.X, y: band.Origin.Y, z: band.Origin.Z, w: band.Low);
            SdfProgram.WriteVector4(words: record, baseIndex: SdfFrameSampled.BandAxisWord, x: axis.X, y: axis.Y, z: axis.Z, w: Math.Max(val1: band.High, val2: band.Low));
            SdfProgram.WriteVector4(words: record, baseIndex: SdfFrameSampled.BandEdgeWord, x: band.EdgeLight.X, y: band.EdgeLight.Y, z: band.EdgeLight.Z, w: Math.Max(val1: band.EdgeWidth, val2: 0f));
            SdfProgram.WriteVector4(words: record, baseIndex: SdfFrameSampled.BandSweepWord, x: Math.Max(val1: band.Roughness, val2: 0f), y: Math.Max(val1: band.NoiseScale, val2: 0f), z: Math.Max(val1: band.Elapsed, val2: 0f), w: band.Seconds);
            SdfProgram.WriteVector4(words: record, baseIndex: SdfFrameSampled.BandMoteLightWord, x: band.MoteLight.X, y: band.MoteLight.Y, z: band.MoteLight.Z, w: Math.Max(val1: band.MoteSize, val2: 0f));
            record[SdfFrameSampled.BandMoteWord] = (uint)moteCount;
            record[(SdfFrameSampled.BandMoteWord + 1)] = (uint)motes;
            record[(SdfFrameSampled.BandMoteWord + 2)] = BitConverter.SingleToUInt32Bits(value: Math.Max(val1: band.MoteSeconds, val2: 1e-3f));
            record[(SdfFrameSampled.BandMoteWord + 3)] = BitConverter.SingleToUInt32Bits(value: band.MoteSpeed);
            record[SdfFrameSampled.BandMotionWord] = BitConverter.SingleToUInt32Bits(value: band.MoteRise);
            record[(SdfFrameSampled.BandMotionWord + 1)] = BitConverter.SingleToUInt32Bits(value: band.MoteSwirl);
            motes += moteCount;
        }
        return (uint)motes;
    }
    // Names, for each form band the latest pack wrote, the staged draw rows riding its slots that its motes take surface
    // points from: up to SdfFrameSampled.BandRowCapacity of them, a group's drawn tier before its kept floor. Runs after
    // the frame's draws are staged, so a row named is the row the kernels read this frame (sdfMeshRecord).
    private void PackFormBandRows() {
        if ((m_formBandCount == 0) || (!m_formBandRowsOwed && (m_formBandDrawRevision == MeshRevision))) { return; }
        m_formBandRowsOwed = false;
        m_formBandDrawRevision = MeshRevision;

        var count = m_formBandCount;
        var capacity = SdfFrameSampled.BandRowCapacity;

        if (m_formBandRows.Length < (count * capacity)) { m_formBandRows = new uint[(count * capacity)]; }
        if (m_formBandRowCounts.Length < count) { m_formBandRowCounts = new int[count]; }
        Array.Clear(array: m_formBandRowCounts, index: 0, length: count);
        for (var pass = 0; (pass < 2); pass++) {
            for (var row = 0; (row < m_stagedCount); row++) {
                ref readonly var draw = ref m_stagedDraws[row];

                if ((draw.Mesh is null) || (draw.Band.IsFloor != (pass == 1))) { continue; }

                var band = ((draw.Displacement is { } displacement) ? FormBandOfDisplacement(handle: displacement.Handle, count: count) : -1);

                if ((band < 0) && (draw.FrameSlot is { } slot)) { band = FormBandOf(slot: slot, count: m_formBandSlotCount); }

                if ((band < 0) || (m_formBandRowCounts[band] >= capacity)) { continue; }
                m_formBandRows[((band * capacity) + m_formBandRowCounts[band]++)] = (uint)row;
            }
        }

        Span<uint> words = stackalloc uint[(1 + SdfFrameSampled.BandRowCapacity)];

        for (var band = 0; (band < count); band++) {
            words.Clear();
            words[0] = (uint)m_formBandRowCounts[band];
            m_formBandRows.AsSpan(start: (band * capacity), length: m_formBandRowCounts[band]).CopyTo(destination: words[1..]);
            if (m_frameSampledRegion.Write(bytes: MemoryMarshal.AsBytes(span: words[..1]), offset: (sizeof(uint) * ((m_formBandBase + (band * SdfFrameSampled.BandWords)) + SdfFrameSampled.BandMotionWord + 2))) |
                m_frameSampledRegion.Write(bytes: MemoryMarshal.AsBytes(span: words[1..]), offset: (sizeof(uint) * ((m_formBandBase + (band * SdfFrameSampled.BandWords)) + SdfFrameSampled.BandRowsWord)))) {
                m_frameSampledRevision++;
            }
        }
    }
    // The band keyed by a displacement handle, or -1: a walk over the bands after the slot bands.
    private int FormBandOfDisplacement(int handle, int count) {
        for (var band = m_formBandSlotCount; (band < count); band++) {
            if (m_formBandKeys[band] == handle) { return band; }
        }
        return -1;
    }
    // The sorted slot band whose run holds a slot, or -1.
    private int FormBandOf(int slot, int count) {
        var low = 0;
        var high = (count - 1);

        while (low <= high) {
            var middle = ((low + high) >> 1);
            ref readonly var band = ref m_formBandScratch[middle];

            if (slot < band.FirstSlot) { high = (middle - 1); } else if (slot >= (band.FirstSlot + band.SlotCount)) { low = (middle + 1); } else { return middle; }
        }
        return -1;
    }
    // A displaced draw's vertices move inside a box that stands, so each row drawn through a displacement the pack moved
    // poses again, and a static one is noted as moved where it stands (conceals), which owes the world's shadows its
    // rectangle at every entry. A row drawn through a displacement that stood is neither.
    private void NoteDisplacedRows() {
        for (var row = 0; (row < m_stagedCount); row++) {
            ref readonly var draw = ref m_stagedDraws[row];

            if ((draw.Displacement is not { } displacement) || ((uint)displacement.Handle >= (uint)m_displacementMoved.Length) || !m_displacementMoved[displacement.Handle]) { continue; }
            if ((displacement.Source is SdfHeightField field) && (draw.Mesh is { } mesh) && !ReadsColumns(field: field, mesh: mesh, columns: m_displacementColumns[displacement.Handle])) { continue; }
            m_posedRows.Touch(row: row, cause: SdfPoseCauses.Displacements);
            if (MotionSlotOf(in draw) >= 0) { continue; }
            var live = RowSelection(row: row, box: out var box, glass: out var glass);

            NoteMotion(cause: SdfMotionCause.Draw, row: row, wasLive: live, before: in box, wasGlass: glass, isLive: live, after: in box, isGlass: glass,
                wasCaster: !draw.CastsNoShadow, isCaster: !draw.CastsNoShadow, conceals: true);
        }
    }
}
/// <summary>One emitter's particles as the frame's sampled table numbers them: the first, how many, and the program they
/// shade with (<see langword="null"/> for the engine's response), which the particle pass dispatches as one run.</summary>
/// <param name="First">The run's first particle among the frame's.</param>
/// <param name="Count">The run's particles.</param>
/// <param name="Program">The program whose particle phase gives their light, or <see langword="null"/>.</param>
internal readonly record struct SdfParticleRun(int First, int Count, Puck.SignedDistance.SdfShadeProgram? Program);
