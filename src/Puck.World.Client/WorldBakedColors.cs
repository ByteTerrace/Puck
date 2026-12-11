using System.Numerics;
using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.World.Client;

/// <summary>
/// The colors a signed-distance program or a screen decal bakes when it is built — a creation palette's surface,
/// fill, bleed, weathering and inset colors, a height field's color, a text screen's ink — read through the state mirror,
/// the one path presentation reads state through. A <c>#RRGGBB</c> literal parses directly; a state binding reads the
/// color slot the document's presentation manifest registered for it (<see cref="WorldPresentationManifest"/>), so a
/// bound color resolves from the mirror's sample rather than from a second read of the document.
/// <para>
/// A builder calls <see cref="Begin"/> when it starts a build, resolves every color through <see cref="Resolve"/>,
/// and asks <see cref="TryTakeMove"/> each frame whether a bound color it baked has moved since, which it answers once
/// per move. Bound colors are Text cells, which never ease, so a move is a write, and the builder rebuilds to follow
/// it. A check with no color slot moved compares two counters and allocates nothing.
/// </para>
/// </summary>
public sealed class WorldBakedColors {
    // The document a mirror is installed over on the first bound color, for colors read on their own (Of).
    private readonly WorldDefinition? m_definition;

    // One resolver a palette entry's layer colors read through, built once rather than per registered palette.
    private Func<string, Vector3>? m_layerColor;
    private Func<string, long?>? m_whole;
    private int m_checkedColorRevision;
    private int m_checkedRevision;
    private int m_checkedGeneration;
    private int m_count;
    private bool m_hasValueBindings;
    private WorldStateMirror? m_mirror;
    private string[] m_tokens = [];
    private WorldStateConversion[] m_conversions = [];
    private int[] m_changed = [];
    // Each remembered binding's slot, resolved under m_checkedGeneration: a slot the mirror answered for a registered
    // binding keeps its index until a registration ends, which moves the generation, and an unregistered binding (-1)
    // gains a slot only by a registration, which moves it too. So while the generation holds, the cached slot is the one
    // SlotOf would answer, and a move check reads no string-keyed table.
    private int[] m_slots = [];
    // The remembered bindings by slot, one past an entry's index (0 ends a chain): the head per slot and the next entry of
    // the same slot, so a slot the mirror's change log names finds its bindings without a walk.
    private int[] m_firstEntryBySlot = [];
    private int[] m_nextEntry = [];
    private readonly List<int> m_changes = [];
    private readonly HashSet<(string Token, WorldStateConversion Conversion)> m_remembered = [];
    // Each instance's reading of a token spelling the instance token, spelled once (AtInstance).
    private readonly Dictionary<(string Token, int Instance), string> m_instanceTokens = [];

    /// <summary>Initializes a new instance of the <see cref="WorldBakedColors"/> class over a state mirror.</summary>
    /// <param name="mirror">The mirror every bound color reads through; its installed document's manifest registers the
    /// colors.</param>
    /// <exception cref="ArgumentNullException"><paramref name="mirror"/> is <see langword="null"/>.</exception>
    public WorldBakedColors(WorldStateMirror mirror) {
        ArgumentNullException.ThrowIfNull(argument: mirror);

        m_mirror = mirror;
    }

    private WorldBakedColors(WorldDefinition definition) => m_definition = definition;

    /// <summary>Gets whether a mirror backs these colors: always for colors over a client's mirror, and for a
    /// document's own colors (<see cref="Of"/>) only once a bound color has been resolved.</summary>
    public bool IsMirrored => (m_mirror is not null);

    /// <summary>Returns the colors of a document read on its own: what a tool, a law, or a build from a document with no
    /// client of its own resolves its colors through. A literal parses directly; the first bound color installs a
    /// mirror over the document, compiling its manifest and reading every slot once, so a build that bakes only
    /// literals builds no mirror.</summary>
    /// <param name="definition">The document.</param>
    /// <returns>The colors, read through a mirror of <paramref name="definition"/> once one is needed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static WorldBakedColors Of(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        return new WorldBakedColors(definition: definition);
    }

    /// <summary>Gets the resolver a palette entry's layer colors (weathering, inset) read through: <see cref="Resolve"/>
    /// with a black fallback, one delegate for the life of these colors.</summary>
    public Func<string, Vector3> LayerColor => (m_layerColor ??= value => Resolve(
        fallback: Vector3.Zero,
        value: value
    ));
    /// <summary>Gets the reader a paint with inks picks its ink through (<see cref="ResolveWhole"/>), one delegate for
    /// the life of these colors.</summary>
    public Func<string, long?> Whole => (m_whole ??= token => ResolveWhole(token: token));

    /// <summary>Starts a build: forgets the colors the previous build baked.</summary>
    public void Begin() {
        for (var index = 0; (index < m_count); index++) {
            if (m_slots[index] >= 0) {
                m_firstEntryBySlot[m_slots[index]] = 0;
            }
        }

        m_count = 0;
        m_remembered.Clear();
        m_hasValueBindings = false;
        m_checkedColorRevision = (m_mirror?.ColorRevision ?? 0);
        m_checkedRevision = (m_mirror?.Revision ?? 0);
        m_checkedGeneration = (m_mirror?.Generation ?? 0);
    }
    /// <summary>Resolves one authored color for the build under way, as the scene colour it means, and remembers a bound
    /// one. The authored colour is a display colour, decoded here (<see cref="DisplayColor.ToScene"/>): every surface
    /// colour reaches shading as linear reflectance through this one door.</summary>
    /// <param name="value">The authored color: a <c>#RRGGBB</c> literal, a <c>state.&lt;row&gt;[.&lt;key&gt;]</c>
    /// binding naming a Text cell, or <see langword="null"/>.</param>
    /// <param name="fallback">The linear color when <paramref name="value"/> is neither, the manifest registers no slot for
    /// the binding, or the cell holds no color.</param>
    /// <returns>The linear color, alpha dropped.</returns>
    public Vector3 Resolve(string? value, Vector3 fallback) {
        if (!StateBinding.TryParse(
            binding: out _,
            token: value
        )) {
            return (HexColor.TryParse(color: out var literal, value: value) ? literal.ToScene().Linear : fallback);
        }

        var mirror = Mirror();
        var slot = mirror.SlotOf(
            conversion: WorldStateConversion.Color,
            token: value
        );

        Remember(
            mirror: mirror,
            slot: slot,
            conversion: WorldStateConversion.Color,
            token: value!
        );

        return (mirror.TryColor(
            slot: slot,
            value: out var color
        )
            ? new DisplayColor(Rgba: color).ToScene().Linear
            : fallback
        );
    }
    /// <summary>Resolves a bound whole-number cell for the build under way (an enum member's ordinal, an integer, or a
    /// boolean as zero or one, which
    /// a palette slot's style selection names its case by) and remembers it, so a write to the cell rebuilds.</summary>
    /// <param name="token">The <c>state.&lt;row&gt;[.&lt;key&gt;]</c> binding naming the cell.</param>
    /// <returns>The cell's value, or <see langword="null"/> when the token binds nothing, the manifest registers no
    /// slot for it, or the cell holds no whole number.</returns>
    public long? ResolveWhole(string? token) {
        if (!StateBinding.TryParse(binding: out _, token: token)) {
            return null;
        }

        var mirror = Mirror();
        var slot = mirror.SlotOf(conversion: WorldStateConversion.Number, token: token);

        m_hasValueBindings = true;
        Remember(mirror: mirror, slot: slot, conversion: WorldStateConversion.Number, token: token!);

        var value = mirror.Sample(slot: slot).Value;

        return (!value.HasValue ? null : (value.Kind switch {
            CellKind.Int => value.AsInt,
            CellKind.Bool => (value.AsBool ? 1L : 0L),
            _ => null,
        }));
    }
    /// <summary>Returns the surface text slot a text paint's glyphs are supplied under at an instance: its position among
    /// the document's surface texts (<see cref="WorldPresentationManifest.SurfaceTextSlot"/>), read from the manifest of
    /// the document the mirror holds, so the program a build emits and the glyphs supplied each frame name one slot.</summary>
    /// <param name="paint">The paint.</param>
    /// <param name="instance">The instance the placement drawing the paint stands for, or -1 for none.</param>
    /// <returns>The slot, or <see cref="Puck.SignedDistance.SdfPaint.NoText"/> for a paint that authors no text or
    /// that the document does not hold at that instance.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="paint"/> is <see langword="null"/>.</exception>
    public int SurfaceTextSlot(Puck.World.Authoring.PalettePaintDocument paint, int instance = -1) {
        ArgumentNullException.ThrowIfNull(argument: paint);

        return ((paint.Text is null) ? Puck.SignedDistance.SdfPaint.NoText : Mirror().Manifest.SurfaceTextSlot(instance: instance, paint: paint));
    }
    /// <summary>Returns a binding token as instance <paramref name="instance"/> reads it
    /// (<see cref="WorldPlacementInstances.Resolve(string, int)"/>), each reading spelled once for the life of these
    /// colors, so a rebuild resolving the same paints allocates nothing.</summary>
    /// <param name="token">The token.</param>
    /// <param name="instance">The instance, or -1 for none.</param>
    /// <returns>The token the instance reads.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="token"/> is <see langword="null"/>.</exception>
    public string AtInstance(string token, int instance) {
        ArgumentNullException.ThrowIfNull(argument: token);

        if ((instance < 0) || !WorldPlacementInstances.Spells(text: token)) {
            return token;
        }
        if (!m_instanceTokens.TryGetValue(key: (token, instance), value: out var resolved)) {
            resolved = WorldPlacementInstances.Resolve(instance: instance, text: token);
            m_instanceTokens.Add(key: (token, instance), value: resolved);
        }

        return resolved;
    }
    /// <summary>Resolves one authored text screen line for the build under way, replacing any
    /// <c>{state.&lt;row&gt;[.&lt;key&gt;]}</c> placeholders (<see cref="HudTemplate"/>) from the state mirror and
    /// remembering each bound cell.</summary>
    /// <param name="line">The authored line.</param>
    /// <returns>The resolved line.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="line"/> is <see langword="null"/>.</exception>
    public string ResolveText(string line) {
        ArgumentNullException.ThrowIfNull(argument: line);

        if (
            !line.Contains(value: '{') &&
            !line.Contains(value: '}')
        ) {
            return line;
        }

        if (!WorldScreenText.TryParse(
            error: out _,
            line: line,
            segments: out var segments
        )) {
            return line;
        }

        var builder = new System.Text.StringBuilder(capacity: line.Length);

        foreach (var segment in segments) {
            if (!segment.IsPlaceholder) {
                builder.Append(value: segment.Text);

                continue;
            }

            if (!StateBinding.TryParse(
                binding: out _,
                token: segment.Text
            )) {
                continue;
            }

            var mirror = Mirror();
            var slot = mirror.SlotOf(
                conversion: WorldStateConversion.Number,
                token: segment.Text
            );

            m_hasValueBindings = true;
            Remember(
                mirror: mirror,
                slot: slot,
                conversion: WorldStateConversion.Number,
                token: segment.Text
            );

            AppendCell(builder: builder, value: mirror.Sample(slot: slot).Value);
        }

        return builder.ToString();
    }
    // Appends a cell as a text placeholder spells it: a whole number in invariant digits, a Fixed in its exact decimal,
    // a Bool as true or false, a Text as itself, and nothing for a cell that holds no value.
    internal static void AppendCell(System.Text.StringBuilder builder, CellValue value) {
        if (!value.HasValue) {
            return;
        }

        switch (value.Kind) {
            case CellKind.Int:
                builder.Append(value: value.AsInt.ToString(provider: System.Globalization.CultureInfo.InvariantCulture));

                break;
            case CellKind.Fixed:
                builder.Append(value: Puck.Maths.FixedQ4816.FromRawBits(value: value.AsFixed).ToString());

                break;
            case CellKind.Bool:
                builder.Append(value: (value.AsBool ? "true" : "false"));

                break;
            case CellKind.Text:
                builder.Append(value: (value.AsText ?? string.Empty));

                break;
        }
    }
    /// <summary>Returns whether a bound color or text placeholder the last build baked has moved since it was resolved,
    /// or has lost or gained its slot, answering each move once.</summary>
    /// <returns><see langword="true"/> when the builder must rebuild to follow a bound value.</returns>
    /// <remarks>With the mirror's generation unchanged, the check visits only the bindings of the slots the mirror's
    /// change log names since the last check (<see cref="WorldStateMirror.TryChangedSince"/>), or each binding's cached
    /// slot when more changes happened than bindings are remembered; a generation move resolves every binding's slot
    /// again. Every path decides by the same comparison of the slot's change revision with the one baked.</remarks>
    public bool TryTakeMove() {
        if ((m_count == 0) || (m_mirror is not { } mirror)) {
            return false;
        }

        var generation = mirror.Generation;
        var revision = mirror.Revision;

        if (generation == m_checkedGeneration) {
            if (revision == m_checkedRevision) {
                return false;
            }
            // Only colour slots bound: a colour slot's change moves the colour revision, so with it unchanged no
            // remembered slot changed, and the change log is read through the current revision.
            if (!m_hasValueBindings && (mirror.ColorRevision == m_checkedColorRevision)) {
                m_checkedRevision = revision;

                return false;
            }
        }

        var since = m_checkedRevision;

        m_checkedColorRevision = mirror.ColorRevision;
        m_checkedRevision = revision;

        if (generation != m_checkedGeneration) {
            m_checkedGeneration = generation;

            return ResolveSlots(mirror: mirror);
        }

        var moved = false;

        m_changes.Clear();

        if (((revision - since) <= m_count) && mirror.TryChangedSince(changed: m_changes, revision: since)) {
            foreach (var slot in m_changes) {
                if (((uint)slot) >= ((uint)m_firstEntryBySlot.Length)) {
                    continue;
                }

                for (var entry = (m_firstEntryBySlot[slot] - 1); (entry >= 0); entry = (m_nextEntry[entry] - 1)) {
                    moved |= TakeChange(entry: entry, changed: mirror.Changed(slot: slot));
                }
            }

            return moved;
        }

        for (var entry = 0; (entry < m_count); entry++) {
            moved |= TakeChange(entry: entry, changed: mirror.Changed(slot: m_slots[entry]));
        }

        return moved;
    }

    // Resolves every remembered binding's slot again after the mirror's generation moved, re-indexing them by slot, and
    // reports whether any binding's change revision differs from the one baked.
    private bool ResolveSlots(WorldStateMirror mirror) {
        var moved = false;

        for (var entry = 0; (entry < m_count); entry++) {
            if (m_slots[entry] >= 0) {
                m_firstEntryBySlot[m_slots[entry]] = 0;
            }
        }

        for (var entry = 0; (entry < m_count); entry++) {
            var slot = mirror.SlotOf(
                conversion: m_conversions[entry],
                token: m_tokens[entry]
            );

            Index(entry: entry, slot: slot);
            moved |= TakeChange(entry: entry, changed: mirror.Changed(slot: slot));
        }

        return moved;
    }
    private bool TakeChange(int entry, int changed) {
        if (changed == m_changed[entry]) {
            return false;
        }

        m_changed[entry] = changed;

        return true;
    }
    private void Index(int entry, int slot) {
        m_slots[entry] = slot;
        m_nextEntry[entry] = 0;

        if (slot < 0) {
            return;
        }

        ArrayCapacity.EnsureLength(array: ref m_firstEntryBySlot, required: (slot + 1));
        m_nextEntry[entry] = m_firstEntryBySlot[slot];
        m_firstEntryBySlot[slot] = (entry + 1);
    }

    // The mirror a bound color reads through, installed over the document on first need for colors read on their own.
    private WorldStateMirror Mirror() {
        if (m_mirror is { } mirror) {
            return mirror;
        }

        var definition = m_definition!;

        mirror = new WorldStateMirror(view: new WorldDocumentStateView(definition: () => definition));
        mirror.Install(
            engineTick: 0UL,
            tick: 0UL
        );
        m_mirror = mirror;
        m_checkedColorRevision = mirror.ColorRevision;
        m_checkedRevision = mirror.Revision;
        m_checkedGeneration = mirror.Generation;

        return mirror;
    }
    private void Remember(WorldStateMirror mirror, string token, WorldStateConversion conversion, int slot) {
        // One entry a binding, however many emissions read it: a segment emitted alone reads its bindings again, and the
        // entry the first reading made still carries the change count every segment baked at, since a moved binding
        // starts the build anew (Begin) before any segment is emitted.
        if (!m_remembered.Add(item: (token, conversion))) { return; }
        if (m_count == m_tokens.Length) {
            var capacity = Math.Max(
                val1: 8,
                val2: (m_tokens.Length * 2)
            );

            Array.Resize(
                array: ref m_tokens,
                newSize: capacity
            );
            Array.Resize(
                array: ref m_conversions,
                newSize: capacity
            );
            Array.Resize(
                array: ref m_changed,
                newSize: capacity
            );
            Array.Resize(
                array: ref m_slots,
                newSize: capacity
            );
            Array.Resize(
                array: ref m_nextEntry,
                newSize: capacity
            );
        }

        m_tokens[m_count] = token;
        m_conversions[m_count] = conversion;
        m_changed[m_count] = mirror.Changed(slot: slot);
        Index(entry: m_count, slot: slot);
        m_count++;
    }
}
