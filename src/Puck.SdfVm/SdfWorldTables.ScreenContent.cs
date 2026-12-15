using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;
using Puck.Commands;
using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.SdfVm;

public sealed partial class SdfWorldTables {
    private SdfGlyphAtlas? m_boundGlyphAtlas;
    // The surface text source these tables last synced from, its version then, how many slots it held, and each slot's
    // version as these tables last wrote it (0 for a slot they hold no glyphs for).
    private ISdfSurfaceTexts? m_textSource;
    private long m_textSourceVersion;
    private int m_textSourceSlots;
    internal int SurfaceTextSlots => m_textSourceSlots;
    private readonly long[] m_textVersions = new long[SdfSurfaceTextLayout.MaxTexts];

    // Binds the frame source's atlas to these tables once per atlas: the tables own their binding, so tables built anew
    // (a park's wake, a release) bind it again although the source supplies the same atlas, and a world load that
    // replaces or removes the atlas reaches each table that draws it.
    internal void ReconcileGlyphAtlas(SdfGlyphAtlas? atlas) {
        if (ReferenceEquals(m_boundGlyphAtlas, atlas)) { return; }
        SetGlyphAtlas(atlas: atlas);
        m_boundGlyphAtlas = atlas;
    }

    /// <summary>Reverts screen slot <paramref name="screenIndex"/> to the image or unbound-glass path (clears its decal
    /// descriptor's gridCols to 0 — the shader's "no decal" gate). A no-op if the slot carried no decal.</summary>
    /// <param name="screenIndex">The screen's identity, a program's declared <see cref="SdfScreenSurface.ScreenIndex"/>; a
    /// screen holding no slot this frame (<see cref="SettleScreenSlots"/>) takes no write.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="screenIndex"/> is negative or past <see cref="SdfProgramBuilder.MaxScreenIdentities"/>.</exception>
    public void ClearScreenDecal(int screenIndex) {
        if (!TryScreenSlot(screen: screenIndex, slot: out var slot)) { return; }
        ClearDecal(descriptor: slot);
        if (m_decalRuns[slot].Length > 0) {
            _ = m_decalPool.Free(start: (ulong)m_decalRuns[slot].Start);
            m_decalRuns[slot] = default;
        }
    }
    /// <summary>Supplies the glyphs surface text slot <paramref name="slot"/> draws for the next produced frame: the
    /// quads a text paint naming the slot (<see cref="SdfPaint.Text"/>) covers its material's surface with, sampled
    /// from the glyph atlas (<see cref="SetGlyphAtlas"/>). A call that reproduces the glyphs the slot already holds
    /// changes nothing.</summary>
    /// <param name="slot">The surface text slot (0..<see cref="SdfSurfaceTextLayout.MaxTexts"/>-1).</param>
    /// <param name="distanceRange">The atlas's distance range in texels (the antialiasing source; 0 = a raw coverage
    /// atlas).</param>
    /// <param name="glyphWords">The packed glyphs, <see cref="SdfSurfaceTextLayout.WordsPerGlyph"/> words each
    /// (<see cref="SdfSurfaceTextLayout"/> states the packing), at most <see cref="SdfSurfaceTextLayout.MaxGlyphs"/>
    /// glyphs; none clears the slot. A text the surface texts' shared pool has no room for clears the slot and counts
    /// in <see cref="DegradedSurfaceTexts"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> is out of range, or more than
    /// <see cref="SdfSurfaceTextLayout.MaxGlyphs"/> glyphs are supplied.</exception>
    /// <exception cref="ArgumentException"><paramref name="glyphWords"/> is not a whole number of glyphs.</exception>
    public void SetSurfaceText(int slot, float distanceRange, ReadOnlySpan<uint> glyphWords) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(other: SdfSurfaceTextLayout.MaxTexts, value: slot);

        var glyphs = (glyphWords.Length / SdfSurfaceTextLayout.WordsPerGlyph);

        if ((glyphs * SdfSurfaceTextLayout.WordsPerGlyph) != glyphWords.Length) {
            throw new ArgumentException(message: $"A surface text packs {SdfSurfaceTextLayout.WordsPerGlyph} words a glyph; got {glyphWords.Length} words.", paramName: nameof(glyphWords));
        }
        if (glyphs > SdfSurfaceTextLayout.MaxGlyphs) {
            throw new ArgumentOutOfRangeException(paramName: nameof(glyphWords), message: $"A surface text of {glyphs} glyphs exceeds the per-slot budget {SdfSurfaceTextLayout.MaxGlyphs}.");
        }
        if (glyphs == 0) {
            ClearSurfaceText(slot: slot);

            return;
        }

        var descriptor = (MaxScreenSurfaces + slot);
        var stored = DecalWords;
        ref var held = ref m_textRuns[slot];

        // A host supplies every slot every frame, mostly unchanged: the glyphs the slot already holds index nothing again.
        if (
            (held.Length > 0) &&
            (stored[(descriptor * DecalWordsPerCell)] == ((uint)glyphs)) &&
            (stored[((descriptor * DecalWordsPerCell) + 2)] == BitConverter.SingleToUInt32Bits(value: distanceRange)) &&
            glyphWords.SequenceEqual(other: stored.Slice(length: glyphWords.Length, start: ((SurfaceTextBase + held.Start) * DecalWordsPerCell)))
        ) {
            return;
        }

        var run = SdfSurfaceTextLayout.IndexedEntries(glyphWords: glyphWords, grid: out var grid);

        if (!TryRunOf(cells: (run.Length / DecalWordsPerCell), pool: m_textPool, run: ref held, start: out var start)) {
            ClearDecal(descriptor: descriptor);
            DegradedSurfaceTexts++;

            return;
        }

        var first = (SurfaceTextBase + start);

        WriteDecal(
            descriptor: descriptor,
            descriptorWords: [((uint)glyphs), ((uint)first), BitConverter.SingleToUInt32Bits(value: distanceRange), grid],
            first: first,
            run: run
        );
    }
    /// <summary>Brings the surface text slots to <paramref name="source"/>'s glyphs: a slot is written only when its
    /// version moved since these tables last wrote it, a slot past the source's last is cleared, and a call while the
    /// source's version stands writes nothing. Tables that sync from another source than the last write every slot the
    /// new source holds and clear the rest.</summary>
    /// <param name="source">The source, after its <see cref="ISdfSurfaceTexts.Refresh"/> for this frame.</param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    public void SyncSurfaceTexts(ISdfSurfaceTexts source) {
        ArgumentNullException.ThrowIfNull(argument: source);

        if (!ReferenceEquals(objA: source, objB: m_textSource)) {
            // No version of another source names these tables' glyphs: -1 matches none, so every held slot is written.
            Array.Fill(array: m_textVersions, value: -1L, startIndex: 0, count: m_textSourceSlots);
            m_textSource = source;
        } else if (source.Version == m_textSourceVersion) {
            return;
        }

        var versions = source.SlotVersions;
        var slots = Math.Min(val1: versions.Length, val2: SdfSurfaceTextLayout.MaxTexts);

        for (var slot = 0; (slot < slots); slot++) {
            if (versions[slot] == m_textVersions[slot]) { continue; }
            m_textVersions[slot] = versions[slot];
            if (source.Frame(slot: slot) is { } text) {
                SetSurfaceText(distanceRange: text.DistanceRange, glyphWords: text.Glyphs.Span, slot: slot);
            } else {
                ClearSurfaceText(slot: slot);
            }
        }
        for (var slot = slots; (slot < m_textSourceSlots); slot++) {
            if (m_textVersions[slot] == 0L) { continue; }
            m_textVersions[slot] = 0L;
            ClearSurfaceText(slot: slot);
        }
        m_textSourceSlots = slots;
        m_textSourceVersion = source.Version;
    }
    /// <summary>Clears surface text slot <paramref name="slot"/>: a paint naming it draws nothing, and the slot's run
    /// returns to the surface texts' pool. A no-op if the slot held no glyphs.</summary>
    /// <param name="slot">The surface text slot (0..<see cref="SdfSurfaceTextLayout.MaxTexts"/>-1).</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> is out of range.</exception>
    public void ClearSurfaceText(int slot) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(other: SdfSurfaceTextLayout.MaxTexts, value: slot);
        ClearDecal(descriptor: (MaxScreenSurfaces + slot));
        if (m_textRuns[slot].Length > 0) {
            _ = m_textPool.Free(start: (ulong)m_textRuns[slot].Start);
            m_textRuns[slot] = default;
        }
    }
    /// <summary>Gets how many surface texts found no room in the surface texts' shared pool
    /// (<see cref="SdfSurfaceTextLayout.PoolEntries"/>) over the tables' lifetime, each drawing nothing for the frame it
    /// was supplied.</summary>
    public long DegradedSurfaceTexts { get; private set; }

    // The first cell of the pool run a screen's grid of `cells` cells writes into (TryRunOf).
    private int DecalRunOf(int slot, int cells) {
        if (!TryRunOf(cells: cells, pool: m_decalPool, run: ref m_decalRuns[slot], start: out var start)) {
            throw new InvalidOperationException(message: $"A decal grid of {cells} cells on screen slot {slot} finds no free run in the screens' cell pool of {ScreenDecalPoolCells} (largest free {m_decalPool.LargestFree}).");
        }

        return start;
    }
    // The first cell of the run of `cells` cells a holder writes into: the run it holds when that fits, otherwise a new run
    // claimed from the pool after its old one is returned, false (holding none) when the pool has no room. The pool is the
    // one door that hands out runs, so no two holders' runs share a cell.
    private static bool TryRunOf(GpuRangeAllocator pool, ref (int Start, int Length) run, int cells, out int start) {
        if (run.Length >= cells) {
            start = run.Start;

            return true;
        }
        if (run.Length > 0) { _ = pool.Free(start: (ulong)run.Start); }
        run = default;
        if (!pool.TryAllocate(count: (ulong)cells, start: out var claimed)) {
            start = 0;

            return false;
        }
        run = ((int)claimed, cells);
        start = run.Start;

        return true;
    }
    // Zeroes one descriptor of the decal buffer, whose first word (a screen's grid columns, a surface text's glyph count)
    // is what the kernels gate on. A descriptor that is already clear is no change: a caller clears every frame, and the
    // decal revision moves only with the stored bytes.
    private void ClearDecal(int descriptor) {
        var descriptorBase = (descriptor * DecalWordsPerCell);

        if (DecalWords[descriptorBase] == 0u) {
            return;
        }

        ReadOnlySpan<uint> cleared = [0u, 0u, 0u, 0u];

        _ = m_decalRegion.Write(
            bytes: MemoryMarshal.AsBytes(span: cleared),
            offset: (descriptorBase * sizeof(uint))
        );
        m_decalRevision++;
    }
    // Writes one descriptor of the decal buffer and the run it names (a screen's cells, a surface text's glyphs), from
    // entry `first`. A provider that supplies the same content every produced frame must not look like new content, so a
    // call that reproduces the stored words writes nothing: the buffer is revision-tracked rather than hashed each frame,
    // and the decal revision is what re-renders the shading passes.
    private void WriteDecal(int descriptor, ReadOnlySpan<uint> descriptorWords, int first, ReadOnlySpan<uint> run) {
        var descriptorBase = (descriptor * DecalWordsPerCell);
        var runStart = (first * DecalWordsPerCell);
        var stored = DecalWords;

        if (
            descriptorWords.SequenceEqual(other: stored.Slice(length: DecalWordsPerCell, start: descriptorBase)) &&
            run.SequenceEqual(other: stored.Slice(length: run.Length, start: runStart))
        ) {
            return;
        }

        _ = m_decalRegion.Write(
            bytes: MemoryMarshal.AsBytes(span: descriptorWords),
            offset: (descriptorBase * sizeof(uint))
        );
        _ = m_decalRegion.Write(
            bytes: MemoryMarshal.AsBytes(span: run),
            offset: (runStart * sizeof(uint))
        );
        m_decalRevision++;
    }

    /// <summary>Uploads the single font atlas the <see cref="SdfShapeType.Glyph"/> primitive samples as a
    /// distance-level field, replacing any previously set atlas. Static: unlike a screen source (an external per-frame
    /// image-view handle), this copies the CPU pixels into a device image once and holds the sampleable view for the
    /// tables' lifetime; the next produced frame binds it. The atlas must carry single-channel signed-distance
    /// samples in alpha, as generated and imported MTSDF atlases do. Quantization, outline approximation, and
    /// filtering mean these samples are not an exact-distance guarantee. Supply the same pixels and dimensions
    /// used to compute each Glyph instruction's sampling correction. Passing <see langword="null"/> or empty pixels
    /// clears the atlas back to the neutral 1×1 filler. The tables keep the atlas's content identity
    /// (<see cref="GlyphAtlasContent"/>) beside its view, so a mesh bake samples a glyph only once these are the pixels
    /// its group's geometry hashed.</summary>
    /// <param name="atlas">The atlas, or <see langword="null"/> to clear.</param>
    /// <exception cref="ObjectDisposedException">The tables have been disposed.</exception>
    /// <exception cref="ArgumentException">The dimensions are zero, or the pixel buffer length is not width × height ×
    /// 4.</exception>
    public void SetGlyphAtlas(SdfGlyphAtlas? atlas) {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );

        if ((atlas is null) || atlas.Rgba.IsEmpty) {
            m_glyphAtlasView = 0;
            GlyphAtlasContent = 0UL;
            m_bindingRevision++;

            return;
        }

        var (rgbaPixels, width, height) = (atlas.Rgba, atlas.Width, atlas.Height);

        if (
            (0 == width) ||
            (0 == height)
        ) {
            throw new ArgumentException(message: "A glyph atlas must have non-zero dimensions.");
        }

        if (rgbaPixels.Length != checked((int)((width * height) * 4))) {
            throw new ArgumentException(
                message: $"A glyph atlas of {width}x{height} needs {((width * height) * 4)} RGBA bytes; got {rgbaPixels.Length}.",
                paramName: nameof(rgbaPixels)
            );
        }

        // The upload owns the image, its staging and the returned view, held for the tables' lifetime. A re-set re-uploads
        // through it: an unchanged extent keeps the view, and its copy is ordered after every earlier sampler on the queue
        // by its own barrier; a changed extent replaces the image and retires the old one behind the copy into the new
        // one (GpuSurfaceUpload). So no wait is needed here, and the handle is re-read every time.
        m_glyphAtlasUpload ??= m_gpu.SurfaceTransferFactory.CreateUpload();
        m_glyphAtlasView = m_glyphAtlasUpload.Upload(
            format: GlyphAtlasFormat,
            height: height,
            pixels: rgbaPixels,
            width: width
        );

        GlyphAtlasContent = atlas.Content;

        // A re-upload retires the previous view, and a retired handle value can come straight back as the new one, so the
        // value alone cannot tell a pass that its binding must be rewritten: the binding revision does.
        m_bindingRevision++;
    }
    /// <summary>Gets the content identity of the glyph atlas the tables bind (<see cref="SdfGlyphAtlas.Content"/>), or
    /// zero while they bind the filler: what a program's glyphs must name (<see cref="SdfProgram.GlyphAtlas"/>) for a bake
    /// to sample them here.</summary>
    public ulong GlyphAtlasContent { get; private set; }
    /// <summary>Binds a glyph decal (the material-level text tier) to screen slot <paramref name="screenIndex"/> for the
    /// next produced frame: the screen's ScreenSlab face then samples this grid of glyph cells + colours at the hit
    /// instead of a bound image (dense reading text, resolution-independent at walk-up distance — see
    /// <c>sdfSampleGlyphDecal</c>). The carrier geometry is the same screen-surface frame the image path uses (declared
    /// by <see cref="SdfProgramBuilder.ScreenSlab(Vector3, float, Vector3, Vector3, Vector3, int, SdfBlendOp, float, int)"/>);
    /// a glyph atlas must be uploaded (<see cref="SetGlyphAtlas"/>) for the letters to resolve. Re-set every frame the
    /// text changes; <see cref="ClearScreenDecal"/> reverts the slot to the image or unbound-glass path.</summary>
    /// <param name="screenIndex">The screen's identity, a program's declared <see cref="SdfScreenSurface.ScreenIndex"/>; a
    /// screen holding no slot this frame (<see cref="SettleScreenSlots"/>) takes no write.</param>
    /// <param name="columns">The grid column count (&gt; 0).</param>
    /// <param name="rows">The grid row count (&gt; 0).</param>
    /// <param name="distanceRange">The atlas's SDF distance range in texels (the AA source; 0 = a raw coverage atlas).</param>
    /// <param name="cellWords">The packed cells, row-major (rows × columns), <see cref="DecalWordsPerCell"/> uints each:
    /// (packedUvTopLeft, packedUvBottomRight [unorm2x16], fgRgba8, bgRgba8); a blank cell packs equal UV corners.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="screenIndex"/>/<paramref name="columns"/>/<paramref name="rows"/> out of range, or the grid exceeds <see cref="MaxScreenDecalCells"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="cellWords"/> is not <c>rows × columns × 4</c> uints.</exception>
    public void SetScreenDecal(int screenIndex, int columns, int rows, float distanceRange, ReadOnlySpan<uint> cellWords) {
        if (!TryScreenSlot(screen: screenIndex, slot: out var slot)) { return; }

        if (
            (columns <= 0) ||
            (rows <= 0)
        ) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(columns),
                message: "A decal grid must have positive columns and rows."
            );
        }

        var cellCount = (columns * rows);

        if (cellCount > MaxScreenDecalCells) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(columns),
                message: $"A decal grid of {columns}×{rows} = {cellCount} cells exceeds the per-screen budget {MaxScreenDecalCells}."
            );
        }

        if (cellWords.Length != (cellCount * DecalWordsPerCell)) {
            throw new ArgumentException(
                message: $"A {columns}×{rows} decal needs {(cellCount * DecalWordsPerCell)} cell words; got {cellWords.Length}.",
                paramName: nameof(cellWords)
            );
        }

        var cellBase = (DecalDescriptorCount + DecalRunOf(slot: slot, cells: cellCount));

        WriteDecal(
            descriptor: slot,
            descriptorWords: [((uint)columns), ((uint)rows), ((uint)cellBase), BitConverter.SingleToUInt32Bits(value: distanceRange)],
            first: cellBase,
            run: cellWords
        );
    }
    /// <summary>Sets how bright a screen's picture shows: a picture value of one is a display's peak luminance, in nits,
    /// which scales both its face and the light its GPU reduction casts into the room, and its face follows the
    /// brightness's share of the viewing eye's adaptation (<see cref="SdfScreenBrightness.Adaptation"/>). A screen whose face
    /// is an opening (<see cref="SdfScreenFace.Opening"/>) shows the luminance of the world beyond it as it is, so it takes
    /// a luminance of one and no adaptation whatever <paramref name="brightness"/> says. Call it after
    /// <see cref="SetScreenMapping"/>, whose face it reads.</summary>
    /// <param name="screenIndex">The screen's identity, a program's declared <see cref="SdfScreenSurface.ScreenIndex"/>; a
    /// screen holding no slot this frame (<see cref="SettleScreenSlots"/>) takes no write.</param>
    /// <param name="brightness">The display's brightness; a luminance of zero or less, or not finite, shows its default,
    /// and the adaptation is held to [0, 1], zero where it is not finite.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="screenIndex"/> is negative or past <see cref="SdfProgramBuilder.MaxScreenIdentities"/>.</exception>
    public void SetScreenBrightness(int screenIndex, SdfScreenBrightness brightness) {
        if (!TryScreenSlot(screen: screenIndex, slot: out var slot)) { return; }
        var row = (slot * ScreenMappingStride);
        var opening = (m_screenFaces[slot] == SdfScreenFace.Opening);
        var luminance = (opening ? 1f : ((float.IsFinite(f: brightness.Luminance) && (brightness.Luminance > 0f)) ? brightness.Luminance : SdfScreenEmission.DefaultLuminance));
        var adaptation = ((opening || !float.IsFinite(f: brightness.Adaptation)) ? 0f : Math.Clamp(value: brightness.Adaptation, min: 0f, max: 1f));
        var windowAdaptation = ((opening && float.IsFinite(f: brightness.WindowAdaptation)) ? Math.Clamp(value: brightness.WindowAdaptation, min: 0f, max: 1f) : 0f);
        Span<float> display = [adaptation, windowAdaptation];

        _ = m_screenMappingRegion.Write(bytes: MemoryMarshal.AsBytes(span: new ReadOnlySpan<float>(reference: in luminance)),
            offset: ((row + ScreenBoundOffset) + (sizeof(float) * 2)));
        _ = m_screenMappingRegion.Write(bytes: MemoryMarshal.AsBytes(span: display),
            offset: (row + ScreenDisplayOffset));
    }
    /// <summary>States whether a declared screen surface (see <see cref="SdfProgramBuilder"/>'s screen-surface
    /// <c>ScreenSlab</c> overload) at <paramref name="screenIndex"/> shows a source this frame: its row's bound flag, which
    /// gates every sample of it, and the screen count the screen-light loop runs to. A view's pass binds the source's
    /// image into the screen-source array from the images its render graph hands it (<see cref="SdfWorldPasses"/>),
    /// rewriting a bound slot's descriptor every frame, since a host's image handle is unique only among live objects. An
    /// unbound screen shades as unbound glass.</summary>
    /// <param name="screenIndex">The screen's identity, a program's declared <see cref="SdfScreenSurface.ScreenIndex"/>; a
    /// screen holding no slot this frame (<see cref="SettleScreenSlots"/>) takes no write.</param>
    /// <param name="bound">Whether the screen shows a source.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="screenIndex"/> is negative or past <see cref="SdfProgramBuilder.MaxScreenIdentities"/>.</exception>
    public void SetScreenBound(int screenIndex, bool bound) {
        if (!TryScreenSlot(screen: screenIndex, slot: out var slot)) { return; }

        var flag = (bound ? 1f : 0f);

        m_screenBound = (bound ? (m_screenBound | BitWords.Bit(index: slot)) : (m_screenBound & ~BitWords.Bit(index: slot)));
        _ = m_screenMappingRegion.Write(
            bytes: MemoryMarshal.AsBytes(span: new ReadOnlySpan<float>(reference: in flag)),
            offset: ((slot * ScreenMappingStride) + ScreenBoundOffset)
        );
    }
    /// <summary>Supplies (or clears) the mapping screen <paramref name="screenIndex"/> is drawn from for the next produced
    /// frame, and what its face is: the mapping its row publishes, whose draw form (<see cref="SourceMapping.Draw"/>) the
    /// screen shading reads for the warp, the layout, the fit's letterbox and the crop, and the display treatment its face
    /// draws the picture through. A screen shades its
    /// bound source only while it has a mapping; with none it shades as unbound glass. A call with the mapping and face
    /// already supplied packs nothing, and the region owes only the words a new mapping changes.</summary>
    /// <param name="screenIndex">The screen's identity, a program's declared <see cref="SdfScreenSurface.ScreenIndex"/>; a
    /// screen holding no slot this frame (<see cref="SettleScreenSlots"/>) takes no write.</param>
    /// <param name="mapping">The screen's surface mapping, or <see langword="null"/> for none.</param>
    /// <param name="face">The screen's face, which decides its luminance. A screen drawing a glyph decal
    /// (<see cref="SetScreenDecal"/>) publishes no mapping and keeps its face, so it shows at its display's luminance.</param>
    /// <param name="treatment">The display treatment the face draws its picture through; read only for a
    /// <see cref="SdfScreenFace.Display"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="screenIndex"/> is negative or past <see cref="SdfProgramBuilder.MaxScreenIdentities"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="mapping"/> is not drawable: its placement is not a
    /// surface, its warp declares no inverse, or its shape is invalid.</exception>
    public void SetScreenMapping(int screenIndex, SourceMapping? mapping, SdfScreenFace face, SdfScreenTreatment treatment = default) {
        if (!TryScreenSlot(screen: screenIndex, slot: out var slot)) { return; }

        if (
            ReferenceEquals(
                objA: m_screenMappings[slot],
                objB: mapping
            ) &&
            (m_screenFaces[slot] == face) &&
            (m_screenTreatments[slot] == treatment)
        ) {
            return;
        }

        // The first six of the ten float4 rows frame/sdf-screen-mapping.hlsli reads as ScreenMappingData: the warp's u and
        // v rows (coefficients of u, v and 1, then the face distance one warped unit spans), the image map's u and v rows
        // (coefficients, then whether the screen is mapped and whether it letterboxes), the crop (left, top, right,
        // bottom), and the crop inset by half a source pixel, which every sample is clamped to; then the seventh row's
        // sampler, the filter's value, and its face; then the treatment's two rows. The seventh row's bound flag is
        // SetScreenBound's.
        Span<float> floats = stackalloc float[(ScreenTreatmentOffset / sizeof(float)) - ScreenStateFloats];
        Span<float> treatmentFloats = stackalloc float[ScreenTreatmentFloats];

        treatmentFloats[0] = treatment.Scanlines;
        treatmentFloats[1] = treatment.SubpixelStripes;
        treatmentFloats[2] = treatment.Vignette;
        treatmentFloats[3] = treatment.Glint;
        treatmentFloats[4] = treatment.GlintPower;
        treatmentFloats[5] = treatment.CornerRadius;
        treatmentFloats[6] = treatment.EdgeSoftness;
        // The fourth float of the second row: whether the face draws the treatment at all.
        treatmentFloats[7] = (treatment.IsNone ? 0f : 1f);

        var sampler = 0f;
        var faceValue = ((float)face);

        floats.Clear();

        if (mapping is not null) {
            var draw = mapping.Draw();
            var warp = draw.Warp;
            var image = draw.Image;
            var crop = draw.Crop;
            var right = (crop.X + crop.Width);
            var bottom = (crop.Y + crop.Height);
            var halfTexel = (draw.Texel * 0.5f);

            floats[0] = warp.M11; floats[1] = warp.M21; floats[2] = warp.M31; floats[3] = FaceSpan(x: warp.M11, y: warp.M21);
            floats[4] = warp.M12; floats[5] = warp.M22; floats[6] = warp.M32; floats[7] = FaceSpan(x: warp.M12, y: warp.M22);
            floats[8] = image.M11; floats[9] = image.M21; floats[10] = image.M31; floats[11] = 1f;
            floats[12] = image.M12; floats[13] = image.M22; floats[14] = image.M32; floats[15] = (draw.Letterboxes ? 1f : 0f);
            floats[16] = crop.X; floats[17] = crop.Y; floats[18] = right; floats[19] = bottom;
            floats[20] = (crop.X + halfTexel.X); floats[21] = (crop.Y + halfTexel.Y); floats[22] = (right - halfTexel.X); floats[23] = (bottom - halfTexel.Y);
            sampler = ((float)draw.Filter);
        }

        _ = m_screenMappingRegion.Write(
            bytes: MemoryMarshal.AsBytes(span: floats),
            offset: (slot * ScreenMappingStride)
        );
        _ = m_screenMappingRegion.Write(
            bytes: MemoryMarshal.AsBytes(span: new ReadOnlySpan<float>(reference: in sampler)),
            offset: ((slot * ScreenMappingStride) + ScreenSamplerOffset)
        );
        _ = m_screenMappingRegion.Write(
            bytes: MemoryMarshal.AsBytes(span: new ReadOnlySpan<float>(reference: in faceValue)),
            offset: ((slot * ScreenMappingStride) + ScreenFaceOffset)
        );
        _ = m_screenMappingRegion.Write(
            bytes: MemoryMarshal.AsBytes(span: treatmentFloats),
            offset: ((slot * ScreenMappingStride) + ScreenTreatmentOffset)
        );
        m_screenMappings[slot] = mapping;
        m_screenFaces[slot] = face;
        m_screenTreatments[slot] = treatment;

        // The face distance one unit of a warped coordinate spans: the reciprocal of its gradient's length, or zero for a
        // warp that collapses the axis.
        static float FaceSpan(float x, float y) {
            var length = MathF.Sqrt(x: ((x * x) + (y * y)));

            return ((length > 0f) ? (1f / length) : 0f);
        }
    }
    /// <summary>Sets the update tier screen <paramref name="screenIndex"/> shows in a tier view
    /// (<see cref="DebugViewModes.ShowsRates"/>) for the next produced frame, which rides its ripple record. Pure host-side
    /// buffer state, so a call that reproduces the code already stored writes nothing.</summary>
    /// <param name="screenIndex">The screen's identity, a program's declared <see cref="SdfScreenSurface.ScreenIndex"/>; a
    /// screen holding no slot this frame (<see cref="SettleScreenSlots"/>) takes no write.</param>
    /// <param name="code">The screen's code; <see cref="SdfUpdateRateCode.None"/> outside a tier view.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="screenIndex"/> is negative or past <see cref="SdfProgramBuilder.MaxScreenIdentities"/>.</exception>
    public void SetScreenRate(int screenIndex, SdfUpdateRateCode code) {
        if (!TryScreenSlot(screen: screenIndex, slot: out var slot)) { return; }

        var value = ((float)code);

        m_screenRates[slot] = value;
        _ = m_screenMappingRegion.Write(
            bytes: MemoryMarshal.AsBytes(span: new ReadOnlySpan<float>(reference: in value)),
            offset: ((slot * ScreenMappingStride) + ScreenRateOffset)
        );
    }
    /// <summary>Sets (or clears) the ripple screen <paramref name="screenIndex"/> shows for the next produced frame: the
    /// clock and contacts an opening that opts in refracts its image by. A screen with no ripple shades undistorted.
    /// Pure host-side buffer state, so a call that reproduces the record already stored writes nothing.</summary>
    /// <param name="screenIndex">The screen's identity, a program's declared <see cref="SdfScreenSurface.ScreenIndex"/>; a
    /// screen holding no slot this frame (<see cref="SettleScreenSlots"/>) takes no write.</param>
    /// <param name="ripple">The screen's ripple, or <see langword="null"/> for none.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="screenIndex"/> is negative or past <see cref="SdfProgramBuilder.MaxScreenIdentities"/>.</exception>
    public void SetScreenRipple(int screenIndex, SdfScreenRipple? ripple) {
        if (!TryScreenSlot(screen: screenIndex, slot: out var slot)) { return; }

        // Row 0: enabled, clock, rate, lifetime. Rows 1..4: contacts (u, v, age, strength).
        // Row 5 (wave): idleAmplitude, contactAmplitude, speed, ringLength.
        // Row 6 (glow): glowColor.rgb * glow, edge.
        // KEEP IN SYNC with ScreenRippleData in frame/sdf-screen-mapping.hlsli.
        Span<float> floats = stackalloc float[(SdfScreenRipple.Rows * 4)];

        floats.Clear();

        floats[2] = m_screenRates[slot];

        if (ripple is { } set) {
            var style = set.Style;

            floats[0] = 1f;
            floats[1] = set.Clock;
            floats[3] = style.Lifetime;
            Pack(contact: set.Contact0, destination: floats[4..]);
            Pack(contact: set.Contact1, destination: floats[8..]);
            Pack(contact: set.Contact2, destination: floats[12..]);
            Pack(contact: set.Contact3, destination: floats[16..]);
            floats[20] = style.IdleAmplitude;
            floats[21] = style.ContactAmplitude;
            floats[22] = style.Speed;
            floats[23] = style.RingLength;
            floats[24] = (style.GlowColor.X * style.Glow);
            floats[25] = (style.GlowColor.Y * style.Glow);
            floats[26] = (style.GlowColor.Z * style.Glow);
            floats[27] = style.Edge;
        }

        _ = m_screenMappingRegion.Write(
            bytes: MemoryMarshal.AsBytes(span: floats),
            offset: ((slot * ScreenMappingStride) + ScreenRippleOffset)
        );

        static void Pack(Vector4 contact, Span<float> destination) {
            destination[0] = contact.X;
            destination[1] = contact.Y;
            destination[2] = contact.Z;
            destination[3] = contact.W;
        }
    }
    /// <summary>Overwrites screen <paramref name="screenIndex"/>'s world-space sampling frame for the next produced
    /// frame — the per-frame counterpart of the screen-surface table <see cref="UploadProgram"/> otherwise writes only
    /// once, at program upload. A slab riding a moving rig must call
    /// this every frame its geometry moves, or its sampling frame goes stale relative to the geometry the dynamic
    /// transform already moved (a mismatched frame sizes/rotates/positions the sampled image wrong without affecting
    /// the geometry at all — see <see cref="SdfProgramBuilder.ScreenSlab(Vector3, float, Vector3, Vector3, Vector3, int, SdfBlendOp, float, int)"/>'s
    /// frame contract). Pure host-side buffer state: the shader's <c>screenSurfaces[screenIndex]</c> read
    /// (<c>shade/sdf-environment.hlsli</c>) already resolves at shading time with no HLSL change required for this seam — only the
    /// host-side table this call patches needed to become writable per frame. A call that reproduces the entry's
    /// current values (a static screen, or a rig sampled at an unchanged pose) is a no-op — it does not dirty the
    /// upload; the GPU table only re-uploads on an actual change.</summary>
    /// <param name="screenIndex">The screen's identity, a program's declared <see cref="SdfScreenSurface.ScreenIndex"/>; a
    /// screen holding no slot this frame (<see cref="SettleScreenSlots"/>) takes no write.</param>
    /// <param name="origin">The front face's world-space center this frame.</param>
    /// <param name="right">The unit world-space axis the UV's U increases along this frame (need not be pre-normalized —
    /// normalized here, matching <see cref="SdfProgramBuilder.ScreenSlab(Vector3, float, Vector3, Vector3, Vector3, int, SdfBlendOp, float, int)"/>'s contract).</param>
    /// <param name="up">The unit world-space axis the UV's V increases against this frame (V = 0 at the top; normalized here).</param>
    /// <param name="halfWidth">The half-extent along <paramref name="right"/> this frame.</param>
    /// <param name="halfHeight">The half-extent along <paramref name="up"/> this frame.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="screenIndex"/> is negative or past <see cref="SdfProgramBuilder.MaxScreenIdentities"/>.</exception>
    public void SetScreenSurface(int screenIndex, Vector3 origin, Vector3 right, Vector3 up, float halfWidth, float halfHeight) {
        if (!TryScreenSlot(screen: screenIndex, slot: out var slot)) { return; }
        m_screenCarried |= BitWords.Bit(index: slot);
        WriteSurfaceRow(halfHeight: halfHeight, halfWidth: halfWidth, origin: origin, right: Vector3.Normalize(value: right), slot: slot, up: Vector3.Normalize(value: up));
    }
    // Writes a slot's surface row: 3 float4 (right.xyz+halfWidth, up.xyz+halfHeight, origin.xyz+range), the slot keeping
    // the range its last frame sized. KEEP IN SYNC with frame/sdf-environment.hlsli's ScreenSurfaceData. The residency
    // polls this every frame via transform providers, often with an unchanged value (a static screen, or a rig sampled at
    // the same pose); the region owes only the words that actually changed.
    private void WriteSurfaceRow(int slot, Vector3 origin, Vector3 right, Vector3 up, float halfWidth, float halfHeight) {
        Span<float> floats = stackalloc float[(ScreenSurfaceByteLength / sizeof(float))];

        floats[0] = right.X; floats[1] = right.Y; floats[2] = right.Z; floats[3] = halfWidth;
        floats[4] = up.X; floats[5] = up.Y; floats[6] = up.Z; floats[7] = halfHeight;
        floats[8] = origin.X; floats[9] = origin.Y; floats[10] = origin.Z; floats[11] = m_screenReach[slot];
        _ = m_screenSurfaceRegion.Write(bytes: MemoryMarshal.AsBytes(span: floats), offset: (slot * ScreenSurfaceByteLength));
    }

    // One past the highest screen slot that lights (a bound source or an emitter face), or zero when none does: the
    // screens shading's light walk and the emission reduction run to.
    internal uint BoundScreenCount() => (uint)BitWords.Span(mask: (m_screenBound | m_screenEmitters));

    // Inspect the actual staged words rather than the provider's intended
    // frame. The mapping is one-based. The shader indexes the decal and
    // face tables by the resulting zero-based slot.
    internal string DescribeTextGrid(int screen) {
        var slot = SlotOfScreen(screen);
        if (slot < 0) { return $"text-screen={screen} slot=none"; }
        var map = MemoryMarshal.Cast<byte, uint>(m_screenMappingRegion.Contents);
        var mapped = map[ScreenSlotMapOffset / sizeof(uint) + screen];
        var brightness = BitConverter.UInt32BitsToSingle(map[(slot * ScreenMappingStride + ScreenBoundOffset) / sizeof(uint) + 2]);
        var surface = MemoryMarshal.Cast<byte, float>(m_screenSurfaceRegion.Contents)[(slot * ScreenSurfaceByteLength / sizeof(float))..];
        var words = DecalWords;
        var descriptor = slot * DecalWordsPerCell;
        var columns = (int)words[descriptor];
        var rows = (int)words[descriptor + 1];
        var first = (int)words[descriptor + 2] * DecalWordsPerCell;
        var glyphs = 0;
        for (var cell = 0; cell < columns * rows; cell++) {
            var offset = first + cell * DecalWordsPerCell;
            if (words[offset] != words[offset + 1]) { glyphs++; }
        }
        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"text-screen={screen} slot={slot} map-word={mapped} grid={columns}x{rows} glyphs={glyphs} half={surface[3]:0.###}x{surface[7]:0.###} luminance={brightness:0.###}");
    }

    // The decal table as the descriptor band + cell region's words.
    private ReadOnlySpan<uint> DecalWords => MemoryMarshal.Cast<byte, uint>(span: m_decalRegion.Contents);

    // The slot a screen holds this frame (SettleScreenSlots), false for a screen holding none: a write to a screen that is
    // not resident has nowhere to land and changes nothing, and the screen shades as one with no source.
    private bool TryScreenSlot(int screen, out int slot) {
        if (
            (screen < 0) ||
            (screen >= SdfProgramBuilder.MaxScreenIdentities)
        ) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(screen),
                message: $"A screen index must be 0..{(SdfProgramBuilder.MaxScreenIdentities - 1)}."
            );
        }
        slot = SlotOfScreen(screen: screen);

        return (slot >= 0);
    }
}
