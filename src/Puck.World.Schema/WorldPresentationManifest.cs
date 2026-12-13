using Puck.Commands;
using Puck.Assets.Documents;
using Puck.World.Authoring;

namespace Puck.World.Client;

/// <summary>One state read the presentation manifest records: a parsed binding and how its reader converts the cell.
/// It is the key a <c>WorldStateMirror</c> slot is found by.</summary>
/// <param name="Binding">The parsed binding.</param>
/// <param name="Conversion">How the reader converts the cell.</param>
public readonly record struct WorldPresentationBinding(StateBinding Binding, WorldStateConversion Conversion);
/// <summary>One surface text a world draws: a text paint, read at the instance whose state it shows
/// (<see cref="WorldPlacementInstances"/>) or at none.</summary>
/// <param name="Paint">The text paint.</param>
/// <param name="Instance">The instance whose state the paint's template reads, or -1 for a paint that reads no
/// instance's.</param>
public readonly record struct WorldSurfaceText(PalettePaintDocument Paint, int Instance);
/// <summary>
/// The presentation manifest: every state read a document's presentation makes, compiled once from the document and
/// deduplicated. <see cref="Bindings"/> are the reads that last as long as the document, which a
/// <c>WorldStateMirror</c> registers when it installs the document: a HUD element's binding or template
/// placeholder, an overlay <c>state</c> predicate, a binding bar's layout and model cells, every bindable scalar and
/// color (camera program operands, markers, render lighting, sky and environment colors, the theme), every state
/// clock's row (read eased, as every keyed value on it reads it), every color a signed-distance program bakes (a creation palette's surface, fill, bleed,
/// weathering and inset colors, a height field's color, a text screen's ink), and each height field's row read whole,
/// which its brick is baked from. <see cref="BodyBindings"/> are templates a body reads through its own
/// <c>WorldStateLease</c>: the population's scale row, a look's pose references and lane operands, every state cell a
/// creation's rig reads (<see cref="CreationRig.Reads"/>), and its scalar expressions. A template keeps its
/// <see cref="StateBinding.BodyKey"/> key as authored; a body's lease resolves that key to the body's index when it
/// acquires the template, so every body reads its own slot of one table, and the slot is released when the body leaves.
/// Each template is also recorded under the document object that carries it (<see cref="TemplatesOf"/>): the
/// document itself for the population's scale row, which every body reads, a <see cref="WorldLook"/> for its motion's
/// reads, and a
/// <see cref="WorldPrototype"/> for its creation's drivers and effectors, so a body's lease acquires exactly the
/// templates of what it wears when it arrives. What a seat composes rather than any one document authors — its binding
/// contexts, radial wheel cells and binding bar cells — is compiled per seat by <see cref="SeatBindings"/>.
/// <para>
/// A surface is found by the type that carries it, wherever the document places that type, so a section that gains a
/// bindable member is covered without a new walker: the manifest is a consumer of the document walk
/// (<see cref="WorldDocumentWalker"/>), which enters only members whose type can reach a surface, so a document's state
/// rows, rules and literal-only sections are never read. A direction or a vector binds no state cell, so neither is a
/// surface; a keyed one reads its clock, whose state row the manifest records with the timeline's.
/// </para>
/// </summary>
public sealed class WorldPresentationManifest {
    /// <summary>The manifest of a document that binds nothing.</summary>
    public static readonly WorldPresentationManifest Empty = new(
        bindings: [],
        bodyBindings: [],
        clocks: [],
        templates: []
    );

    private static readonly WorldDocumentDerivedTable<WorldPresentationManifest> Compiled = new();
    private static readonly WorldDocumentWalker Walker = new(surfaces: [
        typeof(BindableAngle),
        typeof(BindableColor),
        typeof(BindableScalar),
        typeof(CreationDocument),
        typeof(DocumentScalar),
        typeof(CreationEffectorTargetDocument),
        typeof(OverlayPredicate.State),
        typeof(WorldBindingBarAuthoring),
        typeof(WorldHudElement),
        typeof(WorldLookMotion),
        typeof(WorldScreenSource.Text),
        .. WorldPaletteReads.Surfaces,
    ]);

    private readonly WorldPresentationBinding[] m_bindings;
    private readonly WorldPresentationBinding[] m_bodyBindings;
    private readonly WorldClock[] m_clocks;
    private readonly Lazy<HashSet<(string Path, StateBinding Binding)>> m_authored;
    private readonly Dictionary<object, WorldPresentationBinding[]> m_templates;
    private readonly WorldPresentationBinding[] m_rootTemplates;
    private readonly WorldSurfaceText[] m_surfaceTexts;
    // Each text paint's slot at each instance it reads, its position in m_surfaceTexts, built on the first lookup.
    private readonly Lazy<Dictionary<WorldSurfaceText, int>> m_surfaceTextSlots;

    private WorldPresentationManifest(WorldPresentationBinding[] bindings, WorldPresentationBinding[] bodyBindings, WorldClock[] clocks, Dictionary<object, WorldPresentationBinding[]> templates, WorldSurfaceText[]? surfaceTexts = null, WorldDefinition? definition = null, HashSet<string>? sceneRows = null, HashSet<string>? observedRows = null) {
        SceneRows = (sceneRows ?? new HashSet<string>(comparer: StringComparer.Ordinal));
        Rows = new HashSet<string>(collection: bindings.Select(selector: static read => read.Binding.Row).Concat(second: bodyBindings.Select(selector: static read => read.Binding.Row)), comparer: StringComparer.Ordinal);
        ObservedRows = (observedRows ?? Rows);
        m_surfaceTexts = (surfaceTexts ?? []);
        m_surfaceTextSlots = new Lazy<Dictionary<WorldSurfaceText, int>>(valueFactory: () => {
            var slots = new Dictionary<WorldSurfaceText, int>(capacity: m_surfaceTexts.Length);

            for (var slot = 0; (slot < m_surfaceTexts.Length); slot++) { slots[m_surfaceTexts[slot]] = slot; }

            return slots;
        });
        m_authored = new Lazy<HashSet<(string Path, StateBinding Binding)>>(valueFactory: () => ((definition is null)
            ? []
            : [.. WorldKeyedValues.BoundOf(definition: definition).Where(predicate: static bound => (bound.Field is not null)).Select(selector: static bound => (bound.Path, bound.Binding))]));
        m_bindings = bindings;
        m_bodyBindings = bodyBindings;
        m_clocks = clocks;
        m_rootTemplates = definition is not null && templates.TryGetValue(definition, out var root) ? root : [];
        m_templates = templates;
        SimulationRateHz = (definition?.SimulationRateHz ?? WorldDefinition.UnauthoredSimulationRateHz);
    }

    /// <summary>Gets the authored simulation rate used to map a clock preview's engine tick to a row read.</summary>
    public int SimulationRateHz { get; }
    /// <summary>Gets the name of every state row the presentation reads, each once: the rows of <see cref="Bindings"/>
    /// and <see cref="BodyBindings"/>.</summary>
    public IReadOnlySet<string> Rows { get; }
    /// <summary>Gets the name of every state row a scene drawn from the document reads, each once: every row a read
    /// outside an overlay section binds (the HUD, the interface surfaces, the theme and the seats' binding layers are
    /// overlays, which each view draws from its own mirror over the scene, <see cref="WorldPresentationLayer"/>), the
    /// row of each state clock a scene part keys on, each field region's rows and the row its travel resistance reads,
    /// every row a document value reads, and every row whose line one of those rows' values reads
    /// (<see cref="StateCatalog.AdvanceChain"/>). A row only an overlay reads is absent. <see cref="WorldSceneInputs"/>
    /// reads it, so a read the presentation binds into a scene is a row the scene's sharing is judged on.</summary>
    public IReadOnlySet<string> SceneRows { get; }
    /// <summary>Gets the name of every state row a presentation projection's recipient reads through a binding other than
    /// a state clock's. Bindings in <see cref="WorldPresentationLayer.Local"/> stay local. The projection selects
    /// observations from these bindings and brings the ancestors each recipient needs to evaluate them.</summary>
    public IReadOnlySet<string> ObservedRows { get; }

    /// <summary>Returns whether the document authors a presentation scalar at a path bound to a state binding: the
    /// identity of a bound field, which lasts exactly as long as the document keeps authoring it.</summary>
    /// <param name="path">The document path of the field, such as <c>render.sky.layers[0].softness</c>.</param>
    /// <param name="binding">The state binding the field is bound to.</param>
    /// <returns><see langword="true"/> when the document binds that field to that binding.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    public bool Authors(string path, in StateBinding binding) {
        ArgumentNullException.ThrowIfNull(argument: path);

        return m_authored.Value.Contains(item: (path, binding));
    }

    /// <summary>Gets the document's surface texts: each distinct text paint (a creation palette paint that authors
    /// <see cref="PalettePaintDocument.Text"/>) once in document order, then each paint whose text reads an instance's
    /// state (<see cref="WorldPlacementInstances"/>) once for each instance a still placement shows its prototype at. A
    /// text's position here is the surface text slot (<see cref="Puck.SignedDistance.SdfPaint.Text"/>) its program names
    /// and its glyphs are supplied under, so the two agree by reading one list. Paints equal in every field share a slot
    /// at one instance, since they draw the same lettering.</summary>
    public ReadOnlySpan<WorldSurfaceText> SurfaceTexts => m_surfaceTexts;
    /// <summary>Returns the surface text slot a text paint draws through at an instance.</summary>
    /// <param name="paint">The paint.</param>
    /// <param name="instance">The instance the placement drawing it stands for, or -1 for none; a paint whose text reads
    /// no instance's state draws through one slot at every instance.</param>
    /// <returns>The slot, or <see cref="Puck.SignedDistance.SdfPaint.NoText"/> for a paint that authors no text, one
    /// the document does not hold at that instance, or one past the renderer's
    /// <see cref="Puck.SignedDistance.SdfSurfaceTextLayout.MaxTexts"/> slots, which draws nothing.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="paint"/> is <see langword="null"/>.</exception>
    public int SurfaceTextSlot(PalettePaintDocument paint, int instance = -1) {
        ArgumentNullException.ThrowIfNull(argument: paint);

        var key = new WorldSurfaceText(Paint: paint, Instance: (WorldPlacementInstances.ReadsInstance(paint: paint) ? instance : -1));

        return (((paint.Text is not null) && m_surfaceTextSlots.Value.TryGetValue(key: key, value: out var slot) && (slot < Puck.SignedDistance.SdfSurfaceTextLayout.MaxTexts))
            ? slot
            : Puck.SignedDistance.SdfPaint.NoText);
    }
    /// <summary>Gets the reads that last as long as the document, each once, in document order.</summary>
    public ReadOnlySpan<WorldPresentationBinding> Bindings => m_bindings;
    /// <summary>Gets the templates a body reads through its lease, each once, in document order; a template's key may
    /// be <see cref="StateBinding.BodyKey"/>.</summary>
    public ReadOnlySpan<WorldPresentationBinding> BodyBindings => m_bodyBindings;
    /// <summary>Gets the document's presentation clocks (its <c>timeline</c> section), which every keyed value reads
    /// by name; a state clock's row is among <see cref="Bindings"/>, read eased as a number.</summary>
    public ReadOnlySpan<WorldClock> Clocks => m_clocks;

    /// <summary>Returns the clock the document's timeline names.</summary>
    /// <param name="name">The clock's name.</param>
    /// <param name="clock">The clock, or <see langword="null"/> when the timeline names none.</param>
    /// <returns><see langword="true"/> when the timeline names the clock.</returns>
    public bool TryClock(string name, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldClock? clock) {
        foreach (var candidate in m_clocks) {
            if (string.Equals(
                a: candidate.Name,
                b: name,
                comparisonType: StringComparison.Ordinal
            )) {
                clock = candidate;

                return true;
            }
        }

        clock = null;

        return false;
    }
    /// <summary>Returns the binding a state clock's row is read through: the row's slot cell, eased.</summary>
    /// <param name="clock">The state clock.</param>
    /// <returns>The binding.</returns>
    /// <exception cref="ArgumentException"><paramref name="clock"/> is a tick clock.</exception>
    public static StateBinding ClockBinding(WorldClock clock) {
        ArgumentNullException.ThrowIfNull(argument: clock);

        return new StateBinding(
            Key: null,
            Row: (clock.State ?? throw new ArgumentException(
                message: $"Clock '{clock.Name}' reads the tick, not a state row.",
                paramName: nameof(clock)
            )),
            Target: false
        );
    }
    /// <summary>Returns the templates one document object carries, each once, in document order: the document's own
    /// (<see cref="WorldDefinition"/>, the population's scale row every body reads), a <see cref="WorldLook"/>'s pose
    /// references and lane operands, or a <see cref="WorldPrototype"/>'s driver and effector reads. The object is found by reference, so
    /// it must be the instance the compiled document holds.</summary>
    /// <param name="owner">The document object.</param>
    /// <returns>The templates; empty for an object that carries none or that the document does not hold.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="owner"/> is <see langword="null"/>.</exception>
    public ReadOnlySpan<WorldPresentationBinding> TemplatesOf(object owner) {
        ArgumentNullException.ThrowIfNull(argument: owner);

        if (owner is WorldDefinition document && m_rootTemplates.Length > 0 &&
            Compiled.TryGetValue(document, out var manifest) && ReferenceEquals(manifest, this)) { return m_rootTemplates; }

        return (m_templates.TryGetValue(
            key: owner,
            value: out var templates
        )
            ? templates
            : []
        );
    }
    // The walker records every response arm. InstancesShowing likewise names
    // all variants, so changing only which arm holds moves no manifest row.
    internal static void CarryAcrossHolding(WorldDefinition source, WorldDefinition target) =>
        Compiled.Carry(source, target);

    /// <summary>Returns just the slots needed to evaluate a named camera and the state clocks its keys can use.</summary>
    public static WorldPresentationBinding[] CameraBindings(WorldDefinition definition, WorldCamera camera) {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(camera);
        var builder = new Builder { Definition = definition };
        Walker.Walk(root: camera, visitor: builder);
        foreach (var clock in definition.Timeline.Clocks ?? []) {
            if (clock is { IsStateClock: true }) { builder.AddClock(clock, scene: false); }
        }
        return [.. builder.Bindings];
    }

    /// <summary>Returns a document's manifest, compiling it on the first request for that document instance and
    /// answering later requests for the same instance from a table that does not keep the document alive.</summary>
    /// <param name="definition">The document.</param>
    /// <returns>The document's manifest.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static WorldPresentationManifest Of(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        return Compiled.GetValue(
            definition: definition,
            derive: static document => Compile(definition: document)
        );
    }
    /// <summary>Compiles a document's manifest: the deduplicated union of the state bindings its presentation
    /// sections author.</summary>
    /// <param name="definition">The document.</param>
    /// <returns>The manifest.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static WorldPresentationManifest Compile(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        var builder = new Builder { Definition = definition };

        if (definition.Population.Scale is { } scale) {
            builder.Owner = definition;
            builder.AddBody(binding: new StateBinding(
                Key: StateBinding.BodyKey,
                Row: WorldBodyStateReads.BindingRow(slot: scale),
                Target: false
            ));
            builder.Owner = null;
        }

        Walker.Walk(
            root: definition,
            visitor: builder
        );
        builder.AddInstances(placements: definition.Placements);
        WorldBootWork.Count(kind: WorldBootWork.ManifestCompiles);
        WorldBootWork.Count(amount: builder.PartsWalked, kind: WorldBootWork.ManifestPartsWalked);
        WorldBootWork.Count(amount: builder.PartsReplayed, kind: WorldBootWork.ManifestPartsReplayed);
        foreach (var region in definition.FieldRegions) {
            builder.AddFields(fields: region);
            // A field's rows reach a scene as the field view the delivery carries, not through a mirror slot, so they are
            // scene rows the bindings do not name; as is the row a field's travel resistance reads.
            foreach (var field in region.Fields) { _ = builder.SceneRows.Add(item: field.Name); }
            if (region.TravelResistance?.Row is { } resistance) { _ = builder.SceneRows.Add(item: resistance); }
        }

        var clocks = (definition.Timeline.Clocks ?? []).Where(predicate: static clock => (clock is not null)).ToArray();
        // Every state clock's row is a binding, which the mirror reads for any keyed value; a scene reads it only when a
        // scene part keys on the clock (WorldProjection.SceneClocks), and a projection carries it as anchors alone.
        var sceneClocks = WorldProjection.SceneClocks(definition: definition);

        foreach (var clock in clocks) {
            if (clock.IsStateClock) { builder.AddClock(clock: clock, scene: sceneClocks.Contains(item: clock.Name)); }
        }
        // A document value bound to a cell (a placement's position, a creation's geometry, a look's creation, an
        // inhabit's kit or look) is read through the document itself, not a mirror slot, wherever it sits.
        builder.SceneRows.UnionWith(other: WorldStateDocumentValues.ReferencedRows(definition: definition));
        // A nested row's value reads the lines of the rows its advance nests on, so a scene or a recipient reading it
        // reads them too (StateCatalog.AdvanceChain).
        if (builder.SceneRows.Count != 0) {
            var catalog = definition.StateCatalog;

            catalog.AddAdvanceChains(rows: builder.SceneRows);
        }

        return (((builder.Bindings.Count == 0) && (builder.BodyBindings.Count == 0) && (clocks.Length == 0) && (builder.SurfaceTexts.Count == 0) && (builder.SceneRows.Count == 0))
            ? Empty
            : new WorldPresentationManifest(
                bindings: [.. builder.Bindings],
                bodyBindings: [.. builder.BodyBindings],
                clocks: clocks,
                surfaceTexts: [.. builder.SurfaceTexts],
                templates: builder.Templates.ToDictionary(
                    comparer: ReferenceEqualityComparer.Instance,
                    elementSelector: static pair => pair.Value.ToArray(),
                    keySelector: static pair => pair.Key
                ),
                definition: definition,
                sceneRows: builder.SceneRows,
                observedRows: builder.ObservedRows
            )
        );
    }
    /// <summary>Compiles the reads one seat's presentation makes that no single document records, because the seat
    /// composes their sources: its binding document, composed from the world's overlays, the seat identity's layer and
    /// its session rebinds, and its binding bar, resolved from the identity or the world
    /// (<see cref="WorldBindingBarAuthoring.Resolve"/>). They are every state-backed binding context family's row
    /// (<c>state:&lt;row&gt;</c>, read as stored truth and keyed by the seat's body when the row is keyed), every radial
    /// wheel's label and icon cells keyed by each sector's id and the label row's
    /// <see cref="BindingWheelDefinition.HubLabelKey"/>, the bar's icon cell keyed by every page entry's
    /// <see cref="BindingPageEntryDefinition.KeyOf"/>, the bar's layout and model cells, and every binding and template
    /// placeholder of the seat's own player-scope HUD panel. A seat registers them on the mirror it reads through
    /// (<c>WorldStateMirror.Register</c>), so none is first read on a frame.</summary>
    /// <param name="definition">The world the seat presents from, whose rows say which context family is keyed.</param>
    /// <param name="bindings">The seat's composed binding document.</param>
    /// <param name="bar">The seat's resolved binding bar.</param>
    /// <param name="bodyIndex">The seat's controlled body, or -1 for none; a keyed family reads nothing without one.</param>
    /// <param name="hud">The seat's player-scope HUD panel, its profile's <c>Hud</c>, or <see langword="null"/> for
    /// none.</param>
    /// <returns>The reads, each once, in document order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/>, <paramref name="bindings"/> or
    /// <paramref name="bar"/> is <see langword="null"/>.</exception>
    public static WorldPresentationBinding[] SeatBindings(WorldDefinition definition, BindingProfileDocument bindings, WorldBindingBarAuthoring bar, int bodyIndex, WorldHudPanel? hud) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: bindings);
        ArgumentNullException.ThrowIfNull(argument: bar);

        var builder = new Builder();

        foreach (var context in (bindings.Contexts ?? [])) {
            if (
                (context is null) ||
                !WorldStateBindingContext.TryResolveRow(
                definition: definition,
                family: context.Family,
                row: out var row
            ) ||
                !StateBinding.TryResolveBodyKey(
                bodyIndex: bodyIndex,
                key: (row.IsKeyed
                ? StateBinding.BodyKey
                : null),
                resolved: out var key
            )
            ) {
                continue;
            }

            builder.Add(
                binding: new StateBinding(
                    Key: key,
                    Row: row.Name.Value,
                    Target: true
                ),
                conversion: WorldStateConversion.Number
            );
        }
        foreach (var wheel in (bindings.Wheels ?? [])) {
            if (wheel is null) {
                continue;
            }

            builder.AddCell(
                key: BindingWheelDefinition.HubLabelKey,
                rowReference: wheel.LabelRow
            );

            foreach (var ring in wheel.Rings) {
                foreach (var sector in (ring?.Entries ?? [])) {
                    builder.AddCell(
                        key: sector?.Id,
                        rowReference: wheel.LabelRow
                    );
                    builder.AddCell(
                        key: sector?.Id,
                        rowReference: wheel.IconRow
                    );
                }
            }
        }
        foreach (var chord in bindings.Chords) {
            // A page's own id keys the icon a plate wears when its control opens that page (BindingPageView.Openers).
            builder.AddCell(
                key: chord?.Page?.Id,
                rowReference: bar.IconRow
            );

            foreach (var entry in (chord?.Page?.Entries ?? [])) {
                if (entry is not null) {
                    builder.AddCell(
                        key: BindingPageEntryDefinition.KeyOf(entry: entry),
                        rowReference: bar.IconRow
                    );
                }
            }
        }

        builder.Add(
            binding: StateBinding.Parse(token: bar.LayoutCell),
            conversion: WorldStateConversion.Number
        );
        builder.Add(
            binding: StateBinding.Parse(token: bar.ModelCell),
            conversion: WorldStateConversion.Number
        );

        foreach (var element in (hud?.Elements ?? [])) {
            if (element is not null) {
                builder.AddHud(element: element);
            }
        }

        return [.. builder.Bindings];
    }

    // What one part of a document adds to a compile, in walk order, so a later compile that meets the same part instance
    // replays it instead of walking it. A part is a direct member of the definition and each placement, look and creation
    // row (Builder.IsPart): every document object is immutable, so the same instance adds the same reads, except a whole
    // row binding's conversion, which reads the compiling document's state rows and is resolved again on replay.
    private enum PartEntryKind : byte {
        // A read that lasts as long as the document, with its conversion.
        Add,
        // A keyless binding of a bindable scalar, read whole when the compiling document's row is a bound row.
        Whole,
        // A template a body reads, recorded under its owner.
        Body,
        // A distinct text paint.
        Text,
        // A paint reading an instance's state, recorded under its prototype's id.
        Instance,
    }
    // Layer: the presentation layer the read was made in, which a replay restores, so a part's scene and observed rows
    // are the same whether its reads were walked or replayed.
    private readonly record struct PartEntry(PartEntryKind Kind, StateBinding Binding, WorldStateConversion Conversion, object? Owner, PalettePaintDocument? Paint, WorldPresentationLayer Layer = WorldPresentationLayer.Scene);
    private sealed class Part(PartEntry[] entries) {
        public static readonly Part Empty = new(entries: []);

        public PartEntry[] Entries { get; } = entries;
    }

    private static readonly Puck.Abstractions.CodeDerivedTable<object, Part> Parts = new();

    // What one paint reads at each instance a placement shows its prototype at: a function of the paint and the instance
    // alone, both immutable, so a document compiled again after an install that kept the paint (a lift's step installs
    // one a tick) replays its reads, where it resolved the paint's tokens and parsed its text's templates again at every
    // instance.
    private sealed class InstanceReads {
        private readonly Dictionary<int, (StateBinding Binding, bool Number)[]> m_reads = [];
        private readonly Lock m_gate = new();

        public (StateBinding Binding, bool Number)[] At(PalettePaintDocument paint, int instance) {
            lock (m_gate) {
                if (m_reads.TryGetValue(instance, out var result)) { return result; }
                result = Recorded.Of(paint, instance);
                m_reads.Add(instance, result);
                return result;
            }
        }
    }
    // Records one paint's reads at one instance (WorldPaletteReads.ReadPaint), in order.
    private sealed class Recorded : IWorldPaletteReader {
        private readonly List<(StateBinding Binding, bool Number)> m_reads = [];

        public static (StateBinding Binding, bool Number)[] Of(PalettePaintDocument paint, int instance) {
            var recorded = new Recorded();

            WorldPaletteReads.ReadPaint(instance: instance, paint: paint, reader: recorded);
            return [.. recorded.m_reads];
        }
        void IWorldPaletteReader.Read(StateBinding binding, bool number) => m_reads.Add(item: (binding, number));
        void IWorldPaletteReader.Paint(PalettePaintDocument paint) { }
    }
    private static readonly Puck.Abstractions.CodeDerivedTable<PalettePaintDocument, InstanceReads> PaintReads = new();

    private sealed class Builder : IWorldDocumentVisitor, IWorldPaletteReader {
        private readonly HashSet<WorldPresentationBinding> m_bodySeen = [];
        private readonly Stack<object?> m_owners = [];
        private readonly HashSet<WorldPresentationBinding> m_seen = [];
        // The parts being walked, innermost last, each recording what it adds; and per entered value whether it is one.
        private readonly Stack<List<PartEntry>> m_recording = [];
        private readonly Stack<bool> m_entered = [];

        public List<WorldPresentationBinding> Bindings { get; } = [];
        // The parts the walk entered and those whose recorded reads it replayed.
        public int PartsWalked { get; private set; }
        public int PartsReplayed { get; private set; }

        // The document the walk compiles, which says whether a keyless token names a keyed row; null for a seat's reads.
        public WorldDefinition? Definition { get; init; }

        public List<WorldPresentationBinding> BodyBindings { get; } = [];

        // The document's distinct surface texts, in walk order then instance order: a text's index is its slot.
        public List<WorldSurfaceText> SurfaceTexts { get; } = [];
        private readonly HashSet<WorldSurfaceText> m_surfaceTextsSeen = [];
        // The paints reading an instance's state, by the id of the prototype carrying them, in walk order.
        private readonly Dictionary<string, List<PalettePaintDocument>> m_instancePaints = new(comparer: StringComparer.Ordinal);

        // The look or creation whose members the walk is inside, which each template is recorded under.
        public object? Owner { get; set; }

        public Dictionary<object, List<WorldPresentationBinding>> Templates { get; } = new(comparer: ReferenceEqualityComparer.Instance);

        public void Add(StateBinding? binding, WorldStateConversion conversion) {
            if ((binding is { } recorded) && (m_recording.Count > 0)) {
                m_recording.Peek().Add(item: new PartEntry(Kind: PartEntryKind.Add, Binding: recorded, Conversion: conversion, Owner: null, Paint: null, Layer: Layer));
            }
            AddRead(binding: binding, conversion: conversion, layer: Layer);
        }
        // A state clock's row, read eased as a number: a scene row only when a scene keys on the clock, and never an
        // observed row, since a clock's source row crosses a projection as the clock's anchors.
        public void AddClock(WorldClock clock, bool scene) => AddRead(
            binding: ClockBinding(clock: clock),
            conversion: WorldStateConversion.Number,
            observed: false,
            scene: scene
        );
        // A bindable scalar's keyless binding names its row whole: read as the row when the compiling document's row is a
        // bound row (a pass's array reads it), otherwise as a number.
        private void AddWhole(StateBinding binding) {
            if (m_recording.Count > 0) {
                m_recording.Peek().Add(item: new PartEntry(Kind: PartEntryKind.Whole, Binding: binding, Conversion: default, Owner: null, Paint: null, Layer: Layer));
            }
            AddRead(
                binding: binding,
                conversion: (((Definition is { } document) && WorldBoundRow.TryResolve(definition: document, length: out _, row: out _, rowName: binding.Row))
                    ? WorldStateConversion.Row
                    : WorldStateConversion.Number),
                layer: Layer
            );
        }
        // A palette cell (WorldPaletteReads): a colour, or a number that picks an ink, a style or a text's value.
        void IWorldPaletteReader.Read(StateBinding binding, bool number) =>
            Add(binding: binding, conversion: (number ? WorldStateConversion.Number : WorldStateConversion.Color));
        // A slot's or an attachment's paint: its cells and, for a text paint, its text. A paint reading an instance's
        // state is read at each instance a placement shows its prototype at (AddInstances), never as authored.
        void IWorldPaletteReader.Paint(PalettePaintDocument paint) {
            if (WorldPlacementInstances.ReadsInstance(paint: paint) && (Owner is WorldPrototype prototype)) {
                AddInstancePaint(prototype: prototype.Id.Value, paint: paint);

                return;
            }
            WorldPaletteReads.ReadPaint(instance: -1, paint: paint, reader: this);
            if (paint.Text is not null) { AddText(paint: paint); }
        }
        private void AddText(PalettePaintDocument paint, int instance = -1) {
            if ((m_recording.Count > 0) && (instance < 0)) {
                m_recording.Peek().Add(item: new PartEntry(Kind: PartEntryKind.Text, Binding: default, Conversion: default, Owner: null, Paint: paint));
            }
            if (m_surfaceTextsSeen.Add(item: new WorldSurfaceText(Paint: paint, Instance: instance))) {
                SurfaceTexts.Add(item: new WorldSurfaceText(Paint: paint, Instance: instance));
            }
        }
        private void AddInstancePaint(string prototype, PalettePaintDocument paint) {
            if (m_recording.Count > 0) {
                m_recording.Peek().Add(item: new PartEntry(Kind: PartEntryKind.Instance, Binding: default, Conversion: default, Owner: prototype, Paint: paint));
            }
            if (!m_instancePaints.TryGetValue(key: prototype, value: out var paints)) {
                paints = [];
                m_instancePaints.Add(key: prototype, value: paints);
            }
            paints.Add(item: paint);
        }
        // Each paint reading an instance's state, read at every instance a placement shows its prototype at: its colour or
        // ink cell and its text's placeholders as reads that last as long as the document, and its text as a surface
        // text of that instance. A placement standing for no instance reads none (validation refuses it).
        public void AddInstances(IReadOnlyList<WorldPlacement> placements) {
            if (m_instancePaints.Count == 0) { return; }
            var showing = WorldPlacementInstances.InstancesShowing(placements);
            // An instanced paint normally contributes at least one binding.
            // Reserve once for the visible prototype/instance pairs so the
            // ordered stream and its de-duplication set grow together.
            var capacity = Bindings.Count;
            foreach (var (id, rows) in showing) {
                if (m_instancePaints.ContainsKey(id)) { capacity += rows.Length; }
            }
            Bindings.EnsureCapacity(capacity);
            m_seen.EnsureCapacity(capacity);
            foreach (var (prototype, instances) in showing) {
                if (!m_instancePaints.TryGetValue(key: prototype, value: out var paints)) { continue; }
                var reads = new InstanceReads[paints.Count];

                for (var at = 0; (at < paints.Count); at++) { reads[at] = PaintReads.GetValue(key: paints[at], derive: static _ => new InstanceReads()); }
                // Instance by instance, each instance's paints in order, as a text's slot is its index in walk order.
                foreach (var instance in instances) {
                    for (var at = 0; (at < paints.Count); at++) {
                        var paint = paints[at];

                        foreach (var (binding, number) in reads[at].At(instance: instance, paint: paint)) {
                            ((IWorldPaletteReader)this).Read(binding: binding, number: number);
                        }
                        if (paint.Text is not null) { AddText(instance: instance, paint: paint); }
                    }
                }
            }
        }
        // The rows a scene reads: every read made outside an overlay section, and the rows Compile adds beside them.
        public HashSet<string> SceneRows { get; } = new(comparer: StringComparer.Ordinal);
        // The rows a projection's recipient reads through a binding other than a state clock's: every read made outside a
        // section the projection does not carry (WorldPresentationLayer.Local).
        public HashSet<string> ObservedRows { get; } = new(comparer: StringComparer.Ordinal);
        // The overlay sections the walk is inside (WorldPresentationLayerDepth): a read in one is drawn over the scene by
        // each view from its own mirror, never into a scene two views may share, and a read in a local one is drawn from
        // the document alone. Anything else a presentation binds is a scene read, a section added later included. A
        // replay stands in the layer its entry recorded (m_replaying).
        private WorldPresentationLayerDepth m_layers;
        private WorldPresentationLayer? m_replaying;

        private WorldPresentationLayer Layer => ((m_replaying is { } replayed) && (replayed > m_layers.Current)) ? replayed : m_layers.Current;
        private void AddRead(StateBinding? binding, WorldStateConversion conversion, WorldPresentationLayer layer) =>
            AddRead(binding: binding, conversion: conversion, observed: (layer != WorldPresentationLayer.Local), scene: (layer == WorldPresentationLayer.Scene));
        private void AddRead(StateBinding? binding, WorldStateConversion conversion, bool scene, bool observed) {
            if ((binding is { } read) && scene) { _ = SceneRows.Add(item: read.Row); }
            if ((binding is { } held) && observed) { _ = ObservedRows.Add(item: held.Row); }
            if (
                (binding is { } bound) &&
                m_seen.Add(item: new WorldPresentationBinding(
                    Binding: bound,
                    Conversion: conversion
                ))
            ) {
                Bindings.Add(item: new WorldPresentationBinding(
                    Binding: bound,
                    Conversion: conversion
                ));
            }
        }
        // A HUD element's binding and every placeholder of its template, each read as a number.
        public void AddHud(WorldHudElement element) {
            Add(
                binding: StateBinding.Parse(token: element.Binding),
                conversion: WorldStateConversion.Number
            );

            if (
                (element.Template is { Length: > 0 } template) &&
                HudTemplate.TryEnumeratePlaceholders(
                error: out _,
                placeholders: out var placeholders,
                template: template
            )
            ) {
                foreach (var placeholder in placeholders) {
                    Add(
                        binding: StateBinding.Parse(token: placeholder),
                        conversion: WorldStateConversion.Number
                    );
                }
            }
        }
        // A color a signed-distance program bakes at build (a palette's, a field's, a text screen's ink), authored as a
        // #RRGGBB literal or a state binding naming a Text cell; a literal reads nothing.
        public void AddColor(string? token) => Add(
            binding: StateBinding.Parse(token: token),
            conversion: WorldStateConversion.Color
        );
        // The bound colours of height fields. Their cells come directly from the delivered field view.
        public void AddFields(WorldFieldsSection? fields) {
            foreach (var row in (fields?.Fields ?? [])) {
                if (!row.DrawsSurface) {
                    continue;
                }

                AddColor(token: row.Color);
            }
        }
        // A keyed cell of a row named by a state.<row> reference, read as text through its number slot.
        public void AddCell(string? rowReference, string? key) {
            if (
                (key is { Length: > 0 }) &&
                WorldStateBindingContext.TryParseRowReference(
                reference: rowReference,
                rowName: out var row
            )
            ) {
                Add(
                    binding: new StateBinding(
                        Key: key,
                        Row: row,
                        Target: false
                    ),
                    conversion: WorldStateConversion.Number
                );
            }
        }
        // A lease reads every template as a number.
        public void AddBody(StateBinding binding) {
            var layer = Layer;

            if (layer == WorldPresentationLayer.Scene) { _ = SceneRows.Add(item: binding.Row); }
            if (layer != WorldPresentationLayer.Local) { _ = ObservedRows.Add(item: binding.Row); }
            if (m_recording.Count > 0) {
                m_recording.Peek().Add(item: new PartEntry(Kind: PartEntryKind.Body, Binding: binding, Conversion: default, Owner: Owner, Paint: null, Layer: layer));
            }

            var entry = new WorldPresentationBinding(
                Binding: binding,
                Conversion: WorldStateConversion.Number
            );

            if (m_bodySeen.Add(item: entry)) {
                BodyBindings.Add(item: entry);
            }
            if (Owner is not { } owner) {
                return;
            }
            if (!Templates.TryGetValue(
                key: owner,
                value: out var templates
            )) {
                templates = [];
                Templates[owner] = templates;
            }
            if (!templates.Contains(item: entry)) {
                templates.Add(item: entry);
            }
        }
        // A lease reads a token with the truth when its reader asks for it, and whenever the token spells .$target.
        public void AddBodyToken(string? token, bool truth) {
            if (StateBinding.TryParse(
                binding: out var binding,
                token: token
            )) {
                AddBody(binding: (binding with { Target = (truth || binding.Target) }));
            }
        }
        // A look's or a creation's members record their templates under it.
        public bool Enter(object value, WorldDocumentSite site) {
            var part = IsPart(value: value);
            var layered = m_layers.Enter(value: value);

            if (part) {
                if (Parts.TryGetValue(key: value, value: out var held)) {
                    Replay(part: held);
                    PartsReplayed++;
                    if (layered) { m_layers.Leave(value: value); }
                    return false;
                }
                PartsWalked++;
                m_recording.Push(item: []);
            }
            if (!Collect(value: value)) {
                if (part) { Close(value: value); }
                if (layered) { m_layers.Leave(value: value); }
                return false;
            }
            if (value is WorldLook or WorldPrototype) {
                m_owners.Push(item: Owner);
                Owner = value;
            }
            m_entered.Push(item: part);

            return true;
        }
        public void Leave(object value) {
            if (value is WorldLook or WorldPrototype) {
                Owner = m_owners.Pop();
            }
            m_layers.Leave(value: value);
            if (m_entered.Pop()) { Close(value: value); }
        }
        // Whether a value is a part whose reads are recorded and replayed: a direct member of the definition (the root's
        // own Enter is the one with nothing entered), or a placement, look or creation row. A look or creation records
        // its reads under itself whatever encloses it; anything else is a part only outside an owner, since a scalar
        // inside one is read as a body's template.
        private bool IsPart(object value) => !value.GetType().IsValueType &&
            ((value is WorldLook or WorldPrototype) || ((Owner is null) && ((m_entered.Count == 1) || (value is WorldPlacement))));
        // Holds what the part just walked added, and hands it to the part enclosing it, which added it too.
        private void Close(object value) {
            var entries = m_recording.Pop();

            Parts.AddOrUpdate(key: value, value: ((entries.Count == 0) ? Part.Empty : new Part(entries: [.. entries])));
            if (m_recording.Count > 0) { m_recording.Peek().AddRange(collection: entries); }
        }
        private void Replay(Part part) {
            var outer = m_replaying;

            foreach (var entry in part.Entries) {
                m_replaying = entry.Layer;
                ReplayOne(entry: entry);
            }
            m_replaying = outer;
        }
        private void ReplayOne(PartEntry entry) {
            switch (entry.Kind) {
                case PartEntryKind.Add:
                    Add(binding: entry.Binding, conversion: entry.Conversion);
                    break;
                case PartEntryKind.Whole:
                    AddWhole(binding: entry.Binding);
                    break;
                case PartEntryKind.Body:
                    var owner = Owner;

                    Owner = entry.Owner;
                    AddBody(binding: entry.Binding);
                    Owner = owner;
                    break;
                case PartEntryKind.Text:
                    AddText(paint: entry.Paint!);
                    break;
                case PartEntryKind.Instance:
                    AddInstancePaint(paint: entry.Paint!, prototype: (string)entry.Owner!);
                    break;
            }
        }

        // Records the bindings a surface carries; returns whether the walk continues into its members.
        private bool Collect(object value) {
            switch (value) {
                case DocumentScalar scalar:
                    if (Owner is not null) {
                        AddBodyToken(token: scalar.Reference, truth: false);
                    } else if (StateBinding.TryParse(binding: out var binding, token: scalar.Reference)) {
                        Add(binding: binding, conversion: WorldStateConversion.Number);
                    }

                    return false;
                case BindableScalar scalar:
                    if (scalar.State is { Key: StateBinding.BodyKey } bodyBinding) {
                        AddBody(binding: bodyBinding);
                    } else if (scalar.State is { Key: null } whole) {
                        // A token naming a keyed row with no key binds the whole row, which a pass's array reads.
                        AddWhole(binding: whole);
                    } else {
                        Add(binding: scalar.State, conversion: WorldStateConversion.Number);
                    }

                    return false;
                case BindableAngle angle:
                    Add(
                        binding: angle.Value.State,
                        conversion: WorldStateConversion.Number
                    );

                    return false;
                case BindableColor color:
                    Add(
                        binding: color.State,
                        conversion: WorldStateConversion.Color
                    );

                    return false;
                case PaletteEntryDocument or PaletteAttachDocument or CreationColorDocument or PaletteRadialStopDocument or PaletteSurfaceDocument:
                    // The palette's reads are named once (WorldPaletteReads), for this manifest and the scene's read set.
                    return WorldPaletteReads.Collect(palette: out _, reader: this, value: value);
                case WorldScreenSource.Text text:
                    AddColor(token: text.Foreground);
                    AddColor(token: text.Background);

                    foreach (var (_, _, binding) in WorldScreenText.Placeholders(text: text)) {
                        Add(
                            binding: binding,
                            conversion: WorldStateConversion.Number
                        );
                    }

                    return false;
                case OverlayPredicate.State state:
                    Add(
                        binding: StateBinding.Parse(token: state.Binding),
                        conversion: WorldStateConversion.Number
                    );

                    return false;
                case WorldHudElement element:
                    AddHud(element: element);

                    return true;
                case WorldBindingBarAuthoring bar:
                    Add(
                        binding: StateBinding.Parse(token: bar.LayoutCell),
                        conversion: WorldStateConversion.Number
                    );
                    Add(
                        binding: StateBinding.Parse(token: bar.ModelCell),
                        conversion: WorldStateConversion.Number
                    );

                    return true;
                case WorldLookMotion motion:
                    if (motion.Poses is { } poses) {
                        foreach (var reference in poses.Values) {
                            AddBodyToken(
                                token: reference,
                                truth: true
                            );
                        }
                    }
                    if (motion.Lanes is { } lanes) {
                        foreach (var lane in lanes) {
                            if (lane is null) {
                                continue;
                            }

                            foreach (var instruction in lane.Instructions) {
                                if (instruction.Payload is InstructionPayload.State operand) {
                                    AddBody(binding: WorldLookLaneReads.Binding(operand: operand));
                                }
                            }
                        }
                    }

                    return true;
                case CreationDocument creation:
                    // Every state cell the creation's pose reads is in its rig's compiled reads (CreationRig.Reads), which
                    // the pose pass can only read through, so registering them registers every one: drivers' signals
                    // and gates, effectors' gates and targets, and the size binding, each as truth or eased as read.
                    if (!creation.Lowered) {
                        foreach (var read in CreationRig.Of(document: creation).Reads) {
                            if (read.Kind == CreationRigReadKind.State) {
                                AddBodyToken(token: read.Reference, truth: read.Truth);
                            }
                        }
                    }

                    // Scalar expressions are surfaces too, wherever a member carries them.
                    return true;
                case CreationEffectorTargetDocument:
                    return false;
                default:
                    return true;
            }
        }
    }
}
