using Puck.Assets.Documents;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Puck.World.Authoring;
using Puck.Maths;
using Puck.Physics;
using Puck.Abstractions.Documents;
using Puck.Abstractions.Gpu;

namespace Puck.World;

/// <summary>
/// One creation asset row — a whole <c>puck.creation.v2</c> document embedded inline, in canonical form, in the world
/// file with its identity hash pinned beside it. The document and hash must come from the same
/// <see cref="Puck.Assets.Documents.CanonicalDocument{TDocument}"/>: the compose boundary canonicalizes on upsert
/// and rejects a hash the pipeline did not itself compute; the validator re-verifies the pin on every candidate, so a
/// tampered world file rejects loudly. World files stay self-contained — the CAS is an authoring-time import/export
/// cache, never a load-time dependency.
/// </summary>
/// <param name="Id">The row's stable string id — its mutation address and the handle placements reference — authored
/// literally or through a Text state cell.</param>
/// <param name="Document">The creation document, normalized when a mutation upserted it.</param>
/// <param name="HashRaw">The SHA-256 hex64 of the document's canonical bytes (<see cref="Puck.Assets.Documents.CanonicalDocument{TDocument}.Hash"/>
/// on the canonical result the compose boundary produces). ABSENT resolves to the hash computed from
/// <paramref name="Document"/> at load — an author never writes a content hash by hand; see <see cref="Hash"/>.</param>
/// <param name="Mesh">Opaque triangles every static placement of the prototype draws beside its field, or
/// <see langword="null"/> for none.</param>
/// <param name="Lights">The lights the creation carries (<see cref="WorldCreationLights"/>): point, spot, tube and
/// occluder lights that name no anchor, each positioned and aimed in the frame a placement draws the creation's shapes
/// in (the placement's own frame, at its scale). Every placement showing the prototype carries them, so placing the
/// creation places its light, moving the placement moves it, and a placement whose response shows another prototype
/// shows that prototype's lights instead. A light of a placement that stands still (no attach, inhabit, turn or deal)
/// is traced and occluded by the irradiance volume as an unanchored light is. <see langword="null"/> carries none.</param>
/// <param name="Occlusion">How the creation darkens what stands about it (<see cref="WorldPrototypeOcclusion"/>): an
/// analytic sphere, capsule or box fitted to its shapes that takes its share of the ambient and indirect light of the
/// surfaces about it and casts a soft shadow toward every ranged light, screen and emitter face, wherever a placement
/// or a body wearing it as a look stands. <see langword="null"/>, the engine default, casts none.</param>
/// <param name="LocalMaterials">Whether a placed copy reads its material layers in its own coordinates.</param>
/// <param name="Sockets">The named frames other creations mount on and by (<see cref="WorldSocket"/>), or
/// <see langword="null"/> for none: what makes the creation a building module or a grid.</param>
/// <param name="Dig">Whether and how the creation is cut into and filled in play (<see cref="WorldPrototypeDig"/>), or
/// <see langword="null"/>, the default, for a creation that takes no stroke.</param>
/// <param name="AttachesTo">The prototype this row is an attachment of, or <see langword="null"/>, the default, for a
/// creation of its own. An attachment's document rides its base's shapes: its shapes may parent to the base's by name and
/// name the base's drivers, and it changes the base's palette slots only through
/// <see cref="CreationDocument.PaletteAttach"/> (<see cref="CreationAttachments"/>). It is validated composed onto its
/// base, never placed or worn on its own, and worn only through a look's attachment choice
/// (<see cref="WorldLook.Attachments"/>). Its <see cref="Hash"/> is its own document's, so one attachment shares its
/// identity across every composition that carries it.</param>
public sealed partial record WorldPrototype(
    [property: DocumentName(WorldNameKind.Prototype, WorldNameRole.Declares)] DocumentIdentifier Id,
    CreationDocument Document,
    [property: DocumentText("a content digest")]
    [property: JsonPropertyName("hash"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? HashRaw = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPrototypeMesh? Mesh = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldRenderLight>? Lights = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPrototypeOcclusion? Occlusion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool LocalMaterials = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldSocket>? Sockets = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPrototypeDig? Dig = null,
    [property: DocumentName(WorldNameKind.Prototype, WorldNameRole.Names)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AttachesTo = null
) {
    internal const string DocumentMember = "document";

    // Every cache derives from Document alone (a composed row's identity and inputs name what its Document was composed
    // from). A `with` copies them, so Document's init clears them; a `with` that keeps Document keeps caches that still
    // hold.
    private CreationRig? m_rig;
    private string? m_canonicalHash;
    // A shareable document's hash already normalized it. Lend that result to the
    // first rig lookup, retaining neither serialized bytes nor an extra copy after use.
    private CreationDocument? m_normalized;
    private bool? m_unshadedValid;

    /// <summary>Gets the creation document as it arrived: normalized when a mutation upserted it (the compose boundary
    /// canonicalizes), the author's own bytes when the world loaded it. Consumers read <see cref="EngineDocument"/>
    /// and <see cref="Rig"/>, which are normalized whichever way the row arrived.</summary>
    [JsonPropertyName(DocumentMember)]
    public CreationDocument Document {
        get;
        init {
            field = value;
            m_rig = null;
            m_canonicalHash = null;
            m_normalized = null;
            m_unshadedValid = null;
            m_composedKey = null;
            m_composedFrom = null;
            m_fieldKey = null;
        }
    } = Document;
    /// <summary>Gets the creation's rig (<see cref="CreationRig"/>), compiled once from <see cref="Document"/> normalized
    /// (<see cref="CreationCanonicalizer.Normalize"/>: unit swing and slide axes, explicit gates, clamped amplitudes), in
    /// the engine's frame, which is the frame a creation is authored in: every writer of each shape's pose, what the pose
    /// reads, and its reach. Every consumer of motion reads this. Cached
    /// on first read since <see cref="WorldPrototype"/> rows are replaced, not mutated, on edit, and shared by every row
    /// whose document has the same canonical bytes (<see cref="CanonicalHash"/>): the rows of one creation that each world
    /// a process runs carries, the authority's and its presentation's, hold one rig and one engine document. A document
    /// holding a state reference, whose values its canonical bytes do not hold, has a rig of its own.</summary>
    [JsonIgnore]
    public CreationRig Rig => (m_rig ??= SharedRig());

    // A rig is a function of its document's canonical form, which the canonical hash names, for a document whose values
    // its canonical bytes hold (SharedRig).
    private static readonly Puck.Abstractions.CodeDerivedSharedValues<string, CreationRig> SharedRigs = new();

    private static CreationRig Compile(CreationDocument document) => CreationRig.Compile(document: CreationCanonicalizer.Normalize(document: document));
    // The rig every row of this document's canonical bytes shares; a document the canonicalizer refuses has no such name,
    // and compiles a rig of its own, which the validator then refuses by name. So does a document that names a shade
    // program its world's table has not handed it yet (a row a mutation submits, read before the compose boundary
    // resolves it): the canonical bytes name a program by its key alone, so its rig, whose document holds the palette,
    // is not interchangeable with the rig of the same bytes resolved, and sharing it would hand every later row of
    // those bytes a palette that names programs it does not hold.
    // So does a document holding a state reference (a palette colour bound to a cell): its canonical bytes write the
    // reference, never the value, and its holders belong to one owner (bound to that owner's live arena, or resolved
    // against its cells). The same bytes in another world, or a later run of one, name other values, and a shared rig
    // would hand them, through Rig.Document, holders that read the first owner's arena and keep that owner's server
    // reachable through their clock.
    // A composed row's rig is shared under its composed identity, derived from its inputs' hashes, so the composite is
    // never serialized to name it.
    private CreationRig SharedRig() {
        string key;

        if (!Shares(row: this)) { return Compile(document: Document); }
        if (m_composedKey is { } composed) {
            key = composed;
        } else {
            try { key = CanonicalHash; } catch (Puck.Assets.Documents.DocumentValidationException) { return Compile(document: Document); }
        }
        var rig = SharedRigs.GetValue(
            derive: static row => ((row.m_normalized is { } normalized)
                ? CreationRig.Compile(document: normalized)
                : Compile(document: row.Document)),
            key: key, state: this);
        m_normalized = null;
        return rig;
    }

    /// <summary>Gets the creation as every render, collision, and anchor consumer reads it, never
    /// <see cref="Document"/>: normalized, with its shapes' swings and slides removed because
    /// <see cref="Rig"/> plays them (<see cref="CreationRig.Document"/>), so a loaded row and an upserted one animate
    /// alike and no reader can move a shape around the rig.</summary>
    [JsonIgnore]
    public CreationDocument EngineDocument => Rig.Document;
    /// <summary>Gets the SHA-256 hex64 of <see cref="Document"/>'s canonical bytes, computed through
    /// <see cref="Puck.World.Authoring.CreationCanonicalizer"/> on first read and cached on this instance: the hash
    /// is a function of <see cref="Document"/> alone, so an edit, which builds a new row or document, reads a fresh
    /// one. The validator compares <see cref="HashRaw"/> against it.</summary>
    /// <remarks>An attachment row (<see cref="AttachesTo"/>) hashes its own document, judged alone only on what it can be
    /// judged on alone (<see cref="CreationCanonicalizer.CanonicalizeAttachment"/>); the validator judges it composed
    /// onto its base. A composed row (<see cref="ComposedFrom"/>) answers its composed identity, never serializing the
    /// composite.</remarks>
    /// <exception cref="Puck.Assets.Documents.DocumentValidationException"><see cref="Document"/> fails the
    /// canonicalizer's validation.</exception>
    [JsonIgnore]
    public string CanonicalHash => (m_canonicalHash ??= (m_composedKey ?? CanonicalizeForRig()));

    private string CanonicalizeForRig() {
        if (AttachesTo is not null) {
            return CreationCanonicalizer.CanonicalizeAttachment(document: Document, source: Id).Hash;
        }
        var canonical = CreationCanonicalizer.Canonicalize(document: Document, source: Id);
        if ((m_rig is null) && Shares(row: this)) { m_normalized = canonical.Document; }
        return canonical.Hash;
    }
    /// <summary>Returns this row holding the document a canonicalization produced, with the hash that canonicalization
    /// named its bytes by as <see cref="CanonicalHash"/>: the compose boundary canonicalizes every creation it upserts,
    /// and a normalized document canonicalizes to the bytes it was normalized into, so the row it builds need not
    /// validate, normalize and serialize the document again to name it.</summary>
    /// <param name="canonical">The canonicalization of this row's document (<see cref="CreationCanonicalizer.Canonicalize"/>
    /// or, for an attachment, composed onto its base, which names the same bytes as
    /// <see cref="CreationCanonicalizer.CanonicalizeAttachment"/>).</param>
    /// <returns>The row.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="canonical"/> is <see langword="null"/>.</exception>
    public WorldPrototype WithCanonicalDocument(Puck.Assets.Documents.CanonicalDocument<CreationDocument> canonical) {
        ArgumentNullException.ThrowIfNull(argument: canonical);

        var row = (this with { Document = canonical.Document });

        row.m_canonicalHash = canonical.Hash;
        return row;
    }
    /// <summary>Gets the SHA-256 hex64 of <see cref="Document"/>'s canonical bytes — <see cref="HashRaw"/> when
    /// authored, else <see cref="CanonicalHash"/>, so an absent hash is trivially self-consistent with no validator
    /// special case.</summary>
    /// <exception cref="Puck.Assets.Documents.DocumentValidationException"><see cref="HashRaw"/> is absent and
    /// <see cref="Document"/> fails the canonicalizer's validation.</exception>
    [JsonIgnore]
    public string Hash => (HashRaw ?? CanonicalHash);

    /// <summary>Returns whether <paramref name="other"/> differs from this row only in what shading reads: its
    /// palette's colours and materials, with the palette keeping its length and every slot its glass, its text paints
    /// their number, and every paint reading a placement's instance
    /// (<see cref="WorldPlacementInstances.ReadsInstance(Puck.World.Authoring.PalettePaintDocument)"/>) as it was, so
    /// nothing a simulation, a collider, a contact field, a bake's geometry or a check of the placements wearing the row
    /// (the surface text slots it takes at every instance) reads differs.</summary>
    /// <remarks>Every member but the palette is compared by the bytes of its normalized form, motion included, with the
    /// mesh and identifier, so a row a field edit rebuilt from JSON compares equal to the one it replaced. A document the
    /// normalizer refuses differs. A paint reading an instance binds where a placement shows the row at its instance,
    /// which the placements partition judges, so a change to one is never the prototype's alone.</remarks>
    /// <param name="other">The replacement row.</param>
    /// <returns><see langword="true"/> when only shading differs.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="other"/> is <see langword="null"/>.</exception>
    public bool DiffersInShadingAlone(WorldPrototype other) {
        ArgumentNullException.ThrowIfNull(argument: other);

        // Compare immutable structure value-by-value before falling back to canonical normalization and JSON
        // serialization so rebuilt rows whose unshaded members match keep zero shape-copy or normalize work.
        if (SameUnshadedStructure(left: this, right: other) && ((AttachesTo is null) || (m_canonicalHash is not null) || (m_rig is not null))) {
            if ((AttachesTo is null) && !CanNormalizeUnshaded()) {
                return false;
            }
        } else if ((UnshadedDigest(row: this) is not { } before) || (UnshadedDigest(row: other) != before)) {
            return false;
        }

        var left = (Document.Palette ?? []);
        var right = (other.Document.Palette ?? []);

        if (left.Count != right.Count) {
            return false;
        }

        for (var index = 0; (index < left.Count); index++) {
            if (left[index]?.IsGlass != right[index]?.IsGlass) {
                return false;
            }
        }

        // The surface text slots a world draws are counted over every prototype with the instances showing each, in the
        // placements partition, so a change in how many text paints a row carries is never the prototype's alone.
        return ((TextPaints(row: this) == TextPaints(row: other)) && (InstanceDigest(row: this) == InstanceDigest(row: other)));
    }

    private bool CanNormalizeUnshaded() {
        if ((m_canonicalHash is not null) || (m_rig is not null) || (m_unshadedValid == true)) {
            return true;
        }
        if (m_unshadedValid == false) {
            return false;
        }

        try {
            var valid = (CreationCanonicalizer.Validate(document: Document).Count == 0);

            m_unshadedValid = valid;
            return valid;
        } catch (Exception exception) when ((exception is DocumentValidationException or InvalidOperationException)) {
            m_unshadedValid = false;
            return false;
        }
    }

    private static bool SameUnshadedStructure(WorldPrototype left, WorldPrototype right) {
        if (ReferenceEquals(objA: left, objB: right)) {
            return true;
        }

        return (
            Equals(objA: left.Id, objB: right.Id) &&
            MeshEquals(left: left.Mesh, right: right.Mesh) &&
            ListEquals(left: left.Lights, right: right.Lights, itemEquals: LightEquals) &&
            Equals(objA: left.Occlusion, objB: right.Occlusion) &&
            (left.LocalMaterials == right.LocalMaterials) &&
            ListEquals(left: left.Sockets, right: right.Sockets, itemEquals: SocketEquals) &&
            Equals(objA: left.Dig, objB: right.Dig) &&
            StringEquals(left: left.AttachesTo, right: right.AttachesTo) &&
            UnshadedDocumentEquals(left: left.Document, right: right.Document)
        );
    }

    private static bool UnshadedDocumentEquals(CreationDocument left, CreationDocument right) {
        if (ReferenceEquals(objA: left, objB: right)) {
            return true;
        }

        return (
            StringEquals(left: left.Schema, right: right.Schema) &&
            Equals(objA: left.Name, objB: right.Name) &&
            ListEquals(left: left.Shapes, right: right.Shapes, itemEquals: ShapeEquals) &&
            ListEquals(left: left.Frames, right: right.Frames, itemEquals: FrameEquals) &&
            ListEquals(left: left.Chains, right: right.Chains, itemEquals: ChainEquals) &&
            ListEquals(left: left.Cameras, right: right.Cameras, itemEquals: RecordEquals) &&
            BehaviorEquals(left: left.Behavior, right: right.Behavior) &&
            ListEquals(left: left.TextRuns, right: right.TextRuns, itemEquals: RecordEquals) &&
            ListEquals(left: left.Parts, right: right.Parts, itemEquals: RecordEquals) &&
            NoiseEquals(left: left.Noise, right: right.Noise) &&
            ListEquals(left: left.Drivers, right: right.Drivers, itemEquals: DriverEquals) &&
            ListEquals(left: left.Effectors, right: right.Effectors, itemEquals: EffectorEquals) &&
            ListEquals(left: left.Volumes, right: right.Volumes, itemEquals: VolumeEquals) &&
            StringEquals(left: left.SizeBy, right: right.SizeBy) &&
            ListEquals(left: left.Clips, right: right.Clips, itemEquals: ClipEquals) &&
            Equals(objA: left.Contact, objB: right.Contact) &&
            Equals(objA: left.SizeAbout, objB: right.SizeAbout) &&
            ListEquals(left: left.PaletteAttach, right: right.PaletteAttach, itemEquals: PaletteAttachEquals) &&
            ListEquals(left: left.Colors, right: right.Colors, itemEquals: RecordEquals) &&
            (left.FinestDetail == right.FinestDetail) &&
            ExtensionsEquals(left: left.Extensions, right: right.Extensions)
        );
    }

    private static bool RecordEquals<T>(T? left, T? right) where T : class => Equals(objA: left, objB: right);

    private static bool StringEquals(string? left, string? right) =>
        string.Equals(a: left, b: right, comparisonType: StringComparison.Ordinal);

    private static bool IntEquals(int left, int right) => (left == right);

    private static bool Vector2Equals(Vector2 left, Vector2 right) => (left == right);

    private static bool ListEquals<T>(IReadOnlyList<T>? left, IReadOnlyList<T>? right, Func<T, T, bool> itemEquals) {
        if (ReferenceEquals(objA: left, objB: right)) {
            return true;
        }
        if ((left is null) || (right is null) || (left.Count != right.Count)) {
            return false;
        }
        for (var index = 0; (index < left.Count); index++) {
            if (!itemEquals(arg1: left[index], arg2: right[index])) {
                return false;
            }
        }
        return true;
    }

    private static bool MeshEquals(WorldPrototypeMesh? left, WorldPrototypeMesh? right) =>
        ReferenceEquals(objA: left, objB: right) ||
        ((left is not null) && (right is not null) &&
            (left.Material == right.Material) &&
            ListEquals(left: left.Vertices, right: right.Vertices, itemEquals: static (a, b) => (a == b)) &&
            ListEquals(left: left.Indices, right: right.Indices, itemEquals: static (a, b) => (a == b)));

    private static bool LightEquals(WorldRenderLight? left, WorldRenderLight? right) {
        if (ReferenceEquals(objA: left, objB: right)) { return true; }
        if ((left is null) || (right is null)) { return false; }
        if (Equals(objA: left, objB: right)) { return true; }
        if ((left is not WorldRenderLight.Directional ld) || (right is not WorldRenderLight.Directional rd)) { return false; }
        return (
            Equals(objA: ld.Direction, objB: rd.Direction) &&
            Equals(objA: ld.Color, objB: rd.Color) &&
            Equals(objA: ld.Illuminance, objB: rd.Illuminance) &&
            Equals(objA: ld.AngularRadius, objB: rd.AngularRadius) &&
            (ld.Shadow == rd.Shadow) &&
            StringEquals(left: ld.Name, right: rd.Name) &&
            Equals(objA: ld.Temperature, objB: rd.Temperature) &&
            LightSourceEquals(left: ld.Source, right: rd.Source)
        );
    }

    private static bool LightSourceEquals(WorldRenderLightSource? left, WorldRenderLightSource? right) =>
        ReferenceEquals(objA: left, objB: right) ||
        ((left is not null) && (right is not null) &&
            Equals(objA: left.Position, objB: right.Position) &&
            (left.Radius == right.Radius) &&
            (left.Distance == right.Distance) &&
            ListEquals(left: left.Orbits, right: right.Orbits, itemEquals: RecordEquals));

    private static bool SocketEquals(WorldSocket? left, WorldSocket? right) =>
        ReferenceEquals(objA: left, objB: right) ||
        ((left is not null) && (right is not null) &&
            StringEquals(left: left.Name, right: right.Name) &&
            (left.Position == right.Position) &&
            (left.YawDegrees == right.YawDegrees) &&
            StringEquals(left: left.Kind, right: right.Kind) &&
            ListEquals(left: left.Accepts, right: right.Accepts, itemEquals: StringEquals) &&
            (left.Turns == right.Turns) &&
            (left.Clear == right.Clear) &&
            ((left.Cells is null && right.Cells is null) ||
                ((left.Cells is not null) && (right.Cells is not null) &&
                    (left.Cells.Step == right.Cells.Step) &&
                    ListEquals(left: left.Cells.Count, right: right.Cells.Count, itemEquals: IntEquals))));

    private static bool ShapeEquals(ShapeDocument? left, ShapeDocument? right) =>
        ReferenceEquals(objA: left, objB: right) ||
        ((left is not null) && (right is not null) &&
            (left.Id == right.Id) &&
            Equals(objA: left.Name, objB: right.Name) &&
            (left.Type == right.Type) &&
            Equals(objA: left.Position, objB: right.Position) &&
            Equals(objA: left.Rotation, objB: right.Rotation) &&
            Equals(objA: left.Scale, objB: right.Scale) &&
            (left.Material == right.Material) &&
            (left.Blend == right.Blend) &&
            Equals(objA: left.Smooth, objB: right.Smooth) &&
            (left.Group == right.Group) &&
            (left.Twist == right.Twist) &&
            (left.Onion == right.Onion) &&
            (left.Bend == right.Bend) &&
            (left.Dilate == right.Dilate) &&
            ListEquals(left: left.Domain, right: right.Domain, itemEquals: RecordEquals) &&
            ListEquals(left: left.Swings, right: right.Swings, itemEquals: RecordEquals) &&
            ListEquals(left: left.Slides, right: right.Slides, itemEquals: RecordEquals) &&
            StringEquals(left: left.Parent, right: right.Parent) &&
            Equals(objA: left.Joint, objB: right.Joint) &&
            (left.Taper == right.Taper) &&
            PrismProfileEquals(left: left.Profile, right: right.Profile) &&
            (left.Lift == right.Lift) &&
            (left.Rounding == right.Rounding) &&
            Equals(objA: left.Panel, objB: right.Panel) &&
            (left.Chamfer == right.Chamfer) &&
            ListEquals(left: left.Trims, right: right.Trims, itemEquals: RecordEquals) &&
            (left.Detail == right.Detail) &&
            Equals(objA: left.Flare, objB: right.Flare) &&
            (left.Exponent == right.Exponent) &&
            ListEquals(left: left.Bumps, right: right.Bumps, itemEquals: RecordEquals) &&
            Equals(objA: left.Shear, objB: right.Shear) &&
            Equals(objA: left.Curve, objB: right.Curve) &&
            Equals(objA: left.Erode, objB: right.Erode) &&
            Equals(objA: left.Cells, objB: right.Cells) &&
            Equals(objA: left.Warp, objB: right.Warp) &&
            Equals(objA: left.Displace, objB: right.Displace) &&
            Equals(objA: left.Elongate, objB: right.Elongate) &&
            (left.Steps == right.Steps) &&
            Equals(objA: left.Morph, objB: right.Morph) &&
            (left.LightsAs == right.LightsAs) &&
            Equals(objA: left.Piece, objB: right.Piece) &&
            (left.Polyhedron == right.Polyhedron));

    private static bool PrismProfileEquals(Puck.SignedDistance.SdfPrismProfile? left, Puck.SignedDistance.SdfPrismProfile? right) =>
        ReferenceEquals(objA: left, objB: right) ||
        ((left is not null) && (right is not null) &&
            (left.Kind == right.Kind) &&
            (left.CornerRadius == right.CornerRadius) &&
            (left.Sides == right.Sides) &&
            ListEquals(left: left.Vertices, right: right.Vertices, itemEquals: Vector2Equals) &&
            Equals(objA: left.Path, objB: right.Path));

    private static bool FrameEquals(FrameDocument? left, FrameDocument? right) =>
        ReferenceEquals(objA: left, objB: right) ||
        ((left is not null) && (right is not null) &&
            StringEquals(left: left.Name, right: right.Name) &&
            ListEquals(left: left.Transforms, right: right.Transforms, itemEquals: RecordEquals));

    private static bool ChainEquals(ChainDocument? left, ChainDocument? right) =>
        ReferenceEquals(objA: left, objB: right) ||
        ((left is not null) && (right is not null) &&
            (left.Id == right.Id) &&
            StringEquals(left: left.Name, right: right.Name) &&
            ListEquals(left: left.Shapes, right: right.Shapes, itemEquals: IntEquals) &&
            StringEquals(left: left.Kind, right: right.Kind) &&
            Equals(objA: left.Goal, objB: right.Goal) &&
            Equals(objA: left.Pole, objB: right.Pole));

    private static bool BehaviorEquals(CreationBehaviorDocument? left, CreationBehaviorDocument? right) =>
        ReferenceEquals(objA: left, objB: right) ||
        ((left is not null) && (right is not null) &&
            StringEquals(left: left.Locomotion, right: right.Locomotion) &&
            ListEquals(left: left.Faces, right: right.Faces, itemEquals: RecordEquals) &&
            ListEquals(left: left.Sounds, right: right.Sounds, itemEquals: RecordEquals) &&
            (left.ReducedRateAtDistance == right.ReducedRateAtDistance) &&
            (left.RestRate == right.RestRate) &&
            Equals(objA: left.FlowBend, objB: right.FlowBend));

    private static bool NoiseEquals(CreationNoiseDocument? left, CreationNoiseDocument? right) =>
        ReferenceEquals(objA: left, objB: right) ||
        ((left is not null) && (right is not null) &&
            (left.Frequency == right.Frequency) &&
            (left.Amplitude == right.Amplitude) &&
            (left.Octaves == right.Octaves) &&
            (left.Gain == right.Gain) &&
            (left.Lacunarity == right.Lacunarity) &&
            (left.Seed == right.Seed) &&
            ListEquals(left: left.Masks, right: right.Masks, itemEquals: ReliefMaskEquals));

    private static bool ReliefMaskEquals(CreationReliefMaskDocument? left, CreationReliefMaskDocument? right) =>
        ReferenceEquals(objA: left, objB: right) ||
        ((left is not null) && (right is not null) &&
            (left.Fade == right.Fade) &&
            (left.Start == right.Start) &&
            (left.Inside == right.Inside) &&
            (left.Outside == right.Outside) &&
            ListEquals(left: left.Shapes, right: right.Shapes, itemEquals: ShapeEquals));

    private static bool DriverEquals(CreationDriverDocument? left, CreationDriverDocument? right) =>
        ReferenceEquals(objA: left, objB: right) ||
        ((left is not null) && (right is not null) &&
            StringEquals(left: left.Name, right: right.Name) &&
            StringEquals(left: left.Signal, right: right.Signal) &&
            Equals(objA: left.Cadence, objB: right.Cadence) &&
            ListEquals(left: left.When, right: right.When, itemEquals: StringEquals) &&
            (left.BlendInSeconds == right.BlendInSeconds) &&
            (left.BlendOutSeconds == right.BlendOutSeconds) &&
            StringEquals(left: left.Dynamics, right: right.Dynamics) &&
            ListEquals(left: left.CadenceBy, right: right.CadenceBy, itemEquals: RecordEquals) &&
            ListEquals(left: left.WeightBy, right: right.WeightBy, itemEquals: RecordEquals) &&
            ListEquals(left: left.Parts, right: right.Parts, itemEquals: StringEquals) &&
            StringEquals(left: left.Mode, right: right.Mode) &&
            StringEquals(left: left.Lead, right: right.Lead) &&
            (left.LeadSeconds == right.LeadSeconds) &&
            (left.Limit == right.Limit) &&
            Equals(objA: left.Range, objB: right.Range));

    private static bool EffectorEquals(CreationEffectorDocument? left, CreationEffectorDocument? right) =>
        ReferenceEquals(objA: left, objB: right) ||
        ((left is not null) && (right is not null) &&
            StringEquals(left: left.Name, right: right.Name) &&
            ListEquals(left: left.Chain, right: right.Chain, itemEquals: StringEquals) &&
            StringEquals(left: left.Tip, right: right.Tip) &&
            Equals(objA: left.Target, objB: right.Target) &&
            ListEquals(left: left.When, right: right.When, itemEquals: StringEquals) &&
            Equals(objA: left.Weight, objB: right.Weight) &&
            Equals(objA: left.Plant, objB: right.Plant) &&
            (left.Align == right.Align) &&
            Equals(objA: left.WeightBy, objB: right.WeightBy) &&
            (left.BlendInSeconds == right.BlendInSeconds) &&
            (left.BlendOutSeconds == right.BlendOutSeconds));

    private static bool VolumeEquals(VolumeDocument? left, VolumeDocument? right) =>
        ReferenceEquals(objA: left, objB: right) ||
        ((left is not null) && (right is not null) &&
            StringEquals(left: left.Kind, right: right.Kind) &&
            Equals(objA: left.Position, objB: right.Position) &&
            Equals(objA: left.Rotation, objB: right.Rotation) &&
            Equals(objA: left.HalfExtent, objB: right.HalfExtent) &&
            ListEquals(left: left.Ramp, right: right.Ramp, itemEquals: RecordEquals) &&
            StringEquals(left: left.Parent, right: right.Parent) &&
            (left.Axis == right.Axis) &&
            (left.Width == right.Width) &&
            (left.Speed == right.Speed) &&
            (left.Seed == right.Seed) &&
            (left.Steps == right.Steps) &&
            (left.Intensity == right.Intensity) &&
            (left.Extinction == right.Extinction) &&
            (left.PulseAmplitude == right.PulseAmplitude) &&
            (left.PulseFrequency == right.PulseFrequency) &&
            (left.IntensityLane == right.IntensityLane) &&
            (left.Enabled == right.Enabled) &&
            (left.Coverage == right.Coverage) &&
            (left.Softness == right.Softness) &&
            (left.Scatter == right.Scatter) &&
            (left.Spread == right.Spread) &&
            (left.Fade == right.Fade) &&
            (left.NoiseScale == right.NoiseScale) &&
            (left.NoiseDepth == right.NoiseDepth) &&
            (left.Phase == right.Phase));

    private static bool ClipEquals(CreationClipDocument? left, CreationClipDocument? right) =>
        ReferenceEquals(objA: left, objB: right) ||
        ((left is not null) && (right is not null) &&
            StringEquals(left: left.Name, right: right.Name) &&
            StringEquals(left: left.Driver, right: right.Driver) &&
            (left.Wrap == right.Wrap) &&
            (left.Period == right.Period) &&
            ListEquals(left: left.Keys, right: right.Keys, itemEquals: ClipKeyEquals));

    private static bool ClipKeyEquals(CreationClipKeyDocument? left, CreationClipKeyDocument? right) =>
        ReferenceEquals(objA: left, objB: right) ||
        ((left is not null) && (right is not null) &&
            (left.At == right.At) &&
            StringEquals(left: left.Ease, right: right.Ease) &&
            ListEquals(left: left.Poses, right: right.Poses, itemEquals: ClipPoseEquals));

    private static bool ClipPoseEquals(CreationClipPoseDocument? left, CreationClipPoseDocument? right) =>
        ReferenceEquals(objA: left, objB: right) ||
        ((left is not null) && (right is not null) &&
            StringEquals(left: left.Shape, right: right.Shape) &&
            (left.Slide == right.Slide) &&
            ListEquals(left: left.Turn, right: right.Turn, itemEquals: RecordEquals));

    private static bool PaletteAttachEquals(PaletteAttachDocument? left, PaletteAttachDocument? right) =>
        ReferenceEquals(objA: left, objB: right) ||
        ((left is not null) && (right is not null) &&
            Equals(objA: left.Slot, objB: right.Slot) &&
            Equals(objA: left.Define, objB: right.Define) &&
            ListEquals(left: left.Paints, right: right.Paints, itemEquals: RecordEquals));

    private static bool ExtensionsEquals(IDictionary<string, JsonElement>? left, IDictionary<string, JsonElement>? right) {
        if (ReferenceEquals(objA: left, objB: right)) { return true; }
        if ((left is null) || (right is null) || (left.Count != right.Count)) { return false; }
        foreach (var (key, value) in left) {
            if (!right.TryGetValue(key: key, value: out var otherValue) || !JsonElement.DeepEquals(element1: value, element2: otherValue)) {
                return false;
            }
        }
        return true;
    }

    // How many text paints a row's palette and attachment entries carry, each of which takes a surface text slot.
    private static int TextPaints(WorldPrototype row) {
        var count = 0;

        if (row.Document.Palette is { } palette) {
            for (var index = 0; (index < palette.Count); index++) {
                if (palette[index]?.Paints is { } paints) {
                    for (var paintIndex = 0; (paintIndex < paints.Count); paintIndex++) {
                        if (paints[paintIndex]?.Text is not null) { count++; }
                    }
                }
            }
        }
        if (row.Document.PaletteAttach is { } attach) {
            for (var index = 0; (index < attach.Count); index++) {
                var entry = attach[index];

                if (entry is null) { continue; }
                if (entry.Paints is { } paints) {
                    for (var paintIndex = 0; (paintIndex < paints.Count); paintIndex++) {
                        if (paints[paintIndex]?.Text is not null) { count++; }
                    }
                }
                if (entry.Define?.Paints is { } definePaints) {
                    for (var paintIndex = 0; (paintIndex < definePaints.Count); paintIndex++) {
                        if (definePaints[paintIndex]?.Text is not null) { count++; }
                    }
                }
            }
        }

        return count;
    }

    // The digest of the paints of a row's palette that read a placement's instance, slot by slot, once per row; zero for
    // a row with none, so two rows reading no instance compare equal without serializing anything.
    private static readonly Puck.Abstractions.CodeDerivedTable<WorldPrototype, UInt128[]> InstanceDigests = new();

    private static UInt128 InstanceDigest(WorldPrototype row) => (!WorldPlacementInstances.ReadsInstance(creation: row)
        ? UInt128.Zero
        : InstanceDigests.GetValue(key: row, derive: static row => {
            var info = Puck.World.Authoring.CreationJsonContext.Document.GetTypeInfo(type: typeof(Puck.World.Authoring.PalettePaintDocument))
                ?? throw new InvalidOperationException(message: "the creation serializer describes no palette paint.");
            var buffer = new System.Buffers.ArrayBufferWriter<byte>();

            using (var writer = new Utf8JsonWriter(bufferWriter: buffer)) {
                writer.WriteStartArray();
                foreach (var entry in (row.Document.Palette ?? [])) {
                    writer.WriteStartArray();
                    foreach (var paint in (entry?.Paints ?? [])) {
                        if ((paint is not null) && WorldPlacementInstances.ReadsInstance(paint: paint)) {
                            JsonSerializer.Serialize(jsonTypeInfo: info, value: paint, writer: writer);
                        }
                    }
                    writer.WriteEndArray();
                }
                writer.WriteEndArray();
            }

            return [IdentityKeyBuilder.Of(content: buffer.WrittenSpan)];
        })[0]);

    // The digest of a row with its palette removed, once per row; null for a row the normalizer refuses.
    private static readonly Puck.Abstractions.CodeDerivedTable<WorldPrototype, UInt128?[]> UnshadedDigests = new();

    private static UInt128? UnshadedDigest(WorldPrototype row) => UnshadedDigests.GetValue(key: row, derive: static row => {
        try {
            return [IdentityKeyBuilder.Of(content: JsonSerializer.SerializeToUtf8Bytes(
                jsonTypeInfo: WorldJsonContext.Default.WorldPrototype,
                value: (row with { Document = (CreationCanonicalizer.Normalize(document: row.Document) with { Palette = null }), HashRaw = null })
            ))];
        } catch (Exception exception) when ((exception is DocumentValidationException or InvalidOperationException)) {
            return [null];
        }
    })[0];
}
/// <summary>A prototype's mesh: an indexed triangle list in its creation's frame, the frame
/// <see cref="WorldPrototype.Document"/>'s shapes are authored in. Each triangle is three entries of
/// <see cref="Indices"/> naming <see cref="Vertices"/>, counter-clockwise seen from its front. The triangles shade with
/// the creation's palette entry <see cref="Material"/>, and a placement draws them with its position, yaw, scale and
/// mirror, as it places the creation's shapes.</summary>
/// <param name="Vertices">The vertex positions, in the creation's frame.</param>
/// <param name="Indices">Three vertex indices per triangle.</param>
/// <param name="Material">The index of the creation palette entry the triangles shade with.</param>
public sealed record WorldPrototypeMesh(
    IReadOnlyList<Vector3> Vertices,
    IReadOnlyList<uint> Indices,
    int Material = 0
);
/// <summary>A reflection plane in a placement's local frame.</summary>
/// <param name="Normal">The plane normal.</param>
/// <param name="Offset">The signed plane offset along the normalized <paramref name="Normal"/>.</param>
public sealed record WorldPlacementMirror(DocumentVector3 Normal, float Offset);
/// <summary>A placement's inhabit facet — the row's binding to live population bodies. An inhabited placement is a
/// normal entry in the entity table: it holds a <c>Puck.World.Server.WorldBody</c>, integrates under the named
/// kit, and is addressable as <see cref="WorldAnchor.Entity"/> like any avatar. Its stamp rides the body's pose instead
/// of the row's static transform; the row's position/yaw become its spawn pose. Absent (null) = decoration, the
/// unchanged furniture behaviour.</summary>
/// <param name="Kit">The <see cref="WorldKit.Name"/> the bodies move under, authored literally or through a Text state
/// cell (<c>state.&lt;row&gt;.&lt;key&gt;</c>) every reader reads whole, which is read as each body is admitted (and
/// as a structural install binds a standing body again), so a pool shared by several games stands each body under the
/// kit its game names. Null resolves the creation's own
/// <see cref="Puck.World.Authoring.CreationBehaviorDocument.Locomotion"/> token AS a kit name — a creation declaring "swim"
/// inhabits the world's kit row named "swim". Neither resolving is a loud rejection naming every kit the world
/// declares; a write that leaves the cell naming no kit is refused where a written binding is judged, and a body is
/// admitted only while the cell names a declared kit.</param>
/// <param name="Look">The <see cref="WorldLook.Name"/> the bodies wear, authored literally or through a Text state cell
/// read as <paramref name="Kit"/>'s is, under the same rules; or null to wear an implicit creation look on this
/// placement's own <c>PrototypeId</c>.</param>
/// <param name="Source">The live, idle, or named producer source the bodies wake on.</param>
/// <param name="Count">How many bodies: an authored literal, or a live cell reference naming an Int
/// <c>state.world</c> row whose value the population admits and retires bodies to track
/// (<c>WorldPopulation.ReconcileInhabitCounts</c>) — the spawner primitive a crawl's mob generator
/// rides. Either way, bounded by the world's authored peer capacity; a cell reference is additionally bounded by
/// <see cref="Distribution"/>'s own sample count, the tighter of the two winning. Absent is an authored literal of
/// 1 — see <see cref="ResolvedCount"/>.</param>
/// <param name="Distribution">The region and deterministic fill sequence that place the bodies relative to the
/// placement root.</param>
/// <param name="Role">The name of the companion role (<see cref="WorldRole"/>) the body holds: it goes where the player
/// it follows goes, under the role declaration of each world it enters. Absent: the body holds no role.</param>
/// <param name="Follows">The 0-based local seat whose player the role's body follows. Required with
/// <paramref name="Role"/> and refused without it.</param>
/// <param name="Pool">A shared Int cell (<c>{"row": "&lt;row&gt;"[, "key": "&lt;key&gt;"]}</c>) that admits this facet's
/// bodies: while it holds zero the facet stands no body whatever <paramref name="Count"/> says, and while it holds any
/// other value <paramref name="Count"/> stands. Every placement naming one cell is a pool whose bodies stand and leave
/// on one write of it (<c>WorldPopulation.ReconcileInhabitCounts</c>), however many there are. Absent: the count
/// alone decides. Refused as a literal and beside <paramref name="Role"/>.</param>
public sealed record WorldPlacementInhabit(
    DocumentIdentifier? Kit,
    DocumentIdentifier? Look,
    Puck.World.Protocol.IntentSource Source,
    WorldPlacementInhabitCount? Count = null,
    WorldDistribution? Distribution = null,
    [property: DocumentText("a role name")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Role = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Follows = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPlacementInhabitCount? Pool = null
) {
    /// <summary>Gets <see cref="Count"/> as authored — an absent field reads as a literal 1, exactly as before this
    /// facet's count could name a cell.</summary>
    [JsonIgnore]
    public WorldPlacementInhabitCount ResolvedCount => (Count ?? new WorldPlacementInhabitCount(Literal: 1));
    /// <summary>Gets whether a cell decides how many bodies the facet stands: a <see cref="Count"/> naming a cell, or a
    /// <see cref="Pool"/>. Such a facet starts every install with no body and follows its cells
    /// (<c>WorldPopulation.ReconcileInhabitCounts</c>); any other stands its literal count from the install on.</summary>
    [JsonIgnore]
    public bool FollowsCells => ((Count?.Row is not null) || (Pool is not null));
    /// <summary>Gets whether the facet stands at most one body, so <c>placement:&lt;id&gt;</c> names that body (or none):
    /// an authored literal of 1, or a cell reference whose <see cref="Distribution"/> disc declares one sample, which
    /// <c>WorldPopulation.ReconcileInhabitCounts</c> clamps the live count to. A pool body can use the second kind:
    /// its count cell switches it between standing and released.</summary>
    [JsonIgnore]
    public bool StandsOneBody => ((ResolvedCount is { Row: null, Literal: 1 }) ||
        ((ResolvedCount.Row is not null) && ((Distribution?.Region as WorldDistributionRegion.Disc)?.SampleCount == 1)));

    /// <summary>The largest live count this facet could ever admit — the document-global dynamic-instance
    /// ceiling's own worst-case term for this row: the authored literal, or, for a cell reference whose live value
    /// the ceiling cannot know at author time, the tighter of <paramref name="peerCapacity"/> and
    /// <see cref="Distribution"/>'s own declared sample count (the identical two bounds
    /// <c>WorldPopulation.ReconcileInhabitCounts</c> clamps a live cell against).</summary>
    /// <param name="peerCapacity">The world's authored peer capacity (population capacity minus local seats).</param>
    public int DeclaredMax(int peerCapacity) {
        if (Count?.Row is not null) {
            var sampleCount = ((Distribution?.Region as WorldDistributionRegion.Disc)?.SampleCount);

            return Math.Clamp(
                max: peerCapacity,
                min: 0,
                value: (sampleCount ?? peerCapacity)
            );
        }

        return Math.Clamp(
            value: (ResolvedCount.Literal ?? 1),
            min: 0,
            max: peerCapacity
        );
    }
}
/// <summary>An inhabit facet's declared body count: an authored integer literal, or a live cell reference
/// (<c>{"row": "&lt;row&gt;"[, "key": "&lt;key&gt;"]}</c>) naming an Int <c>state.world</c> row. Unlike
/// <see cref="BindableScalar"/>'s single <c>state.&lt;row&gt;[.&lt;key&gt;]</c> string token, a cell reference here
/// is its own object shape, so the reconcile path holds the parsed (row, key) pair directly rather than re-parsing
/// a binding token on the tick path.</summary>
/// <param name="Literal">The authored literal count, or <see langword="null"/> when <see cref="Row"/> names a cell
/// instead.</param>
/// <param name="Row">The bound <c>state.world</c> row's name, or <see langword="null"/> for a literal.</param>
/// <param name="Key">The cell inside <see cref="Row"/>, or <see langword="null"/> for its slot cell. Meaningless
/// alongside <see cref="Literal"/>.</param>
[JsonConverter(typeof(WorldPlacementInhabitCountJsonConverter))]
public sealed record WorldPlacementInhabitCount(
    int? Literal = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string? Row = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] string? Key = null
) {
    /// <summary>The refusal every inhabit count field shares.</summary>
    public const string Grammar = "must be an integer, or {\"row\": \"<row>\"[, \"key\": \"<key>\"]} naming an Int cell";

    /// <summary>Resolves this count against the live document: the authored literal, or the referenced cell's live
    /// raw value — <see langword="null"/> when this names an undeclared row (the validator refuses that at author
    /// time; a live document edit that drops the row reads defensively as absent rather than throwing).</summary>
    /// <param name="definition">The document to resolve against.</param>
    /// <param name="tick">The tick this read answers as of.</param>
    /// <param name="engineTick">The engine tick this read answers as of.</param>
    /// <param name="arena">The live store, or declaration seeds at an edit boundary.</param>
    public long? Resolve(WorldDefinition definition, ulong tick = 0UL, ulong engineTick = 0UL, StateArena? arena = null) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        if (Row is not { } row) {
            return Literal;
        }

        return (WorldStateReader.TryRead(arena: arena,
            definition: definition,
            key: Key,
            rawValue: out var raw,
            row: out _,
            rowName: row,
            tick: tick,
            engineTick: engineTick,
            text: out _
        )
            ? raw
            : null
        );
    }
    /// <inheritdoc/>
    public override string ToString() => ((Row is { } row)
        ? ((Key is { } key)
            ? $"{row}.{key}"
            : row)
        : (Literal ?? 1).ToString(provider: CultureInfo.InvariantCulture)
    );

    /// <summary>Lets an authored literal be written as a plain <see cref="int"/> everywhere this type is
    /// constructed from C# — every pre-existing literal-count call site keeps compiling unchanged.</summary>
    public static implicit operator WorldPlacementInhabitCount(int literal) => new(Literal: literal);
}
/// <summary>Reads/writes <see cref="WorldPlacementInhabitCount"/> as a JSON integer (literal) or object
/// (<c>{"row": ..., "key": ...}</c>, a cell reference).</summary>
public sealed class WorldPlacementInhabitCountJsonConverter : JsonConverter<WorldPlacementInhabitCount>, IJsonSchemaTypeConverter {
    private static readonly string[] AcceptedSchemaTypes = ["integer", "object"];

    /// <inheritdoc/>
    public IReadOnlyList<string> SchemaTypes => AcceptedSchemaTypes;

    /// <inheritdoc/>
    public override WorldPlacementInhabitCount Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) {
        if (reader.TokenType == JsonTokenType.Number) {
            return new WorldPlacementInhabitCount(Literal: reader.GetInt32());
        }

        if (reader.TokenType != JsonTokenType.StartObject) {
            throw new JsonException(message: $"Expected {nameof(WorldPlacementInhabitCount)} to be an integer or an object ({WorldPlacementInhabitCount.Grammar}).");
        }

        string? row = null;
        string? key = null;

        while (
            reader.Read() &&
            (reader.TokenType != JsonTokenType.EndObject)
        ) {
            if (reader.TokenType != JsonTokenType.PropertyName) {
                throw new JsonException(message: $"Unexpected token inside {nameof(WorldPlacementInhabitCount)} ({WorldPlacementInhabitCount.Grammar}).");
            }

            var propertyName = reader.GetString();

            reader.Read();

            if (string.Equals(
                a: propertyName,
                b: "row",
                comparisonType: StringComparison.Ordinal
            )) {
                row = reader.GetString();
            } else if (string.Equals(
                a: propertyName,
                b: "key",
                comparisonType: StringComparison.Ordinal
            )) {
                key = reader.GetString();
            } else {
                throw new JsonException(message: $"{nameof(WorldPlacementInhabitCount)} does not declare a '{propertyName}' member ({WorldPlacementInhabitCount.Grammar}).");
            }
        }

        if (row is not { Length: > 0 }) {
            throw new JsonException(message: $"{nameof(WorldPlacementInhabitCount)}'s object form must name \"row\" ({WorldPlacementInhabitCount.Grammar}).");
        }

        return new WorldPlacementInhabitCount(
            Row: row,
            Key: key
        );
    }
    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, WorldPlacementInhabitCount value, JsonSerializerOptions options) {
        ArgumentNullException.ThrowIfNull(argument: value);

        if (value.Row is { } row) {
            writer.WriteStartObject();
            writer.WriteString(
                propertyName: "row",
                value: row
            );

            if (value.Key is { } key) {
                writer.WriteString(
                    propertyName: "key",
                    value: key
                );
            }

            writer.WriteEndObject();
        } else {
            writer.WriteNumberValue(value: (value.Literal ?? 1));
        }
    }
}
/// <summary>A per-instance override of one declared creation face's feed — the face twin of the emission facet's
/// per-instance override channel.</summary>
/// <param name="Face">The declared <see cref="Puck.World.Authoring.CreationFaceDocument.Name"/> to override.</param>
/// <param name="Source">The screen source the face shows, in the existing <see cref="WorldScreenSource"/> vocabulary.</param>
/// <param name="Portal">The face's portal facet (see <see cref="WorldPlacementPortal"/>) — absent (the default)
/// means this face is not a door. Optional and trailing deliberately: a face authored before this facet existed
/// round-trips unchanged, and it composes freely with <paramref name="Source"/> — the door and the screen it shows
/// are independent facts about the same face.</param>
/// <param name="Filter">How the face's screen samples its source's image, as a screen row's
/// <see cref="WorldScreen.Filter"/> does: <c>Nearest</c>, the default, keeps each source pixel crisp; <c>Linear</c>
/// blends between source pixels. Omitted from the wire when <c>Nearest</c>.</param>
/// <param name="Material">The id of the screen material the face's screen draws its picture through, as a screen row's
/// <see cref="WorldScreen.Material"/> does, or <see langword="null"/> for none. Refused on a window. Omitted from the
/// wire when null.</param>
/// <param name="Routes">The destinations the face's portal and session source lead to and show, chosen by a state cell
/// (<see cref="WorldFaceRoutes"/>), or <see langword="null"/> for a face that always leads where its own portal and
/// source say. Omitted from the wire when null.</param>
public sealed record WorldPlacementFace(
    [property: DocumentText("a creation face name")] string Face,
    WorldScreenSource Source,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPlacementPortal? Portal = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] GpuSamplerFilter Filter = GpuSamplerFilter.Nearest,
    [property: DocumentName(WorldNameKind.ScreenMaterial, WorldNameRole.Names, WorldExportFacet.Binding)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Material = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldFaceRoutes? Routes = null
);
/// <summary>A placement's region facet — a named volume row, not a trigger system: any placement may carry one,
/// turning its stamp into a sensing volume the world-events feed watches for body enter/exit edges (see
/// <c>Server.WorldEventFeed</c> and the <c>observe region:&lt;name&gt;</c> grant subject). The region's name is the
/// carrying placement's <see cref="WorldPlacement.Id"/> — one identity, never a second string kept in sync by hand.
/// The volume is a sphere of <paramref name="Radius"/> or an oriented box of <paramref name="HalfExtents"/> (exactly
/// one is authored), so a room or a corridor is one region. Its center is <paramref name="Center"/> in the placement's
/// resolved frame and a box turns with the placement's resolved yaw plus its own <paramref name="YawDegrees"/>; the
/// placement's own <see cref="WorldPlacement.Scale"/> never sizes it, since a region's size is its own authored extent,
/// never derived from the creation's visual bounds, but the scale of the frame the row stands in does
/// (<see cref="GroupScale"/>), so a region under a scaled group shrinks and grows with everything else in it.
/// Presentation-only in itself (drawing no geometry); sensing reads
/// the fixed-point shape <see cref="ShapeAt"/> compiles from the placement's resolved frame — unless the row also
/// carries <see cref="WorldPlacement.Attach"/>, in which case the frame is the resolved live body pose instead
/// (<c>Server.WorldEventFeed.CollectRegions</c>, the same resolve <c>world.attachments</c> answers): the sensing
/// volume follows the carrier, and an inactive carrier senses nobody rather than sensing at a stale point. A body is
/// inside when its foot point lies within the closed volume, the test <see cref="FixedSpatialShape.Contains"/> owns.</summary>
/// <param name="Radius">The sensing sphere's radius in world units, or zero for a box. A sphere's radius must be finite
/// and positive (validated).</param>
/// <param name="HalfExtents">The sensing box's half-extents in world units along its own axes, or absent for a
/// sphere. Each must be finite and positive (validated).</param>
/// <param name="Center">The volume's center in the placement's frame, in the frame's units (yawed with it, and scaled
/// by its group's scale, <see cref="GroupScale"/>).</param>
/// <param name="YawDegrees">A box's yaw about +Y in degrees, added to the placement's resolved yaw. Ignored by a sphere.</param>
/// <param name="Capacity">How many occupants the work sheet prices a rule's <c>forEach: region(...)</c> sweep at: the
/// bodies the author expects the place to hold at once. Absent for the most bodies that fit the volume
/// (<see cref="WorldRuleWorkBudget.RegionSweepCapacity"/>). It prices and nothing else: the region senses and counts
/// every body inside it, and a sweep binds every one.</param>
public sealed record WorldPlacementRegion(
    [property: DocumentUnit("m")] float Radius = 0f,
    [property: DocumentUnit("m")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Vector3? HalfExtents = null,
    [property: DocumentUnit("m")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] Vector3 Center = default,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float YawDegrees = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Capacity = null
) {
    /// <summary>Gets whether the region is a box rather than a sphere.</summary>
    [JsonIgnore]
    public bool IsBox => HalfExtents.HasValue;

    /// <summary>Returns the scale a region carried by a row stands at: the row's composed frame scale over the row's
    /// own, which is the scale of the group (its parent chain) the row stands in. A root row's is one.</summary>
    /// <param name="frame">The row's resolved frame.</param>
    /// <param name="placement">The row.</param>
    /// <returns>The group's scale; one when the row's own scale does not quantize to a positive value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="placement"/> is <see langword="null"/>.</exception>
    public static FixedQ4816 GroupScale(CompiledPlacementFrame frame, WorldPlacement placement) {
        ArgumentNullException.ThrowIfNull(argument: placement);

        var own = FixedQ4816.FromDouble(value: placement.Scale);

        return ((own > FixedQ4816.Zero) ? (frame.FixedScale / own) : FixedQ4816.One);
    }
    /// <summary>Compiles the region's fixed-point volume in a frame: the one conversion every sensing reader uses.</summary>
    /// <param name="origin">The frame's world origin: the placement's resolved position, or its carrier's live pose.</param>
    /// <param name="yawRadians">The frame's world yaw about +Y.</param>
    /// <param name="scale">The frame's scale (<see cref="GroupScale"/>), which multiplies the center's offset, the
    /// half-extents and the radius; one for a carrier's live pose.</param>
    /// <returns>The sphere or oriented box the region occupies.</returns>
    public FixedSpatialShape ShapeAt(FixedVector3 origin, FixedQ4816 yawRadians, FixedQ4816 scale) {
        var rotation = FixedQuaternion.FromAxisAngle(angle: yawRadians, axis: FixedVector3.UnitY);
        var center = (origin + rotation.Rotate(vector: (FixedVector3.FromVector3(value: Center) * scale)));

        return ((HalfExtents is { } halfExtents)
            ? FixedSpatialShape.OfBox(
                center: center,
                halfExtents: (FixedVector3.FromVector3(value: halfExtents) * scale),
                rotation: FixedQuaternion.FromAxisAngle(
                    angle: (yawRadians + FixedQ4816.FromDegrees(degrees: YawDegrees)),
                    axis: FixedVector3.UnitY
                )
            )
            : FixedSpatialShape.OfSphere(center: center, radius: (FixedQ4816.FromDouble(value: Radius) * scale)));
    }

    /// <summary>Gets the region's volume in cubic world units, presentation-side: the order <c>body.place</c> lists
    /// nested regions in, smallest (innermost) first.</summary>
    [JsonIgnore]
    public double Volume => ((HalfExtents is { } halfExtents)
        ? (((8.0 * ((double)halfExtents.X)) * ((double)halfExtents.Y)) * ((double)halfExtents.Z))
        : (((((4.0 / 3.0) * Math.PI) * ((double)Radius)) * ((double)Radius)) * ((double)Radius)));
}
/// <summary>How a tabletop board binding treats an illegal move — the author's choice per table, engine-side and
/// game-agnostic: the judge that computes <see cref="WorldPlacementBoard.Verdict"/> is authored per world, and this
/// field only decides what the engine itself does once that verdict refuses.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldBoardEnforcement>))]
public enum WorldBoardEnforcement : byte {
    /// <summary>An illegal move is recorded; the body that moved stays where it settled.</summary>
    Record,

    /// <summary>An illegal move is recorded and the body that moved is posed back onto the move's origin cell.</summary>
    Return,
}
/// <summary>A placement's board facet — the tabletop primitive. Anchors a <c>state.lattices</c> Grid topology
/// (which already carries its own world-space <c>origin</c>/<c>cellSize</c> frame) to this placement, so a board and its topology share one placement — carriable as a unit once an
/// attachment primitive picks it up. A topology is carried by at most one placement (validated). <paramref
/// name="Occupancy"/> is the only row the engine reads; <paramref name="Turn"/>/<paramref name="Verdict"/>/
/// <paramref name="Move"/>/<paramref name="Plan"/> are author-named convenience bindings <c>world.tabletop</c>
/// echoes together — ordinary declared rows, never engine-interpreted, so this facet stays a reusable primitive
/// and can be shared across board designs.</summary>
/// <param name="Topology">The state.lattices Grid topology this placement anchors.</param>
/// <param name="Occupancy">The board-typed row over <paramref name="Topology"/> holding current occupant codes.</param>
/// <param name="Turn">An optional phase row read back beside the frame.</param>
/// <param name="Verdict">An optional row read back beside the frame (a ruling on the last recorded change). Required
/// when <paramref name="Enforcement"/> is <see cref="WorldBoardEnforcement.Return"/> (validated).</param>
/// <param name="Move">An optional keyed row (conventionally cells "from"/"to") read back beside the frame. Required
/// when <paramref name="Enforcement"/> is <see cref="WorldBoardEnforcement.Return"/> (validated).</param>
/// <param name="Plan">An optional board-typed row over <paramref name="Topology"/> a future addon paints candidate
/// cells into for highlight rendering — the seam, not the addon.</param>
/// <param name="Enforcement">What the engine itself does once <paramref name="Verdict"/> refuses a move.</param>
/// <param name="Accept">The <paramref name="Verdict"/> value the judge writes to accept a move — any other value is
/// a refusal.</param>
/// <param name="Engage">How a seat sits down at the table, or <see langword="null"/> for a table no seat engages:
/// the context button that engages and leaves it, how near a seat must stand and the board view its camera eases
/// to.</param>
/// <param name="Surface">The height above the topology's origin, in world units, of the plane a pointer ray meets
/// when it picks a cell (<c>board(pointer, …)</c>): the playing surface, so a cell under the pointer is the cell the
/// eye sees. Any player's ray picks on it, seated at the board or looking at it through a camera of its own.
/// Non-negative.</param>
public sealed record WorldPlacementBoard(
    [property: DocumentName(WorldNameKind.Topology, WorldNameRole.Names)] string Topology,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] string Occupancy,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string? Turn = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string? Verdict = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string? Move = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string? Plan = null,
    WorldBoardEnforcement Enforcement = WorldBoardEnforcement.Record,
    long Accept = 1L,
    WorldTabletopEngage? Engage = null,
    [property: DocumentUnit("m")] double Surface = 0
);
/// <summary>How a seat engages and views a surface backed by a topology.</summary>
/// <param name="Radius">The positive reach in world units.</param>
/// <param name="Pitch">The board view's elevation above the horizontal, in degrees: 90 looks straight down, smaller
/// leans toward the seat's side. Omit it to keep the current view. In (0, 90].</param>
/// <param name="Margin">World units of room the board view leaves around the board's footprint. Non-negative.</param>
/// <param name="Seats">The chairs a seat sits in, each at one edge of the board facing across it; a seat sits in
/// the one nearest where it stands. Omission supplies no chairs.</param>
/// <param name="Interaction">Optional input edges for composing and releasing this route.</param>
/// <param name="Distance">Metric for measuring the route's reach.</param>
public sealed record WorldTabletopEngage(
    [property: DocumentUnit("m")] double Radius,
    WorldRouteInteraction? Interaction = null,
    WorldRouteDistance? Distance = null,
    [property: DocumentUnit("deg")] double? Pitch = null,
    [property: DocumentUnit("m")] double Margin = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldTabletopSeat>? Seats = null
);
/// <summary>One chair at a tabletop: the edge of the board a seat sits at, given as the way it faces.</summary>
/// <param name="YawDegrees">The chair's facing relative to the board, in the convention of a spawn point's and a body's
/// yaw: 0 faces the board's -Z (the chair stands at its +Z edge), 90 faces its -X, 180 its +Z and 270 its +X. The board
/// turns with the placement that carries it, so a chair's world facing is this plus that placement's yaw, and a chair
/// faces across one of the board's four edges: a whole number of quarter turns.</param>
/// <param name="Setback">How far beyond the board's footprint edge, in world units, the chair holds the body that sits
/// in it: the authority poses the body there, facing across the board, every tick it sits, and leaves it to its own
/// motion when it leaves. Absent, the chair still takes one occupant but leaves the body where it stood. Non-negative.</param>
/// <param name="Height">The height above the topology's origin, in world units, of the seated body's origin. Absent, the
/// body keeps the height it stands at.</param>
public sealed record WorldTabletopSeat(
    double YawDegrees,
    [property: DocumentUnit("m")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Setback = null,
    [property: DocumentUnit("m")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Height = null
);
/// <summary>A placement's grip facet — overrides the world's <see cref="WorldCollision.DefaultHold"/> hold
/// policy for every collider this row compiles, composing as the tighter authoring layer: present, it decides;
/// absent, the row's colliders fall back to the world default. Requires <see cref="WorldPlacement.Solid"/> (nothing
/// else compiles a collider a grip trait could apply to). Every collider a distribution/mirror expands from one row
/// shares the row's single grip decision — a lattice of holdable handholds is authored as one placement, not one
/// per copy.</summary>
/// <param name="Holdable">Whether a body's surface hold may take this row's compiled surface(s), overriding the
/// world default.</param>
public sealed record WorldPlacementGrip(bool Holdable);
/// <summary>A placement's attach facet — binds the row's stamp to a live population body's transform, so the
/// resolved world pose follows that body every tick (an avatar's hat, held item, nameplate, or aura) instead of
/// sitting at the row's own authored <see cref="WorldPlacement.Position"/>/<see cref="WorldPlacement.YawDegrees"/>.
/// The offset rides the body's own local frame — rotated by the body's orientation before adding, the
/// <c>Puck.SdfVm.Views.OrientedFollowRig</c>/<c>FirstPersonRig</c> convention for a moving anchor, never the
/// world-axis <c>FollowRig</c> shape a fixed subject would use. The resolved pose is never written back into the
/// document, and it is derived twice, at two clocks, from the one authored facet:
/// <list type="bullet">
/// <item><description>the authoritative answer is fixed point — the body's fixed-point pose composed with this
/// facet's authored (float, quantized at resolution like every other placement field) offset, by
/// <c>Puck.World.Server.WorldPlacementAttachment.TryResolve</c>, on demand by <c>world.attachments</c> and once per
/// tick by attached local gravity areas;</description></item>
/// <item><description>the rendered pose is presentation float — the same composition over the client's
/// interpolated body pose, packed every frame by <c>Client.WorldCreationInstances</c>, which is what makes an attached row
/// visibly ride its body as smoothly as the body itself. An attached row draws through that reserved stamp pool and
/// not as a static stamp (<c>Client.WorldPlacementStamper.IsStaticStamp</c>), and it charges
/// the live creation instance storage like an animated row does.</description></item>
/// </list>
/// Region, solid (under the analytic contact provider), and emission were once refused on the same row as this one
/// because each read the row's own static transform — all three now read the same resolved dynamic pose instead
/// (<c>Server.WorldEventFeed.CollectRegions</c>, <c>Server.WorldColliderSet.RefreshAttached</c>,
/// <c>Server.WorldGravityField.RefreshAttachedAreas</c>,
/// <c>Client.WorldAnchorPoses</c>), so a region's aura, an analytic collider's
/// hitbox, and an emission's voice all track the carrier: an equipped item's sensing sphere, hitbox, or source point
/// rides the body it is attached to. What stays refused: distribution/mirror (static-stamp-only, the same rule an
/// animated or inhabited row already enforces), inhabit (a row cannot both spawn its own driven bodies and ride
/// another's), and solid specifically under the field contact provider (it compiles every solid row's geometry once
/// into one SDF program and never rebuilds it per tick) — refused by name rather than defining a blend (see
/// <see cref="WorldDefinitionValidator"/>).</summary>
/// <param name="BodyIndex">The 0-based population entity index the placement rides — the same indexing
/// <see cref="WorldAnchor.Entity"/> and the console's <c>body:&lt;n&gt;</c> grant subject use, not the 1-based
/// <c>player.*</c> seat number (<c>body:1</c> is "player 2"). Validated within <c>0..</c>the world's authored
/// population capacity; the target need not be active at author time (see remarks — an inactive body at runtime
/// makes the row contribute nothing, it does not refuse). Absent when <paramref name="Placement"/> names the
/// carrier; a row authors exactly one of the three carrier spellings.</param>
/// <param name="LocalOffset">The stamp's position offset in the body's own local frame, world units.</param>
/// <param name="LocalYawDegrees">The stamp's yaw offset from the body's own heading, degrees. Zero rides the
/// body's exact facing.</param>
/// <param name="Placement">The inhabited placement whose body the row rides, named by its
/// <see cref="WorldPlacement.Id"/>: the lowest active entity that placement's inhabit facet spawned. The population
/// assigns a body its index when it admits it, so a module that names its carrier this way rides it in whatever world
/// composes the module and in whatever order. While no body inhabits the placement the row contributes nothing.</param>
/// <param name="State">The declared Int <c>state.world</c> row whose cell names the body the row rides: the cell holds
/// a 0-based entity index, read as a rule's <c>cell:&lt;row&gt;:&lt;key&gt;</c> body reference reads one
/// (<see cref="WorldBodiesLimits.BodyOfCell"/>), so the row rides whichever body a rule writes there, follows it while
/// the cell holds it, and contributes nothing once the cell clears (a negative number, or no cell). A pool of carried
/// things (a stall's handhelds, a rack of torches) is one row per thing, each naming its holder's cell, so what the
/// world stands follows the things it stocks rather than the bodies that could hold them.</param>
/// <param name="Key">The cell inside <paramref name="State"/>, or <see langword="null"/> for its slot cell: present
/// exactly when the row is keyed.</param>
public sealed record WorldPlacementAttach(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? BodyIndex,
    DocumentVector3 LocalOffset,
    float LocalYawDegrees = 0f,
    [property: DocumentName(WorldNameKind.Placement, WorldNameRole.Names)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Placement = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? State = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Key = null
) {
    /// <summary>Describes how the row names its carrier, as a read-back spells it: <c>body:&lt;n&gt;</c>,
    /// <c>placement:&lt;id&gt;</c> or <c>cell:&lt;row&gt;[:&lt;key&gt;]</c>, the body-reference grammar a rule
    /// reads.</summary>
    /// <returns>The carrier's spelling.</returns>
    public string DescribeCarrier() => ((BodyIndex is { } index)
        ? $"body:{index.ToString(provider: CultureInfo.InvariantCulture)}"
        : ((State is { } row)
            ? ((Key is { } key) ? $"cell:{row}:{key}" : $"cell:{row}")
            : $"placement:{Placement}"));

    /// <summary>Resolves the body the row rides: the authored index, the body inhabiting the named placement, or the
    /// body the named cell holds. Every reader of an attached row's carrier resolves it here, so the three spellings
    /// cannot drift apart.</summary>
    /// <typeparam name="TCarriers">The table that answers which body inhabits a placement and which a cell
    /// names.</typeparam>
    /// <param name="carriers">The population, or a client's mirror of it.</param>
    /// <param name="index">The 0-based entity index, or -1 when the row names a placement no active body inhabits or a
    /// cell that names no body.</param>
    /// <returns><see langword="true"/> when the row resolves a body; one named by index or cell may still be
    /// inactive.</returns>
    public bool TryCarrier<TCarriers>(TCarriers carriers, out int index) where TCarriers : IWorldCarriers {
        if (BodyIndex is { } authored) {
            index = authored;

            return true;
        }
        if ((Placement is { } placementId) && carriers.TryInhabitantBody(index: out index, placementId: placementId)) {
            return true;
        }
        if ((State is { } row) && carriers.TryCellBody(index: out index, key: Key, row: row)) {
            return true;
        }

        index = -1;

        return false;
    }
}
/// <summary>Answers what an attached row's carrier resolves through (<see cref="WorldPlacementAttach.TryCarrier"/>):
/// which body inhabits a placement, and which body a state cell names. The population on the authority, a client's
/// mirror of it elsewhere.</summary>
public interface IWorldCarriers {
    /// <summary>Resolves the lowest active entity that inhabits a placement.</summary>
    /// <param name="placementId">The placement row id.</param>
    /// <param name="index">The 0-based entity index, or -1 when no active entity inhabits it.</param>
    /// <returns><see langword="true"/> when an active entity inhabits the placement.</returns>
    bool TryInhabitantBody(string placementId, out int index);
    /// <summary>Resolves the body a numeric state cell names: its whole number as a 0-based entity index
    /// (<see cref="WorldBodiesLimits.BodyOfCell"/>), read as the reader holds the cell now.</summary>
    /// <param name="row">The declared <c>state.world</c> row.</param>
    /// <param name="key">The cell, or <see langword="null"/> for the row's slot cell.</param>
    /// <param name="index">The 0-based entity index, or -1 when the row or cell is absent, holds no number, or holds a
    /// number that names no body the reader's table can hold.</param>
    /// <returns><see langword="true"/> when the cell names a body; it may still be inactive.</returns>
    bool TryCellBody(string row, string? key, out int index);
}
/// <summary>
/// One placement instance row — a creation asset stamped into the world by reference: transform + facets as
/// data, addressed by its stable <paramref name="Id"/>. A placement whose creation carries timeline frames is
/// animated: it replays client-side on the render clock through the reserved dynamic-transform pool (distribution/mirror
/// facets are static-stamp-only and reject on an animated row). A placement carrying an <paramref name="Inhabit"/>
/// facet is a live population body rather than furniture (see <see cref="WorldPlacementInhabit"/>); its declared
/// creation eyes derive <see cref="WorldCamera"/> feeds and its declared faces derive screens (both at the delivery
/// boundary, never written to the document).
/// </summary>
/// <param name="Surface">Optional one-time projection of each static occurrence onto explicitly named contact surfaces.</param>
/// <param name="Id">The row's stable string id (its mutation address). It may not carry <c>:</c> or be exactly
/// <c>$each</c> (<see cref="TryValidateId"/>).</param>
/// <param name="PrototypeId">The referenced <see cref="WorldPrototype.Id"/> (must resolve; removal of a referenced
/// creation rejects loudly).</param>
/// <param name="Position">The opaque stored translation — a local offset when <paramref name="Parent"/> is null,
/// or relative to <paramref name="Parent"/>'s composed frame otherwise
/// (see <paramref name="Parent"/>). A dealt child's is its displacement from its <paramref name="DealSlot"/>'s offset
/// in its template's region (<see cref="WorldPlacementFrameCompilation.LocalFrame"/>). Exact runtime writes retain
/// Q48.16 through serialization; geometric readers require a resolved frame. Inert (still validated and stored, but read by nothing — neither the resolve nor
/// the renderer) when <paramref name="Attach"/> is set: the row's live position is the resolved attachment, never
/// this authored one.</param>
/// <param name="YawDegrees">The stamp yaw about +Y, degrees — world-space when <paramref name="Parent"/> is null,
/// added to the parent's own composed yaw otherwise. Same attach caveat as <paramref name="Position"/>.</param>
/// <param name="Scale">The uniform stamp scale in <paramref name="Parent"/>'s frame (clamped to the placement policy
/// envelope by validation). A parent's scale multiplies it as it multiplies the row's offset, as an SVG group's does
/// (<see cref="WorldPlacementFrameCompilation.LocalFrame"/>), so the row's size in the world is its composed frame's
/// <see cref="CompiledPlacementFrame.FixedScale"/> (its stamp's <see cref="CompiledPlacementStamp.Frame"/>): every
/// consumer that sizes the row's drawn form, colliders, faces, net, region, board or anchored light reads that, never
/// this local value. An attached or inhabited row has no static frame, so its own scale is its whole one.</param>
/// <param name="Distribution">The placement distribution, or <see langword="null"/> for a single copy. Static
/// placements accept a Lattice or Noise region, each with a <c>none</c> fill — Lattice materializes a
/// regular two-axis grid (<see cref="WorldPlacementStamp.PatternFor"/>); Noise materializes a
/// deterministic hash-sampled instance set instead (<see cref="WorldPlacementStamp.SampledFixedOffsetsFor"/>), the
/// placement twin of the field lattice's own Noise fill. Refused together with <paramref name="Attach"/>.</param>
/// <param name="Mirror">The authored local reflection plane, or <see langword="null"/> for no reflected copy. Refused
/// together with <paramref name="Attach"/>.</param>
/// <param name="Emission">The placement's emission facet (a synth voice the stamp itself makes — see
/// <see cref="WorldEmission"/>), or <see langword="null"/> for silent. Under <paramref name="Distribution"/> the emission
/// binds to the placement root only. Omitted from the wire when null. Composes with <paramref name="Attach"/>: an
/// attached row's source point rides the resolved live pose (<c>Client.WorldAnchorPoses</c>) instead
/// of the row's static position, and an inactive carrier silences the emitter rather than leaving it at a stale point.</param>
/// <param name="Solid">The placement's solidity facet (see <see cref="WorldSolid"/>). Both contact providers compile
/// the creation's emitted shapes; analytic collision uses per-primitive colliders, including exact half-spaces for
/// planes. Omitted from the wire when null. Composes with <paramref name="Attach"/> under the analytic provider only
/// (<c>WorldColliderSet.RefreshAttached</c> recomputes an attached row's colliders every tick from the resolved live
/// pose); still refused together under the field provider, which compiles every solid row's geometry once into one
/// SDF program and never rebuilds it per tick.</param>
/// <param name="Inhabit">The inhabit facet (null = decoration), binding the row to live population bodies. Omitted from
/// the wire when null. Refused together with <paramref name="Attach"/> — a row cannot both spawn its own driven
/// bodies and ride another body's pose.</param>
/// <param name="FaceSources">Per-instance overrides of the creation's declared faces (null = every face shows its
/// declared default). Omitted from the wire when null. Orthogonal to <paramref name="Attach"/> (a content selector,
/// not a transform) — composes freely, like every other facet that now tracks the dynamic pose.</param>
/// <param name="Region">The placement's region facet (see <see cref="WorldPlacementRegion"/>) — a named volume the
/// world-events feed watches for body enter/exit, or <see langword="null"/> for none. Omitted from the wire when null.
/// Composes with <paramref name="Attach"/>: an attached row's sensing sphere centers on the resolved live pose
/// (<c>Server.WorldEventFeed.CollectRegions</c>) instead of the row's static position — see
/// <see cref="WorldPlacementRegion"/>'s own remarks.</param>
/// <param name="Attach">The placement's attach facet (see <see cref="WorldPlacementAttach"/>) — binds the row's
/// resolved world pose to a live population body, or <see langword="null"/> for a static/authored transform (the
/// default, unchanged behavior). Omitted from the wire when null.</param>
/// <param name="Contribution">The placement's contribution facet (see <see cref="WorldPlacementContribution"/>) —
/// marks the row a host-authored slot a federation partner fills, or <see langword="null"/> for an ordinary
/// placement. Omitted from the wire when null. Composes with every other facet: the facet governs which creation the
/// row shows and for how long, never its transform.</param>
/// <param name="Respond">The placement's response facet (see <see cref="WorldPlacementResponse"/>) — the ordered
/// prototype swaps a lattice-field or state-cell condition fires, or <see langword="null"/> for an ordinary
/// placement that always shows <paramref name="PrototypeId"/>. Omitted from the wire when null. Refused together
/// with <paramref name="Attach"/>, <paramref name="Inhabit"/>, and <paramref name="FaceSources"/>.</param>
/// <param name="Grip">The placement's grip facet (see <see cref="WorldPlacementGrip"/>) — overrides the world's
/// default hold policy for this row's compiled surface(s), or <see langword="null"/> to inherit the world default.
/// Omitted from the wire when null. Requires <paramref name="Solid"/> (validated).</param>
/// <param name="Board">The placement's board facet (see <see cref="WorldPlacementBoard"/>) — the tabletop
/// primitive, or <see langword="null"/> for no anchored topology. Omitted from the wire when null.</param>
/// <param name="Parent">Another placement's <see cref="Id"/> this row's frame composes over, or <see langword="null"/>
/// for a world-space row (today's behavior, unchanged). <see cref="Position"/>/<see cref="YawDegrees"/> become this
/// row's own LOCAL offset/heading in the parent's composed frame: the parent's resolved yaw rotates the offset before
/// adding the parent's resolved position (the same local-offset-rotated-by-orientation convention
/// <see cref="WorldPlacementAttach"/> already uses), and yaw adds. Resolved by
/// <see cref="WorldPlacementFrameCompilation"/> into <see cref="WorldDefinition.PlacementFrames"/>, with cached
/// frames only for immutable inputs and fresh frames for state-bound translations or lattice steps,
/// which every consumer of a placement's WORLD transform reads instead of this row's own Position/YawDegrees.
/// Validated: must name a declared placement other than itself, must not close a cycle, and that placement must
/// carry neither a <see cref="Distribution"/> nor a <see cref="Mirror"/> (an expanded row has no single frame to
/// compose against). Parent scale multiplies the child's local offset and resolved scale.</param>
/// <param name="Deal">The placement's deal facet (see <see cref="WorldPlacementDeal"/>) — the row is a template whose
/// instances are dealt from a keyed state row as child placements over its own <see cref="Distribution"/> region, or
/// <see langword="null"/> for an ordinary placement. A template renders nothing and collides with nothing itself.
/// Omitted from the wire when null. Requires <see cref="Distribution"/>; refused together with <see cref="Inhabit"/>,
/// <see cref="Attach"/>, <see cref="Respond"/>, <see cref="Mirror"/>, and <see cref="FaceSources"/>.</param>
/// <param name="DealSlot">A dealt child's reserved distribution slot, independent of its editable transform.
/// Absent on ordinary placements and templates.</param>
/// <param name="Spatial">Named occupation, clearance, and influence volumes in this placement's local frame. The
/// compiled static-query eligibility is exposed by <see cref="WorldSpatialQueryIndex.Unsupported"/>; ordinary
/// inhabit/attach/distribution facets remain legal and are reported there when they have no single static frame.</param>
/// <param name="Holding">Which of <paramref name="Respond"/>'s entries held at the last response sweep, in authored
/// order (<see cref="WorldResponseHolding"/>); empty while none holds, and always empty on a row without
/// <paramref name="Respond"/>. The response sweep writes it, and a booting document's state entries are settled into
/// it before admission (<see cref="WorldStateSettlement.SettleResponses"/>); the row shows the lowest held entry, else its own
/// authored <paramref name="PrototypeId"/> (<see cref="ShownPrototypeId"/>). Refused on a row without
/// <paramref name="Respond"/> and with an entry at or past its entry count. A reader whose disclosure withholds a cell an
/// entry reads is handed the holding without that entry (<see cref="WorldPlacementResponse.Disclosed"/>). Omitted
/// from the wire when empty.</param>
/// <param name="Pointer">The placement's pointer surface (see <see cref="WorldPointerSurface"/>): a rectangle in the
/// row's frame that a seat's pointer ray maps onto, with named regions a rule hit-tests, or <see langword="null"/> for
/// none. Omitted from the wire when null.</param>
/// <param name="Turn">The placement's turn facet (see <see cref="WorldPlacementTurn"/>): the row turns about its own up
/// axis by an angle read from state, a turntable, or <see langword="null"/> for a row that keeps its authored yaw.
/// Omitted from the wire when null.</param>
/// <param name="Net">The placement's net facet (see <see cref="WorldPlacementNet"/>): the row's creation is a net of rope
/// strands the authority steps, that gives under the bodies leaning on it and carries the bodies holding it, or
/// <see langword="null"/> for a rigid row. Omitted from the wire when null.</param>
/// <param name="DetailEffect">The surface effect its descendants play through a change in their scale.</param>
/// <param name="PresentationFrame">The placement whose presentation includes this row, independent of its coordinates.</param>
/// <param name="Shift">The placement's shift facet (see <see cref="WorldPlacementShift"/>): the row's root moves by an offset
/// read from state, or <see langword="null"/> for a row that stays where it is placed. Omitted from the wire when null.</param>
/// <param name="Scatter">On-demand procedural scatter configuration; streams visual copies and collision cells from seed.</param>
/// <param name="Mount">The placement's mount facet (see <see cref="WorldPlacementMount"/>): the row is a module attached
/// to a socket of its <paramref name="Parent"/>'s creation by a socket of its own, and its pose is the one the mount
/// derives (<see cref="WorldSocketMount"/>), or <see langword="null"/> for a row posed by its own transform. Omitted from the
/// wire when null.</param>
/// <param name="PitchDegrees">The row's tilt about its own +X after its yaw, degrees; positive raises its -Z edge, as a
/// body's pitch does. With <paramref name="RollDegrees"/> it turns the row by <c>Ry(yaw)·Rx(pitch)·Rz(roll)</c> in its
/// parent's frame (<see cref="FixedQuaternion.FromYawPitchRoll"/>), so a card authored upright lies on a table at a pitch
/// of -90. A tilted row, and every row under one, carries only the members whose readers compose the whole rotation
/// (<see cref="TiltedMembers"/>). Zero, omitted from the wire, keeps the row level.</param>
/// <param name="RollDegrees">The row's tilt about its own +Z after its yaw and pitch, degrees. Zero, omitted from the
/// wire, keeps the row level.</param>
/// <param name="Instances">The frames the row stands at, one an instance, or <see langword="null"/> for a row that stands
/// once: an instanced row and every row whose id spells <see cref="WorldPlacementInstances.Token"/> and reaches it
/// through its <paramref name="Parent"/> or <paramref name="Attach"/> placement are one definition the document
/// carries once and the world stands once an instance (<see cref="WorldPlacementInstances"/>). Every
/// <see cref="WorldPlacementInstances.Token"/> a member spells reads as the instance's ordinal, and instance k of the
/// instanced row stands at the k-th frame in place of its own position, yaw and parent. A loaded document holds the
/// instances only, so no reader past the load meets this member.</param>
/// <param name="Instance">The ordinal of the instance this row stands for (<see cref="WorldPlacementInstances"/>), which
/// every <see cref="WorldPlacementInstances.Token"/> a prototype it shows spells reads as, so one prototype draws each
/// instance's own state; <see langword="null"/> for a row that stands for none, whose prototypes spell no token.</param>
public sealed record WorldPlacement(
    [property: DocumentName(WorldNameKind.Placement, WorldNameRole.Declares)] string Id,
    [property: DocumentName(WorldNameKind.Prototype, WorldNameRole.Names)] string PrototypeId,
    [property: DocumentUnit("m")] WorldPlacementTranslation Position,
    [property: DocumentUnit("deg")] float YawDegrees,
    [property: DocumentUnit("%")] DocumentScalar Scale,
    WorldDistribution? Distribution = null,
    WorldPlacementMirror? Mirror = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldEmission? Emission = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldSolid? Solid = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPlacementInhabit? Inhabit = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldPlacementFace>? FaceSources = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPlacementRegion? Region = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPlacementAttach? Attach = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPlacementContribution? Contribution = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldPlacementResponse>? Respond = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPlacementGrip? Grip = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPlacementBoard? Board = null,
    [property: DocumentName(WorldNameKind.Placement, WorldNameRole.Names)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Parent = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPlacementDeal? Deal = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? DealSlot = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldPlacementSpatialVolume>? Spatial = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] WorldResponseHolding Holding = default,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPlacementSurface? Surface = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPointerSurface? Pointer = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPlacementTurn? Turn = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPlacementNet? Net = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPlacementShift? Shift = null,
    [property: DocumentName(WorldNameKind.Placement, WorldNameRole.Names)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PresentationFrame = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldFormEffect? DetailEffect = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPlacementScatter? Scatter = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldPlacementMount? Mount = null,
    [property: DocumentUnit("deg")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float PitchDegrees = 0f,
    [property: DocumentUnit("deg")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float RollDegrees = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldPlacementInstance>? Instances = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Instance = null
) {
    /// <summary>The members a tilted row (<see cref="IsTilted"/>), or a row under one, may carry, by JSON name: its
    /// identity, prototype, transform, parent, presentation frame, a distribution and a deal with its slot. Their readers
    /// compose the frame's whole rotation (<see cref="CompiledPlacementFrame.FixedRotation"/>); every other facet reads a
    /// level frame's yaw alone (a region, a board, a collider, a face, a spawn) and is refused under a tilt until its
    /// reader composes the rotation too.</summary>
    public static IReadOnlySet<string> TiltedMembers { get; } = new HashSet<string>(collection: ["id", "prototypeId", "position", "yawDegrees", "pitchDegrees", "rollDegrees", "scale", "parent", "presentationFrame", "distribution", "deal", "dealSlot", "instance"], comparer: StringComparer.Ordinal);
    /// <summary>Gets whether the row tilts out of level: a nonzero <see cref="PitchDegrees"/> or <see cref="RollDegrees"/>.</summary>
    [JsonIgnore]
    public bool IsTilted => ((PitchDegrees != 0f) || (RollDegrees != 0f));
    /// <summary>The body-reference token a rule's <c>placement:$each</c> binds to its <c>forEach</c> key; no placement
    /// may be named it.</summary>
    public const string EachToken = "$each";

    /// <summary>Gets the creation the row draws and collides as: the prototype of the first <see cref="Respond"/>
    /// entry <see cref="Holding"/> marks, else the authored <see cref="PrototypeId"/>.</summary>
    [JsonIgnore]
    public string ShownPrototypeId => WorldPlacementResponse.Shown(placement: this);
    /// <summary>Gets whether the row's root moves off its compiled frame from one tick or frame to the next: it rides a
    /// body (<see cref="Attach"/>) or turns (<see cref="Turn"/>). Every reader of such a row poses it live: the drawn
    /// copy every frame and a solid row's colliders every tick.</summary>
    [JsonIgnore]
    public bool MovesRoot => ((Attach is not null) || (Turn is not null) || (Shift is not null));
    /// <summary>Gets whether the row has one static frame another row, a spawn point or a surface may compose over: no
    /// expanding distribution (a deal template's region lays out its children and stays one frame), no procedural scatter,
    /// no mirror, and no facet that moves the row off its compiled frame (<see cref="Attach"/>, <see cref="Inhabit"/>,
    /// <see cref="Turn"/>, <see cref="Shift"/>).</summary>
    [JsonIgnore]
    public bool HasStaticFrame => (((Distribution is null) || (Deal is not null)) && (Scatter is null) && (Mirror is null) && (Attach is null) && (Inhabit is null) && (Turn is null) && (Shift is null));

    /// <summary>Validates a placement id against the channel spellings that name a placement: it may not carry
    /// <c>:</c>, which separates a reserved channel's arguments (<c>$region:&lt;placementId&gt;</c>,
    /// <c>$influence:&lt;channel&gt;:&lt;placementId&gt;</c>, <c>placement:&lt;id&gt;</c>), and it may not be exactly
    /// <see cref="EachToken"/>, which <c>placement:$each</c> reads as the iterated key.</summary>
    /// <param name="id">The placement id.</param>
    /// <param name="reason">Why the id was refused, naming the rule, or empty on success.</param>
    /// <returns><see langword="true"/> when a channel can name the placement unambiguously.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="id"/> is <see langword="null"/>.</exception>
    public static bool TryValidateId(string id, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: id);

        if (id.Contains(value: ':')) {
            reason = $"placement id '{id}' carries ':', which separates a channel's arguments ('$region:<placementId>', '$influence:<channel>:<placementId>'); write an id without ':'";

            return false;
        }

        if (string.Equals(
            a: id,
            b: EachToken,
            comparisonType: StringComparison.Ordinal
        )) {
            reason = $"placement id '{id}' is the token 'placement:{EachToken}' reads as the enclosing rule's forEach key; choose another id";

            return false;
        }

        reason = string.Empty;

        return true;
    }
}
/// <summary>Adapts placement document facets to the shared creation-stamp vocabulary.</summary>
public static partial class WorldPlacementStamp {
    /// <summary>The worst-case, seed-independent materialized copy count a placement's distribution could ever
    /// produce — a Lattice's exact CountA x CountB, a Noise grid's worst case
    /// (Width x Depth, since actual admission needs the world seed and is not paid for during validation), or 1 for
    /// no distribution — mirror-doubled and saturated at <paramref name="ceiling"/>. The seed-independent ceiling
    /// the document validator bounds an authored grid against; see <see cref="SampledFixedOffsetsFor"/> for the
    /// actual (seed-resolved) count a booted world materializes.</summary>
    /// <param name="placement">The placement row.</param>
    /// <param name="ceiling">The largest returned value.</param>
    public static long MaterializedCopyCeiling(WorldPlacement placement, long ceiling = long.MaxValue) {
        if (placement.Scatter is not null) {
            return 0L;
        }

        var mirror = MirrorFor(placement: placement);

        return placement.Distribution?.Region switch {
            WorldDistributionRegion.Noise noise => WithMirror(
            copies: Math.Min(
                val1: CreationStampSampling.NoiseInstanceCeiling(
                    width: noise.Width,
                    depth: noise.Depth
                ),
                val2: ceiling
            ),
            mirror: mirror,
            ceiling: ceiling
        ),
            WorldDistributionRegion.Hex hex => WithMirror(
            copies: Math.Min(
                val1: (((hex.Radius >= 0) && (hex.Radius <= HexagonalIndex.MaxRadius)) ? HexagonalIndex.DiskCount(radius: hex.Radius) : long.MaxValue),
                val2: ceiling
            ),
            mirror: mirror,
            ceiling: ceiling
        ),
            _ => CreationStampLattice.MaterializedCopyCount(
            pattern: PatternFor(placement: placement),
            sampledCount: null,
            mirror: mirror,
            ceiling: ceiling
        ),
        };

        static long WithMirror(long copies, CreationStampPlane? mirror, long ceiling) => ((mirror is null)
            ? copies
            : CreationStampLattice.MultiplySaturated(
                ceiling: ceiling,
                left: copies,
                right: 2L
            )
        );
    }
    /// <summary>Returns whether a solid row's colliders live by row in contact's live set, posed every tick, rather
    /// than compiled once into the static set: a creation sized by state (<c>sizeBy</c>), a row riding a body
    /// (<see cref="WorldPlacement.Attach"/>), a turning row (<see cref="WorldPlacement.Turn"/>) or a net
    /// (<see cref="WorldPlacement.Net"/>), whose colliders move,
    /// and a row some body may pass (<see cref="WorldSolid.Gated"/>), whose colliders one body's sweep leaves out. Both
    /// contact providers read this one predicate, so neither compiles a standing copy of a row the other keeps
    /// live.</summary>
    /// <param name="placement">The placement row.</param>
    /// <param name="creation">The creation the row shows.</param>
    /// <returns><see langword="true"/> when the row's colliders live by row.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="placement"/> or <paramref name="creation"/> is
    /// <see langword="null"/>.</exception>
    public static bool CollidesLive(WorldPlacement placement, WorldPrototype creation) {
        ArgumentNullException.ThrowIfNull(argument: placement);
        ArgumentNullException.ThrowIfNull(argument: creation);

        return ((creation.Document.SizeBy is not null) || placement.MovesRoot || (placement.Net is not null) || (placement.Solid?.Gated ?? false));
    }
    /// <summary>Returns whether a placement renders as a static stamp, emitted once into its world's static program: not
    /// when its creation is animated (the stamp pool replays it), not when it inhabits (a live body renders it), not when
    /// its root moves (riding a body, turning or shifting, the stamp pool poses it), and not for a deal template, which
    /// renders nothing itself, or a scattered row. The static program is the one path that reads a prototype at a
    /// placement's <see cref="WorldPlacement.Instance"/>.</summary>
    /// <param name="placement">The placement row.</param>
    /// <param name="creation">The creation it shows.</param>
    /// <returns><see langword="true"/> when the row renders as a static stamp.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static bool IsStatic(WorldPlacement placement, WorldPrototype creation) {
        ArgumentNullException.ThrowIfNull(argument: placement);
        ArgumentNullException.ThrowIfNull(argument: creation);

        return (!creation.Rig.Animates && (placement.Inhabit is null) && !placement.MovesRoot && (placement.Deal is null) && (placement.Scatter is null));
    }
    /// <summary>Returns the placement's shared reflection plane.</summary>
    public static CreationStampPlane? MirrorFor(WorldPlacement placement) => ((placement.Mirror is { } mirror)
        ? new CreationStampPlane(
            Normal: mirror.Normal,
            Offset: mirror.Offset
        )
        : null
    );
    /// <summary>Returns the placement's shared lattice declaration.</summary>
    public static CreationStampPattern? PatternFor(WorldPlacement placement) => ((placement.Distribution?.Region is WorldDistributionRegion.Lattice lattice)
        ? PatternOf(lattice: lattice)
        : null
    );
    /// <summary>Returns a lattice region's declaration as a stamp pattern.</summary>
    /// <param name="lattice">The lattice region.</param>
    public static CreationStampPattern PatternOf(WorldDistributionRegion.Lattice lattice) => new(
        StepA: lattice.StepA,
        CountA: lattice.CountA,
        StepB: lattice.StepB,
        CountB: lattice.CountB
    );
    /// <summary>Resolves a Noise or Hex distribution's placement-local offsets in fixed point — the deterministic,
    /// Q48.16-only instance decision (see <see cref="CreationStampSampling"/>, <see cref="WorldDistributionRegion.Hex.FixedOffsets"/>).
    /// <see langword="null"/> when the placement carries no distribution or a Lattice/none region
    /// (<see cref="PatternFor"/> governs those instead).</summary>
    /// <param name="placement">The placement row.</param>
    /// <param name="worldSeed">The world's reroll seed (<c>generation.worldSeed</c>).</param>
    public static IReadOnlyList<FixedVector3>? SampledFixedOffsetsFor(WorldPlacement placement, ulong worldSeed) => placement.Distribution?.Region switch {
        WorldDistributionRegion.Hex hex => hex.FixedOffsets(),
        WorldDistributionRegion.Noise noise => CreationStampSampling.ResolveNoise(
        cellSize: FixedQ4816.FromDouble(value: noise.CellSize),
        width: noise.Width,
        depth: noise.Depth,
        frequency: noise.Frequency,
        threshold: FixedQ4816.FromDouble(value: noise.Threshold),
        octaves: noise.Octaves,
        seed: noise.Seed,
        worldSeed: worldSeed
    ),
        _ => null,
    };
}
