using System.Globalization;
using System.Numerics;
using System.Text;
using Puck.Maths;
using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.Text;
using Puck.World.Authoring;

namespace Puck.World.Client;

/// <summary>
/// The glyphs one world's text paints draw (<see cref="PalettePaintDocument.Text"/>): for every surface text slot of
/// the document the mirror holds (<see cref="WorldPresentationManifest.SurfaceTexts"/>), the quads of the paint's
/// template with its placeholders read from the mirror, laid out in the paint's box through the world's own font
/// catalog (<see cref="TextLayout"/>, or <see cref="MathLayout"/> for a math text) and, for marked-up text, moved,
/// sized, faded and tinted a glyph at a time (<see cref="TextGlyphChannel"/>).
/// <para>Each slot's template is parsed once a document into its literal runs and the mirror slots its placeholders
/// read. A refresh on which the mirror moved compares each read's change stamp and resolves again only the slots whose
/// reads moved, so the work a move costs follows the texts it reaches, not the world's texts. A slot's layout is kept
/// while the text it resolves to and the catalog hold; a text whose markup animates packs its quads again at every
/// refresh from the kept layout. A slot's version moves when its glyphs change (<see cref="ISdfSurfaceTexts"/>), so
/// the renderer writes only the slots that moved.</para>
/// </summary>
/// <remarks>Presentation only, used on the thread that presents frames. The surface text tier draws a glyph's offset,
/// scale, coverage and tint; it has no weight, so a <c>weight</c> effect draws as plain text.</remarks>
public sealed class WorldSurfaceTexts : ISdfSurfaceTexts {
    // The content clock's resolution: a text effect's motion is a function of this tick alone.
    private const float TicksPerSecond = 1000f;
    // An em's share one unit of an effect's amplitude moves a glyph by, for a text that authors no effectUnit.
    private const float DefaultEffectUnitEms = (1f / 32f);

    private readonly Func<PackedFontAtlasCatalog?> m_catalog;
    private readonly WorldStateMirror m_mirror;
    private readonly TextLayout m_layout = new();
    private readonly MathLayout m_mathLayout = new();
    private readonly StringBuilder m_spelling = new();

    private WorldPresentationManifest? m_manifest;
    private PackedFontAtlasCatalog? m_laidCatalog;
    private Slot[] m_slots = [];
    private long[] m_versions = [];
    // Every placeholder of every slot's templates: the token, the mirror slot it reads, the change stamp it was last
    // resolved at, and the surface text slot that reads it.
    private Read[] m_reads = [];
    private int m_readCount;
    // The slots a moved read marked since the last refresh resolved them.
    private int[] m_dirty = [];
    private int m_dirtyCount;
    // The slots whose markup animates, which pack again at every refresh.
    private int[] m_moving = [];
    private int m_movingCount;
    private bool m_movingStale;
    private int m_generation = int.MinValue;
    private int m_revision = int.MinValue;
    private long m_version;
    private int m_refreshes;
    private double m_seconds;
    private bool m_stale = true;

    /// <summary>Initializes a new instance of the <see cref="WorldSurfaceTexts"/> class.</summary>
    /// <param name="mirror">The mirror every placeholder reads through, whose installed document's manifest names the
    /// slots.</param>
    /// <param name="catalog">The world's resolved font catalog, or <see langword="null"/> while it has none.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public WorldSurfaceTexts(WorldStateMirror mirror, Func<PackedFontAtlasCatalog?> catalog) {
        ArgumentNullException.ThrowIfNull(argument: mirror);
        ArgumentNullException.ThrowIfNull(argument: catalog);

        m_mirror = mirror;
        m_catalog = catalog;
    }

    /// <inheritdoc/>
    public long Version => m_version;
    /// <inheritdoc/>
    public ReadOnlySpan<long> SlotVersions => m_versions;

    /// <summary>Sets the presentation time the next refresh's text effects are read at.</summary>
    /// <param name="seconds">The presentation clock, in seconds.</param>
    public void Advance(double seconds) => m_seconds = seconds;
    /// <summary>Lays every slot out again at the next refresh: a delivery may have changed a paint or the fonts.</summary>
    public void Invalidate() {
        for (var slot = 0; (slot < m_slots.Length); slot++) {
            m_slots[slot].Laid = null;
        }
        m_stale = true;
    }
    /// <inheritdoc/>
    public SdfSurfaceTextFrame? Frame(int slot) => (((slot >= 0) && (slot < m_slots.Length)) ? m_slots[slot].Frame : null);
    /// <inheritdoc/>
    public void Refresh() {
        var manifest = m_mirror.Manifest;

        if (!ReferenceEquals(objA: manifest, objB: m_manifest)) {
            Rebuild(manifest: manifest);
        }

        var catalog = m_catalog();

        if (!ReferenceEquals(objA: catalog, objB: m_laidCatalog)) {
            m_laidCatalog = catalog;
            m_stale = true;
        }
        // A registration change may retire or reuse any slot a read found, so every read finds its slot again.
        if (m_mirror.Generation != m_generation) {
            m_generation = m_mirror.Generation;
            m_revision = m_mirror.Revision;
            for (var index = 0; (index < m_readCount); index++) {
                ref var read = ref m_reads[index];

                read.Slot = m_mirror.SlotOf(conversion: WorldStateConversion.Number, token: read.Token);
                read.Stamp = m_mirror.Changed(slot: read.Slot);
            }
            m_stale = true;
        } else if (m_mirror.Revision != m_revision) {
            m_revision = m_mirror.Revision;
            for (var index = 0; (index < m_readCount); index++) {
                ref var read = ref m_reads[index];
                var stamp = m_mirror.Changed(slot: read.Slot);

                if (stamp != read.Stamp) {
                    read.Stamp = stamp;
                    MarkDirty(slot: read.Owner);
                }
            }
        }

        m_refreshes++;
        if (m_stale) {
            m_stale = false;
            m_dirtyCount = 0;
            for (var slot = 0; (slot < m_slots.Length); slot++) {
                m_slots[slot].Dirty = false;
                ResolveSlot(catalog: catalog, slot: slot);
            }
        } else {
            for (var index = 0; (index < m_dirtyCount); index++) {
                var slot = m_dirty[index];

                m_slots[slot].Dirty = false;
                ResolveSlot(catalog: catalog, slot: slot);
            }
            m_dirtyCount = 0;
        }
        if (m_movingStale) {
            m_movingStale = false;
            m_movingCount = 0;
            for (var slot = 0; (slot < m_slots.Length); slot++) {
                if (m_slots[slot].Layout.Moves) { m_moving[m_movingCount++] = slot; }
            }
        }
        for (var index = 0; (index < m_movingCount); index++) {
            var slot = m_moving[index];

            if (m_slots[slot].Refreshed != m_refreshes) { PackSlot(slot: slot); }
        }
    }
    /// <summary>Describes every math text slot as the latest refresh laid it out: its slot, the formulas it brings in,
    /// the term it highlights, the live values it shows, its scroll (the share asked and the offset shown, in the paint
    /// frame's units, against the most it can scroll), its lines and its glyphs.</summary>
    /// <returns>One line a math text slot, in slot order; none while no math text has been laid out.</returns>
    public IReadOnlyList<string> DescribeMath() {
        var lines = new List<string>();

        for (var slot = 0; (slot < m_slots.Length); slot++) {
            ref var held = ref m_slots[slot];

            if (held.Layout.Expansion is not { } expansion) { continue; }

            var overflow = MathF.Max(x: 0f, y: (held.Layout.Layout.Height - (2f * held.Layout.Half.Y)));

            lines.Add(item: string.Create(provider: CultureInfo.InvariantCulture, handler: $"slot={slot} formulas=[{string.Join(separator: ",", values: expansion.Formulas)}] highlight={expansion.Highlight ?? "none"} values=[{string.Join(separator: ",", values: expansion.Values.Select(selector: static value => $"{value.Key}={value.Value}"))}] scroll={held.Scroll:0.###} shown={held.Offset:0.####}/{overflow:0.####} lines={expansion.Lines.Count} height={held.Layout.Layout.Height:0.####} box={(2f * held.Layout.Half.Y):0.####} glyphs={held.Frame?.Glyphs.Length / SdfSurfaceTextLayout.WordsPerGlyph ?? 0}"));
        }

        return lines;
    }

    // Parses every slot's templates of a newly installed document once, and gives every slot a fresh version so a
    // consumer writes each again.
    private void Rebuild(WorldPresentationManifest manifest) {
        var texts = manifest.SurfaceTexts;
        var count = Math.Min(val1: texts.Length, val2: SdfSurfaceTextLayout.MaxTexts);

        m_manifest = manifest;
        m_slots = new Slot[count];
        m_versions = new long[count];
        m_dirty = new int[count];
        m_moving = new int[count];
        m_dirtyCount = 0;
        m_movingCount = 0;
        m_readCount = 0;
        for (var slot = 0; (slot < count); slot++) {
            var authored = texts[slot].Paint.Text;
            var instance = texts[slot].Instance;

            m_versions[slot] = ++m_version;
            if (authored is null) { continue; }
            // A text reading an instance's state spells that instance's cells (WorldPlacementInstances).
            m_slots[slot].Template = Compile(line: WorldPlacementInstances.Resolve(instance: instance, text: (authored.Template ?? string.Empty)), owner: slot);
            m_slots[slot].ScrollTemplate = ((authored.Scroll is { } scroll) ? Compile(line: WorldPlacementInstances.Resolve(instance: instance, text: scroll), owner: slot) : null);
        }
        m_generation = int.MinValue;
        m_stale = true;
    }
    // A template as its literal runs and its placeholders' reads; a line with no placeholder, or one that does not
    // parse, is its own literal, and a placeholder naming no state binding spells nothing.
    private Part[] Compile(string line, int owner) {
        if ((!line.Contains(value: '{') && !line.Contains(value: '}')) || !WorldScreenText.TryParse(error: out _, line: line, segments: out var segments)) {
            return [new Part(Literal: line, Read: -1)];
        }

        var parts = new List<Part>(capacity: segments.Count);

        foreach (var segment in segments) {
            if (!segment.IsPlaceholder) {
                parts.Add(item: new Part(Literal: segment.Text, Read: -1));
            } else if (StateBinding.TryParse(binding: out _, token: segment.Text)) {
                if (m_readCount == m_reads.Length) { Array.Resize(array: ref m_reads, newSize: Math.Max(val1: 16, val2: (m_reads.Length * 2))); }
                m_reads[m_readCount] = new Read { Owner = owner, Slot = -1, Token = segment.Text };
                parts.Add(item: new Part(Literal: null, Read: m_readCount++));
            }
        }

        return [.. parts];
    }
    private void MarkDirty(int slot) {
        ref var held = ref m_slots[slot];

        if (held.Dirty) { return; }
        held.Dirty = true;
        m_dirty[m_dirtyCount++] = slot;
    }
    // A template spelled from the mirror's current samples.
    private string Spell(Part[] parts) {
        if (parts is [{ Literal: { } only }]) { return only; }
        m_spelling.Clear();
        foreach (var part in parts) {
            if (part.Literal is { } literal) {
                m_spelling.Append(value: literal);
            } else {
                WorldBakedColors.AppendCell(builder: m_spelling, value: m_mirror.Sample(slot: m_reads[part.Read].Slot).Value);
            }
        }

        return m_spelling.ToString();
    }
    // Resolves a slot's templates, lays the text out again when it or the catalog changed, and packs it.
    private void ResolveSlot(int slot, PackedFontAtlasCatalog? catalog) {
        ref var held = ref m_slots[slot];
        var text = ((held.Template is { } template) ? Spell(parts: template) : null);
        var moved = held.Layout.Moves;

        held.Scroll = ((held.ScrollTemplate is { } scroll) ? ScrollShare(text: Spell(parts: scroll)) : 0f);
        held.Refreshed = m_refreshes;
        if ((text is not { Length: > 0 }) || (catalog is null)) {
            held.Laid = null;
            held.Catalog = null;
            held.Layout = default;
            Publish(frame: null, slot: slot);
        } else {
            if (!string.Equals(a: held.Laid, b: text, comparisonType: StringComparison.Ordinal) || !ReferenceEquals(objA: held.Catalog, objB: catalog)) {
                held.Laid = text;
                held.Catalog = catalog;
                held.Layout = Lay(atlas: catalog.Resolve(name: m_manifest!.SurfaceTexts[slot].Paint.Text!.Font), paint: m_manifest.SurfaceTexts[slot].Paint, text: text);
                held.Packed = false;
            }
            PackSlot(slot: slot);
        }
        m_movingStale |= (held.Layout.Moves != moved);
    }
    // Packs a laid-out slot's quads when it has none yet, its markup animates, or its scroll moved.
    private void PackSlot(int slot) {
        ref var held = ref m_slots[slot];

        held.Refreshed = m_refreshes;
        if ((held.Laid is null) || (held.Catalog is not { } catalog)) { return; }

        var paint = m_manifest!.SurfaceTexts[slot].Paint;
        // A math text scrolls its share of the overflow past the box up out of it; the box's top edge clips it.
        var offset = (held.Layout.Expansion is null
            ? 0f
            : (held.Scroll * MathF.Max(x: 0f, y: (held.Layout.Layout.Height - (2f * held.Layout.Half.Y)))));

        if (!held.Packed || held.Layout.Moves || (offset != held.Offset)) {
            held.Offset = offset;
            held.Packed = true;
            Publish(frame: Pack(atlas: catalog.Resolve(name: paint.Text!.Font), held: ref held, offset: offset, text: paint.Text), slot: slot);
        }
    }
    private void Publish(int slot, SdfSurfaceTextFrame? frame) {
        ref var held = ref m_slots[slot];

        if (ReferenceEquals(objA: held.Frame, objB: frame)) { return; }
        held.Frame = frame;
        m_versions[slot] = ++m_version;
    }
    private static float ScrollShare(string text) => ((float.TryParse(s: text, style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out var share) && float.IsFinite(f: share))
        ? Math.Clamp(value: share, min: 0f, max: 1f)
        : 0f);
    // Lays a paint's resolved text out in its box: the anchored line (or, with no anchor, the whole block) on the box's
    // middle, placed across its width by the text's alignment, and shrunk to the box when the text asks to fit; a math
    // text from the box's top-left corner. Every length is in the paint frame's units, about the box's centre.
    private Laid Lay(PalettePaintDocument paint, string text, FontAtlas atlas) {
        var authored = paint.Text!;
        var bound = paint.ToPaint(resolve: static _ => Vector3.Zero).Shape.Bound;
        var half = new Vector2(x: bound.HalfExtents.X, y: bound.HalfExtents.Y);

        if (authored.Math) {
            var expansion = WorldMathText.Expand(text: text);
            var mathLayout = m_mathLayout.Layout(
                atlas: atlas,
                lines: expansion.Lines,
                options: new MathLayoutOptions(
                    FixedPitch: authored.Pitch,
                    Highlight: expansion.Highlight,
                    HighlightTint: expansion.HighlightTint,
                    LineSpacing: (authored.LineSpacing ?? 1f),
                    MaxLineWidth: (2f * half.X)
                ),
                scale: authored.EmHeight
            );

            return new Laid(Expansion: expansion, Fit: 1f, Half: half, Layout: mathLayout, Moves: false, Origin: new Vector2(x: -half.X, y: half.Y), Spans: Spans(layout: mathLayout, moves: out _));
        }

        var options = authored.LayoutOptions(boxWidth: (2f * half.X));
        var layout = (authored.Markup
            ? m_layout.Layout(atlas: atlas, options: options, runes: BbCodeTextMarkup.EnrichRunes(markup: text), scale: authored.EmHeight)
            : m_layout.Layout(atlas: atlas, options: options, scale: authored.EmHeight, text: text));
        var fit = 1f;

        if (authored.Fit && (layout.Width > 0f) && (layout.Height > 0f)) {
            fit = MathF.Min(x: 1f, y: MathF.Min(x: ((2f * half.X) / layout.Width), y: ((2f * half.Y) / layout.Height)));
        }

        // The layout's x origin is its alignment's anchor: a left-aligned line starts at it, a centred line is centred
        // on it and a right-aligned line ends at it (TextLayout), so the anchor goes to the box's matching edge or middle.
        var anchor = (authored.Alignment switch {
            TextAlignment.Left => -half.X,
            TextAlignment.Right => half.X,
            _ => 0f,
        });
        // An anchored layout already stands its anchor line at zero (TextLayout). Otherwise the first baseline stands at
        // zero and the block runs from the ascender above it down its whole height.
        var top = (atlas.Metrics.Ascender * authored.EmHeight);
        var lift = ((authored.Anchor is null) ? -((top - (0.5f * layout.Height)) * fit) : 0f);
        var spans = Spans(layout: layout, moves: out var moves);

        return new Laid(Expansion: null, Fit: fit, Half: half, Layout: layout, Moves: moves, Origin: new Vector2(x: anchor, y: lift), Spans: spans);
    }
    // Each glyph's ordinal within its run of one effect, and whether any effect moves.
    private static int[] Spans(TextLayoutResult layout, out bool moves) {
        var spans = new int[layout.Placements.Count];

        moves = false;
        for (var index = 0; (index < spans.Length); index++) {
            var effect = layout.Placements[index].Effect;

            spans[index] = (((index > 0) && (effect == layout.Placements[(index - 1)].Effect)) ? (spans[(index - 1)] + 1) : 0);
            moves |= effect.IsMotion;
        }

        return spans;
    }
    // Packs a laid-out text's glyph quads (SdfSurfaceTextLayout): each glyph's plane rectangle, raised by the scroll
    // offset, then its effect's channel at the current content tick. A glyph wholly outside the box draws nothing and
    // packs nothing. A packing equal to the slot's frame answers that frame, so its version stands.
    private SdfSurfaceTextFrame? Pack(PalettePaintTextDocument text, ref Slot held, FontAtlas atlas, float offset) {
        ref readonly var layout = ref held.Layout;
        var placements = layout.Layout.Placements;

        if ((placements.Count == 0) || !(layout.Half.X > 0f) || !(layout.Half.Y > 0f)) {
            return null;
        }

        var capacity = (Math.Min(val1: placements.Count, val2: SdfSurfaceTextLayout.MaxGlyphs) * SdfSurfaceTextLayout.WordsPerGlyph);
        var scratch = ((held.Scratch is { } existing && (existing.Length >= capacity)) ? existing : (held.Scratch = new uint[capacity]));
        var wordCount = 0;
        var effectUnit = ((text.EffectUnit ?? (text.EmHeight * DefaultEffectUnitEms)) * layout.Fit);
        var tick = ((long)(m_seconds * TicksPerSecond));
        var origin = (layout.Origin + new Vector2(x: 0f, y: offset));

        for (var index = 0; ((index < placements.Count) && (wordCount < (SdfSurfaceTextLayout.MaxGlyphs * SdfSurfaceTextLayout.WordsPerGlyph))); index++) {
            var placement = placements[index];
            var channel = TextGlyphChannel.Resolve(
                contentTick: tick,
                effect: placement.Effect,
                glyphIndex: layout.Spans[index],
                glyphPhase: placement.BaselineOrigin.X,
                ticksPerSecond: TicksPerSecond
            );
            var plane = placement.PlaneBounds;
            var centre = ((new Vector2(x: (0.5f * (plane.Left + plane.Right)), y: (0.5f * (plane.Bottom + plane.Top))) * layout.Fit) + origin + (channel.Offset * effectUnit));
            var reach = (new Vector2(x: MathF.Abs(x: (plane.Right - plane.Left)), y: MathF.Abs(x: (plane.Top - plane.Bottom))) * (0.5f * layout.Fit * MathF.Max(x: channel.Scale, y: 0f)));
            var low = ((centre - reach) / layout.Half);
            var high = ((centre + reach) / layout.Half);

            if ((high.X < -1f) || (low.X > 1f) || (high.Y < -1f) || (low.Y > 1f)) {
                continue;
            }

            var (topLeft, bottomRight) = WorldScreenTextDecal.PackCell(atlas: atlas, bounds: placement.AtlasBounds);
            var ink = (channel.HasTint
                ? new DisplayColor(Rgba: channel.Tint).ToScene().Linear
                : Vector3.One);

            scratch[wordCount++] = BitConverter.SingleToUInt32Bits(value: low.X);
            scratch[wordCount++] = BitConverter.SingleToUInt32Bits(value: low.Y);
            scratch[wordCount++] = BitConverter.SingleToUInt32Bits(value: high.X);
            scratch[wordCount++] = BitConverter.SingleToUInt32Bits(value: high.Y);
            scratch[wordCount++] = topLeft;
            scratch[wordCount++] = bottomRight;
            scratch[wordCount++] = VectorFunctions.PackRgba8(rgba: new Vector4(value: ink, w: (Math.Clamp(value: channel.Coverage, min: 0f, max: 1f) * (channel.HasTint ? Math.Clamp(value: channel.Tint.W, min: 0f, max: 1f) : 1f))));
            scratch[wordCount++] = (channel.HasTint ? SdfSurfaceTextLayout.TintFlag : 0u);
        }

        if (wordCount == 0) {
            return null;
        }
        var packed = scratch.AsSpan(start: 0, length: wordCount);
        if ((held.Frame is { } previous) && (previous.DistanceRange == atlas.DistanceRange) && previous.Glyphs.Span.SequenceEqual(other: packed)) {
            return previous;
        }

        return new SdfSurfaceTextFrame(DistanceRange: atlas.DistanceRange, Glyphs: packed.ToArray());
    }

    // A slot's kept work: its templates, the text its template last resolved to, its scroll share, the layout of that
    // text and whether it has been packed since, the scroll offset it was last packed at, the frame it draws, whether a
    // moved read marked it, and the refresh it was last resolved or packed at.
    private struct Slot {
        public Part[]? Template;
        public Part[]? ScrollTemplate;
        public PackedFontAtlasCatalog? Catalog;
        public SdfSurfaceTextFrame? Frame;
        public string? Laid;
        public Laid Layout;
        public bool Packed;
        public float Offset;
        public uint[]? Scratch;
        public float Scroll;
        public bool Dirty;
        public int Refreshed;
    }
    private struct Read {
        public string Token;
        public int Slot;
        public int Stamp;
        public int Owner;
    }
    // A template's run: its literal text, or the index of the read its placeholder spells.
    private readonly record struct Part(string? Literal, int Read);
    // A text laid out in its paint's box: the layout in the paint frame's units before the fit, the box's half-extents,
    // where the fitted layout's origin (its alignment's anchor on the first baseline, or a math text's top-left corner)
    // stands about the box's centre, each glyph's ordinal within its effect's span, whether any effect moves, and a math
    // text's expansion (null for any other text).
    private readonly record struct Laid(TextLayoutResult Layout, Vector2 Half, Vector2 Origin, float Fit, int[] Spans, bool Moves, WorldMathTextExpansion? Expansion);
}
