using Puck.Abstractions;
using Puck.Assets.Documents;
using Puck.World.Authoring;
using Puck.Commands;
using Puck.Assets;
using Puck.Maths;
using System.Text.Json;
using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;
using Puck.World.Protocol;

namespace Puck.World;

/// <summary>The <c>metadata</c> section as a Presentation-tier peer sees it — <see cref="WorldMetadataSection.Title"/>
/// and <see cref="WorldMetadataSection.Description"/> only. Authors, tags, and <see cref="WorldMetadataSection.Custom"/>
/// stay behind the authority; see <see cref="WorldProjectionDocument"/>'s remarks.</summary>
/// <param name="Title">The world's author-facing display name, when authored.</param>
/// <param name="Description">The author description, when authored.</param>
public sealed record WorldProjectedMetadata(string? Title = null, string? Description = null);
/// <summary>
/// One kit as a visitor's client sees it — the embodiment facts (which motion tuning a body wears, what shape it
/// occupies, whether it depenetrates). The projection document's own row type, not a <see cref="WorldKit"/> with
/// holes: it carries no member for the kit's <c>producers</c>/<c>actions</c>, which are the world's game logic and
/// are read only by the authority that runs them.
/// </summary>
/// <param name="Name">The kit's name — the identity a placement/assignment row addresses.</param>
/// <param name="BodyMotionProgram">The program name the destination advances this kit on. A name only; the
/// <c>bodyMotionPrograms</c> section itself never crosses below the replica tier.</param>
/// <param name="Motion">The kit's motion tuning, which is what decides how a client interpolates and frames a body
/// wearing it.</param>
/// <param name="Collider">The kit's collider, when it authors one.</param>
/// <param name="BodyContact">Whether two bodies wearing this kit physically depenetrate.</param>
/// <param name="PushCompliance">How readily a body wearing this kit gives way to another solid body
/// (<see cref="WorldKit.PushCompliance"/>).</param>
public sealed record WorldProjectedKit(
    string Name,
    string BodyMotionProgram,
    WorldMotion Motion,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldCollider? Collider = null,
    WorldBodyContactMode BodyContact = WorldBodyContactMode.Overlap,
    float PushCompliance = 1f
);
/// <summary>
/// One machine as a visitor's client sees it: what the device is and what it is cabled to, which is what a screen
/// showing it and a client running it from its inputs both read. The projection document's own row type, not a
/// <see cref="WorldMachine"/> with holes: it carries no member for the machine's <c>memory</c> bindings, which tie its
/// hardware to state rows a projection does not carry, nor for its <c>contentFolders</c> and
/// <c>preferFolderDefault</c>, which name places on the authority's disk and are read only by the authority that
/// mounts from them. The content a machine runs is named by pin where the machine's state is delivered, never by a
/// folder.
/// </summary>
/// <param name="Name">The instance identity a screen's machine source names.</param>
/// <param name="Engine">The registered provider identifier.</param>
/// <param name="Configuration">The provider's versioned configuration. A path inside it is a label on a recipient:
/// nothing a delivery names is opened.</param>
/// <param name="Running">Whether the authority advances the instance.</param>
/// <param name="Cable">The standing cable endpoint, when the machine authors one: linked machines step as one unit, so a
/// recipient reads which machines a unit holds.</param>
public sealed record WorldProjectedMachine(
    string Name,
    string Engine,
    JsonElement Configuration,
    bool Running = true,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldMachineCable? Cable = null
) {
    /// <summary>Projects a machine declaration: its presentation half.</summary>
    /// <param name="machine">The authority's declaration.</param>
    /// <returns>The projected row.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="machine"/> is <see langword="null"/>.</exception>
    public static WorldProjectedMachine Of(WorldMachine machine) {
        ArgumentNullException.ThrowIfNull(argument: machine);

        return new WorldProjectedMachine(
            Name: machine.Name,
            Engine: machine.Engine,
            Configuration: machine.Configuration,
            Running: machine.Running,
            Cable: machine.Cable
        );
    }

    /// <summary>Rebuilds the declaration a recipient holds: the presentation half, with no hardware binding and no
    /// content folder.</summary>
    /// <returns>The declaration.</returns>
    public WorldMachine ToMachine() => new(
        Name: Name,
        Engine: Engine,
        Configuration: Configuration,
        Running: Running,
        Cable: Cable
    );
}
/// <summary>The client-facing half of <see cref="WorldInputModes"/>: the global channels, allowed tuple combinations,
/// and per-family states, suppressions and transitions a visitor's <c>WorldSeatInput</c> compiles its tuple mappings
/// and held-action continuity from. Selector partitions over <c>state.body</c>, <c>state.identity</c> and kits stay on
/// the authority that selects tuples; only a <see cref="WorldInputModeSelectorKind.SeatState"/> family's seat-mode name
/// crosses so <c>player.mode</c> routes authoritative seat-mode changes to the authority.</summary>
/// <param name="Global">Actions eligible in every tuple.</param>
/// <param name="Families">Projected input-mode families.</param>
/// <param name="Combinations">Allowed tuples keyed by family, when authored.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldProjectedInputModes(
    IReadOnlyList<string> Global,
    IReadOnlyList<WorldProjectedInputModeFamily> Families,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<IReadOnlyDictionary<string, string>>? Combinations = null
) {
    /// <summary>Projects an authored <see cref="WorldInputModes"/> section for a presentation-tier peer.</summary>
    public static WorldProjectedInputModes? Of(WorldInputModes? modes) => ((modes is null)
        ? null
        : new WorldProjectedInputModes(
            Global: modes.Global,
            Families: [.. modes.Families.Select(selector: WorldProjectedInputModeFamily.Of)],
            Combinations: modes.Combinations
        ));

    /// <summary>Hydrates the client-side <see cref="WorldInputModes"/> representation.</summary>
    public WorldInputModes ToInputModes() => new(
        Global: Global,
        Families: [.. Families.Select(selector: static family => family.ToFamily())],
        Combinations: Combinations
    );
}
/// <summary>One input-mode family as a visitor's client sees it: its states' eligible channels, suppressions and
/// directed transitions, without authority-only selector envelopes.</summary>
/// <param name="Name">Family name.</param>
/// <param name="Default">Default state name.</param>
/// <param name="States">Named states and their eligible channels.</param>
/// <param name="SeatState">The <c>seatModes</c> family name when this family's selector is
/// <see cref="WorldInputModeSelectorKind.SeatState"/>; otherwise <see langword="null"/>.</param>
/// <param name="SuspendedBy">Selections in other families that suppress this family's channels.</param>
/// <param name="Transitions">Directed keep sets across state transitions.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldProjectedInputModeFamily(
    string Name,
    string Default,
    IReadOnlyList<WorldProjectedInputModeState> States,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SeatState = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldInputModeSuppression>? SuspendedBy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldInputModeTransition>? Transitions = null
) {
    /// <summary>Projects one authored <see cref="WorldInputModeFamily"/>.</summary>
    public static WorldProjectedInputModeFamily Of(WorldInputModeFamily family) {
        ArgumentNullException.ThrowIfNull(argument: family);

        return new WorldProjectedInputModeFamily(
            Name: family.Name,
            Default: family.Default,
            States: [.. family.States.Select(selector: static state => new WorldProjectedInputModeState(Name: state.Name, Channels: state.Channels))],
            SeatState: ((family.Selector.Kind == WorldInputModeSelectorKind.SeatState) ? family.Selector.Name : null),
            SuspendedBy: family.SuspendedBy,
            Transitions: family.Transitions
        );
    }

    /// <summary>Rebuilds the client-side family representation with an authority-selected marker.</summary>
    public WorldInputModeFamily ToFamily() => new(
        Name: Name,
        Selector: ((SeatState is { } seatState)
            ? new WorldInputModeSelector(Kind: WorldInputModeSelectorKind.SeatState, Name: seatState) { AuthoritySelected = true }
            : new WorldInputModeSelector(Kind: WorldInputModeSelectorKind.Engagement) { AuthoritySelected = true }),
        Default: Default,
        States: [.. States.Select(selector: static state => new WorldInputModeState(Name: state.Name, Channels: state.Channels))],
        SuspendedBy: SuspendedBy,
        Transitions: Transitions
    );
}
/// <summary>One state of a <see cref="WorldProjectedInputModeFamily"/>.</summary>
/// <param name="Name">Stable state name.</param>
/// <param name="Channels">Eligible logical action names.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldProjectedInputModeState(string Name, IReadOnlyList<string> Channels);
/// <summary>One body or identity register as a visitor's client sees it: its name and storage kind, which map the
/// ordinal slots of <c>EntitySnapshot.State</c> to <c>$bodyState:&lt;name&gt;</c> bindings and <c>bodies.scale</c>
/// without disclosing authority-only birth, reset-fact or write-envelope rules.</summary>
/// <param name="Name">The register's name, unique across body and identity registers.</param>
/// <param name="Kind">Whether the register stores a fixed-point counter or remaining engine ticks.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldProjectedBodyRegister(string Name, Puck.Physics.Motion.ActionStateKind Kind) {
    /// <summary>Projects one declared <see cref="ActionStateSlot"/>.</summary>
    public static WorldProjectedBodyRegister Of(ActionStateSlot slot) {
        ArgumentNullException.ThrowIfNull(argument: slot);

        return new WorldProjectedBodyRegister(
            Name: slot.Name,
            Kind: slot.Kind
        );
    }

    /// <summary>Hydrates the client-side register declaration.</summary>
    public ActionStateSlot ToSlot() => new(
        Name: Name,
        Kind: Kind
    );
}
/// <summary>Where a projection came from and what it is. Every projection carries this: a document that cannot say
/// which authority composed it, at what revision, and under which tier is a document a reader has to guess
/// about.</summary>
/// <param name="Authority">The composing authority's own addressable namespace (a <c>host.authority</c> endpoint, or
/// the process-local <c>boot</c> namespace for an in-process authority).</param>
/// <param name="DocumentId">The source document's stable id, when it carries one.</param>
/// <param name="Revision">The source document's revision at composition.</param>
/// <param name="Tier">The tier this projection was composed at — always
/// <see cref="WorldDisclosureTier.Presentation"/> today, since <see cref="WorldDisclosureTier.Replica"/> sends the
/// definition verbatim and <see cref="WorldDisclosureTier.Frames"/> sends no document at all.</param>
/// <param name="Check">What the recipient must hold once it applies the delivery that carries this
/// (<see cref="WorldProjectionDigest"/>), or <see langword="null"/> for a projection no feed sealed; the recipient's hold
/// compares it with what it holds (<see cref="WorldProjectionHold.Audit"/>).</param>
public sealed record WorldProjectionProvenance(string Authority, string? DocumentId, int Revision, WorldDisclosureTier Tier,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldProjectionCheck? Check = null);
/// <summary>
/// <c>puck.world.projection.v1</c> — what an authority hands a peer holding the
/// <see cref="WorldDisclosureTier.Presentation"/> tier. A separate versioned document rather than a
/// <see cref="WorldDefinition"/> with sections nulled out: a partial definition either refuses at
/// <see cref="WorldDefinitionValidator"/> or misreports what it carries. This type's member list
/// is the disclosure decision: a section that must not leave an authority below the replica tier has no member here.
/// <para>Absent by construction: <c>rules</c>, <c>grants</c>, <c>state</c>, <c>admission</c>,
/// <c>generation</c>, <c>generators</c>, <c>groups</c>, <c>properties</c>, <c>addons</c>, <c>storage</c>,
/// <c>host</c>, <c>authoring</c>, <c>identity</c>, <c>inputHold</c>, <c>targetRegisters</c>,
/// <c>bodyMotionPrograms</c>, <c>portals</c>, every kit's <c>producers</c>/<c>actions</c> (see
/// <see cref="WorldProjectedKit"/>), and every machine's <c>memory</c>, <c>contentFolders</c> and
/// <c>preferFolderDefault</c> (see <see cref="WorldProjectedMachine"/>).</para>
/// <para><see cref="Adjacencies"/>, <see cref="Destinations"/>, <see cref="References"/>, and
/// <see cref="Interactions"/> cross because <see cref="WorldAdjacencyPolicy.TryDeriveOverlap(WorldDefinition, WorldDefinition, out Puck.Maths.FixedQ4816, out string)"/> reads them from both
/// sides of a seam and must derive the same depth on each; withholding one side's inputs desymmetrizes it silently.</para>
/// <para><see cref="Metadata"/> crosses in reduced form: <see cref="WorldProjectedMetadata"/> carries
/// <c>title</c>/<c>description</c> only — a world's authored name and blurb are harmless to a presentation-tier
/// peer. <c>authors</c>, <c>tags</c>, and <c>custom</c> never cross; <c>custom</c> in particular is an unbounded
/// author scratch bag that may hold notes never meant to leave the authority.</para>
/// </summary>
/// <param name="Provenance">Who composed this, from what, at which revision and tier.</param>
/// <param name="Motion">The world's motion defaults.</param>
/// <param name="SpawnPoints">The authored spawn points.</param>
/// <param name="Render">The render defaults.</param>
/// <param name="Screens">The screen surfaces.</param>
/// <param name="ScreenMaterials">The screen materials the screens and the placements' creation faces name by id, so a
/// presentation peer draws each display through the treatment its authority authored.</param>
/// <param name="Cameras">The camera rows.</param>
/// <param name="Population">The population defaults — capacity, distribution, seat activation.</param>
/// <param name="PlayerDefaults">The player defaults.</param>
/// <param name="Channels">The channel table — the ordinal vocabulary an intent image is addressed in.</param>
/// <param name="Kits">The kit roster, projected (see <see cref="WorldProjectedKit"/>).</param>
/// <param name="DefaultSeatKit">The default seat kit's name.</param>
/// <param name="Assignment">The body-to-kit assignment.</param>
/// <param name="BindingOverlays">The world's binding layers — a visitor's seat composes over them.</param>
/// <param name="Creations">The content references rendering resolves prototype bodies from.</param>
/// <param name="Placements">The placement rows, as the recipient's state disclosure deals them
/// (<see cref="WorldStateDisclosure.Disclose"/>).</param>
/// <param name="Speakers">The speaker rows.</param>
/// <param name="Tunes">The tune assets.</param>
/// <param name="Patches">The synth patch assets.</param>
/// <param name="Audio">The audio defaults.</param>
/// <param name="Music">The authored score assets.</param>
/// <param name="Collision">The contact tuning — a client reads body radius/height from it to frame and interpolate.</param>
/// <param name="Views">The authored window composition (slots, layouts, seat framing), or <see langword="null"/>
/// when the document authors none — a seatless world composes no seat view.</param>
/// <param name="Looks">The look rows.</param>
/// <param name="LookAssignment">The body-to-look assignment.</param>
/// <param name="Dynamics">The named second-order "personality" rows every look/camera/kit follower reference
/// resolves against.</param>
/// <param name="Hud">The HUD section.</param>
/// <param name="FieldRegions">The named physical region declarations — a presentation peer renders field geometry from the snapshot's
/// cell deltas and needs the lattice footprint, height scales, and colours to do it.</param>
/// <param name="Simulation">The authored simulation rate, when the world authors one.</param>
/// <param name="Interactions">The interaction table — carried for its distance reach alone (see the type remarks).</param>
/// <param name="References">The named neighbouring documents.</param>
/// <param name="Destinations">The scoped destination rows layered over those references.</param>
/// <param name="Adjacencies">The reciprocal boundary rows.</param>
/// <param name="Metadata">The title/description half of <c>metadata</c>, when the world authors one — see the type
/// remarks.</param>
/// <param name="Observations">Explicitly disclosed state observations, without draw bookkeeping: each cell as stored,
/// with the value-over-time trait that governs it.</param>
/// <param name="Spaces">The vector spaces the disclosed vector rows among <paramref name="Observations"/> name, and no
/// other: a space declares only a model, a revision, and a dimension count, and a vector row loads only against its
/// own.</param>
/// <param name="Timeline">The world's clocks as a recipient evaluates them from the tick it presents: each tick clock as
/// authored, and each state clock a carried value keys on as an anchored clock holding the anchor of its phase the
/// recipient was last sent (<see cref="WorldClockAnchorLedger"/>), never the row it reads. A state clock no carried
/// value keys on does not cross.</param>
/// <param name="Haptics">The world's authored haptic pulse rows driven by delivered state, evaluated per local
/// seat by the haptic director.</param>
/// <param name="KeyLights">The world's authored keyboard lamp section, painted per local seat from delivered
/// state.</param>
/// <param name="Highlights">The world's authored highlight rows, triggered by delivered state.</param>
/// <param name="Shades">The shade programs the render defaults and the prototype bodies name by key
/// (<see cref="WorldShadeTable"/>): a body travels naming its programs, never holding them, so each program crosses
/// once however many bodies use it.</param>
/// <param name="Text">The world's font catalog: each font by name, content pin and generated subset, so a recipient
/// draws the text its screens and creations carry. A font's source path is a label on a recipient; its bytes are read
/// by the pin (<see cref="WorldProjectionContent.Resolver"/>).</param>
/// <param name="Machines">The world's machines, projected (see <see cref="WorldProjectedMachine"/>), so a recipient
/// knows what each machine screen shows.</param>
/// <param name="Navigation">The world's navigation domains, area types, marked areas and cost profiles, so a recipient
/// plans routes over the delivered document (<c>WorldDocumentNavigation</c>).</param>
/// <param name="InputModes">The world's input-mode tuples and transitions, projected without authority-only selector
/// partitions (<see cref="WorldProjectedInputModes"/>), so a visitor's seat reconciles authority-published mappings.</param>
/// <param name="SeatModes">The world's per-seat mode families, so a visitor's bindings and <c>player.mode</c> resolve them.</param>
/// <param name="InputEventsPerStep">The per-step ordered input event bound from <c>inputHistory.maximumEventsPerStep</c>,
/// when authored.</param>
/// <param name="BodyState">The body-lane register declarations (<see cref="WorldProjectedBodyRegister"/>) mapping
/// <c>EntitySnapshot.State</c> ordinals to <c>$bodyState:&lt;name&gt;</c> bindings and <c>bodies.scale</c>.</param>
/// <param name="IdentityState">The identity-lane register declarations (<see cref="WorldProjectedBodyRegister"/>)
/// following <paramref name="BodyState"/> in <c>EntitySnapshot.State</c>.</param>
public sealed record WorldProjectionDocument(
    WorldProjectionProvenance Provenance,
    WorldMotionDefaults Motion,
    IReadOnlyList<WorldSpawnPoint> SpawnPoints,
    WorldRenderDefaults Render,
    IReadOnlyList<WorldScreen> Screens,
    IReadOnlyList<WorldScreenMaterial> ScreenMaterials,
    IReadOnlyList<WorldCamera> Cameras,
    WorldBodiesDefaults Population,
    WorldPlayerDefaults PlayerDefaults,
    IReadOnlyList<WorldChannel> Channels,
    IReadOnlyList<WorldProjectedKit> Kits,
    string DefaultSeatKit,
    WorldRowAssignment Assignment,
    IReadOnlyList<WorldBindingOverlay> BindingOverlays,
    [property: System.Text.Json.Serialization.JsonPropertyName("prototypes")] IReadOnlyList<WorldPrototypeReference> Creations,
    IReadOnlyList<WorldPlacement> Placements,
    IReadOnlyList<WorldSpeaker> Speakers,
    IReadOnlyList<WorldTune> Tunes,
    IReadOnlyList<WorldPatch> Patches,
    WorldAudioDefaults Audio,
    WorldCollision Collision,
    WorldViewDefaults? Views,
    IReadOnlyList<WorldLook> Looks,
    WorldRowAssignment LookAssignment,
    IReadOnlyList<DynamicsRow> Dynamics,
    WorldHudSection Hud,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldFieldsSection>? FieldRegions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldSimulationDefaults? Simulation = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldInteractionsSection? Interactions = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldReference>? References = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldDestination>? Destinations = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldAdjacency>? Adjacencies = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldProjectedMetadata? Metadata = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldObservedRow>? Observations = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<StateSpace>? Spaces = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldTimelineSection? Timeline = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldMusicRow>? Music = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldHapticRow>? Haptics = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldKeyLightSection? KeyLights = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldHighlightRow>? Highlights = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, Puck.SignedDistance.SdfShadeDefinition>? Shades = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Puck.Text.TextFontCatalogDefinition? Text = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldProjectedMachine>? Machines = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldNavigationSection? Navigation = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldProjectedInputModes? InputModes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldSeatModeFamily>? SeatModes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? InputEventsPerStep = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldProjectedBodyRegister>? BodyState = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldProjectedBodyRegister>? IdentityState = null
) {
    /// <summary>The document schema version. A reader refuses any other value; the canonical writer always emits it.</summary>
    public const string SchemaVersion = "puck.world.projection.v1";

    /// <summary>Gets the unknown top-level members captured during deserialization — the same
    /// <see cref="DocumentExtensionsPolicy"/> regime <see cref="WorldDefinition.Extensions"/> rides: a reserved-prefix
    /// ('$'/'_') key round-trips untouched, any other key refuses at
    /// <see cref="WorldProjection.TryDeserialize"/>.</summary>
    [JsonExtensionData]
    public IDictionary<string, JsonElement>? Extensions { get; set; }
    /// <summary>Gets the document schema tag — <see cref="SchemaVersion"/> for a well-formed projection. A document
    /// that omits it is refused: the initializer names what the canonical writer emits, and does not stand in for a
    /// tag a peer left out.</summary>
    [JsonRequired]
    public string Schema { get; init; } = SchemaVersion;
}
/// <summary>
/// The one egress door. A raw <see cref="WorldDefinition"/> leaves an authority only at
/// <see cref="WorldDisclosureTier.Replica"/>; every other remote egress composes through <see cref="Compose"/> and
/// sends a <see cref="WorldProjectionDocument"/>. Local in-process consumers (the boot client, a colocated instance)
/// read the definition directly — colocated trust is home trust.
/// </summary>
/// <remarks>
/// <para><see cref="TryToDefinition"/> rebuilds a <see cref="WorldDefinition"/> from a projection so a receiving
/// consumer keeps its existing type. The wire carries the projection; the receiver constructs a locally-valid
/// document whose undisclosed sections carry their neutral built-in defaults. A hydrated document is never saved,
/// journaled, or treated as a source of authority.</para>
/// <para>A projection is flat: <see cref="Compose"/> answers every <c>state.&lt;row&gt;[.&lt;key&gt;]</c> document
/// value from the composing authority's own state and sends the literal, because the projection discloses no state
/// section for a receiver to answer one against.</para>
/// <para>At <see cref="WorldDisclosureTier.Replica"/> <see cref="Compose"/> answers <see langword="null"/> and the
/// caller sends the definition whole, in the compact form every definition travels in
/// (<see cref="WorldDefinitionSerialization.SerializeCompact"/>). For a flat document that download re-serializes to
/// the authored file's canonical bytes; for a document composed from imports it is the flattened composition —
/// self-contained by construction, since a live document never carries imports (see
/// <see cref="WorldDefinition.Imports"/>), and a receiver has no directory to resolve one against.</para>
/// </remarks>
public static class WorldProjection {
    /// <summary>Gets the definition an observer holds when nothing of a world is disclosed to it — the
    /// <see cref="WorldDisclosureTier.Frames"/> tier, or an observation withheld before its first delivery: a document
    /// authoring no section at all.</summary>
    public static WorldDefinition Undisclosed { get; } = WorldDefinitionSerialization.Deserialize(utf8Json: System.Text.Encoding.UTF8.GetBytes(s: $$"""{"schema":"{{WorldDefinition.SchemaVersion}}"}"""));

    // A projection discloses no `state` section, so a retained `state.<row>[.<key>]` reference would reach the peer
    // as a pointer into a table it was never handed — read as one, it faults; resolved as one, it refuses. The egress
    // is therefore flat: every reference is answered from this authority's own state and dropped. The rows above are
    // the live document's own objects; the flattening copies only the paths to its references and leaves them as they
    // are.
    private static T Flatten<T>(T graph, WorldDefinition definition, StateArena? arena = null, ArenaTime? time = null) where T : class {
        if (!WorldStateDocumentValues.TryFlatten(
            arena: arena,
            flattened: out var flattened,
            graph: graph,
            reason: out var flattenReason,
            source: definition,
            time: time
        )) {
            throw new InvalidOperationException(message: $"the composed projection could not be flattened: {flattenReason}");
        }

        return flattened;
    }

    /// <summary>Composes what <paramref name="tier"/> authorizes a peer to receive of <paramref name="definition"/>.</summary>
    /// <param name="definition">The authority's live document.</param>
    /// <param name="tier">The tier the admission door decided for this peer.</param>
    /// <param name="authority">The composing authority's addressable namespace.</param>
    /// <param name="revision">The document revision this composition names.</param>
    /// <returns>The projection at <see cref="WorldDisclosureTier.Presentation"/>; <see langword="null"/> at
    /// <see cref="WorldDisclosureTier.Replica"/> (the caller sends the definition verbatim) and at
    /// <see cref="WorldDisclosureTier.Frames"/> (the caller sends no document at all).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    /// <param name="recipient">The authenticated recipient, or null for public observation.</param>
    /// <param name="arena">The authority's live store, which every disclosed value and audience is read from.</param>
    /// <param name="time">The clocks a disclosed cell's value-over-time trait is read at.</param>
    /// <param name="unrestricted">Whether to compose as a reader every restriction admits — the most any recipient could
    /// be handed, which a measurement sizing for every possible recipient reads — instead of as
    /// <paramref name="recipient"/>.</param>
    /// <param name="anchors">The anchors the recipient holds, which the composed timeline carries while their
    /// predictions hold and replaces where they miss, or <see langword="null"/> for a one-off composition that no
    /// recipient keeps anchors from, which carries each state clock's anchor at <paramref name="time"/>.</param>
    /// <exception cref="WorldDisclosureException">A carried value keys on a state clock whose row the recipient may not
    /// read, or binds a state cell it may not read: the composition refuses by name before any derived value is
    /// emitted.</exception>
    /// <exception cref="InvalidOperationException">The composed projection does not round-trip or flatten: a fault, not
    /// a refusal.</exception>
    /// <param name="content">The store receiving disclosed prototype bodies, or the shared store.</param>
    /// <param name="view">The capability supplying shared observable row images, when composing a delivery.</param>
    public static WorldProjectionDocument? Compose(WorldDefinition definition, WorldDisclosureTier tier, string authority, int revision, StateArena arena, in ArenaTime time, Principal? recipient = null, bool unrestricted = false, WorldClockAnchorLedger? anchors = null, ContentAddressedStore? content = null, WorldRecipientView? view = null) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        if (tier != WorldDisclosureTier.Presentation) {
            return null;
        }

        WorldProjectionWork.Count(kind: WorldProjectionWork.Compositions);

        // Every state clock a carried value keys on is a dependency of a derived value: it must pass the disclosure
        // boundary before anything is composed, or nothing is.
        var reads = ReadsOf(definition: definition);
        var keyed = reads.Keyed;
        var bound = reads.Bound;

        if (!unrestricted) {
            RefuseHiddenClocks(
                arena: arena,
                definition: definition,
                keyed: keyed,
                recipient: recipient
            );
            RefuseHiddenBindings(
                arena: arena,
                bound: bound,
                definition: definition,
                recipient: recipient
            );
        }

        // Placements cross as the recipient's disclosure deals them: a dealt placement reads the cells it was dealt
        // from, so one dealt from a cell this recipient may not read is re-dealt without it.
        var placements = WorldStateDisclosure.PlacementProjection(
            arena: arena,
            definition: definition,
            recipient: recipient,
            unrestricted: unrestricted
        );
        var kits = new WorldProjectedKit[definition.Kits.Count];

        for (var index = 0; (index < kits.Length); index++) {
            var kit = definition.Kits[index];

            kits[index] = new WorldProjectedKit(
                Name: kit.Name,
                BodyMotionProgram: kit.BodyMotionProgram,
                Motion: kit.Motion,
                Collider: kit.Collider,
                BodyContact: kit.BodyContact,
                PushCompliance: kit.PushCompliance
            );
        }

        var projection = new WorldProjectionDocument(
            Provenance: new WorldProjectionProvenance(
                Authority: authority,
                DocumentId: definition.DocumentId,
                Revision: revision,
                Tier: WorldDisclosureTier.Presentation
            ),
            Motion: definition.Motion,
            SpawnPoints: definition.SpawnPoints,
            Render: definition.Render,
            Screens: definition.Screens,
            ScreenMaterials: definition.ScreenMaterials,
            Cameras: definition.Cameras,
            Population: definition.Population,
            PlayerDefaults: definition.PlayerDefaults,
            Channels: definition.Channels,
            Kits: kits,
            DefaultSeatKit: definition.DefaultSeatKit,
            Assignment: definition.Assignment,
            BindingOverlays: definition.BindingOverlays,
            Creations: ReferencePrototypes(definition, arena, recipient, unrestricted, (content ?? WorldProjectionContent.Shared)),
            Placements: placements,
            Speakers: definition.Speakers,
            Tunes: definition.Tunes,
            Patches: definition.Patches,
            Music: definition.Music,
            Audio: definition.Audio,
            Collision: definition.Collision,
            Views: definition.ViewsRaw,
            Looks: definition.Looks,
            LookAssignment: definition.LookAssignment,
            Dynamics: definition.Dynamics,
            Hud: definition.Hud,
            FieldRegions: WorldStateDisclosure.FieldProjection(arena: arena, definition: definition, recipient: recipient, unrestricted: unrestricted),
            Simulation: definition.Simulation,
            Interactions: definition.Interactions,
            References: definition.References,
            Destinations: definition.Destinations,
            Adjacencies: definition.Adjacencies,
            Metadata: ((definition.Metadata is { } metadata)
            ? new WorldProjectedMetadata(
                    Title: metadata.Title,
                    Description: metadata.Description
                )
            : null),
            Timeline: CarriedClocks(
                anchors: anchors,
                arena: arena,
                definition: definition,
                keyed: keyed,
                time: in time
            ),
            Haptics: definition.HapticsRaw,
            KeyLights: definition.KeyLightsRaw,
            Highlights: definition.HighlightsRaw,
            Shades: definition.ShadesRaw,
            Text: definition.Text,
            Machines: ((definition.MachinesRaw is { Count: > 0 } machines)
            ? [.. machines.Select(selector: WorldProjectedMachine.Of)]
            : null),
            Navigation: definition.NavigationRaw,
            InputModes: WorldProjectedInputModes.Of(modes: definition.InputModes),
            SeatModes: definition.SeatModesRaw,
            InputEventsPerStep: definition.InputHistory?.MaximumEventsPerStep,
            BodyState: ((definition.BodyState.Count > 0) ? [.. definition.BodyState.Select(selector: WorldProjectedBodyRegister.Of)] : null),
            IdentityState: ((definition.IdentityState.Count > 0) ? [.. definition.IdentityState.Select(selector: WorldProjectedBodyRegister.Of)] : null)
        );

        WorldStateDisclosure.ValidateBindings(
            arena: arena,
            definition: definition,
            graph: projection,
            recipient: recipient,
            unrestricted: unrestricted
        );
        var observations = view is not null ? view.Observations(PresentedRows(definition: definition)) : WorldStateDisclosure.Compose(
            arena: arena,
            definition: definition,
            presented: PresentedRows(definition: definition),
            recipient: recipient,
            unrestricted: unrestricted
        );

        projection = projection with {
            Observations = observations,
            Spaces = SpacesOf(
                observations: observations,
                spaces: definition.StateRaw?.Spaces
            ),
        };
        return Flatten(
            arena: arena,
            definition: definition,
            graph: projection,
            time: time
        );
    }

    // What a document's values read of its clocks and cells, derived once per document: every clock a carried value keys
    // on by the path that first names it, the clocks a scene part keys on, and the bound values a projection carries.
    private sealed record AuthoredReads(Dictionary<string, string> Keyed, HashSet<string> SceneClocks, IReadOnlyList<WorldBoundValue> Bound);

    private static readonly WorldDocumentDerivedTable<AuthoredReads> AuthoredReadTable = new();

    private static AuthoredReads ReadsOf(WorldDefinition definition) => AuthoredReadTable.GetValue(
        definition: definition,
        derive: static candidate => {
            var authored = WorldKeyedValues.AuthoredBy(definition: candidate);
            var keyed = new Dictionary<string, string>(comparer: StringComparer.Ordinal);
            var scene = new HashSet<string>(comparer: StringComparer.Ordinal);

            foreach (var (clock, path, layer) in KeyedClockSites(definition: candidate, values: authored.Keyed)) {
                // A value in a section the projection does not carry is never composed for a recipient.
                if (layer != WorldPresentationLayer.Local) { _ = keyed.TryAdd(key: clock, value: path); }
                if (layer == WorldPresentationLayer.Scene) { _ = scene.Add(item: clock); }
            }
            return new AuthoredReads(
                Bound: (authored.Bound.All(predicate: static bound => (bound.Layer != WorldPresentationLayer.Local))
                    ? authored.Bound
                    : [.. authored.Bound.Where(predicate: static bound => (bound.Layer != WorldPresentationLayer.Local))]),
                Keyed: keyed,
                SceneClocks: scene
            );
        }
    );
    private static Dictionary<string, string> KeyedClocksFor(WorldDefinition definition) => ReadsOf(definition: definition).Keyed;
    /// <summary>Returns the clocks a scene drawn from a document keys on: the render section's lighting and sky clocks, each
    /// directional light's orbit clocks, and every keyed value's outside an overlay section
    /// (<see cref="WorldPresentationLayer.Scene"/>).</summary>
    /// <param name="definition">The document.</param>
    /// <returns>The clock names, each once, memoized for the document's lifetime.</returns>
    internal static IReadOnlySet<string> SceneClocks(WorldDefinition definition) => ReadsOf(definition: definition).SceneClocks;

    // Refuses, as a composition does before anything is composed, a recipient that may no longer read a state clock a
    // carried value keys on or a cell a bindable binds: what a policy move asks again of a projection whose document
    // stands. Both lists are the definition's, memoized, so the check walks nothing.
    internal static void RefuseHidden(WorldDefinition definition, StateArena arena, Principal? recipient, bool unrestricted) {
        if (unrestricted) { return; }
        var reads = ReadsOf(definition: definition);

        RefuseHiddenClocks(arena: arena, definition: definition, keyed: reads.Keyed, recipient: recipient);
        RefuseHiddenBindings(arena: arena, bound: reads.Bound, definition: definition, recipient: recipient);
    }
    internal static WorldTimelineSection? ComposeTimeline(WorldDefinition definition, WorldClockAnchorLedger? anchors, StateArena arena, in ArenaTime time) =>
        CarriedClocks(
            anchors: anchors,
            arena: arena,
            definition: definition,
            keyed: KeyedClocksFor(definition: definition),
            time: in time
        );

    // Every place a value of the document keys on a clock, with the path naming it and the layer it sits in: a keyed
    // section's own clock, each keyed value's, and each orbit of a light's source. The render section's are the scene's.
    private static IEnumerable<(string Clock, string Path, WorldPresentationLayer Layer)> KeyedClockSites(WorldDefinition definition, IReadOnlyList<WorldKeyedValue> values) {
        foreach (var (path, clock) in new[] { ("render.lighting", definition.Render.Lighting?.Clock), ("render.sky", definition.Render.Sky?.Clock) }) {
            if (clock is not null) {
                yield return (clock, path, WorldPresentationLayer.Scene);
            }
        }

        foreach (var value in values) {
            yield return (value.Track.Clock, value.Path, value.Layer);
        }

        // A light's source rides each of its orbits on a clock, which the recipient reads to place it.
        if (definition.Render.Lighting?.Lights is { } lights) {
            for (var index = 0; (index < lights.Count); index++) {
                if (lights[index] is not WorldRenderLight.Directional { Source.Orbits: { } orbits }) {
                    continue;
                }

                for (var orbit = 0; (orbit < orbits.Count); orbit++) {
                    if (orbits[orbit]?.Clock is { } orbitClock) {
                        yield return (orbitClock, $"render.lighting.lights[{index}].source.orbits[{orbit}]", WorldPresentationLayer.Scene);
                    }
                }
            }
        }
    }
    // A state clock reads its row's slot, so a keyed value on it is a reading of that cell: a recipient that may not
    // read the cell is sent no value derived from it.
    private static void RefuseHiddenClocks(WorldDefinition definition, StateArena arena, Dictionary<string, string> keyed, Principal? recipient) {
        foreach (var clock in (definition.Timeline.Clocks ?? [])) {
            if (
                (clock?.State is not { } rowName) ||
                !keyed.TryGetValue(key: clock.Name, value: out var path) ||
                (definition.State.FirstOrDefault(predicate: row => string.Equals(
                    a: row.Name.Value,
                    b: rowName,
                    comparisonType: StringComparison.Ordinal
                )) is not { } row)
            ) {
                continue;
            }

            if (!WorldStateDisclosure.CanRead(
                arena: arena,
                definition: definition,
                key: WorldStateRow.SlotKey,
                recipient: recipient,
                row: row
            )) {
                throw new WorldDisclosureException(message: $"{path} keys on clock '{clock.Name}', which reads state row '{rowName}' this recipient may not read; a hidden source sends no derived value.");
            }
        }
    }
    // A bindable bound to a state cell is a reading of that cell, under the rule a state clock's keys are: a recipient
    // that may not read the cell, or, for a value read per body, every cell of its row, is sent no value derived from
    // it.
    private static void RefuseHiddenBindings(WorldDefinition definition, StateArena arena, IReadOnlyList<WorldBoundValue> bound, Principal? recipient) {
        foreach (var (path, binding, _, _) in bound) {
            if (definition.State.FirstOrDefault(predicate: row => string.Equals(
                a: row.Name.Value,
                b: binding.Row,
                comparisonType: StringComparison.Ordinal
            )) is not { } row) {
                continue;
            }

            bool Reads(CellName key) => WorldStateDisclosure.CanRead(
                arena: arena,
                definition: definition,
                key: key,
                recipient: recipient,
                row: row
            );
            var perBody = string.Equals(
                a: binding.Key,
                b: StateBinding.BodyKey,
                comparisonType: StringComparison.Ordinal
            );

            // A key no cell name spells reads nothing, which the validator refuses; a per-body read reads every cell.
            var reads = (perBody
                ? (Reads(key: WorldStateRow.SlotKey) && (row.Cells ?? []).All(predicate: held => Reads(key: held.Key)))
                : (!CellName.TryParse(
                    candidate: (binding.Key ?? WorldStateRow.SlotKey.Value),
                    name: out var cell,
                    reason: out _
                ) || Reads(key: cell)));

            if (reads) {
                continue;
            }

            throw new WorldDisclosureException(message: $"{path} binds state row '{binding.Row}' this recipient may not read; a hidden source sends no derived value.");
        }
    }
    // The first reason a projected placement breaks instancing's rules (WorldPlacementInstances.Refusals), against the
    // projection's own prototypes, or null when every row keeps them.
    private static string? InstancingRefusal(IReadOnlyList<WorldPlacement>? placements, IReadOnlyList<WorldPrototype> prototypes) {
        if (placements is not { Count: > 0 }) { return null; }

        var byId = new Dictionary<string, WorldPrototype>(comparer: StringComparer.Ordinal);

        foreach (var prototype in prototypes) {
            if (prototype is not null) { _ = byId.TryAdd(key: prototype.Id.Value, value: prototype); }
        }
        for (var index = 0; (index < placements.Count); index++) {
            if (placements[index] is not { } placement) {
                return $"projection placements[{index}] is required.";
            }
            foreach (var refusal in WorldPlacementInstances.Refusals(path: $"projection placements[{index}]", placement: placement, prototypeOf: id => byId.GetValueOrDefault(key: id))) {
                return refusal;
            }
        }

        return null;
    }
    private static readonly WorldDocumentDerivedTable<IReadOnlySet<string>> PresentedRowTable = new();

    // The rows a projection presents: the rows the presentation reads through a binding other than a state clock's (every
    // such read its manifest binds outside a section the projection does not carry,
    // Puck.World.Client.WorldPresentationManifest.ObservedRows), a carried bindable and a binding layer
    // (BindingLayerRows) reads, which cross as observations so the recipient reads the value the authority presents
    // rather than its fallback. A nested row's value reads the lines of the rows its advance nests on, so the rows any
    // presented row, or any row that crosses by its own declaration (WorldRecipientView.ObservesRow), nests on are
    // presented too (StateCatalog.AdvanceChain), or a recipient handed the row could not evaluate it. A clock's source row
    // crosses as the clock's anchors alone, a row a policy restricts still crosses only to a recipient the policy admits
    // (WorldStateDisclosure.ComposeRow), and a field row crosses as the field it is, never also as an observation.
    // Derived once per document.
    internal static IReadOnlySet<string> PresentedRows(WorldDefinition definition) => PresentedRowTable.GetValue(
        definition: definition,
        derive: static candidate => {
            var read = new HashSet<string>(collection: Puck.World.Client.WorldPresentationManifest.Of(definition: candidate).ObservedRows, comparer: StringComparer.Ordinal);

            foreach (var bound in ReadsOf(definition: candidate).Bound) { _ = read.Add(item: bound.Binding.Row); }
            BindingLayerRows(definition: candidate, read: read);
            foreach (var row in candidate.AuthoredState) {
                if ((row.Visibility is not null) || ArenaLayout.DeclaresCellVisibility(row: row)) { _ = read.Add(item: row.Name.Value); }
            }
            if (read.Count == 0) { return new HashSet<string>(comparer: StringComparer.Ordinal); }
            candidate.StateCatalog.AddAdvanceChains(rows: read);

            var rows = new HashSet<string>(comparer: StringComparer.Ordinal);

            foreach (var row in candidate.State) {
                if ((row.Field is null) && read.Contains(item: row.Name.Value)) { _ = rows.Add(item: row.Name.Value); }
            }
            return rows;
        }
    );
    // The rows the world's binding layers read on a seat's behalf, which a visitor's client composes its seat over: a
    // layer's condition, each state-backed context family (WorldStateBindingContext), each wheel's label and icon rows,
    // the layer bar's icon row, and every placeholder of a page's or an entry's label (WorldSeatLabels). Without them a
    // visitor's pages never follow the state that selects and labels them.
    private static void BindingLayerRows(WorldDefinition definition, HashSet<string> read) {
        foreach (var overlay in definition.BindingOverlays) {
            if (overlay is null) {
                continue;
            }
            if (overlay.When is { } when) {
                _ = read.Add(item: when.State);
                if (when.ComparandState is { Length: > 0 } comparand) { _ = read.Add(item: comparand); }
            }
            AddReference(reference: overlay.BindingBar?.IconRow, read: read);

            var document = overlay.Document;

            foreach (var context in (document.Contexts ?? [])) {
                if ((context is not null) && WorldStateBindingContext.TryParseFamily(family: context.Family, rowName: out var row)) {
                    _ = read.Add(item: row.Value);
                }
            }
            foreach (var wheel in (document.Wheels ?? [])) {
                if (wheel is null) {
                    continue;
                }
                AddReference(reference: wheel.LabelRow, read: read);
                AddReference(reference: wheel.IconRow, read: read);
                foreach (var ring in wheel.Rings) { AddLabels(page: ring, read: read); }
            }
            foreach (var chord in document.Chords) { AddLabels(page: chord?.Page, read: read); }
        }

        static void AddReference(string? reference, HashSet<string> read) {
            if (WorldStateBindingContext.TryParseRowReference(reference: reference, rowName: out var row)) { _ = read.Add(item: row); }
        }
        static void AddLabels(BindingPageDefinition? page, HashSet<string> read) {
            if (page is null) {
                return;
            }
            foreach (var (_, binding) in WorldScreenText.Placeholders(line: page.Label)) { _ = read.Add(item: binding.Row); }
            foreach (var entry in page.Entries) {
                foreach (var (_, binding) in WorldScreenText.Placeholders(line: entry?.Label)) { _ = read.Add(item: binding.Row); }
            }
        }
    }
    // The timeline a projection carries: each tick clock as authored, each state clock a value keys on as the anchored
    // clock the recipient's ledger carries for it, or, for a one-off composition no recipient holds anchors from, the
    // anchor of its phase now; and nothing else; null when that is no clock.
    private static WorldTimelineSection? CarriedClocks(WorldDefinition definition, Dictionary<string, string> keyed, WorldClockAnchorLedger? anchors, in ArenaTime time, StateArena arena) {
        var clocks = new List<WorldClock>();

        foreach (var clock in (definition.Timeline.Clocks ?? [])) {
            if (clock is null) {
                continue;
            }

            // A tick clock and a view clock carry no state of the world: each recipient reads its own tick and its own
            // viewer.
            if (clock.IsTickClock || clock.IsViewClock) {
                clocks.Add(item: clock);
            } else if (clock.IsStateClock && keyed.ContainsKey(key: clock.Name)) {
                clocks.Add(item: ((anchors is not null)
                    ? anchors.Carry(
                        arena: arena,
                        clock: clock,
                        definition: definition,
                        engineTick: time.EngineTick,
                        tick: time.Tick
                    )
                    : new WorldClock(
                        Anchor: WorldClockAnchors.Read(
                            arena: arena,
                            clock: clock,
                            definition: definition,
                            engineTick: time.EngineTick,
                            tick: time.Tick
                        ),
                        Name: clock.Name,
                        SpanSeconds: clock.SpanSeconds
                    )));
            }
        }

        return ((clocks.Count == 0)
            ? null
            : new WorldTimelineSection(Clocks: clocks));
    }

    /// <summary>Returns why a hydrated definition's clocks do not stand, or <see langword="null"/> when they do: a value
    /// keyed on a clock the timeline does not declare would resolve to its fallback, a state clock would read a row no
    /// projection carries, and an anchor that names a rate without the ticks it is per predicts nothing.</summary>
    /// <param name="definition">The hydrated definition.</param>
    /// <returns>The named refusal, or <see langword="null"/>.</returns>
    public static string? Uncarried(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        var names = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var clock in (definition.Timeline.Clocks ?? [])) {
            if ((clock is null) || string.IsNullOrWhiteSpace(value: clock.Name) || !names.Add(item: clock.Name)) {
                return "projection clocks must be non-null and named uniquely.";
            }

            if (!double.IsFinite(d: clock.Span) || (clock.Span <= 0d)) {
                return $"projection clock '{clock.Name}' must have a finite positive span.";
            }

            if (clock.IsTickClock) {
                if ((clock.Anchor is not null) || !WorldClocks.TryWholeTicks(seconds: clock.PeriodSeconds!.Value, ticks: out _) ||
                    ((clock.StartSeconds is { } start) && (!double.IsFinite(d: start) || (start < 0d) || (start >= clock.Span)))) {
                    return $"projection tick clock '{clock.Name}' must have a whole-tick period, a start inside its span, and no anchor.";
                }
            } else if (clock.StartSeconds is not null) {
                return $"projection anchored clock '{clock.Name}' cannot carry a tick clock's start.";
            }

            if (clock.View is { } view) {
                if ((clock.State is not null) || (clock.PeriodSeconds is not null) || (clock.Anchor is not null) ||
                    !double.IsFinite(d: view.From) || !double.IsFinite(d: view.To) || (view.To <= view.From) ||
                    ((view.Axis?.Value is { } axis) && !(float.IsFinite(f: axis.LengthSquared()) && (axis.LengthSquared() > 0f))) ||
                    ((view.Origin?.Value is { } origin) && !float.IsFinite(f: origin.LengthSquared()))) {
                    return $"projection view clock '{clock.Name}' must measure a finite, rising distance from a finite origin along a finite axis, and carry nothing else.";
                }

                continue;
            }

            if (clock.IsStateClock) {
                return $"projection carries clock '{clock.Name}' over state row '{clock.State}'; a projection carries a state clock as an anchor of its phase, never its row.";
            }

            if (clock.Anchor is { IsWellFormed: false }) {
                return $"projection anchors clock '{clock.Name}' with a curve of {clock.Anchor.Curve?.Count ?? 0} coefficients that does not read its own phase; a curve holds from one to {WorldClockAnchor.MaxCurveCoefficients} exact rationals of at most {WorldClockAnchor.MaxCurveCoefficientBits} bits a part, and its value at the anchor's tick is the anchor's phase.";
            }
        }

        // A hydrated document draws every section it holds, so every keyed value's clock must stand, whatever its layer.
        foreach (var (clock, path, _) in KeyedClockSites(definition: definition, values: WorldKeyedValues.Of(definition: definition))) {
            if (!WorldKeyResolver.TryClock(
                clock: out _,
                name: clock,
                timeline: definition.Timeline
            )) {
                return $"projection keys {path} on clock '{clock}', which it does not carry.";
            }
        }

        return null;
    }

    // The declared spaces a disclosed vector row names, in declaration order; null when no vector row was disclosed.
    internal static StateSpace[]? SpacesOf(IReadOnlyList<WorldObservedRow>? observations, IReadOnlyList<StateSpace>? spaces) {
        if (
            (observations is null) ||
            (spaces is null)
        ) {
            return null;
        }

        var named = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var observed in observations) {
            if (observed.Space is { } space) {
                _ = named.Add(item: space);
            }
        }

        return ((named.Count == 0)
            ? null
            : [.. spaces.Where(predicate: space => named.Contains(item: space.Name.Value))]);
    }
    private static IReadOnlyList<WorldPrototypeReference> ReferencePrototypes(WorldDefinition definition, StateArena arena,
        Principal? recipient, bool unrestricted, ContentAddressedStore store) {
        var references = new List<WorldPrototypeReference>();

        foreach (var prototype in definition.Creations) {
            var flattened = FlattenPrototype(definition, arena, recipient, unrestricted, prototype);
            references.Add(item: WorldProjectionContent.Put(prototype: flattened, store: store));
        }
        return references;
    }
    internal static WorldPrototype FlattenPrototype(WorldDefinition definition, StateArena arena, Principal? recipient, bool unrestricted, WorldPrototype prototype) {
        if (!WorldStateDocumentValues.HasReference(graph: prototype)) {
            return prototype;
        }
        WorldStateDisclosure.ValidateBindings(arena: arena, definition: definition, graph: prototype,
            recipient: recipient, unrestricted: unrestricted);
        return Flatten(prototype, definition, arena);
    }

    internal static bool TryPrototypeContent(WorldDefinition definition, StateArena arena, Principal? recipient, bool unrestricted, ContentPin pin, ContentAddressedStore store, out byte[]? bytes) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: arena);
        ArgumentNullException.ThrowIfNull(argument: store);

        bytes = null;
        RefuseHidden(arena: arena, definition: definition, recipient: recipient, unrestricted: unrestricted);

        var pinText = pin.ToString();

        foreach (var prototype in definition.Creations) {
            var flattened = FlattenPrototype(definition, arena, recipient, unrestricted, prototype);

            if (string.Equals(a: WorldProjectionContent.Put(prototype: flattened, store: store).Content, b: pinText, comparisonType: StringComparison.Ordinal)) {
                bytes = (store.TryGet(content: out var held, pin: pin) ? held : null);
                return true;
            }
        }

        return false;
    }

    /// <summary>Serializes a projection to its compact canonical UTF-8 bytes, the form it travels to a recipient in:
    /// <see cref="Serialize"/>'s members and order with no whitespace.</summary>
    /// <param name="projection">The projection.</param>
    /// <returns>The compact canonical UTF-8 byte form.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="projection"/> is <see langword="null"/>.</exception>
    public static byte[] SerializeCompact(WorldProjectionDocument projection) {
        ArgumentNullException.ThrowIfNull(argument: projection);

        return CanonicalJsonDocument.SerializeCompact(
            jsonTypeInfo: WorldJsonContext.Default.WorldProjectionDocument,
            value: projection
        );
    }
    /// <summary>Serializes a projection to its canonical UTF-8 bytes.</summary>
    /// <param name="projection">The projection.</param>
    /// <returns>The canonical UTF-8 byte form.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="projection"/> is <see langword="null"/>.</exception>
    public static byte[] Serialize(WorldProjectionDocument projection) {
        ArgumentNullException.ThrowIfNull(argument: projection);

        return CanonicalJsonDocument.Serialize(
            jsonTypeInfo: WorldJsonContext.Default.WorldProjectionDocument,
            value: projection
        );
    }
    /// <summary>Parses a projection from untrusted bytes, refusing by name — the same Try-shaped, never-throwing
    /// discipline every other wire leaf follows.</summary>
    /// <param name="utf8Json">The document bytes.</param>
    /// <param name="projection">The projection on success.</param>
    /// <param name="reason">The named refusal on failure.</param>
    /// <returns><see langword="true"/> when the bytes are a well-formed <c>puck.world.projection.v1</c> document.</returns>
    public static bool TryDeserialize(ReadOnlySpan<byte> utf8Json, out WorldProjectionDocument? projection, out string reason) {
        projection = null;

        try {
            projection = JsonSerializer.Deserialize(
                utf8Json: utf8Json,
                jsonTypeInfo: WorldJsonContext.Untrusted.WorldProjectionDocument
            );
        } catch (Exception exception) when (WorldJsonPayload.IsParseFailure(exception: exception)) {
            reason = $"the projection is not a valid {WorldProjectionDocument.SchemaVersion} document: {exception.Message.ReplaceLineEndings(replacementText: " ")}";

            return false;
        }

        if (projection is null) {
            reason = "the projection deserialized to null.";

            return false;
        }

        if (!string.Equals(
            a: projection.Schema,
            b: WorldProjectionDocument.SchemaVersion,
            comparisonType: StringComparison.Ordinal
        )) {
            reason = $"projection schema '{projection.Schema}' is not {WorldProjectionDocument.SchemaVersion}.";
            projection = null;

            return false;
        }

        foreach (var key in ((projection.Extensions?.Keys) ?? ((ICollection<string>)Array.Empty<string>()))) {
            if (!DocumentExtensionsPolicy.IsReservedKey(key: key)) {
                reason = $"projection contains unrecognized top-level member '{key}'.";
                projection = null;

                return false;
            }
        }

        if (projection.Provenance.Tier != WorldDisclosureTier.Presentation) {
            reason = $"projection provenance names tier '{projection.Provenance.Tier}'; only '{WorldDisclosureTier.Presentation}' composes a projection document.";
            projection = null;

            return false;
        }

        reason = string.Empty;

        return true;
    }
    /// <summary>Rebuilds a locally-valid <see cref="WorldDefinition"/> from a projection — see the class remarks. Every
    /// undisclosed section arrives as its neutral built-in default, never as a fabricated stand-in for what the
    /// composing authority actually authored. The <see cref="WorldProjectionDocument.Observations"/> the projection
    /// was composed with arrive as plain <c>state.world</c> rows holding exactly the disclosed cells, since the
    /// composition already chose them for this recipient, and a vector row arrives in the vector space
    /// <see cref="WorldProjectionDocument.Spaces"/> carries for it.</summary>
    /// <remarks>
    /// The hydration runs the same document-value resolution pass a file load runs, so a delivered definition is
    /// indistinguishable from a loaded one. <see cref="Compose"/> flattens what it sends, so a peer that still names a
    /// state cell no observed row carries refuses here rather than faulting later at the first read of the value.
    /// </remarks>
    /// <param name="projection">The projection.</param>
    /// <param name="definition">The hydrated definition on success.</param>
    /// <param name="reason">The named refusal, or empty on success.</param>
    /// <returns><see langword="true"/> when the projection hydrated and every document value resolved.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="projection"/> is <see langword="null"/>.</exception>
    /// <param name="content">The recipient content cache, or the shared store.</param>
    /// <param name="fetch">The authorized fetch door for missing prototype objects.</param>
    /// <param name="known">A definition already held by the recipient whose literal prototypes may satisfy matching pins.</param>
    /// <param name="fallbackKnown">A secondary definition held by the recipient whose literal prototypes may satisfy matching pins.</param>
    /// <param name="previousProjection">The projection <paramref name="known"/> was hydrated from, so sections the delta left untouched keep <paramref name="known"/>'s instances.</param>
    public static bool TryToDefinition(WorldProjectionDocument projection, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldDefinition? definition, out string reason, ContentAddressedStore? content = null, Func<ContentPin, byte[]?>? fetch = null, WorldDefinition? known = null, WorldDefinition? fallbackKnown = null, WorldProjectionDocument? previousProjection = null) {
        ArgumentNullException.ThrowIfNull(argument: projection);

        definition = null;
        var same = ((known is not null) && (previousProjection is not null));

        // Nullable annotations do not constrain collection elements on the JSON boundary.
        if ((projection.Kits is null) || projection.Kits.Any(predicate: static kit => (kit is null)) ||
            (projection.Haptics?.Any(predicate: static row => (row is null)) == true) ||
            (projection.KeyLights?.Rows?.Any(predicate: static row => (row is null)) == true) ||
            (projection.Highlights?.Any(predicate: static row => (row is null)) == true) ||
            (projection.Machines?.Any(predicate: static row => (row is null)) == true) ||
            (projection.SeatModes?.Any(predicate: static row => ((row is null) || string.IsNullOrWhiteSpace(value: row.Name) || (row.States.Count == 0) || row.States.Any(predicate: static state => ((state is null) || string.IsNullOrWhiteSpace(value: state.Name))) || !row.States.Any(predicate: state => string.Equals(a: state.Name, b: row.DefaultState, comparisonType: StringComparison.Ordinal)))) == true) ||
            ((projection.InputModes is { } projectedInputModes) && (
                (projectedInputModes.Global is null) ||
                projectedInputModes.Global.Any(predicate: static name => string.IsNullOrWhiteSpace(value: name)) ||
                (projectedInputModes.Families is null) ||
                projectedInputModes.Families.Any(predicate: family => (
                    (family is null) ||
                    (family.States is null) ||
                    family.States.Any(predicate: static state => ((state is null) || (state.Channels is null))) ||
                    ((family.SeatState is { } seatFamily) && (projection.SeatModes?.Any(predicate: row => string.Equals(a: row.Name, b: seatFamily, comparisonType: StringComparison.Ordinal)) != true)))))) ||
            (projection.InputEventsPerStep is < 1 or > ushort.MaxValue) ||
            ((projection.Navigation is { } navigation) && (
                (navigation.Domains?.Any(predicate: static row => (row is null)) == true) ||
                (navigation.AreaTypes?.Any(predicate: static row => (row is null)) == true) ||
                (navigation.Areas?.Any(predicate: static row => (row is null)) == true) ||
                (navigation.Profiles?.Any(predicate: static row => (row is null)) == true))) ||
            ((projection.Text is { } catalog) && ((catalog.Fonts is null) || catalog.Fonts.Any(predicate: static row => (row is null)))) ||
            (projection.BodyState?.Any(predicate: static row => ((row is null) || !CellName.TryParse(candidate: row.Name, name: out _, reason: out _) || !Enum.IsDefined(value: row.Kind))) == true) ||
            (projection.IdentityState?.Any(predicate: static row => ((row is null) || !CellName.TryParse(candidate: row.Name, name: out _, reason: out _) || !Enum.IsDefined(value: row.Kind))) == true) ||
            (projection.Observations?.Any(predicate: static row => ((row is null) || (row.Cells is null) || row.Cells.Any(predicate: static cell => (cell is null)))) == true)) {
            reason = "projection kits, machines, input modes, seat modes, body registers, navigation, fonts, observations and observed cells must be non-null well-formed rows.";

            return false;
        }
        if (((projection.BodyState?.Count ?? 0) + (projection.IdentityState?.Count ?? 0)) > 0) {
            if (((projection.BodyState?.Count ?? 0) + (projection.IdentityState?.Count ?? 0)) > StateCapacity.MaxBodySlots) {
                reason = $"projection declares more than {StateCapacity.MaxBodySlots} body and identity registers.";
                return false;
            }
            var seenRegisters = new HashSet<string>(comparer: StringComparer.Ordinal);
            foreach (var row in (projection.BodyState ?? [])) {
                if (!seenRegisters.Add(item: row.Name)) {
                    reason = $"projection declares duplicate body/identity register '{row.Name}'.";
                    return false;
                }
            }
            foreach (var row in (projection.IdentityState ?? [])) {
                if (!seenRegisters.Add(item: row.Name)) {
                    reason = $"projection declares duplicate body/identity register '{row.Name}'.";
                    return false;
                }
            }
        }

        IReadOnlyList<WorldPrototype>? prototypes;

        if (same && ReferenceEquals(objA: projection.Creations, objB: previousProjection!.Creations)) {
            prototypes = known!.CreationsRaw;
        } else if (!WorldProjectionContent.TryResolve(references: projection.Creations, store: (content ?? WorldProjectionContent.Shared),
            fetch: fetch, prototypes: out var resolvedPrototypes, reason: out reason, known: known, fallbackKnown: fallbackKnown)) {
            return false;
        } else {
            prototypes = resolvedPrototypes;
        }

        var reuseFields = (same && ReferenceEquals(objA: projection.FieldRegions, objB: previousProjection!.FieldRegions));
        var reuseBodyRegisters = (same &&
            ReferenceEquals(objA: projection.BodyState, objB: previousProjection!.BodyState) &&
            ReferenceEquals(objA: projection.IdentityState, objB: previousProjection.IdentityState));
        var reuseState = (reuseFields && reuseBodyRegisters &&
            ReferenceEquals(objA: projection.Observations, objB: previousProjection!.Observations) &&
            ReferenceEquals(objA: projection.Spaces, objB: previousProjection.Spaces));
        WorldStateSection? state;

        if (reuseState) {
            state = known!.StateRaw;
        } else {
            var builtState = WorldFieldsSection.ToStateSection(composite: (projection.FieldRegions ?? []));
            var fieldRowCount = (builtState.World?.Count ?? 0);

            if (projection.Observations is { Count: > 0 } observations) {
                var rows = new List<WorldStateRow>(capacity: (fieldRowCount + observations.Count));
                if (builtState.World is { } fieldRows) {
                    rows.AddRange(collection: fieldRows);
                }
                var prevObs = (reuseFields ? previousProjection?.Observations : null);
                var prevWorld = (reuseFields ? known?.StateRaw?.World : null);
                var canShareRows = ((prevObs is not null) && (prevWorld is not null) &&
                    (prevWorld.Count == (fieldRowCount + prevObs.Count)) && (prevObs.Count == observations.Count));

                for (var obsIndex = 0; (obsIndex < observations.Count); obsIndex++) {
                    var observed = observations[obsIndex];
                    if (canShareRows && ReferenceEquals(objA: observed, objB: prevObs![obsIndex])) {
                        rows.Add(item: prevWorld![fieldRowCount + obsIndex]);
                        continue;
                    }
                    if (!TryObservedRow(
                        observed: observed,
                        reason: out reason,
                        row: out var row
                    )) {
                        return false;
                    }

                    rows.Add(item: row);
                }

                builtState = (builtState with {
                    Spaces = projection.Spaces,
                    World = rows,
                });
            }

            var bodySlots = ((same && ReferenceEquals(objA: projection.BodyState, objB: previousProjection!.BodyState))
                ? known!.StateRaw?.Body
                : ((projection.BodyState is { Count: > 0 } projectedBody)
                    ? [.. projectedBody.Select(selector: static slot => slot.ToSlot())]
                    : null));
            var identitySlots = ((same && ReferenceEquals(objA: projection.IdentityState, objB: previousProjection!.IdentityState))
                ? known!.StateRaw?.Identity
                : ((projection.IdentityState is { Count: > 0 } projectedIdentity)
                    ? [.. projectedIdentity.Select(selector: static slot => slot.ToSlot())]
                    : null));

            if ((bodySlots is not null) || (identitySlots is not null)) {
                builtState = (builtState with {
                    Body = bodySlots,
                    Identity = identitySlots,
                });
            }

            state = builtState;
        }

        WorldKitsSection kitsSection;

        if (same && ReferenceEquals(objA: projection.Kits, objB: previousProjection!.Kits) && (projection.Assignment == previousProjection.Assignment) && (known!.KitsRaw is { } heldKits)) {
            kitsSection = heldKits;
        } else {
            var kits = new WorldKit[projection.Kits.Count];

            for (var index = 0; (index < kits.Length); index++) {
                var kit = projection.Kits[index];

                // An empty producer/action table is the honest hydration: this client never runs either, and the
                // authority that does never reads this document.
                kits[index] = new WorldKit(
                    Name: kit.Name,
                    BodyMotionProgram: kit.BodyMotionProgram,
                    Motion: kit.Motion,
                    Collider: kit.Collider,
                    BodyContact: kit.BodyContact,
                    PushCompliance: kit.PushCompliance
                );
            }

            kitsSection = new WorldKitsSection(
                Assignment: projection.Assignment,
                Rows: kits
            );
        }

        // A projection carries rows its authority already stood, so a row breaking instancing's rules is refused as the
        // validator refuses it, never stood or drawn (WorldPlacementInstances.Refusals).
        var placementsHeld = (same && ReferenceEquals(objA: projection.Placements, objB: previousProjection!.Placements) && ReferenceEquals(objA: projection.Creations, objB: previousProjection.Creations));

        if (!placementsHeld && (InstancingRefusal(placements: projection.Placements, prototypes: (prototypes ?? [])) is { } instancing)) {
            reason = instancing;

            return false;
        }

        var shadesUnchanged = (same && ReferenceEquals(objA: projection.Shades, objB: previousProjection!.Shades));
        var placementsSection = ((same && ReferenceEquals(objA: projection.Placements, objB: previousProjection!.Placements) && (known!.PlacementsRaw is { } heldPlacements))
            ? heldPlacements
            : new WorldPlacementsSection(Rows: projection.Placements));
        var looksSection = ((same && shadesUnchanged && ReferenceEquals(objA: projection.Looks, objB: previousProjection!.Looks) && (projection.LookAssignment == previousProjection.LookAssignment) && (known!.LooksRaw is { } heldLooks))
            ? heldLooks
            : new WorldLooksSection(
                Assignment: projection.LookAssignment,
                Rows: projection.Looks
            ));
        var renderRaw = ((same && shadesUnchanged && ReferenceEquals(objA: projection.Render, objB: previousProjection!.Render) && (known!.RenderRaw is { } heldRender))
            ? heldRender
            : projection.Render);
        var machinesRaw = ((same && ReferenceEquals(objA: projection.Machines, objB: previousProjection!.Machines))
            ? known!.MachinesRaw
            : ((projection.Machines is { Count: > 0 } projectedMachines)
                ? [.. projectedMachines.Select(selector: static machine => machine.ToMachine())]
                : null));
        var metadataSection = ((same && ReferenceEquals(objA: projection.Metadata, objB: previousProjection!.Metadata))
            ? known!.Metadata
            : ((projection.Metadata is { } metadata)
                ? new WorldMetadataSection(
                    Title: metadata.Title,
                    Description: metadata.Description
                )
                : null));

        var inputModes = ((same && ReferenceEquals(objA: projection.InputModes, objB: previousProjection!.InputModes))
            ? known!.InputModes
            : projection.InputModes?.ToInputModes());
        var inputHistory = ((same && (projection.InputEventsPerStep == previousProjection!.InputEventsPerStep))
            ? known!.InputHistory
            : ((projection.InputEventsPerStep is { } eventsPerStep)
                ? new WorldInputHistory(EventCapacity: Math.Max(val1: 256, val2: eventsPerStep), MaximumEventsPerStep: eventsPerStep)
                : null));

        var hydrated = new WorldDefinition(
            MotionRaw: projection.Motion,
            SpawnPointsRaw: projection.SpawnPoints,
            RenderRaw: renderRaw,
            ScreensRaw: projection.Screens,
            ScreenMaterialsRaw: projection.ScreenMaterials,
            CamerasRaw: projection.Cameras,
            PopulationRaw: projection.Population,
            PlayerDefaultsRaw: projection.PlayerDefaults,
            ChannelsRaw: projection.Channels,
            InputModes: inputModes,
            InputHistory: inputHistory,
            TargetRegistersRaw: (same ? known!.TargetRegistersRaw : []),
            BodyMotionProgramsRaw: (same ? known!.BodyMotionProgramsRaw : []),
            KitsRaw: kitsSection,
            DefaultSeatKitRaw: projection.DefaultSeatKit,
            AddonsRaw: (same ? known!.AddonsRaw : []),
            BindingOverlaysRaw: projection.BindingOverlays,
            StorageRaw: (same ? known!.StorageRaw : new WorldStorageDefaults()),
            CreationsRaw: prototypes,
            PlacementsRaw: placementsSection,
            SpeakersRaw: projection.Speakers,
            TunesRaw: projection.Tunes,
            PatchesRaw: projection.Patches,
            AudioRaw: projection.Audio,
            Music: projection.Music,
            CollisionRaw: projection.Collision,
            HostRaw: null,
            ViewsRaw: projection.Views,
            LooksRaw: looksSection,
            DynamicsRaw: projection.Dynamics,
            GrantsRaw: (same ? known!.GrantsRaw : []),
            HudRaw: projection.Hud,
            StateRaw: (same ? known!.StateRaw : state),
            InputHoldRaw: (same ? known!.InputHoldRaw : new WorldInputHoldAuthoring(
                CeilingSeconds: 0f,
                DefaultSeconds: 0f,
                EqualizeByDefault: false,
                LowerAfterSeconds: 0f,
                Participants: []
            )),
            Simulation: projection.Simulation,
            Interactions: projection.Interactions,
            References: projection.References,
            Destinations: projection.Destinations,
            Adjacencies: projection.Adjacencies,
            Metadata: metadataSection,
            TimelineRaw: projection.Timeline,
            HapticsRaw: projection.Haptics,
            KeyLightsRaw: projection.KeyLights,
            HighlightsRaw: projection.Highlights,
            SeatModesRaw: projection.SeatModes,
            NavigationRaw: projection.Navigation,
            Text: projection.Text,
            MachinesRaw: machinesRaw
        ) {
            DocumentId = projection.Provenance.DocumentId,
            ShadesRaw = (shadesUnchanged ? known!.StoredShades : projection.Shades),
        };

        if (same && !reuseState) {
            hydrated = hydrated.WithStateSection(state: state);
        }

        if (Uncarried(definition: hydrated) is { } uncarried) {
            reason = uncarried;

            return false;
        }

        var audioUnchanged = (same &&
            ReferenceEquals(objA: projection.Audio, objB: previousProjection!.Audio) &&
            ReferenceEquals(objA: projection.Speakers, objB: previousProjection.Speakers) &&
            ReferenceEquals(objA: projection.Tunes, objB: previousProjection.Tunes) &&
            ReferenceEquals(objA: projection.Patches, objB: previousProjection.Patches) &&
            ReferenceEquals(objA: projection.Music, objB: previousProjection.Music) &&
            ReferenceEquals(objA: projection.Hud, objB: previousProjection.Hud));

        if (!audioUnchanged && !WorldDefinitionValidator.TryValidateDeliveredAudio(definition: hydrated, reason: out reason)) {
            return false;
        }

        if (!WorldStateDocumentValues.TryResolve(
            definition: hydrated,
            reason: out reason,
            resolved: out var resolved
        )) {
            return false;
        }

        var inputUnchanged = (same &&
            ReferenceEquals(objA: projection.Channels, objB: previousProjection!.Channels) &&
            ReferenceEquals(objA: projection.InputModes, objB: previousProjection.InputModes) &&
            ReferenceEquals(objA: projection.SeatModes, objB: previousProjection.SeatModes) &&
            (projection.InputEventsPerStep == previousProjection.InputEventsPerStep));

        if (!inputUnchanged) {
            try {
                _ = WorldInputCatalog.For(definition: resolved);
            } catch (ArgumentException exception) {
                reason = $"projection input contract is invalid: {exception.Message}";

                return false;
            }
        }

        definition = resolved;
        if (!audioUnchanged || !ReferenceEquals(objA: projection.Text, objB: previousProjection!.Text)) {
            WorldContentIndex.Fetch(definition: resolved, fetch: fetch, held: content);
        }

        reason = string.Empty;

        return true;
    }

    // An observed row crosses as a state row of the cells the recipient was disclosed, each with the value-over-time
    // trait that governs it, so the recipient evaluates it as the authority does: no visibility, and no placeholder
    // cell, since a placeholder names no key and a withheld cell is simply absent. A slot's trait is its row's, since a
    // slot cell carries no trait of its own.
    private static bool TryObservedRow(WorldObservedRow observed, out WorldStateRow row, out string reason) {
        row = null!;

        if (!CellName.TryParse(
            candidate: observed.Name,
            name: out var name,
            reason: out var nameReason
        )) {
            reason = $"projection observation row '{observed.Name}' {nameReason}";

            return false;
        }

        if (!Enum.IsDefined(value: observed.Kind)) {
            reason = $"projection observation row '{observed.Name}' carries kind '{observed.Kind}', which is no cell kind";

            return false;
        }

        if (observed.Domain is not (StateDomain.Slot or StateDomain.Keys) ||
            (observed.Domain is StateDomain.Slot && observed.Capacity is not null) ||
            observed.Capacity is < 1 or > StateCapacity.MaxCellsPerRow) {
            reason = $"projection observation row '{observed.Name}' carries no valid slot/keyed storage shape and capacity";
            return false;
        }

        if ((observed.Min is { } min) && (observed.Max is { } max) && (min > max)) {
            reason = $"projection observation row '{observed.Name}' carries an envelope whose min {min} exceeds its max {max}";

            return false;
        }

        var cells = new List<StateCell>(capacity: observed.Cells.Count);
        WorldObservedCell? slotTrait = null;

        foreach (var cell in observed.Cells) {
            if (cell.Hidden) {
                continue;
            }

            var traits = ((((cell.Advance is null) ? 0 : 1) + ((cell.Cycle is null) ? 0 : 1)) + ((cell.Dynamics is null) ? 0 : 1));

            if (traits > 1) {
                reason = $"projection observation row '{observed.Name}' cell '{cell.Key}' carries {traits} value-over-time traits; a cell is governed by one";

                return false;
            }

            if ((traits == 1) && (observed.Kind is not (CellKind.Fixed or CellKind.Int))) {
                reason = $"projection observation row '{observed.Name}' cell '{cell.Key}' carries a value-over-time trait, which only a Fixed or Int row does";

                return false;
            }

            if ((cell.Clock is not null) && (traits == 0)) {
                reason = $"projection observation row '{observed.Name}' cell '{cell.Key}' carries a clock without the trait that reads it";

                return false;
            }

            if (!CellName.TryParse(
                candidate: cell.Key,
                name: out var key,
                reason: out var keyReason
            )) {
                reason = $"projection observation row '{observed.Name}' cell '{cell.Key}' {keyReason}";

                return false;
            }

            if (
                (observed.Kind == CellKind.Vector) &&
                (cell.Vector is null)
            ) {
                reason = $"projection observation row '{observed.Name}' cell '{cell.Key}' is a vector cell carrying no vector";

                return false;
            }

            var slot = (key == WorldStateRow.SlotKey);

            if (slot && (traits == 1)) {
                slotTrait = cell;
            }

            cells.Add(item: new StateCell(
                Advance: (slot
                    ? null
                    : cell.Advance),
                Clock: cell.Clock,
                Cycle: (slot
                    ? null
                    : cell.Cycle),
                Dynamics: (slot
                    ? null
                    : cell.Dynamics),
                Key: key,
                Observation: cell.Observation,
                Value: (observed.Kind switch {
                    CellKind.Text => CellValue.Text(value: cell.Text),
                    CellKind.Vector => CellValue.Vector(components: cell.Vector!.Memory),
                    _ => CellValue.FromNumber(
                        kind: observed.Kind,
                        raw: cell.Value
                    ),
                })
            ));
        }

        // A slot's trait is the row's default, which every other cell that carries none opts out of.
        if (slotTrait is not null) {
            for (var index = 0; (index < cells.Count); index++) {
                if ((cells[index].Key != WorldStateRow.SlotKey) && (cells[index] is { Advance: null, Cycle: null, Dynamics: null })) {
                    cells[index] = (cells[index] with { Behavior = StateCellBehavior.None });
                }
            }
        }

        row = new WorldStateRow(
            Advance: slotTrait?.Advance,
            Capacity: observed.Capacity,
            Cells: cells,
            Cycle: slotTrait?.Cycle,
            Domain: observed.Domain,
            Dynamics: slotTrait?.Dynamics,
            Kind: observed.Kind,
            Max: observed.Max,
            Min: observed.Min,
            Name: name,
            Space: observed.Space
        );
        reason = string.Empty;

        return true;
    }
}
/// <summary>A prototype's local name and the full content pin of its disclosed body.</summary>
/// <param name="Id">The name placements address in this projection.</param>
/// <param name="Content">The SHA-256 pin of the canonical document and mesh.</param>
public sealed record WorldPrototypeReference(DocumentIdentifier Id, string Content);
/// <summary>The content shared by prototypes, independently of their names in individual worlds.</summary>
/// <param name="Document">The disclosed creation document.</param>
/// <param name="Mesh">The disclosed mesh, when present.</param>
/// <param name="Lights">The creation's own lights (<see cref="WorldPrototype.Lights"/>), when present.</param>
/// <param name="Sockets">The creation's sockets (<see cref="WorldPrototype.Sockets"/>), when present: a seat's
/// construction tool targets them on every tier it is shown the creation at.</param>
/// <param name="Dig">The creation's dig facet (<see cref="WorldPrototype.Dig"/>), when present, for the same
/// targeting.</param>
public sealed record WorldPrototypeContent(
    CreationDocument Document,
    WorldPrototypeMesh? Mesh,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldRenderLight>? Lights = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldSocket>? Sockets = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] WorldPrototypeDig? Dig = null
);
/// <summary>Stores and resolves projection prototype bodies through the existing content-addressed store.</summary>
public static class WorldProjectionContent {
    private static readonly Lock StoreGate = new();

    private static ContentAddressedStore? ConfiguredStore;

    private static readonly Lazy<ContentAddressedStore> SharedStore = new(valueFactory: () => new ContentAddressedStore(
        retention: Retention,
        root: PuckUserDirectory.Resolve(name: "projections")));

    /// <summary>The bound the shared recipient cache is held to, least recently used out; an evicted body is fetched
    /// again through the authorized door.</summary>
    public static readonly CacheBound Retention = new(MaxBytes: (256L << 20), MaxEntries: 4096);

    /// <summary>The most bytes one prototype body read by pin may hold; a larger one reads as missing.</summary>
    public const int MaxPrototypeBytes = (32 << 20);

    /// <summary>The bound every authority's content together is held to: how many authorities' stores are kept, least
    /// recently used out and removed whole, and the bytes they hold between them.</summary>
    public static readonly CacheBound AuthorityRetention = new(MaxBytes: (1L << 30), MaxEntries: 16);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ContentAddressedStore> AuthorityStores = new(comparer: StringComparer.Ordinal);
    private static readonly System.Collections.Concurrent.ConcurrentBag<FileStream?> AuthorityHolds = [];

    /// <summary>Gets the process's one resolver of content by pin: the files its loaded worlds registered, then
    /// <see cref="Shared"/>. A document another process delivered has no directory, so its content is read here.</summary>
    public static ContentResolver Resolver { get; } = new(store: static () => Shared);

    /// <summary>Gets the store one authority's fetched content is kept in: a directory of its own beside
    /// <see cref="Shared"/>'s objects, named by a digest of the authority's identity and held to
    /// <see cref="Retention"/>. What an authority makes this process fetch evicts only that authority's own content,
    /// so no authority can push another's, or this process's own, out of the cache. The stores together are held to
    /// <see cref="AuthorityRetention"/>.</summary>
    /// <param name="authority">The authority's identity: the name this process authenticated it under.</param>
    /// <returns>The authority's store, the same instance for one identity.</returns>
    /// <exception cref="ArgumentException"><paramref name="authority"/> is <see langword="null"/>, empty or white
    /// space.</exception>
    public static ContentAddressedStore AuthorityStore(string authority) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: authority);

        return AuthorityStores.GetOrAdd(
            key: authority,
            valueFactory: static name => {
                var directory = Path.Combine(path1: Shared.Root, path2: "authorities");
                var root = Path.Combine(path1: directory, path2: IdentityKeyBuilder.HexOfText(text: name));
                var created = new ContentAddressedStore(retention: Retention, root: root);

                // The store is pinned for the life of this process, so no process's enforcement removes it; the least
                // recently used of the others go whole once the stores together pass their bound. The hold is never
                // released: the operating system drops it with the process.
                AuthorityHolds.Add(item: CacheRetention.HoldSet(setDirectory: root));
                _ = CacheRetention.EnforceSets(bound: AuthorityRetention, directory: directory, isEntry: static name => !name.EndsWith(value: ".lease", comparisonType: StringComparison.Ordinal));

                return created;
            }
        );
    }

    /// <summary>Gets the recipient cache shared across worlds and observation lifetimes.</summary>
    public static ContentAddressedStore Shared {
        get {
            lock (StoreGate) {
                return (ConfiguredStore ?? SharedStore.Value);
            }
        }
    }

    /// <summary>Chooses the process's immutable-content store before any default consumer opens it.</summary>
    /// <param name="store">The store the host or test process owns.</param>
    /// <exception cref="InvalidOperationException">A consumer has already opened or configured the store.</exception>
    public static void ConfigureShared(ContentAddressedStore store) {
        ArgumentNullException.ThrowIfNull(argument: store);
        lock (StoreGate) {
            if (SharedStore.IsValueCreated || (ConfiguredStore is not null)) {
                throw new InvalidOperationException(message: "Configure projection content before any consumer opens it.");
            }
            ConfiguredStore = store;
        }
    }
    private sealed class DerivedPrototype {
        public ContentPin Pin { get; init; }
        public string Text { get; init; } = string.Empty;
        public ContentAddressedStore? Store;
    }

    private static readonly CodeDerivedTable<WorldPrototype, DerivedPrototype> DerivedPrototypes = new();
    private static readonly WorldDocumentDerivedTable<Dictionary<ContentPin, WorldPrototype>> KnownPrototypes = new();

    /// <summary>Gets the content pin of a disclosed prototype's canonical document and mesh.</summary>
    /// <param name="prototype">The prototype.</param>
    /// <returns>Its content pin.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="prototype"/> is <see langword="null"/>.</exception>
    public static ContentPin PinOf(WorldPrototype prototype) {
        ArgumentNullException.ThrowIfNull(argument: prototype);

        return DerivedOf(prototype: prototype, serialized: out _).Pin;
    }

    private static DerivedPrototype DerivedOf(WorldPrototype prototype, out byte[]? serialized) {
        if (DerivedPrototypes.TryGetValue(key: prototype, value: out var cached)) {
            serialized = null;

            return cached;
        }

        serialized = Serialize(prototype: prototype);
        var pin = ContentPin.Compute(content: serialized);
        var created = new DerivedPrototype {
            Pin = pin,
            Text = pin.ToString(),
        };

        DerivedPrototypes.AddOrUpdate(key: prototype, value: created);

        return created;
    }

    private static Dictionary<ContentPin, WorldPrototype> KnownOf(WorldDefinition definition) => KnownPrototypes.GetValue(
        definition: definition,
        derive: static candidate => {
            var table = new Dictionary<ContentPin, WorldPrototype>();

            foreach (var prototype in candidate.Creations) {
                if ((prototype is null) || WorldStateDocumentValues.HasReference(graph: prototype)) {
                    continue;
                }

                var derived = DerivedOf(prototype: prototype, serialized: out _);

                _ = table.TryAdd(key: derived.Pin, value: prototype);
            }

            return table;
        }
    );

    private static bool TryKnownPrototype(ContentPin pin, WorldDefinition? known, WorldDefinition? fallbackKnown, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldPrototype? prototype) {
        if ((known is not null) && KnownOf(definition: known).TryGetValue(key: pin, value: out prototype)) {
            return true;
        }
        if ((fallbackKnown is not null) && !ReferenceEquals(objA: fallbackKnown, objB: known) && KnownOf(definition: fallbackKnown).TryGetValue(key: pin, value: out prototype)) {
            return true;
        }

        prototype = null;

        return false;
    }

    /// <summary>Serializes exactly the disclosed prototype body, without its world-local name.</summary>
    /// <param name="prototype">The flattened prototype.</param>
    /// <returns>Its compact canonical bytes.</returns>
    public static byte[] Serialize(WorldPrototype prototype) => CanonicalJsonDocument.SerializeCompact(
        value: new WorldPrototypeContent(Document: prototype.Document, Mesh: prototype.Mesh, Lights: prototype.Lights, Sockets: prototype.Sockets, Dig: prototype.Dig),
        jsonTypeInfo: WorldJsonContext.Default.WorldPrototypeContent);
    /// <summary>Stores a flattened prototype and returns its reference.</summary>
    /// <param name="prototype">The disclosed prototype.</param>
    /// <param name="store">The content store.</param>
    /// <returns>The name and content pin.</returns>
    public static WorldPrototypeReference Put(WorldPrototype prototype, ContentAddressedStore store) {
        ArgumentNullException.ThrowIfNull(argument: prototype);
        ArgumentNullException.ThrowIfNull(argument: store);

        var derived = DerivedOf(prototype: prototype, serialized: out var serialized);

        if (!ReferenceEquals(objA: Volatile.Read(location: ref derived.Store), objB: store) || !store.Contains(pin: derived.Pin)) {
            _ = store.Put(content: (serialized ?? Serialize(prototype: prototype)));
            Volatile.Write(location: ref derived.Store, value: store);
        }

        return new WorldPrototypeReference(Id: prototype.Id, Content: derived.Text);
    }
    /// <summary>Resolves references from the recipient's cache, fetching only missing objects and verifying their pins.</summary>
    /// <param name="references">The references delivered by the authority.</param>
    /// <param name="store">The recipient cache.</param>
    /// <param name="fetch">The authorized fetch door, or null when all objects must already be held.</param>
    /// <param name="prototypes">The hydrated prototypes on success.</param>
    /// <param name="reason">The refusal on failure.</param>
    /// <param name="known">A definition already held by the recipient whose literal prototypes may satisfy matching pins.</param>
    /// <param name="fallbackKnown">A secondary definition held by the recipient whose literal prototypes may satisfy matching pins.</param>
    /// <returns>Whether every reference resolved.</returns>
    public static bool TryResolve(IReadOnlyList<WorldPrototypeReference> references, ContentAddressedStore store,
        Func<ContentPin, byte[]?>? fetch, out IReadOnlyList<WorldPrototype> prototypes, out string reason, WorldDefinition? known = null, WorldDefinition? fallbackKnown = null) {
        var result = new List<WorldPrototype>();

        prototypes = [];
        reason = "projection prototype content is missing, malformed or does not match its pin.";
        if (references is null) { return false; }
        foreach (var reference in references) {
            if ((reference is null) || !ContentPin.TryParse(text: reference.Content, pin: out var pin)) { return false; }

            if (TryKnownPrototype(pin: pin, known: known, fallbackKnown: fallbackKnown, prototype: out var local)) {
                var reused = ((local.Id == reference.Id)
                    ? local
                    : new WorldPrototype(Id: reference.Id, Document: local.Document, Mesh: local.Mesh, Lights: local.Lights, Sockets: local.Sockets, Dig: local.Dig));

                if (!ReferenceEquals(objA: reused, objB: local)) {
                    DerivedPrototypes.AddOrUpdate(
                        key: reused,
                        value: new DerivedPrototype {
                            Pin = pin,
                            Text = pin.ToString(),
                        }
                    );
                }
                result.Add(item: reused);
                continue;
            }

            // A fetched body is parsed before it is stored, so bytes that are no prototype never enter the store; a
            // body the store already held is parsed after the read.
            WorldPrototypeContent? body = null;

            if (!Resolver.TryRead(
                admit: arrived => TryParse(bytes: arrived.Span, body: out body),
                content: out var bytes,
                fetch: fetch,
                held: store,
                maximumBytes: MaxPrototypeBytes,
                pin: pin
            ) || ((body is null) && !TryParse(bytes: bytes.Span, body: out body))) {
                return false;
            }
            var hydrated = new WorldPrototype(Id: reference.Id, Document: body!.Document, Mesh: body.Mesh, Lights: body.Lights, Sockets: body.Sockets, Dig: body.Dig);
            DerivedPrototypes.AddOrUpdate(
                key: hydrated,
                value: new DerivedPrototype {
                    Pin = pin,
                    Store = store,
                    Text = pin.ToString(),
                }
            );
            result.Add(item: hydrated);
        }
        prototypes = result;
        reason = string.Empty;
        return true;
    }

    private static bool TryParse(ReadOnlySpan<byte> bytes, out WorldPrototypeContent? body) {
        try {
            body = JsonSerializer.Deserialize(utf8Json: bytes, jsonTypeInfo: WorldJsonContext.Untrusted.WorldPrototypeContent);
        } catch (Exception exception) when (WorldJsonPayload.IsParseFailure(exception: exception)) {
            body = null;
        }

        if (body?.Document is null) { body = null; }

        return (body is not null);
    }
}
