using System.Numerics;
using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.Text;
using Puck.World.Authoring;

namespace Puck.World.Client;

public sealed partial class WorldRigidAssets {
    // A static template: its palette and retained emission are the catalogue's (m_retained), held by the asset.
    private sealed class StaticAsset(WorldPrototype creation) {
        public readonly WorldPrototype Creation = creation;
        public readonly int MaxMaterialOffset = ComputeMaxMaterialOffset(document: creation.EngineDocument);

        public SdfMeshTemplateRange Range;
    }
    // Audience is the draw tag every draw of the copy carries (SdfMeshAudience): neutral for a row every reader is shown
    // alike, the residency's own for a row the disclosure varies, an overlay's for that overlay's row.
    // Scale is the row's composed scale (its stamp's frame: its own times its parents'), never its local Scale.
    private sealed record StaticCopy(StaticAsset Asset, WorldPlacement Placement, WorldPickTarget Target, object MotionKey, Vector3 Position, Quaternion Orientation, float Scale, byte Audience);
    // One static row as the latest reconcile admitted it: the creation it showed, the audience its copies are drawn for,
    // whether it was admitted, and the copies its stamp placed (empty for a refused row or an empty stamp). A row is
    // immutable, so the same instance showing the same creation instance is admitted alike, and the same compiled stamp
    // (WorldPlacementStamp keeps one per row while its frame and inputs stand) places the same copies.
    // A static row as the roster meets it: the row instance, compared by reference, and the overlay's view audience it is
    // placed for, zero for the presentation's own.
    private readonly record struct RowKey(Puck.Abstractions.Collections.ByReference<WorldPlacement> Placement, byte Overlay);
    private sealed class StaticRow(WorldPrototype creation, string? refusal, byte audience) {
        public readonly WorldPrototype Creation = creation;
        public readonly string? Refusal = refusal;
        public readonly byte Audience = audience;

        public CompiledPlacementStamp? Stamp;
        public StaticAsset? Asset;

        public StaticCopy[] Copies = [];
    }

    private readonly List<StaticAsset> m_staticAssets = [];
    private readonly List<StaticCopy> m_staticCopies = [];
    // The rows the latest reconcile met, by instance, and the scratch the next reconcile fills before the two swap.
    private Dictionary<RowKey, StaticRow> m_staticRowsMet = [];
    private Dictionary<RowKey, StaticRow> m_staticRowsNext = [];
    private readonly Dictionary<string, StaticAsset> m_staticVariants = new(comparer: StringComparer.Ordinal);
    private readonly Dictionary<string, StaticAsset> m_staticVariantsNext = new(comparer: StringComparer.Ordinal);
    private readonly Dictionary<string, int> m_staticUnsupported = new(comparer: StringComparer.Ordinal);
    private readonly List<SdfVolume> m_staticVolumes = [];
    private readonly List<object?> m_staticVolumeOwners = [];

    private WorldDefinition? m_staticDefinition;
    private IReadOnlyList<WorldPlacement>? m_staticRows;
    private IReadOnlyList<WorldPrototype>? m_staticCreations;
    private IReadOnlyDictionary<string, CompiledPlacementFrame>? m_staticFrames;
    private ulong m_staticSeed;
    private string? m_staticScope;

    /// <summary>Gets the last emission's occurrences with at least one shape left visible by isolation.</summary>
    public int StaticVisibleCopies { get; private set; }

    /// <summary>Returns whether this exact row is owned by the retained static-copy roster.</summary>
    public bool ContainsPlacement(WorldPlacement placement) => (m_staticRowsMet.TryGetValue(key: new RowKey(Overlay: 0, Placement: placement), value: out var row) && (row.Refusal is null));
    /// <summary>Prepares static occurrences from the same definition and rows the visual scene will emit. This is the
    /// sole admission door: visual emission skips exactly these rows; query emission never passes this catalog. A
    /// definition that replaces some rows costs those rows: a row instance met before, showing the same creation
    /// instance under the same seed and scope, keeps its verdict, and keeps its copies while its compiled stamp
    /// stands. A reconcile whose presentation inputs all stand (the definition, its frames, rows and creations, the seed,
    /// the scope and the riding), so that only the overlays or the previews moved, walks the overlays' rows alone.</summary>
    public void ReconcileStatic(WorldDefinition definition, IReadOnlyList<WorldPlacement> placements, string? scope = null, bool riding = false, IReadOnlyList<WorldAudienceOverlay>? overlays = null) {
        overlays ??= [];
        var seed = (definition.Generation?.WorldSeed ?? 0UL);
        var frames = definition.PlacementFrames;
        var presentationSame = (ReferenceEquals(objA: m_staticFrames, objB: frames) && ReferenceEquals(objA: m_staticDefinition, objB: definition) && ReferenceEquals(objA: m_staticRows, objB: placements) &&
            ReferenceEquals(objA: m_staticCreations, objB: definition.Creations) && (m_staticSeed == seed) && (m_staticScope == scope) && (m_staticRiding == riding));

        if (presentationSame && SameOverlays(overlays: overlays) && (m_previewAssetsReconciled == PreviewAssetsVersion)) { return; }
        m_staticRiding = riding;
        // Copies carry the scope and the seed places them, so a change of either starts every row again.
        var keeps = ((m_staticSeed == seed) && (m_staticScope == scope));

        m_staticFrames = frames;
        m_staticDefinition = definition;
        m_staticRows = placements;
        m_staticCreations = definition.Creations;
        m_staticSeed = seed;
        m_staticScope = scope;
        m_staticOverlays = [.. overlays];
        if (!keeps) { m_staticRowsMet.Clear(); }
        var met = m_staticRowsMet;
        var next = m_staticRowsNext;
        var variants = m_staticVariantsNext;
        var rebuilt = 0;

        next.Clear();
        variants.Clear();
        m_staticUnsupported.Clear();
        if (presentationSame && m_presented.Valid) {
            // The presentation's own rows read nothing an overlay or a preview changes, so what their pass left stands:
            // its rows, its assets and copies (the first of each list), its variants and its refusals.
            foreach (var (key, row) in met) {
                if (key.Overlay == 0) { next.Add(key: key, value: row); }
            }
            foreach (var (key, asset) in m_presented.Variants) { variants.Add(key: key, value: asset); }
            foreach (var (reason, count) in m_presented.Unsupported) { m_staticUnsupported.Add(key: reason, value: count); }
            m_staticAssets.RemoveRange(index: m_presented.Assets, count: (m_staticAssets.Count - m_presented.Assets));
            m_staticCopies.RemoveRange(index: m_presented.Copies, count: (m_staticCopies.Count - m_presented.Copies));
            WorldCreationWork.ProcessWork.Count(kind: WorldCreationWork.StaticPresentationKept);
        } else {
            m_staticAssets.Clear();
            m_staticCopies.Clear();
            rebuilt += ReconcileRows(creations: definition, met: met, next: next, overlay: null, placements: placements, rows: definition, scope: scope, seed: seed, variants: variants);
            m_presented.Take(assets: m_staticAssets.Count, copies: m_staticCopies.Count, unsupported: m_staticUnsupported, variants: variants);
        }
        foreach (var overlay in overlays) {
            rebuilt += ReconcileRows(creations: definition, met: met, next: next, overlay: overlay.Audience, rows: overlay.Definition, placements: overlay.Definition.Placements, scope: scope, seed: seed, variants: variants);
        }
        AdmitPreviewAssets(definition: definition, variants: variants);
        m_staticRowsMet = next;
        m_staticRowsNext = met;
        m_staticVariants.Clear();
        foreach (var (key, asset) in variants) { m_staticVariants.Add(key: key, value: asset); }
        if (!StaticTemplatesStand) { StaticTemplateRevision++; }
        WorldCreationWork.ProcessWork.Count(kind: WorldCreationWork.StaticReconciles);
        WorldCreationWork.ProcessWork.Add(WorldCreationWork.StaticCopiesRebuilt, rebuilt);
    }

    // The overlays the latest reconcile placed copies for.
    private WorldAudienceOverlay[] m_staticOverlays = [];

    // What the latest pass over the presentation's own rows left, which a reconcile whose presentation inputs stand
    // (the definition, its frames, rows and creations, the seed, the scope and the riding) keeps in place of a pass:
    // that pass reads nothing else, and it runs first, so its assets and copies are the first of their lists.
    private readonly PresentedPass m_presented = new();

    private sealed class PresentedPass {
        public readonly Dictionary<string, StaticAsset> Variants = new(comparer: StringComparer.Ordinal);
        public readonly Dictionary<string, int> Unsupported = new(comparer: StringComparer.Ordinal);
        public int Assets;
        public int Copies;
        public bool Valid;

        public void Take(int assets, int copies, Dictionary<string, int> unsupported, Dictionary<string, StaticAsset> variants) {
            Variants.Clear();
            foreach (var (key, asset) in variants) { Variants.Add(key: key, value: asset); }
            Unsupported.Clear();
            foreach (var (reason, count) in unsupported) { Unsupported.Add(key: reason, value: count); }
            (Assets, Copies, Valid) = (assets, copies, true);
        }
    }

    // Whether the overlays are the ones the latest reconcile placed, audience by audience and document by instance.
    private bool SameOverlays(IReadOnlyList<WorldAudienceOverlay> overlays) {
        if (overlays.Count != m_staticOverlays.Length) { return false; }
        for (var index = 0; (index < overlays.Count); index++) {
            if ((overlays[index].Audience != m_staticOverlays[index].Audience) || !ReferenceEquals(objA: overlays[index].Definition, objB: m_staticOverlays[index].Definition)) { return false; }
        }
        return true;
    }
    // Reconciles one document's static rows into the roster: the presentation's own rows (overlay null), each tagged for
    // every view when no reader is shown it otherwise and for the residency's own views when the disclosure varies it
    // (WorldPlacementAudiences.Varies); or an overlay's rows, of which only those the disclosure varies are placed, each
    // tagged for that overlay's views alone, since every other row is the presentation's own. Creations always resolve
    // in the presentation's document, whose templates every copy draws. Returns the copies placed anew.
    private int ReconcileRows(WorldDefinition creations, WorldDefinition rows, IReadOnlyList<WorldPlacement> placements, byte? overlay, Dictionary<RowKey, StaticRow> met, Dictionary<RowKey, StaticRow> next, Dictionary<string, StaticAsset> variants, string? scope, ulong seed) {
        IReadOnlyDictionary<string, WorldPlacement>? byId = null;
        var rebuilt = 0;

        foreach (var placement in placements) {
            if (placement.Scatter is { } scatter) {
                if (overlay is null) {
                    AdmitScatterVariant(definition: creations, prototypeId: placement.PrototypeId, variants: variants);

                    if (scatter.Variants is { } scatterVariants) {
                        for (var v = 0; (v < scatterVariants.Count); v++) {
                            AdmitScatterVariant(definition: creations, prototypeId: scatterVariants[v].PrototypeId, variants: variants);
                        }
                    }
                }
                continue;
            }

            var varies = (MayVary(placement: placement) && WorldPlacementAudiences.Varies(definition: creations, placement: placement, placementsById: (byId ??= WorldPlacementIndex.ById(placements: placements))));

            if ((overlay is not null) && !varies) { continue; }
            var audience = ((overlay is { } own) ? SdfMeshAudience.DrawTagOf(viewAudience: own) : (varies ? SdfMeshAudience.Own : SdfMeshAudience.Neutral));
            var creation = WorldDefinitionRows.FindCreation(creations: creations.Creations, id: placement.ShownPrototypeId);

            if ((creation is null) || !CopiesRow(creation: creation, placement: placement)) { continue; }
            var key = new RowKey(Overlay: (overlay ?? 0), Placement: placement);

            if (!met.TryGetValue(key: key, value: out var row) || !ReferenceEquals(objA: row.Creation, objB: creation) || (row.Audience != audience)) {
                row = new StaticRow(audience: audience, creation: creation, refusal: Refusal(creation: creation, placement: placement));
            }
            // A row listed twice is one occurrence set, as the instance it is. Sessions of one disclosure share their
            // delivered row instances, with the presentation's too where a row stands as authored, so a row is met once
            // for the presentation and once for each overlay that holds it.
            if (!next.TryAdd(key: key, value: row)) { continue; }
            if (row.Refusal is { } reason) {
                m_staticUnsupported[reason] = (m_staticUnsupported.GetValueOrDefault(key: reason) + 1);
                continue;
            }
            var stamp = WorldPlacementStamp.Resolve(rows, placement, worldSeed: seed);

            if (stamp.Count == 0) { row.Stamp = stamp; row.Copies = []; continue; }
            // A riding or turning row is one copy rooted on its moving root; a pattern of occurrences stays with the stamp pool.
            if (placement.MovesRoot && (stamp.Count != 1)) { next.Remove(key: key); m_staticUnsupported["riding-pattern"] = (m_staticUnsupported.GetValueOrDefault(key: "riding-pattern") + 1); continue; }
            // A responding row holds a template for every creation it can show, in its authored order, so a sweep that
            // moves its holding swaps the copies' template and leaves the template set, and the program, standing.
            if (placement.Respond is { Count: > 0 } responses) {
                AdmitVariant(definition: creations, placement: placement, prototypeId: placement.PrototypeId, variants: variants);
                foreach (var response in responses) { AdmitVariant(definition: creations, placement: placement, prototypeId: response.PrototypeId, variants: variants); }
            }
            var asset = AdmitAsset(creation: creation, variants: variants);

            if (!ReferenceEquals(objA: row.Stamp, objB: stamp) || !ReferenceEquals(objA: row.Asset, objB: asset)) {
                var copies = new StaticCopy[stamp.Count];
                var visitor = new StaticCopyVisitor(asset: asset, audience: audience, copies: copies, placement: placement, scope: scope, stamp: stamp);

                stamp.ForEach(visitor: ref visitor);
                row.Stamp = stamp;
                row.Asset = asset;
                row.Copies = copies;
                rebuilt += copies.Length;
            }
            m_staticCopies.AddRange(collection: row.Copies);
        }
        return rebuilt;
    }
    // Whether a row can be one the disclosure varies at all: under a parent, or responding. Every other row is shown
    // alike to every reader, so the parent walk is never taken for it.
    private static bool MayVary(WorldPlacement placement) => ((placement.Parent is not null) || (placement.Respond is { Count: > 0 }));

    /// <summary>Returns why one residency of a world could not draw a document's varying placements as rigid copies for
    /// their audience alone, or <see langword="null"/> when it can: every placement the disclosure varies
    /// (<see cref="WorldPlacementAudiences.Varies"/>) shows a creation of the presentation's document that this catalog
    /// copies (a rigid static stamp, or with <paramref name="riding"/> a responding row riding a body). A varying row
    /// anything else drew would enter a merged bake group or the stamp pool, whose draws every view of the residency
    /// draws, so a viewer of another disclosure would be shown it.</summary>
    /// <param name="rows">The document whose placements are judged: the presentation's own, or a session's delivery.</param>
    /// <param name="creations">The presentation's document, whose creations the copies draw.</param>
    /// <param name="riding">Whether the catalog roots riding responding rows on their bodies.</param>
    /// <returns>The first refusal, naming the placement and why, or <see langword="null"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="rows"/> or <paramref name="creations"/> is <see langword="null"/>.</exception>
    public static string? AudienceRefusal(WorldDefinition rows, WorldDefinition creations, bool riding) {
        ArgumentNullException.ThrowIfNull(argument: rows);
        ArgumentNullException.ThrowIfNull(argument: creations);

        var placements = rows.Placements;
        IReadOnlyDictionary<string, WorldPlacement>? byId = null;

        foreach (var placement in placements) {
            if (!MayVary(placement: placement) || !WorldPlacementAudiences.Varies(definition: creations, placement: placement, placementsById: (byId ??= WorldPlacementIndex.ById(placements: placements)))) { continue; }
            // A deal template renders nothing itself; its dealt children are the rows.
            if (placement.Deal is not null) { continue; }
            if (WorldDefinitionRows.FindCreation(creations: creations.Creations, id: placement.ShownPrototypeId) is not { } creation) { return $"placement '{placement.Id}' shows '{placement.ShownPrototypeId}', which the presentation's document does not hold"; }
            var copies = (WorldPlacementStamper.IsStaticStamp(creation: creation, placement: placement) || (riding && Rides(placement: placement, creation: creation, screens: rows.Screens)));

            if (!copies) { return $"placement '{placement.Id}' is no rigid static copy (animated, inhabited or riding)"; }
            if (Refusal(creation: creation, placement: placement) is { } reason) { return $"placement '{placement.Id}' is no rigid copy ({reason})"; }
        }
        return null;
    }
    /// <summary>Gets whether any copy the latest placement placed is drawn for an audience
    /// (<see cref="SdfMeshAudience.DrawTagOf"/> of <paramref name="viewAudience"/>), so a view of that audience could
    /// draw it: an audience is handed to another viewer only once no copy carries it.</summary>
    /// <param name="viewAudience">The view audience, one or more.</param>
    /// <returns>Whether a copy carries it.</returns>
    public bool CarriesAudience(byte viewAudience) => m_carriedAudiences[SdfMeshAudience.DrawTagOf(viewAudience: viewAudience)];

    // Which draw tags the latest placement's copies carry.
    private readonly bool[] m_carriedAudiences = new bool[(byte.MaxValue + 1)];

    // The creation is baked once in its own frame. Every occurrence supplies its full world scale.
    private StaticAsset AdmitAsset(WorldPrototype creation, Dictionary<string, StaticAsset> variants) {
        var key = creation.Id.Value;

        if (!variants.TryGetValue(key: key, value: out var asset)) {
            if (!m_staticVariants.TryGetValue(key: key, value: out asset) || !ReferenceEquals(objA: asset.Creation, objB: creation)) { asset = new StaticAsset(creation: creation); }
            variants.Add(key: key, value: asset);
            m_staticAssets.Add(item: asset);
        }
        return asset;
    }
    // Whether this catalog may copy a row's creation: a static stamp, or a responding row whose root moves (an attached
    // or turning row whose every response is a rigid creation), which the stamp pool otherwise registers and composes
    // again at every response. A copy this catalog admits the stamp pool leaves alone
    // (WorldCreationInstances.ReconcileSlots).
    private bool CopiesRow(WorldPlacement placement, WorldPrototype creation) =>
        (WorldPlacementStamper.IsStaticStamp(creation: creation, placement: placement) || (m_staticRiding && Rides(placement: placement, creation: creation, screens: (m_staticDefinition?.Screens ?? []))));

    // Whether the latest reconcile copies riding rows: only a catalog whose owner packs it (Pack) roots them on a body.
    private bool m_staticRiding;

    // A row a screen's carry lists stays with the stamp pool: its box draws that screen's material, which a template the
    // copies of other rows share cannot (WorldCreationInstances.CarriedScreenMaterials).
    private static bool Rides(WorldPlacement placement, WorldPrototype creation, IReadOnlyList<WorldScreen> screens) =>
        (placement.MovesRoot && (placement.Respond is { Count: > 0 }) && (placement.Inhabit is null) && (placement.Deal is null) && !WorldPlacementStamper.IsAnimated(creation: creation) &&
        !WorldScreenCarry.Lists(screens: screens, placementId: placement.Id));
    // Admits the template of one creation a responding row can show, when that creation would be a rigid copy there.
    private void AdmitVariant(WorldDefinition definition, WorldPlacement placement, string prototypeId, Dictionary<string, StaticAsset> variants) {
        if ((WorldDefinitionRows.FindCreation(creations: definition.Creations, id: prototypeId) is not { } creation) || !CopiesRow(creation: creation, placement: placement) || (Refusal(creation: creation, placement: placement) is not null)) { return; }
        _ = AdmitAsset(creation: creation, variants: variants);
    }
    private void AdmitScatterVariant(WorldDefinition definition, string prototypeId, Dictionary<string, StaticAsset> variants) {
        if (WorldDefinitionRows.FindCreation(creations: definition.Creations, id: prototypeId) is not { } creation) {
            return;
        }
        if (
            !IsRigid(creation: creation) ||
            (creation.Mesh is not null) ||
            WorldStateDocumentValues.HasReference(graph: creation.Document) ||
            ((creation.EngineDocument.Shapes is not { Count: > 0 }) && (creation.EngineDocument.TextRuns is not { Count: > 0 }))
        ) {
            return;
        }

        _ = AdmitAsset(creation: creation, variants: variants);
    }
    private static int ComputeMaxMaterialOffset(CreationDocument document) {
        var palette = (document.Palette ?? []);
        var count = Math.Min(val1: palette.Count, val2: CreationDocument.PaletteSize);

        if (count <= 1) {
            return 0;
        }

        for (var i = 0; (i < count); i++) {
            var entry = palette[i];

            if ((entry is not null) && ((entry.Inset is not null) || (entry.Paints is { Count: > 0 }))) {
                return 0;
            }
        }

        var maxMat = 0;

        foreach (var shape in (document.Shapes ?? [])) {
            var mat = Math.Clamp(max: (count - 1), min: 0, value: (shape.Material ?? 0));

            if (mat > maxMat) {
                maxMat = mat;
            }
        }

        return Math.Max(val1: 0, val2: ((count - 1) - maxMat));
    }

    /// <summary>Gets whether the static templates the latest reconcile admitted are the ones the latest emission wrote, so the copies it placed can be placed again (<see cref="PlaceStaticCopies"/>) without composing
    /// the program again.</summary>
    public bool StaticTemplatesStand => m_staticAssets.SequenceEqual(second: m_emittedStaticAssets);
    /// <summary>Gets a counter that moves when a reconcile admits a static template set other than the one the latest
    /// emission wrote: a program-rebuild watch component of the scene that composes this catalog.</summary>
    public int StaticTemplateRevision { get; private set; }
    /// <summary>Gets a counter that moves when a holding moved on a responding row this catalog cannot present by its copies
    /// (<see cref="PresentHoldings"/>): a program-rebuild watch component of the scene that composes this catalog.</summary>
    public int HoldingComposeRevision { get; private set; }

    // Each responding row's holding as the latest PresentHoldings presented it.
    private readonly Dictionary<string, WorldResponseHolding> m_presentedHoldings = new(comparer: StringComparer.Ordinal);

    /// <summary>Presents a change of the audience overlays alone (<see cref="ReconcileStatic"/>'s
    /// <c>overlays</c>) without reconciling anything else: reconciles the static rows with the new overlays under the
    /// definition, scope and riding the latest reconcile read, lays the copies out again, and places them over the
    /// templates the latest emission wrote when those stand; when they do not, <see cref="StaticTemplateRevision"/> has
    /// moved and the emission that answers it places them.
    /// <para>The invariant: the overlays reach nothing but the static rows this reconciles. No body, registration or
    /// template outside <see cref="ReconcileStatic"/> reads them, so the stamp pool's reconcile, which a document change
    /// owes, owes nothing to an overlay change.</para></summary>
    /// <param name="definition">The presentation definition the latest reconcile read.</param>
    /// <param name="overlays">The overlays, each audience once, with their documents in the presentation's frames.</param>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> or <paramref name="overlays"/> is
    /// <see langword="null"/>.</exception>
    public void PresentOverlays(WorldDefinition definition, IReadOnlyList<WorldAudienceOverlay> overlays) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: overlays);

        ReconcileStatic(definition: definition, overlays: overlays, placements: definition.Placements, riding: m_staticRiding, scope: m_staticScope);
        LayCopies();
        if (StaticTemplatesStand) {
            PlaceStaticCopies();
        }
    }
    /// <summary>Presents a delivery that moved holdings alone without reconciling anything else: reconciles the static rows
    /// against the delivered definition, and while every responding row whose holding moved is a copy here, the copy count
    /// stands and the templates stand, places the copies again (<see cref="PlaceStaticCopies"/>) and answers
    /// <see langword="true"/>. Otherwise it presents nothing and answers <see langword="false"/>, and the caller reconciles
    /// in full and calls <see cref="PresentHoldings"/>.
    /// <para>The invariant: a delivery that moved holdings alone reaches the program only through
    /// <see cref="HoldingComposeRevision"/> and <see cref="StaticTemplateRevision"/>, since the readers that deliver it
    /// keep such a delivery out of their rebuild watch (<c>WorldClient.HoldingRevision</c>,
    /// <c>WorldSessionMirror.ComposingRevision</c>).</para></summary>
    /// <param name="definition">The delivered definition.</param>
    /// <returns>Whether the delivery was presented by the copies alone.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public bool TryPresentHoldingsAlone(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        var placements = definition.Placements;
        var copies = m_staticCopies.Count;

        ReconcileStatic(definition: definition, overlays: m_staticOverlays, placements: placements, riding: m_staticRiding, scope: m_staticScope);
        if ((m_staticCopies.Count != copies) || !StaticTemplatesStand) { return false; }
        var responders = WorldPlacementIndex.Of(placements: placements).Responders;

        foreach (var index in responders) {
            var placement = placements[index];

            if (m_presentedHoldings.TryGetValue(key: placement.Id, value: out var held) && (held == placement.Holding)) { continue; }
            if (!ContainsPlacement(placement: placement)) { return false; }
        }
        foreach (var index in responders) { m_presentedHoldings[placements[index].Id] = placements[index].Holding; }
        PlaceStaticCopies();
        return true;
    }
    /// <summary>Presents the responses the latest reconcile met. A responding row that is a rigid static copy keeps a
    /// template for every creation it can show (<see cref="ReconcileStatic"/>), so while the templates stand its copies
    /// alone move (<see cref="PlaceStaticCopies"/>). A holding that moved on any other row moves
    /// <see cref="HoldingComposeRevision"/>, and a template set the latest emission did not write moves
    /// <see cref="StaticTemplateRevision"/>; either composes the program again. Call after every reconcile of the rows.</summary>
    /// <param name="placements">The placement rows the latest reconcile read.</param>
    /// <exception cref="ArgumentNullException"><paramref name="placements"/> is <see langword="null"/>.</exception>
    public void PresentHoldings(IReadOnlyList<WorldPlacement> placements) {
        ArgumentNullException.ThrowIfNull(argument: placements);
        var compose = false;

        foreach (var index in WorldPlacementIndex.Of(placements: placements).Responders) {
            var placement = placements[index];

            if (m_presentedHoldings.TryGetValue(key: placement.Id, value: out var held) && (held == placement.Holding)) { continue; }
            m_presentedHoldings[placement.Id] = placement.Holding;
            compose |= !ContainsPlacement(placement: placement);
        }
        if (compose) {
            HoldingComposeRevision++;
        } else if (StaticTemplatesStand) {
            PlaceStaticCopies();
        }
    }

    // The local templates the latest emission wrote.
    private readonly List<StaticAsset> m_emittedStaticAssets = [];
    private readonly List<SdfMeshTemplateRange> m_templateRanges = [];

    // Why a static row is left to the ordinary visual emission, or null when it is a rigid static copy.
    private static string? Refusal(WorldPrototype creation, WorldPlacement placement) {
        var document = creation.EngineDocument;

        if (!IsRigid(creation)) { return "not-rigid"; }
        if (placement.Net is not null) { return "net"; }
        if (WorldStateDocumentValues.HasReference(graph: creation.Document)) { return "state-reference"; }
        // A template's one palette cannot read each copy's instance (WorldPlacementInstances); the static program reads
        // it at each placement's.
        if (WorldPlacementInstances.ReadsInstance(creation: creation)) { return "instance-reading"; }
        if (placement.Mirror is not null) { return "reflection"; }
        if (creation.Mesh is not null) { return "authored-mesh"; }
        if ((document.Shapes is not { Count: > 0 }) && (document.TextRuns is not { Count: > 0 })) { return "no-shapes"; }
        return ((placement.MovesRoot && (document.Volumes is { Count: > 0 })) ? "riding-volumes" : null);
    }

    private struct StaticCopyVisitor(StaticCopy[] copies, StaticAsset asset, WorldPlacement placement, CompiledPlacementStamp stamp, string? scope, byte audience) : ICreationStampVisitor {
        private int m_ordinal;

        public void Visit(CreationStampInstance instance) {
            var index = m_ordinal++;
            var ordinal = stamp.OccurrenceAt(index: index);
            var target = new WorldPickTarget(placement.Id, null) { Occurrence = ordinal, Prototype = asset.Creation.Id };
            // An overlay's copy of a row keeps a motion history apart from the presentation's copy of the same id.
            var motion = ((audience > SdfMeshAudience.Own) ? (object)(scope, audience, placement.Id, ordinal) : (scope, placement.Id, ordinal));

            copies[index] = new StaticCopy(asset, placement, target, motion, instance.Origin, stamp.Rotation, stamp.Frame.Scale, audience);
        }
    }

    // Only body assets need template transform slots. Static templates retain the ordinary instance partitions.
    // A template's rows carry the largest scale a copy of the asset draws at (m_drawnScales), one where none is scaled:
    // the one door the bake reads an asset's size through. The group's mesh budget (SdfMeshBakeGroup.ScaleSteps), its
    // demanded tiers (SdfMeshPathBake.UnitsOf) and its geometry key all read this row, so a card drawn small is baked as
    // coarsely as it is seen. The copies draw through their own matrices (SdfMeshInstance.Scale), never through this row.
    // A row a pack changes is owed, since its seat may hold another asset than it did, or none before.
    // A catalogue whose bodies another packs (a neighbour's rows drawn across a seam) writes its template rows alone
    // through PackTemplateRows.
    private void PackTemplates(Span<DynamicTransform> transforms, SdfMovedTransforms moved) {
        for (var asset = 0; (asset < m_offsets.Count); asset++) {
            var scale = ((m_drawnScales[asset] > 0f) ? m_drawnScales[asset] : 1f);
            var row = new DynamicTransform(Vector3.Zero, Quaternion.Identity) { Scale = scale };
            var first = m_offsets[asset];
            var changed = false;

            for (var slot = first; (slot < (first + m_assetSlots[asset])); slot++) { changed |= SdfMovedTransforms.Write(slot: slot, table: transforms, value: row); }
            if (changed) { moved.Owe(count: m_assetSlots[asset], start: first); }
        }
    }
    /// <summary>Writes each template's rows for a catalogue whose copies no <see cref="Pack"/> of its own poses (a
    /// neighbour's rows drawn across a seam): the rows its templates' seats hold, each at the largest scale a copy of the
    /// asset draws at, owing the rows that changed.</summary>
    /// <param name="transforms">The whole shared dynamic-transform table, at least <see cref="SdfSlotSeats.End"/> rows of
    /// <see cref="Seats"/> long.</param>
    /// <param name="moved">The frame's moved set.</param>
    /// <exception cref="ArgumentNullException"><paramref name="moved"/> is <see langword="null"/>.</exception>
    public void PackTemplateRows(Span<DynamicTransform> transforms, SdfMovedTransforms moved) {
        ArgumentNullException.ThrowIfNull(argument: moved);

        PackTemplates(moved: moved, transforms: transforms);
    }
    private void EmitStaticAssets(SdfProgramBuilder builder, WorldBakedColors colors, WorldPickMapBuilder picks, WorldShapeIsolation? isolation, PackedFontAtlasCatalog? text) {
        foreach (var asset in m_staticAssets) {
            var creation = asset.Creation;
            var document = creation.EngineDocument;
            var first = builder.InstanceCount;
            // No old range may bind another template when isolation removes all of this one's shapes.
            asset.Range = new SdfMeshTemplateRange(FirstInstance: first, InstanceCount: 0);
            var hidden = isolation?.HiddenFor(creation.Id, document);

            if ((hidden is not null) && (Array.IndexOf(array: hidden, value: false) < 0)) { continue; }
            var palette = m_retained.Ids(creation: creation, kind: StaticPalette);

            WorldPlacementStamper.FillPalette(builder, colors, document, null, palette, hidden: hidden);
            picks.Materials(creation.Id, palette);
            // The palette just registered runs to the builder's material count, and the template's emission moves with it.
            var paletteBase = (builder.MaterialCount - palette.Length);
            var key = WorldStaticPalettes.EmissionKey.Template(creation: creation, hidden: hidden, slot: -1, text: text);

            if (!m_retained.TryReplay(builder: builder, held: out _, key: key, owner: asset, paletteBase: paletteBase)) {
                var mark = builder.MarkEmission();
                // The existing static visitor owns every shape bound, detail, union partition and warped split.
                WorldPlacementStamper.EmitPlacement(builder, document, m_staticDefinition!, palette,
                    new WorldPlacement(string.Empty, creation.Id, Vector3.Zero, 0f, 1f),
                    textCatalog: text, worldSeed: m_staticSeed, volumes: null, mesh: null, meshMaterial: 0,
                    meshDraws: null, meshScope: null, firstMesh: 0, hidden: hidden,
                    frameOverride: new CompiledPlacementFrame(Vector3.Zero, 0f));
                m_retained.Retain(owner: asset, emission: new WorldStaticPalettes.PlacedEmission(Draws: [], Key: key, Program: builder.RetainEmission(mark: mark, paletteBase: paletteBase), Volumes: []));
            }
            asset.Range = new SdfMeshTemplateRange(FirstInstance: first, InstanceCount: (builder.InstanceCount - first)) {
                Bend = document.Behavior?.FlowBend is { Distance: > 0f } bend
                    ? new SdfMeshBend(Material: palette[bend.Slot], Height: bend.Height, Distance: bend.Distance)
                    : default,
            };
            picks.Instances(first, builder.InstanceCount, TemplateTarget(creation: creation));
            WorldCreationWork.ProcessWork.Count(kind: WorldCreationWork.StaticTemplates);
        }
        m_emittedStaticAssets.Clear();
        m_templateRanges.Clear();
        foreach (var asset in m_staticAssets) {
            m_emittedStaticAssets.Add(item: asset);
            if (asset.Range.InstanceCount > 0) { m_templateRanges.Add(item: asset.Range); }
        }
        m_emittedTemplateVersion++;
        PlaceStaticCopies();
        // The emission moved every template's range, so scatter copies drawn from the old ranges are laid out again now.
        if (m_scatter.LayOutTemplates(resolveTemplate: ResolveScatterTemplate, templateVersion: m_emittedTemplateVersion)) {
            SeatTail();
        }
    }

    private ScatterTemplate? ResolveScatterTemplate(string prototypeId) => (m_staticVariants.TryGetValue(key: prototypeId, value: out var asset)
        ? new ScatterTemplate(MaxMaterialOffset: asset.MaxMaterialOffset, Range: asset.Range, UsesRootMaterialFrame: asset.Creation.LocalMaterials)
        : null);

    /// <summary>Writes every static copy's row from the templates the latest emission wrote: its pose, its uniform world scale, and the template range it draws. An emission places them; a reconcile whose templates stand
    /// (<see cref="StaticTemplatesStand"/>) places them again, so a response that swaps a row between creations it keeps a
    /// template for moves its copies alone.</summary>
    /// <exception cref="InvalidOperationException">The templates the latest reconcile admitted are not the ones the latest
    /// emission wrote.</exception>
    public void PlaceStaticCopies() {
        if (!StaticTemplatesStand) { throw new InvalidOperationException(message: "Static copies are placed only over the templates the latest emission wrote."); }
        var isolation = m_isolation;

        m_staticVolumes.Clear();
        m_staticVolumeOwners.Clear();
        m_ridingCopies.Clear();
        m_attachmentRows.Clear();
        m_attachmentVersions.Clear();
        m_hasPlacementCarriers = false;
        m_continuousCopies.Clear();
        m_ridersByBody.Clear();
        m_ridersPlaced = false;
        Array.Clear(array: m_carriedAudiences);
        StaticVisibleCopies = 0;
        for (var index = 0; (index < m_staticCopies.Count); index++) {
            var occurrence = m_staticCopies[index];
            var asset = occurrence.Asset;
            var copyIndex = (m_bodies.Count + index);
            var previous = m_copies[copyIndex];
            var scale = occurrence.Scale;

            NoteDetailChange(occurrence: occurrence, previous: previous);

            m_carriedAudiences[occurrence.Audience] = true;
            if (occurrence.Placement.MovesRoot) {
                // PackRiding places the copy once it knows whether its carrier is active.
                // The carrier comes from an index, a placement occupant or a cell. Shifts and turns can
                // interpolate between deliveries even when no body or state target changed.
                if (occurrence.Placement is { Attach: { } attach, Turn: null, Shift: null }) {
                    if (attach.State is { } row) { m_attachmentRows.Add(item: row); }
                    if (WorldStateDocumentValues.HasReference(graph: attach)) {
                        WorldStateDocumentValues.CollectReferencedRows(graph: attach, rows: m_attachmentRows);
                    }
                    m_hasPlacementCarriers |= (attach.Placement is not null);
                    m_ridingCopies.Add(item: index);
                } else {
                    m_continuousCopies.Add(item: index);
                }
                if (asset.Range.InstanceCount > 0) { StaticVisibleCopies++; }
                continue;
            }
            var transform = new DynamicTransform(occurrence.Position, occurrence.Orientation) { MaterialScale = scale };

            _ = previous.Update(-1, occurrence.Target, occurrence.MotionKey, transform, scale, false, null, null, 0, [], usesRootMaterialFrame: asset.Creation.LocalMaterials, templateRange: asset.Range, audience: occurrence.Audience);
            // A light or medium is no draw a view's audience filters, so an overlay's copy brings none: the
            // presentation's own copy of the row lights every view.
            if ((asset.Range.InstanceCount > 0) && (occurrence.Audience > SdfMeshAudience.Own)) {
                StaticVisibleCopies++;
            } else if (asset.Range.InstanceCount > 0) {
                var hidden = isolation?.HiddenFor(asset.Creation.Id, asset.Creation.EngineDocument);

                StaticVisibleCopies++;
                WorldPlacementStamper.AppendStaticVolumes(asset.Creation.EngineDocument, occurrence.Position, occurrence.Orientation, occurrence.Scale, m_staticVolumes, hidden);
                WorldVolumeOwners.Fill(count: m_staticVolumes.Count, owner: occurrence.Target, owners: m_staticVolumeOwners);
            }
        }
        foreach (var row in m_attachmentRows) { m_attachmentVersions.Add(key: row, value: null); }
        m_volumesDirty = true;
        WorldCreationWork.ProcessWork.Add(WorldCreationWork.StaticCopies, m_staticCopies.Count);
        CopiesChanged();
    }

    private readonly List<int> m_ridingCopies = [];
    private readonly List<int> m_continuousCopies = [];
    private readonly Puck.Abstractions.Gpu.GpuRowIndex<int> m_ridersByBody = new();
    private readonly HashSet<string> m_attachmentRows = new(comparer: StringComparer.Ordinal);
    private readonly Dictionary<string, ulong?> m_attachmentVersions = new(comparer: StringComparer.Ordinal);
    private bool m_hasPlacementCarriers;
    private bool m_ridersPlaced;
    private long m_riderAppearance;
    private readonly WorldStateLease m_ridingReads = new();

    // The index names ordinals in m_ridingCopies, independent of the number of body copies before the placements.
    // Resolve placement inhabitants again on any appearance change, including an earlier occupant arriving or the
    // last one leaving. An absent journal or a whole pack always takes the full path.
    private void PackRiding(IWorldStampSource source, bool whole) {
        var visited = m_continuousCopies.Count;

        if (visited > 0) {
            m_ridingReads.Bind(bodyIndex: -1, mirror: source.StateMirror);
            foreach (var index in m_continuousCopies) { PackCopy(index: index); }
        } else if (m_ridingReads.Count > 0) {
            m_ridingReads.Release();
        }
        if (m_ridingCopies.Count > 0) {
            var appearance = (m_hasPlacementCarriers ? source.AppearanceChangesSerial : 0L);
            var rebind = (whole || !m_ridersPlaced || (m_hasPlacementCarriers && ((source.AppearanceChanges is null) || (appearance != m_riderAppearance))));

            // Ask once per row read by a carrier or a bound attachment value. An absent proof (including
            // a live clock) forces a fresh resolution, even when the previous answer was also absent.
            foreach (var (row, previous) in m_attachmentVersions) {
                var version = source.CarrierVersion(row: row);

                rebind |= ((version is null) || (version != previous));
                m_attachmentVersions[row] = version;
            }
            if (rebind) {
                m_ridersPlaced = false;
                m_ridersByBody.Clear();
                for (var rider = 0; (rider < m_ridingCopies.Count); rider++) {
                    var index = m_ridingCopies[rider];
                    var attach = m_staticCopies[index].Placement.Attach!;

                    if (attach.TryCarrier(carriers: source, index: out var body)) { m_ridersByBody.Set(key: body, row: rider); }
                    PackCopy(index: index);
                }
                visited += m_ridingCopies.Count;
                m_riderAppearance = appearance;
                m_ridersPlaced = true;
            } else {
                foreach (var body in m_changedBodies) {
                    for (var rider = m_ridersByBody.First(key: body); (rider >= 0); rider = m_ridersByBody.Next(row: rider)) {
                        PackCopy(index: m_ridingCopies[rider]);
                        visited++;
                    }
                }
            }
        }
        WorldCreationWork.ProcessWork.Add(WorldCreationWork.RidingVisited, visited);

        void PackCopy(int index) {
            var occurrence = m_staticCopies[index];
            var copyIndex = (m_bodies.Count + index);
            var previous = m_copies[copyIndex];

            // An empty range removes the copy from the draw index while retaining its seat and wake subscriptions.
            var range = occurrence.Asset.Range;
            var transform = previous.Transform;
            if ((occurrence.Placement.Attach is { } attach) && !WorldAttachedPose.IsRiding(attach: attach, source: source)) {
                range = range with { InstanceCount = 0 };
            } else {
                var (position, orientation) = WorldTurnedPose.Root(orientation: occurrence.Orientation, position: occurrence.Position, reads: m_ridingReads, row: occurrence.Placement, source: source);
                transform = new DynamicTransform(Position: position, Orientation: orientation);
            }

            // A riding copy keeps the draw tag it was placed with: a copy one reader's disclosure chose is drawn into that
            // reader's views alone, whatever its pose.
            if (previous.Update(-1, occurrence.Target, occurrence.MotionKey, transform, occurrence.Scale, true, null, null, 0, [], usesRootMaterialFrame: occurrence.Asset.Creation.LocalMaterials, templateRange: range, audience: occurrence.Audience)) {
                m_changedCopies.Add(item: copyIndex);
            }
        }
    }
}
