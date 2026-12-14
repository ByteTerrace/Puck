using Puck.Abstractions.Documents;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Puck.Text;
using Puck.World.Protocol;
using RuleGroupDeclaration = Puck.State.Rules.RuleGroupDeclaration;

namespace Puck.World;

/// <summary>
/// The definition of this world — the aggregate describing what the world is, distinct from the live session state that
/// plays in it. It gathers named spawn points (<see cref="SpawnPoints"/>), motion defaults (<see cref="Motion"/>), and
/// render-lever defaults and quality presets (<see cref="Render"/>). Every consumer takes it by construction.
/// </summary>
/// <remarks>These serialization-friendly records are populated from world documents. A document declares only what it
/// wants to state — every section below is optional. Each section's primary-constructor parameter carries the "Raw"
/// suffix, and its property carries the section's true JSON key; the resolved, non-nullable property of the section's
/// plain name is what every consumer reads, and states the section's ABSENT semantics on its own summary.
/// <c>with</c>-expressions that replace a live section (the mutation-compose pipeline) target the "Raw" parameter name.
/// <para>Every stored member's property notes the part it reads (<see cref="WorldDocumentReads"/>), so a compiled
/// product built inside a recording learns exactly which parts it was built from, and
/// <see cref="WorldDocumentInputs.Changed"/> compares two documents part by part. A member added without such a
/// property fails the read table's check at the first build.</para>
/// <para>The named static instance a resolved section/table type carries states which shape it is: <c>Absent</c> is a
/// section's own "the author declared nothing" resolution, semantically inert (off, zeroed, no presentation).
/// <c>Empty</c> is the identity element on a compiled table, mask, or collection type (zero rows, zero bits) — the
/// composition seed a builder starts folding into, not a section's resolved-absence value. <c>Default</c> is a
/// chosen, non-inert baseline for a section that has no "off" state of its own (a tuning row, a distribution). A
/// section whose own closed vocabulary already reserves a named "none" member (<see cref="WorldStorageDefaults.None"/>)
/// uses that member directly rather than one of the three generic names.</para></remarks>
public sealed partial record WorldDefinition(
    WorldMotionDefaults? MotionRaw = null,
    IReadOnlyList<WorldSpawnPoint>? SpawnPointsRaw = null,
    WorldRenderDefaults? RenderRaw = null,
    IReadOnlyList<WorldScreen>? ScreensRaw = null,
    IReadOnlyList<WorldScreenMaterial>? ScreenMaterialsRaw = null,
    IReadOnlyList<WorldCamera>? CamerasRaw = null,
    WorldBodiesDefaults? PopulationRaw = null,
    WorldPlayerDefaults? PlayerDefaultsRaw = null,
    IReadOnlyList<WorldChannel>? ChannelsRaw = null,
    WorldInputModes? InputModes = null,
    WorldInputHistory? InputHistory = null,
    IReadOnlyList<WorldInputPattern>? InputPatterns = null,
    IReadOnlyList<WorldTargetRegister>? TargetRegistersRaw = null,
    IReadOnlyList<BodyMotionProgram>? BodyMotionProgramsRaw = null,
    WorldKitsSection? KitsRaw = null,
    string? DefaultSeatKitRaw = null,
    IReadOnlyList<WorldAddonRow>? AddonsRaw = null,
    IReadOnlyList<WorldBindingOverlay>? BindingOverlaysRaw = null,
    WorldStorageDefaults? StorageRaw = null,
    IReadOnlyList<WorldPrototype>? CreationsRaw = null,
    WorldPlacementsSection? PlacementsRaw = null,
    IReadOnlyList<WorldSpeaker>? SpeakersRaw = null,
    IReadOnlyList<WorldTune>? TunesRaw = null,
    IReadOnlyList<WorldPatch>? PatchesRaw = null,
    WorldAudioDefaults? AudioRaw = null,
    WorldCollision? CollisionRaw = null,
    WorldGravity? GravityRaw = null,
    WorldHostDefaults? HostRaw = null,
    WorldViewDefaults? ViewsRaw = null,
    WorldLooksSection? LooksRaw = null,
    IReadOnlyList<DynamicsRow>? DynamicsRaw = null,
    IReadOnlyList<WorldGrant>? GrantsRaw = null,
    WorldHudSection? HudRaw = null,
    WorldIconographySection? IconsRaw = null,
    WorldInterfaceSection? InterfaceRaw = null,
    WorldStateSection? StateRaw = null,
    WorldInputHoldAuthoring? InputHoldRaw = null,
    WorldThemeSection? ThemeRaw = null,
    IReadOnlyList<WorldMarkerRow>? MarkersRaw = null,
    IReadOnlyList<WorldHapticRow>? HapticsRaw = null,
    WorldKeyLightSection? KeyLightsRaw = null,
    IReadOnlyList<WorldHighlightRow>? HighlightsRaw = null,
    IReadOnlyList<WorldRule>? Rules = null,
    WorldIdentityDefinition? Identity = null,
    WorldGroupsSection? Groups = null,
    WorldPropertyRegistrySection? Properties = null,
    WorldInteractionsSection? Interactions = null,
    WorldGenerationDefaults? Generation = null,
    IReadOnlyList<GeneratorRow>? Generators = null,
    IReadOnlyList<WorldReference>? References = null,
    WorldPortalsSection? Portals = null,
    WorldSimulationDefaults? Simulation = null,
    IReadOnlyList<WorldDestination>? Destinations = null,
    IReadOnlyList<WorldAdmissionEntry>? Admission = null,
    IReadOnlyList<WorldAdjacency>? Adjacencies = null,
    TextFontCatalogDefinition? Text = null,
    WorldMetadataSection? Metadata = null,
    WorldUpdateDefaults? Update = null,
    IReadOnlyList<WorldMusicRow>? Music = null,
    IReadOnlyList<WorldSeatModeFamily>? SeatModesRaw = null,
    IReadOnlyList<WorldProbe>? ProbesRaw = null,
    WorldCapturesSection? Captures = null,
    WorldScheduleSection? Schedule = null,
    IReadOnlyList<WorldCurveRow>? CurvesRaw = null,
    WorldNavigationSection? NavigationRaw = null,
    IReadOnlyList<PatternRow>? PatternsRaw = null,
    IReadOnlyList<TableRow>? Tables = null,
    WorldSearchSection? SearchRaw = null,
    IReadOnlyList<WorldMachine>? MachinesRaw = null,
    IReadOnlyList<RuleGroupDeclaration>? RuleGroupsRaw = null,
    IReadOnlyList<CellSetRow>? SetsRaw = null,
    IReadOnlyList<WorldAim>? AimsRaw = null,
    IReadOnlyList<WorldMarks>? MarksRaw = null,
    WorldTimelineSection? TimelineRaw = null,
    IReadOnlyList<WorldConsoleCommand>? CommandsRaw = null,
    IReadOnlyList<WorldScopedReplay>? ReplaysRaw = null,
    IReadOnlyList<WorldRole>? RolesRaw = null,
    IReadOnlyList<WorldSeatProgram>? SeatProgramsRaw = null,
    IReadOnlyList<WorldRoute>? RoutesRaw = null
) {
    /// <summary>The locomotion speeds a stand-in with no seated profile advances on; absent, stand-ins barely move.</summary>
    [JsonPropertyName("motion"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldMotionDefaults? MotionRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Motion); return field; } init; } = MotionRaw;
    /// <summary>The named spawn poses seats and population policies place bodies at; absent, one implicit point at the world origin is declared.</summary>
    [JsonPropertyName("spawnPoints"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldSpawnPoint>? SpawnPointsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.SpawnPoints); return field; } init; } = SpawnPointsRaw;
    /// <summary>The render levers the world boots with and its quality presets; absent, every lever is inert and no preset is offered.</summary>
    [JsonPropertyName("render"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldRenderDefaults? RenderRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Render); return field; } init; } = RenderRaw;
    /// <summary>The diegetic screens standing in the world, each showing a machine, a view or a picture.</summary>
    [JsonPropertyName("screens"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldScreen>? ScreensRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Screens); return field; } init; } = ScreensRaw;
    /// <summary>The screen materials screens and creation faces name; absent, every screen draws its picture untreated.</summary>
    [JsonPropertyName("screenMaterials"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldScreenMaterial>? ScreenMaterialsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.ScreenMaterials); return field; } init; } = ScreenMaterialsRaw;
    /// <summary>The placeable cameras a view screen renders the world from.</summary>
    [JsonPropertyName("cameras"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldCamera>? CamerasRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Cameras); return field; } init; } = CamerasRaw;
    /// <summary>The census: how many local seats, network players and simulated bodies the world holds, and how they are placed and varied.</summary>
    [JsonPropertyName("bodies"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldBodiesDefaults? PopulationRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Bodies); return field; } init; } = PopulationRaw;
    /// <summary>The player-profile seed palette and picker tuning a new seat starts from.</summary>
    [JsonPropertyName("seatDefaults"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldPlayerDefaults? PlayerDefaultsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.SeatDefaults); return field; } init; } = PlayerDefaultsRaw;
    /// <summary>The world's input channels, the movement and action set every binding and kit names; the engine declares none of its own.</summary>
    [JsonPropertyName("channels"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldChannel>? ChannelsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Channels); return field; } init; } = ChannelsRaw;
    /// <summary>The input families a seat switches between and which of them may hold at once.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldInputModes? InputModes { get { WorldDocumentReads.Note(input: WorldDocumentInput.InputModes); return field; } init; } = InputModes;
    /// <summary>How much input each owner retains and how late an input may arrive and still count.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldInputHistory? InputHistory { get { WorldDocumentReads.Note(input: WorldDocumentInput.InputHistory); return field; } init; } = InputHistory;
    /// <summary>Named input patterns (taps, holds, chords, sequences) that match over each owner's recent input.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldInputPattern>? InputPatterns { get { WorldDocumentReads.Note(input: WorldDocumentInput.InputPatterns); return field; } init; } = InputPatterns;
    /// <summary>The named per-body target registers and the envelopes a designation into them must stay within.</summary>
    [JsonPropertyName("targetRegisters"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldTargetRegister>? TargetRegistersRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.TargetRegisters); return field; } init; } = TargetRegistersRaw;
    /// <summary>The fixed-phase body motion programs kits select by name.</summary>
    [JsonPropertyName("bodyMotionPrograms"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<BodyMotionProgram>? BodyMotionProgramsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.BodyMotionPrograms); return field; } init; } = BodyMotionProgramsRaw;
    private readonly WorldKitsSection? m_kits = KitsRaw;
    /// <summary>The locomotion kits bodies are built from, and the policy that deals them to bodies.</summary>
    [JsonPropertyName("kits"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldKitsSection? KitsRaw { get { WorldDocumentReads.Note(inputs: WorldDocumentInputs.Kits); return m_kits; } init => m_kits = value; }
    /// <summary>The kit every seat body is built from; absent, the sole declared kit when exactly one is declared.</summary>
    [DocumentText("a kit in the composed world")]
    [JsonPropertyName("defaultSeatKit"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DefaultSeatKitRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.DefaultSeatKit); return field; } init; } = DefaultSeatKitRaw;
    /// <summary>The addon modules the world mounts, each pinned by its content hash.</summary>
    [JsonPropertyName("addons"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldAddonRow>? AddonsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Addons); return field; } init; } = AddonsRaw;
    /// <summary>Per-world overlays on the standard input bindings.</summary>
    [JsonPropertyName("bindingOverlays"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldBindingOverlay>? BindingOverlaysRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.BindingOverlays); return field; } init; } = BindingOverlaysRaw;
    /// <summary>Where the world keeps durable identity and saves; absent, identity is declined.</summary>
    [JsonPropertyName("storage"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldStorageDefaults? StorageRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Storage); return field; } init; } = StorageRaw;
    /// <summary>The creations the world can place, each a shape a placement row instantiates.</summary>
    [JsonPropertyName("prototypes"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldPrototype>? CreationsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Prototypes); return field; } init; } = CreationsRaw;
    private readonly WorldPlacementsSection? m_placements = PlacementsRaw;
    /// <summary>The placed creation instances and the policy for growing and moving them live. An authored document's
    /// instanced rows stand once an instance before any reader meets them (<see cref="WorldPlacementInstances.TryStand"/>,
    /// run by the authored parse).</summary>
    [JsonPropertyName("placements"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldPlacementsSection? PlacementsRaw { get { WorldDocumentReads.Note(inputs: WorldDocumentInputs.Placements); return m_placements; } init => m_placements = value; }
    /// <summary>The placeable speakers sound plays from.</summary>
    [JsonPropertyName("speakers"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldSpeaker>? SpeakersRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Speakers); return field; } init; } = SpeakersRaw;
    /// <summary>The tunes the world can play.</summary>
    [JsonPropertyName("tunes"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldTune>? TunesRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Tunes); return field; } init; } = TunesRaw;
    /// <summary>The synthesizer patches tunes and cues play through.</summary>
    [JsonPropertyName("patches"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldPatch>? PatchesRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Patches); return field; } init; } = PatchesRaw;
    /// <summary>The audio host settings; absent, the world is silent.</summary>
    [JsonPropertyName("audio"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldAudioDefaults? AudioRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Audio); return field; } init; } = AudioRaw;
    /// <summary>The contact solver's tuning: skin, iterations, slope limit and which contact each body uses. A world with bodies must author it.</summary>
    [JsonPropertyName("collision"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldCollision? CollisionRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Collision); return field; } init; } = CollisionRaw;
    /// <summary>The gravitational field bodies fall in.</summary>
    [JsonPropertyName("gravity"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldGravity? GravityRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Gravity); return field; } init; } = GravityRaw;
    /// <summary>How the world presents itself when it boots windowed; absent, it presents nothing.</summary>
    [JsonPropertyName("host"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldHostDefaults? HostRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Host); return field; } init; } = HostRaw;
    private readonly WorldViewDefaults? m_views = ViewsRaw;
    /// <summary>How the window is composed into views for the seats. A world with bodies must author it.</summary>
    [JsonPropertyName("views"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldViewDefaults? ViewsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Views); return m_views; } init => m_views = value; }
    internal int? ViewNestingInput {
        get {
            WorldDocumentReads.Note(WorldDocumentInput.ViewNesting);
            return m_views?.NestingDepthRaw;
        }
    }
    private readonly WorldLooksSection? m_looks = LooksRaw;
    /// <summary>The appearances bodies wear, and the policy that deals them to bodies.</summary>
    [JsonPropertyName("looks"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldLooksSection? LooksRaw { get { WorldDocumentReads.Note(inputs: WorldDocumentInputs.Looks); return m_looks; } init => m_looks = value; }
    /// <summary>Named second-order follower rows (spring, damping, response) that looks, camera booms, kits and state cells name to ease toward a target.</summary>
    [JsonPropertyName("dynamics"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<DynamicsRow>? DynamicsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Dynamics); return field; } init; } = DynamicsRaw;
    /// <summary>Grant rows that add to the permissions the world starts with.</summary>
    [JsonPropertyName("grants"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldGrant>? GrantsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Grants); return field; } init; } = GrantsRaw;
    /// <summary>The heads-up display: whether it shows, its cursor and its panels.</summary>
    [JsonPropertyName("hud"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldHudSection? HudRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Hud); return field; } init; } = HudRaw;
    /// <summary>The icon repertoire the HUD and bindings draw from.</summary>
    [JsonPropertyName("icons"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldIconographySection? IconsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Icons); return field; } init; } = IconsRaw;
    /// <summary>The interface surfaces: retained UI trees a host lays out for each reader.</summary>
    [JsonPropertyName("interface"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldInterfaceSection? InterfaceRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Interface); return field; } init; } = InterfaceRaw;
    private readonly WorldStateSection? m_state = StateRaw;
    /// <summary>The world's state: its rows and cells, body and identity state, lattices, spaces, enums, families, records and pools.</summary>
    [JsonPropertyName("state"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldStateSection? StateRaw { get { WorldDocumentReads.Note(inputs: WorldDocumentInputs.State); return m_state; } init => m_state = value; }
    /// <summary>How long a participant's input may be held, by default and per participant; absent, nothing is held.</summary>
    [JsonPropertyName("inputHold"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldInputHoldAuthoring? InputHoldRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.InputHold); return field; } init; } = InputHoldRaw;
    /// <summary>The colors, type and spacing the world's interface uses; absent, the engine's neutral theme.</summary>
    [JsonPropertyName("theme"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldThemeSection? ThemeRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Theme); return field; } init; } = ThemeRaw;
    /// <summary>Marker rows: icon chips, and optional rings, the world shows over the rows they follow.</summary>
    [JsonPropertyName("markers"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldMarkerRow>? MarkersRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Markers); return field; } init; } = MarkersRaw;
    /// <summary>Haptic pulses a pad plays when the world names them.</summary>
    [JsonPropertyName("haptics"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldHapticRow>? HapticsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Haptics); return field; } init; } = HapticsRaw;
    /// <summary>What a seat's keyboard lamps show.</summary>
    [JsonPropertyName("keyLights"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldKeyLightSection? KeyLightsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.KeyLights); return field; } init; } = KeyLightsRaw;
    /// <summary>Runs of presented frames the host keeps when the world names them.</summary>
    [JsonPropertyName("highlights"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldHighlightRow>? HighlightsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Highlights); return field; } init; } = HighlightsRaw;
    /// <summary>The rules that react to the world's state and write it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldRule>? Rules { get { WorldDocumentReads.Note(input: WorldDocumentInput.Rules); return field; } init; } = Rules;
    /// <summary>The authored identity that seeds an owned world's player.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldIdentityDefinition? Identity { get { WorldDocumentReads.Note(input: WorldDocumentInput.Identity); return field; } init; } = Identity;
    /// <summary>Group kinds and the groups and memberships the world starts with.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldGroupsSection? Groups { get { WorldDocumentReads.Note(input: WorldDocumentInput.Groups); return field; } init; } = Groups;
    /// <summary>The vocabulary of property names the world's carriers and interactions may use.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldPropertyRegistrySection? Properties { get { WorldDocumentReads.Note(input: WorldDocumentInput.Properties); return field; } init; } = Properties;
    /// <summary>The property interactions: what happens when one thing with a property meets another.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldInteractionsSection? Interactions { get { WorldDocumentReads.Note(input: WorldDocumentInput.Interactions); return field; } init; } = Interactions;
    /// <summary>The world seed, one value that rerolls every random draw in the document at once.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldGenerationDefaults? Generation { get { WorldDocumentReads.Note(input: WorldDocumentInput.Generation); return field; } init; } = Generation;
    /// <summary>Named random sources draw sites reference, so several sites can share one table while drawing independent sequences.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<GeneratorRow>? Generators { get { WorldDocumentReads.Note(input: WorldDocumentInput.Generators); return field; } init; } = Generators;
    /// <summary>Other worlds this world names, which its portals and destinations resolve against.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldReference>? References { get { WorldDocumentReads.Note(input: WorldDocumentInput.References); return field; } init; } = References;
    /// <summary>The portals that join this world to the worlds its references name.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldPortalsSection? Portals { get { WorldDocumentReads.Note(input: WorldDocumentInput.Portals); return field; } init; } = Portals;
    /// <summary>The simulation rate: how many fixed steps the authority advances each second.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldSimulationDefaults? Simulation { get { WorldDocumentReads.Note(input: WorldDocumentInput.Simulation); return field; } init; } = Simulation;
    /// <summary>How an instance of a referenced world is chosen or minted when a player travels to it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldDestination>? Destinations { get { WorldDocumentReads.Note(input: WorldDocumentInput.Destinations); return field; } init; } = Destinations;
    /// <summary>The keys trusted to admit remote peers; absent, no remote peer is admitted.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldAdmissionEntry>? Admission { get { WorldDocumentReads.Note(input: WorldDocumentInput.Admission); return field; } init; } = Admission;
    /// <summary>The neighbouring worlds this one borders, edge by edge, and the overlap the seam between them keeps.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldAdjacency>? Adjacencies { get { WorldDocumentReads.Note(input: WorldDocumentInput.Adjacencies); return field; } init; } = Adjacencies;
    /// <summary>The fonts the world's text surfaces can use.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TextFontCatalogDefinition? Text { get { WorldDocumentReads.Note(input: WorldDocumentInput.Text); return field; } init; } = Text;
    /// <summary>Facts about the world for its readers, such as its credited authors.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldMetadataSection? Metadata { get { WorldDocumentReads.Note(input: WorldDocumentInput.Metadata); return field; } init; } = Metadata;
    /// <summary>The world's self-update settings.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldUpdateDefaults? Update { get { WorldDocumentReads.Note(input: WorldDocumentInput.Update); return field; } init; } = Update;
    /// <summary>The music scores the world can play, each pinned by its content hash.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldMusicRow>? Music { get { WorldDocumentReads.Note(input: WorldDocumentInput.Music); return field; } init; } = Music;
    /// <summary>Per-seat mode families (such as a camera or build mode) a seat switches between.</summary>
    [JsonPropertyName("seatModes"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldSeatModeFamily>? SeatModesRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.SeatModes); return field; } init; } = SeatModesRaw;
    /// <summary>Probes that read live hardware or a recorded track at a bounded rate and route their channels into the world.</summary>
    [JsonPropertyName("probes"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldProbe>? ProbesRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Probes); return field; } init; } = ProbesRaw;
    /// <summary>Captures the world schedules of itself, and the directory they are written to.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldCapturesSection? Captures { get { WorldDocumentReads.Note(input: WorldDocumentInput.Captures); return field; } init; } = Captures;
    /// <summary>Commands submitted at scheduled ticks, and the tick the world writes its state export at.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldScheduleSection? Schedule { get { WorldDocumentReads.Note(input: WorldDocumentInput.Schedule); return field; } init; } = Schedule;
    /// <summary>Named splines a camera path or a body's curve-follow target follows.</summary>
    [JsonPropertyName("curves"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldCurveRow>? CurvesRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Curves); return field; } init; } = CurvesRaw;
    /// <summary>The surfaces, free volumes and live media bodies find routes through.</summary>
    [JsonPropertyName("navigation"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldNavigationSection? NavigationRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Navigation); return field; } init; } = NavigationRaw;
    /// <summary>The pattern-language table rules match over the world's topology.</summary>
    [JsonPropertyName("patterns"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<PatternRow>? PatternsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Patterns); return field; } init; } = PatternsRaw;
    /// <summary>Static lookup tables rules read by name, each pinned by its content hash.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<TableRow>? Tables { get { WorldDocumentReads.Note(input: WorldDocumentInput.Tables); return field; } init; } = Tables;
    /// <summary>Search jobs that ask what a board would be, by trying each token at every other cell under the world's rules.</summary>
    [JsonPropertyName("search"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldSearchSection? SearchRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Search); return field; } init; } = SearchRaw;
    /// <summary>The emulated machines the world runs, each named so a screen can show it; absent, no machine runs.</summary>
    [JsonPropertyName("machines"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldMachine>? MachinesRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Machines); return field; } init; } = MachinesRaw;
    /// <summary>Rule groups that claim rules and run them together, to a fixpoint or in stages; absent, every rule runs on its own.</summary>
    [JsonPropertyName("ruleGroups"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<RuleGroupDeclaration>? RuleGroupsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.RuleGroups); return field; } init; } = RuleGroupsRaw;
    /// <summary>Named cell sets a rule addresses as one.</summary>
    [JsonPropertyName("sets"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CellSetRow>? SetsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Sets); return field; } init; } = SetsRaw;
    /// <summary>What each body's aim meets and where a creation would rest there (<see cref="WorldAim"/>).</summary>
    [JsonPropertyName("aims"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldAim>? AimsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Aims); return field; } init; } = AimsRaw;
    /// <summary>What a seat's view draws over the world for its own body (<see cref="WorldMarks"/>).</summary>
    [JsonPropertyName("marks"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldMarks>? MarksRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Marks); return field; } init; } = MarksRaw;
    /// <summary>The world's named presentation clocks.</summary>
    [JsonPropertyName("timeline"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldTimelineSection? TimelineRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Timeline); return field; } init; } = TimelineRaw;
    /// <summary>Console commands the world builds from existing verbs.</summary>
    [JsonPropertyName("commands"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldConsoleCommand>? CommandsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Commands); return field; } init; } = CommandsRaw;
    /// <summary>Authored input programs, each with the part of the world its replay restores and compares.</summary>
    [JsonPropertyName("replays"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldScopedReplay>? ReplaysRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Replays); return field; } init; } = ReplaysRaw;
    /// <summary>The companion roles the world offers; absent, every companion is refused.</summary>
    [JsonPropertyName("roles"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldRole>? RolesRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Roles); return field; } init; } = RolesRaw;
    /// <summary>How a seat's controls are worked to carry its body along a route, the way a player at a pad works them.</summary>
    [JsonPropertyName("seatPrograms"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldSeatProgram>? SeatProgramsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.SeatPrograms); return field; } init; } = SeatProgramsRaw;
    /// <summary>Routes a seat plays through the world, step by step.</summary>
    [JsonPropertyName("routes"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldRoute>? RoutesRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.Routes); return field; } init; } = RoutesRaw;

    private readonly IReadOnlyDictionary<string, Puck.SignedDistance.SdfShadeDefinition>? m_storedShades;

    /// <summary>Gets or initializes the world's shade programs, each under its computed identity: read, the table a
    /// document carried, which resolves the uses that name a program by key; written, every program this definition's
    /// uses name (<see cref="WorldShadeTable.Of"/>), so a row no use names is never written and a use that holds its
    /// program carries it. ABSENT when nothing uses a program.</summary>
    [JsonPropertyName("shades"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, Puck.SignedDistance.SdfShadeDefinition>? ShadesRaw {
        get { WorldDocumentReads.Note(input: WorldDocumentInput.Shades); return WorldShadeTable.Of(definition: this); }
        init => m_storedShades = value;
    }
    // The placements section as the container of its rows, for the caches keyed by it that read its rows alone: a
    // read notes the rows, so a policy edit leaves what those caches feed alone.
    internal WorldPlacementsSection? PlacementRowsSection { get { WorldDocumentReads.Note(input: WorldDocumentInput.PlacementRows); return m_placements; } }
    // One part of the state section, noting that part alone: what a comparison of two documents' state reads.
    internal object? StatePart(WorldDocumentInput input) {
        WorldDocumentReads.Note(input: input);
        return input switch {
            WorldDocumentInput.StateWorld => m_state?.World,
            WorldDocumentInput.StateBody => m_state?.Body,
            WorldDocumentInput.StateIdentity => m_state?.Identity,
            WorldDocumentInput.StateLattices => m_state?.Lattices,
            WorldDocumentInput.StateSpaces => m_state?.Spaces,
            WorldDocumentInput.StateEnums => m_state?.Enums,
            WorldDocumentInput.StateFamilies => m_state?.Families,
            WorldDocumentInput.StateRecords => m_state?.Records,
            WorldDocumentInput.StatePools => m_state?.Pools,
            WorldDocumentInput.StatePairPools => m_state?.PairPools,
            WorldDocumentInput.StateDrawInstallCount => (m_state?.DrawInstallCount ?? 0L),
            _ => throw new ArgumentOutOfRangeException(paramName: nameof(input), actualValue: input, message: "Not a part of the state section."),
        };
    }
    // The table the document carried, which only resolution reads; consumers read the uses themselves.
    internal IReadOnlyDictionary<string, Puck.SignedDistance.SdfShadeDefinition>? StoredShades { get { WorldDocumentReads.Note(input: WorldDocumentInput.Shades); return m_storedShades; } }

    /// <summary>Gets the companion roles this world declares; absent declares none, so every companion is refused at
    /// reservation.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldRole> Roles => (RolesRaw ?? []);

    /// <summary>Returns the role row named <paramref name="name"/>, or <see langword="null"/> when this world declares
    /// none.</summary>
    /// <param name="name">The role name.</param>
    /// <returns>The declared role, or <see langword="null"/>.</returns>
    public WorldRole? FindRole(string name) {
        foreach (var role in Roles) {
            if (string.Equals(a: role.Name, b: name, comparisonType: StringComparison.Ordinal)) {
                return role;
            }
        }

        return null;
    }

    /// <summary>The document schema version. A loader rejects any other value; the canonical writer always emits it.</summary>
    public const string SchemaVersion = "puck.world.definition.v1";
    /// <summary>The rate a world with no <see cref="Simulation"/> section runs at. Distinct from the resident,
    /// non-stepping rate, which a world reaches only by authoring <c>simulation: {"rateHz": 0}</c> explicitly. See
    /// <see cref="SimulationRateHz"/>.</summary>
    public const int UnauthoredSimulationRateHz = 30;

    /// <summary>Gets the data-side addon descriptors — ABSENT resolves to none.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldAddonRow> Addons => (AddonsRaw ?? []);
    /// <summary>Gets the kit→entity assignment policy — ABSENT resolves to <see cref="WorldRowAssignment.Default"/>.</summary>
    [JsonIgnore]
    public WorldRowAssignment Assignment => (AssignmentRaw ?? WorldRowAssignment.Default);
    /// <summary>Gets or initializes the kit assignment through the kits section (see <see cref="KitRowsRaw"/>).</summary>
    [JsonIgnore]
    public WorldRowAssignment? AssignmentRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.KitAssignment); return m_kits?.Assignment; } init => m_kits = ((m_kits ?? new WorldKitsSection()) with { Assignment = value }); }
    /// <summary>Gets the audio host-section defaults — ABSENT resolves to <see cref="WorldAudioDefaults.Absent"/>
    /// (silent); a world authors its own or inherits its basis's.</summary>
    [JsonIgnore]
    public WorldAudioDefaults Audio => (AudioRaw ?? WorldAudioDefaults.Absent);
    /// <summary>Gets the editor/authoring policy row — ABSENT derives from the placement rows
    /// (<see cref="WorldPlacementPolicyDefaults.DeriveFrom"/>: no live placement authoring, the scale envelope the
    /// authored rows span); a world wanting live placement authoring declares the block deliberately.</summary>
    [JsonIgnore]
    public WorldPlacementPolicyDefaults Authoring => (AuthoringRaw ?? WorldPlacementPolicyDefaults.DeriveFrom(placements: Placements));
    /// <summary>Gets the screen slots the world's creation faces claim, one for each face of a placed creation whose
    /// source renders something (<see cref="WorldFaceCatalog.ClaimingFaceCount"/>), counted from the composed world.
    /// The binder reserves them at boot at <c>[DerivedFaceBase, DerivedFaceBase + this)</c>, so a later definition that
    /// claims more needs a restart.</summary>
    [JsonIgnore]
    public int DerivedFaceScreens => WorldFaceCatalog.For(definition: this).ClaimingFaceCount;
    /// <summary>Gets or initializes the placement policy through the placements section (see <see cref="KitRowsRaw"/>).</summary>
    [JsonIgnore]
    public WorldPlacementPolicyDefaults? AuthoringRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.PlacementPolicy); return m_placements?.Policy; } init => m_placements = ((m_placements ?? new WorldPlacementsSection()) with { Policy = value }); }
    /// <summary>Gets the directory every relative path this document authors resolves beside
    /// (<see cref="WorldDocumentPaths"/>): the full, forward-slashed directory of the file it was loaded from, the
    /// source directory of a compiled <c>.puck</c> world, or <see langword="null"/> for a document with no directory
    /// (read from stdin, built in memory, delivered over the wire), which resolves only absolute paths.</summary>
    /// <remarks>Not document content: never serialized, and never part of a hash or a pin. A <c>with</c> copy
    /// carries it; a door that rebuilds a definition from its JSON restores it from the definition it rebuilt.</remarks>
    [JsonIgnore]
    public string? DocumentDirectory { get { WorldDocumentReads.Note(input: WorldDocumentInput.DocumentDirectory); return field; } init; }
    internal bool ReadFromFile { get { WorldDocumentReads.Note(input: WorldDocumentInput.ReadFromFile); return field; } init; }
    /// <summary>Gets the per-world binding overlays — ABSENT resolves to none.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldBindingOverlay> BindingOverlays => (BindingOverlaysRaw ?? []);
    /// <summary>Gets the versioned fixed-phase body motion programs kits select by name — ABSENT resolves to none
    /// (a kit naming one then refuses by name).</summary>
    [JsonIgnore]
    public IReadOnlyList<BodyMotionProgram> BodyMotionPrograms => (BodyMotionProgramsRaw ?? []);
    /// <summary>Gets the body-owned ephemeral state declarations compiled into every body's ordinal register file.</summary>
    [JsonIgnore]
    public IReadOnlyList<ActionStateSlot> BodyState { get { WorldDocumentReads.Note(input: WorldDocumentInput.StateBody); return (m_state?.Body ?? []); } }
    /// <summary>Gets the placeable cameras a <see cref="WorldScreenSource.View"/> screen renders the world from —
    /// ABSENT resolves to none.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldCamera> Cameras => (CamerasRaw ?? []);
    /// <summary>Gets the world's channel table — ABSENT resolves to none. The engine declares no channel of its own:
    /// a world AUTHORS its movement set or
    /// inherits its basis's. A binding or kit naming a channel the composed document does not declare
    /// refuses by name.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldChannel> Channels => (ChannelsRaw ?? []);
    /// <summary>Gets the contact-solver tuning — ABSENT resolves to the neutral <see cref="WorldCollision.Absent"/>,
    /// whatever the census.</summary>
    [JsonIgnore]
    public WorldCollision Collision => (CollisionRaw ?? WorldCollision.Absent);
    /// <summary>Gets the compiled form of <see cref="InputHold"/> — every <c>*Ticks</c> field in simulation ticks, the
    /// unit <c>Server.WorldInputHoldRuntime</c> actually consumes. <see cref="InputHold"/> itself stays the authored
    /// seconds shape (see its remarks); this compiles it once through <see cref="SimulationRateHz"/>, for the identical
    /// reason <see cref="PopulationReconnectGraceTicks"/> does.</summary>
    [JsonIgnore]
    public WorldInputHoldSettings CompiledInputHold => InputHold.Compile(ratePerSecond: ((uint)SimulationRateHz));
    /// <summary>Gets the creation asset rows — ABSENT resolves to none.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldPrototype> Creations => (CreationsRaw ?? []);
    /// <summary>Gets the named curvature-first spline rows a camera path op or a sim curve-follow target names by
    /// <see cref="WorldCurveRow.Name"/> — ABSENT resolves to none, so an unauthored world is unchanged.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldCurveRow> Curves => (CurvesRaw ?? []);
    /// <summary>Gets the kit row (by name) every seat body constructs from — ABSENT resolves to the sole declared
    /// kit's name when exactly one kit is declared, else empty (nothing to derive; a document that also declares
    /// local seats then refuses by name for naming no kit row).</summary>
    [JsonIgnore]
    public string DefaultSeatKit => (DefaultSeatKitRaw ?? ((Kits.Count == 1)
        ? Kits[0].Name
        : string.Empty));
    /// <summary>Gets the stable document id used when this world submits to another document, or
    /// <see langword="null"/> when the document authors none.</summary>
    [DocumentText("a path or document locator")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DocumentId { get { WorldDocumentReads.Note(input: WorldDocumentInput.DocumentId); return field; } init; }
    /// <summary>Gets the named second-order "personality" rows every follower consumer (looks, camera booms, kit
    /// planar shaping, state cells) names by <see cref="DynamicsRow.Name"/> — ABSENT resolves to none, so an
    /// unauthored world is unchanged.</summary>
    [JsonIgnore]
    public IReadOnlyList<DynamicsRow> Dynamics => (DynamicsRaw ?? []);
    /// <summary>Gets the surface this document offers a host that imports it (<see cref="WorldExports"/>): the
    /// names the host may read, drive, and bind to. Every other name the document declares is private to it. Consumed
    /// where the document is imported (<see cref="WorldModuleExports"/>), so a live document always carries
    /// <see langword="null"/> here and the validator refuses anything else.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorldExports? Exports { get { WorldDocumentReads.Note(input: WorldDocumentInput.Exports); return field; } init; }
    /// <summary>Gets the unknown top-level members captured during deserialization, declared identically on every versioned
    /// document root here and validated
    /// through the shared <see cref="DocumentExtensionsPolicy"/> regime (see <see cref="WorldDefinitionValidator"/>): a
    /// reserved-prefix key ('$' schema-like keys, '_' comments) round-trips as an intentional escape hatch, but any
    /// other unrecognized key is a hard load failure — not a passive round-trip bag — because an unknown section
    /// surviving silently is how authoring drift starts. Null when the document carries no unknown members. A
    /// settable (not <c>init</c>) accessor is required: System.Text.Json appends to it during deserialization.</summary>
    [JsonExtensionData]
    public IDictionary<string, JsonElement>? Extensions { get { WorldDocumentReads.Note(input: WorldDocumentInput.Extensions); return field; } set; }
    /// <summary>Gets the typed deterministic program compiled from the lattice-shaped state rows and their ordered
    /// reactions, in physical region declaration order. Empty when no physical regions are declared.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldFieldProgram> FieldPrograms => GetFieldPrograms();
    /// <summary>Gets the runtime lattice composite compiled from the state section's topology and lattice-shaped
    /// rows, in physical region declaration order. The state section is the single
    /// authored source; this accessor is the engine's compiled view of it.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldFieldsSection> FieldRegions => GetCompiledFields();
    /// <summary>Gets the document-authored grant rows — ABSENT resolves to none (the permissive boot seed still
    /// applies; this section only ADDS to it).</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldGrant> Grants => (GrantsRaw ?? []);
    /// <summary>Gets the gravitational field — ABSENT resolves to <see cref="WorldGravity.Default"/>.</summary>
    [JsonIgnore]
    public WorldGravity Gravity => (GravityRaw ?? WorldGravity.Default);
    /// <summary>Gets the host-section defaults — ABSENT resolves to <see cref="WorldHostDefaults.Absent"/> (no
    /// presentation); a world authors its windowed boot or inherits its basis's.</summary>
    [JsonIgnore]
    public WorldHostDefaults Host => (HostRaw ?? WorldHostDefaults.Absent);
    /// <summary>Gets the <c>hud</c> section — ABSENT resolves to <see cref="WorldHudSection.Absent"/> (disabled, no
    /// cursor, no panels); a world authors its own row or inherits its basis's.</summary>
    [JsonIgnore]
    public WorldHudSection Hud => (HudRaw ?? WorldHudSection.Absent);
    /// <summary>Gets the <c>interface</c> section — ABSENT resolves to <see cref="WorldInterfaceSection.Absent"/> (no
    /// surfaces).</summary>
    [JsonIgnore]
    public WorldInterfaceSection Interface => (InterfaceRaw ?? WorldInterfaceSection.Absent);
    /// <summary>Gets the <c>icons</c> section — ABSENT resolves to <see cref="WorldIconographySection.Absent"/> (no
    /// icons); a world authors its own repertoire or inherits its basis's.</summary>
    [JsonIgnore]
    public WorldIconographySection Icons => (IconsRaw ?? WorldIconographySection.Absent);
    /// <summary>Gets the identity-owned state declarations compiled into every body's ordinal register file and
    /// synchronized through the durable document seam.</summary>
    [JsonIgnore]
    public IReadOnlyList<ActionStateSlot> IdentityState { get { WorldDocumentReads.Note(input: WorldDocumentInput.StateIdentity); return (m_state?.Identity ?? []); } }
    /// <summary>Gets the ordered documents this file composes — each a <see cref="WorldImport"/> naming a file path
    /// resolved against this document's own directory and an optional alias its names compose under (see
    /// <c>WorldDocumentBasis</c>). Composition applies the defaults imports, the ordinary imports, and this file's own
    /// body in that order, each tier refining the one below.</summary>
    /// <remarks>Resolved and consumed at the file-load boundary (<see cref="WorldDefinitionFileSource"/>), which
    /// strips the member from the composed tree: a live document always carries <see langword="null"/> here, the
    /// validator refuses anything else, and every serialization of a running document (a save fold, the replica
    /// egress, a replay embed) is self-contained. A wire-arriving document has no directory to resolve imports
    /// against, so a non-null value on that path refuses rather than resolving.</remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldImport>? Imports { get { WorldDocumentReads.Note(input: WorldDocumentInput.Imports); return field; } init; }
    /// <summary>Gets the participant input-hold policy, authored shape — ABSENT resolves to
    /// <see cref="WorldInputHoldAuthoring.Absent"/> (inert).</summary>
    [JsonIgnore]
    public WorldInputHoldAuthoring InputHold => (InputHoldRaw ?? WorldInputHoldAuthoring.Absent);
    /// <summary>Bridge spellings for compose sites: each writes ONE member of its dealt section, preserving the
    /// other. The document spelling is the section object; these never serialize.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldKit>? KitRowsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.KitRows); return m_kits?.Rows; } init => m_kits = ((m_kits ?? new WorldKitsSection()) with { Rows = value }); }
    /// <summary>Gets the world's locomotion kits — ABSENT resolves to none. A kit row is required only when the
    /// document's population implies a body to move: a zero-capacity census (see <see cref="Population"/>) needs no
    /// kit at all — the derived refusal <see cref="WorldDefinitionValidator"/> applies rather than a flat floor.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldKit> Kits => (KitRowsRaw ?? []);
    /// <summary>Gets the look→entity assignment policy — ABSENT resolves to <see cref="WorldRowAssignment.Default"/>.</summary>
    [JsonIgnore]
    public WorldRowAssignment LookAssignment => (LookAssignmentRaw ?? WorldRowAssignment.Default);
    /// <summary>Gets or initializes the look assignment through the looks section (see <see cref="KitRowsRaw"/>).</summary>
    [JsonIgnore]
    public WorldRowAssignment? LookAssignmentRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.LookAssignment); return m_looks?.Assignment; } init => m_looks = ((m_looks ?? new WorldLooksSection()) with { Assignment = value }); }
    /// <summary>Gets or initializes the look rows through the looks section (see <see cref="KitRowsRaw"/>).</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldLook>? LookRowsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.LookRows); return m_looks?.Rows; } init => m_looks = ((m_looks ?? new WorldLooksSection()) with { Rows = value }); }
    /// <summary>Gets the look rows — ABSENT resolves to none. A consumer resolving an entity's look row (or the
    /// whole table) reads the empty case through <see cref="WorldDefinitionRows.ResolveLook"/>/
    /// <see cref="WorldDefinitionRows.ResolveLookRows"/>, the one place that falls back to the implicit single
    /// catalog look (<see cref="WorldLook.Implicit"/>).</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldLook> Looks => (LookRowsRaw ?? []);
    /// <summary>Gets the named machine instances. An absent section runs no declared devices.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldMachine> Machines => (MachinesRaw ?? []);
    /// <summary>Gets the marker rows — ABSENT resolves to none (no marker channel output).</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldMarkerRow> Markers => (MarkersRaw ?? []);
    /// <summary>Gets the world-authored pad haptic pulse rows — ABSENT resolves to none.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldHapticRow> Haptics => (HapticsRaw ?? []);
    /// <summary>Gets the world-authored highlight rows; absent resolves to none.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldHighlightRow> Highlights => (HighlightsRaw ?? []);
    /// <summary>Gets the profileless locomotion speeds a stand-in with no seated profile advances on — ABSENT
    /// resolves to <see cref="WorldMotionDefaults.Default"/> (inert, near-zero).</summary>
    [JsonIgnore]
    public WorldMotionDefaults Motion => (MotionRaw ?? WorldMotionDefaults.Default);
    /// <summary>Gets the bounded surface, free-volume, and live-medium navigation authoring — ABSENT resolves to no domains.</summary>
    [JsonIgnore]
    public WorldNavigationSection Navigation => (NavigationRaw ?? WorldNavigationSection.Absent);
    /// <summary>Gets the synth-patch asset rows — ABSENT resolves to none.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldPatch> Patches => (PatchesRaw ?? []);
    /// <summary>The pattern-language table, or empty when the document declares none.</summary>
    [JsonIgnore]
    public IReadOnlyList<PatternRow> Patterns => (PatternsRaw ?? []);
    /// <summary>Gets the declared rule groups — the fixpoint and staged groups that claim rules out of
    /// <see cref="Rules"/> and run them as one — ABSENT resolves to none, which is every rule running on its
    /// own.</summary>
    [JsonIgnore]
    public IReadOnlyList<RuleGroupDeclaration> RuleGroups => (RuleGroupsRaw ?? []);
    /// <summary>Gets the declared cell sets a rule addresses by name — ABSENT resolves to none.</summary>
    [JsonIgnore]
    public IReadOnlyList<CellSetRow> Sets => (SetsRaw ?? []);
    /// <summary>Gets every placement's resolved WORLD-space transform, keyed by <see cref="WorldPlacement.Id"/> — a
    /// row naming no <see cref="WorldPlacement.Parent"/> resolves to its own authored Position/YawDegrees unchanged;
    /// a row naming one composes over that parent's own resolved frame (see <see cref="WorldPlacementFrameCompilation"/>).
    /// Compiled once per distinct <see cref="PlacementsRaw"/> instance and cached; every consumer of a placement's
    /// WORLD transform reads THIS, never the row's own Position/YawDegrees directly.</summary>
    [JsonIgnore]
    public IReadOnlyDictionary<string, CompiledPlacementFrame> PlacementFrames => WorldPlacementStamp.ResolveFrames(this);
    /// <summary>Gets or initializes the placement rows through the placements section (see <see cref="KitRowsRaw"/>).</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldPlacement>? PlacementRowsRaw { get { WorldDocumentReads.Note(input: WorldDocumentInput.PlacementRows); return m_placements?.Rows; } init => m_placements = ((m_placements ?? new WorldPlacementsSection()) with { Rows = value }); }
    /// <summary>Gets the placement instance rows — ABSENT resolves to none.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldPlacement> Placements => (PlacementRowsRaw ?? []);
    /// <summary>Gets the authored player-profile seed palette and picker tuning — ABSENT resolves to
    /// <see cref="WorldPlayerDefaults.Default"/>.</summary>
    [JsonIgnore]
    public WorldPlayerDefaults PlayerDefaults => (PlayerDefaultsRaw ?? WorldPlayerDefaults.Default);
    /// <summary>Gets the local/network census — ABSENT resolves to <see cref="WorldBodiesDefaults.Default"/>
    /// (zero local seats, zero capacity — see <see cref="WorldBodiesDefaults"/>'s own ABSENT semantics for every
    /// nested field).</summary>
    [JsonIgnore]
    public WorldBodiesDefaults Population => (PopulationRaw ?? WorldBodiesDefaults.Default);
    /// <summary>Gets where the population's stand-ins spawn: the authored distribution, or for a world that authors none,
    /// a square of <see cref="SpawnSquareHalfExtent"/> about the spawn its first seat boots at (or, with no seat spawn, its
    /// first spawn point), rather than the origin, which it may hold no ground at; a world with no spawn point takes
    /// <see cref="WorldDistribution.Default"/>.</summary>
    [JsonIgnore]
    public WorldDistribution PopulationDistribution => (Population.DistributionRaw
        ?? (((Population.SeatSpawns is { Count: > 0 } seats) ? seats[0] : ((SpawnPoints is { Count: > 0 } spawns) ? spawns[0].Id : null)) is { } spawn
            ? new WorldDistribution(Region: new WorldDistributionRegion.Points(HalfExtent: SpawnSquareHalfExtent, Names: [spawn]), Fill: new WorldSequence(Name: WorldSequence.R2, Offset: 0, Step: 0f))
            : WorldDistribution.Default));
    /// <summary>The half-extent, in metres, of the square an unauthored population's stand-ins scatter in about the first
    /// spawn point: room for a few bodies side by side, near enough that the ground the spawn stands on holds them.</summary>
    public const float SpawnSquareHalfExtent = 2f;
    /// <summary>Gets the compiled form of <see cref="WorldBodiesDefaults.ReconnectGraceSeconds"/> — a
    /// <see cref="CompiledTickDuration"/>, the unit <c>Server.WorldPopulation</c> actually consumes. Not a raw tick
    /// count: at <see cref="SimulationRateHz"/> 0 a positive authored grace has no tick mapping at all
    /// (<see cref="CompiledTickDuration.Never"/> — a disconnected body parks forever rather than tearing down
    /// immediately), which a raw <see langword="int"/> could not distinguish from an authored-disabled zero grace
    /// (<see cref="CompiledTickDuration.IsZero"/>, the immediate-teardown case, unaffected by the rate). Lives here
    /// rather than on <see cref="WorldBodiesDefaults"/> itself because compiling a duration needs
    /// <see cref="SimulationRateHz"/>, which only the whole document can supply — see
    /// <see cref="SimulationRateHz"/>'s remarks. Read once at construction/rebuild, like the rest of
    /// <see cref="Population"/> — a live edit takes effect on the next disconnect, never retroactively on an
    /// already-parked body.</summary>
    [JsonIgnore]
    public CompiledTickDuration PopulationReconnectGraceTicks => WorldSimulationTickConversion.CompiledDuration(
        seconds: Population.ReconnectGraceSeconds,
        ratePerSecond: ((uint)SimulationRateHz)
    );
    /// <summary>Gets the console commands the document authors from existing verbs (<see cref="WorldConsoleCommand"/>) —
    /// ABSENT resolves to none.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldConsoleCommand> Commands => (CommandsRaw ?? []);
    /// <summary>Gets the seat programs the document authors (<see cref="WorldSeatProgram"/>) — ABSENT resolves to none.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldSeatProgram> SeatPrograms => (SeatProgramsRaw ?? []);
    /// <summary>Gets the routes a seat plays through the world (<see cref="WorldRoute"/>) — ABSENT resolves to none.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldRoute> Routes => (RoutesRaw ?? []);
    /// <summary>Gets the world's aims (<see cref="WorldAim"/>), or none.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldAim> Aims => (AimsRaw ?? []);
    /// <summary>Gets the world's seat marks, or none.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldMarks> Marks => (MarksRaw ?? []);
    /// <summary>Gets the declared probe rows — ABSENT resolves to none.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldProbe> Probes => (ProbesRaw ?? []);
    /// <summary>Gets the render-lever boot defaults and quality-preset table — ABSENT resolves to
    /// <see cref="WorldRenderDefaults.Absent"/> (inert levers, no presets); quality presets come from the authored document.</summary>
    [JsonIgnore]
    public WorldRenderDefaults Render => (RenderRaw ?? WorldRenderDefaults.Absent);
    /// <summary>Gets the document schema tag — <see cref="SchemaVersion"/> for a well-formed document.</summary>
    [DocumentText("a schema or program version")]
    public string Schema { get { WorldDocumentReads.Note(input: WorldDocumentInput.Schema); return field; } init; } = SchemaVersion;
    /// <summary>Gets the authored diegetic screens. An omitted section resolves to none.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldScreen> Screens => (ScreensRaw ?? []);

    private static readonly WorldDocumentDerivedTable<IReadOnlyList<WorldScreen>> PlacedScreens = new();
    /// <summary>Gets the declared screens at their current placement poses for spatial queries and presentation.</summary>
    [JsonIgnore] public IReadOnlyList<WorldScreen> ScreenFrames => PlacedScreens.GetValue(this, static document => {
        var screens = document.Screens;
        if (!screens.Any(static screen => screen.Parent is not null)) { return screens; }
        var frames = document.PlacementFrames;
        return screens.Select(screen => screen.Placed(frames)).ToArray();
    }, PlacementFrames);
    /// <summary>Gets the screen materials screens and creation faces name; absent declares none, so every screen draws
    /// its picture untreated.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldScreenMaterial> ScreenMaterials => (ScreenMaterialsRaw ?? []);

    /// <summary>Returns the screen material a screen or face names.</summary>
    /// <param name="id">The material's id, or <see langword="null"/> for none.</param>
    /// <returns>The declared material, or <see langword="null"/> when <paramref name="id"/> is null or names none.</returns>
    public WorldScreenMaterial? ScreenMaterialOf(string? id) => WorldScreenMaterial.Find(id: id, materials: ScreenMaterials);

    /// <summary>Gets the <c>search</c> section — ABSENT resolves to no jobs.</summary>
    [JsonIgnore]
    public WorldSearchSection Search => (SearchRaw ?? WorldSearchSection.Absent);
    /// <summary>Gets the authored per-seat mode families (see <see cref="WorldSeatModeFamily"/>) — ABSENT resolves to
    /// none. A world declares none when it wants no <c>player.mode</c>-addressable seat state at all.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldSeatModeFamily> SeatModes => (SeatModesRaw ?? []);
    /// <summary>Gets the effective simulation rate in Hz — <see cref="Simulation"/>'s authored
    /// <see cref="WorldSimulationDefaults.RateHz"/>, or <see cref="UnauthoredSimulationRateHz"/> when this world
    /// authors no <see cref="Simulation"/> section at all; a world that wants the resident, non-stepping rate
    /// instead authors <c>simulation: {"rateHz": 0}</c> by name.
    /// The seam every simulation-tick-scoped duration on this
    /// document compiles through (see <see cref="PopulationReconnectGraceTicks"/>, <see cref="CompiledInputHold"/>):
    /// computed here, on the fully-parsed aggregate, rather than threaded as a parameter to each sub-section's own
    /// converter, because a sub-section (e.g. <see cref="WorldBodiesDefaults"/>, a struct) has no reference back to
    /// the document that carries both it and the rate, and the rate itself is just another sibling property in the same
    /// JSON object being parsed — there is no ordering guarantee that would let a nested converter see it first. A
    /// caller that already holds a <see cref="WorldDefinition"/> reads this property directly; nothing threads a raw
    /// rate parameter by hand.</summary>
    [JsonIgnore]
    public int SimulationRateHz => (Simulation?.RateHz ?? UnauthoredSimulationRateHz);
    /// <summary>Gets the least attention this world steps at: <see cref="Simulation"/>'s authored
    /// <see cref="WorldSimulationDefaults.StepsAt"/>, or <see cref="WorldAttention.Unobserved"/> when the world
    /// authors no <see cref="Simulation"/> section, so it steps whoever observes it.</summary>
    [JsonIgnore]
    public WorldAttention SimulationStepsAt => (Simulation?.StepsAt ?? WorldAttention.Unobserved);
    /// <summary>Gets the immutable fixed-point spatial query index compiled from the current placement rows. The
    /// index is rebuilt when the placement section instance changes, and reports unsupported dynamic/distributed rows
    /// explicitly instead of silently dropping their possible blockers.</summary>
    [JsonIgnore]
    public WorldSpatialQueryIndex SpatialQueryIndex => WorldSpatialQueryCompilation.Resolve(section: PlacementRowsSection, worldSeed: (Generation?.WorldSeed ?? 0UL));
    /// <summary>Gets the authored spawn points in world space. Parented poses are composed over their placement's
    /// current frame. A missing section has no named spawn points.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldSpawnPoint> SpawnPoints => ((SpawnPointsRaw is { } authored)
        ? WorldSpawnPointFrames.Resolve(definition: this, points: authored, section: m_placements)
        : []);
    /// <summary>Gets the placeable speaker rows — ABSENT resolves to none.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldSpeaker> Speakers => (SpeakersRaw ?? []);
    /// <summary>Gets the document's state rows, including the generated storage of its pools. The source
    /// declarations and pool continuation remain on <see cref="StateRaw"/>.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldStateRow> State => GetStateRows();
    /// <summary>Gets the explicitly authored state rows, excluding generated pool storage.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldStateRow> AuthoredState { get { WorldDocumentReads.Note(input: WorldDocumentInput.StateWorld); return (m_state?.World ?? []); } }
    /// <summary>Gets the declared symbolic value domains a row may name — ABSENT resolves to none.</summary>
    [JsonIgnore]
    public IReadOnlyList<StateEnum> Enums { get { WorldDocumentReads.Note(input: WorldDocumentInput.StateEnums); return (m_state?.Enums ?? []); } }

    /// <summary>Returns the declared enum a state row draws its cells from.</summary>
    /// <param name="row">The row.</param>
    /// <returns>The enum <paramref name="row"/> names, or <see langword="null"/> when it names none or names one the
    /// section does not declare.</returns>
    public StateEnum? EnumOf(WorldStateRow row) {
        ArgumentNullException.ThrowIfNull(argument: row);

        return StateEnum.Named(
            enums: Enums,
            name: row.Enum
        );
    }
    /// <summary>Returns the declared enum a record field draws its values from.</summary>
    /// <param name="field">The field.</param>
    /// <returns>The enum <paramref name="field"/> names, or <see langword="null"/> when it names none or names one
    /// the section does not declare.</returns>
    public StateEnum? EnumOf(StatePoolField field) {
        ArgumentNullException.ThrowIfNull(argument: field);

        return StateEnum.Named(
            enums: Enums,
            name: field.Enum
        );
    }

    /// <summary>Gets the declared vector embedding spaces — ABSENT resolves to none.</summary>
    [JsonIgnore]
    public IReadOnlyList<StateSpace> Spaces { get { WorldDocumentReads.Note(input: WorldDocumentInput.StateSpaces); return (m_state?.Spaces ?? []); } }
    /// <summary>Gets the typed descriptor catalog compiled from the authored <c>state</c> section. Runtime processors
    /// resolve names against this catalog once, retain <see cref="StateHandle"/> values, and then use ordinal
    /// descriptor access without repeated string lookup.</summary>
    [JsonIgnore]
    public StateCatalog StateCatalog => GetStateCatalog();
    /// <summary>Gets the storage host-section defaults — ABSENT resolves to <see cref="WorldStorageDefaults.None"/>
    /// (identity declined).</summary>
    [JsonIgnore]
    public WorldStorageDefaults Storage => (StorageRaw ?? WorldStorageDefaults.None);
    /// <summary>Gets the named per-body target registers and their designation envelopes — ABSENT resolves to
    /// none.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldTargetRegister> TargetRegisters => (TargetRegistersRaw ?? []);
    /// <summary>Gets the <c>theme</c> section — ABSENT resolves to the engine's neutral
    /// <see cref="WorldThemeSection.Default"/>; a world's own look is a theme it authors or imports.</summary>
    [JsonIgnore]
    public WorldThemeSection Theme => (ThemeRaw ?? WorldThemeSection.Default);
    /// <summary>Gets the <c>timeline</c> section, the world's named presentation clocks — ABSENT resolves to
    /// <see cref="WorldTimelineSection.Absent"/> (no named clocks).</summary>
    [JsonIgnore]
    public WorldTimelineSection Timeline => (TimelineRaw ?? WorldTimelineSection.Absent);
    /// <summary>Gets the tune asset rows — ABSENT resolves to none.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldTune> Tunes => (TunesRaw ?? []);
    /// <summary>Gets the window composition — ABSENT resolves to <see cref="WorldViewDefaults.Absent"/>, which
    /// composes nothing; a document whose census implies a body is refused for authoring no <c>views</c>, so only a
    /// seatless world ever reads the placeholder.</summary>
    [JsonIgnore]
    public WorldViewDefaults Views => (ViewsRaw ?? WorldViewDefaults.Absent);

    private static RuntimeCompilationCache GetCompilationCache(WorldStateSection? state) => (
        (state is null)
        ? AbsentStateCompilation
        : RuntimeCompilationCaches.GetOrCreateValue(key: state)
    );
    // Fields/FieldProgram compile from every reaction a lattice-shaped row's topology carries, and a topology's own
    // Reactions list is not a WorldStateSection list — this cache still re-proves its product against the live
    // section on every read to catch an in-place edit reaching in through that inner list.
    private IReadOnlyList<WorldFieldsSection> GetCompiledFields() {
        var cache = GetCompilationCache(state: StateRaw);

        if (Volatile.Read(location: ref cache.FieldsCompiled)) {
            var warm = Volatile.Read(location: ref cache.Fields);

            if (WorldFieldsSection.MatchesState(
                composite: warm,
                state: StateRaw
            )) {
                return warm;
            }
        }

        lock (cache.SyncRoot) {
            if (
                !cache.FieldsCompiled ||
                !WorldFieldsSection.MatchesState(
                composite: cache.Fields,
                state: StateRaw
            )
            ) {
                cache.Fields = WorldFieldsSection.Compile(state: StateRaw);
                Volatile.Write(
                    location: ref cache.FieldsCompiled,
                    value: true
                );
            }

            return cache.Fields;
        }
    }
    private IReadOnlyList<WorldFieldProgram> GetFieldPrograms() {
        var cache = GetCompilationCache(state: StateRaw);

        lock (cache.SyncRoot) {
            var fields = GetCompiledFields();
            var catalog = GetStateCatalog();
            var programs = cache.FieldPrograms;
            var same = (programs.Count == fields.Count);

            for (var index = 0; (same && (index < fields.Count)); index++) {
                same = (ReferenceEquals(objA: programs[index].StateCatalog, objB: catalog) &&
                    (cache.FieldProgramFields[index].Name == fields[index].Name) &&
                    cache.FieldProgramFields[index].HasSameProgram(other: fields[index]));
            }
            if (same) {
                return programs;
            }
            var next = new WorldFieldProgram[fields.Count];

            for (var index = 0; (index < next.Length); index++) {
                var region = fields[index];

                next[index] = (((index < programs.Count) && (index < cache.FieldProgramFields.Count) &&
                    ReferenceEquals(objA: programs[index].StateCatalog, objB: catalog) &&
                    (cache.FieldProgramFields[index].Name == region.Name) &&
                    cache.FieldProgramFields[index].HasSameProgram(other: region))
                        ? programs[index]
                        : WorldFieldProgram.Compile(document: region, state: catalog));
            }
            cache.FieldPrograms = next;
            cache.FieldProgramFields = fields;
            return cache.FieldPrograms;
        }
    }
    // The catalog's shape depends only on WorldStateSection's own lists (World/Body/Identity/Lattices' names and
    // kinds), every one of which the section owns an immutable copy of — construction and `with` alike. A candidate
    // section that changed shape is therefore always a NEW StateRaw reference (a `with` publishes a new instance),
    // so a product keyed under this reference (the ConditionalWeakTable key) is the answer for it for as long as the
    // reference lives; a warm read trusts that without re-walking the shape, which is what makes this cache cheap on
    // the tick path (every rule operand resolves a name through the catalog). The lock covers only compilation and
    // its publication; a product is published after it is complete, so a reader that observes it observes a
    // finished one.
    private StateCatalog GetStateCatalog() {
        var cache = GetCompilationCache(state: StateRaw);

        if (Volatile.Read(location: ref cache.StateCatalog) is { } warm) {
            return warm;
        }

        lock (cache.SyncRoot) {
            cache.StateCatalog ??= StateCatalog.Compile(section: StateRaw);

            return cache.StateCatalog;
        }
    }
    private void PreserveCompatibleCompilation(WorldDefinition target) {
        if (!TryGetCompilationCache(
            state: StateRaw,
            cache: out var sourceCache
        )) {
            return;
        }

        var targetCache = GetCompilationCache(state: target.StateRaw);

        lock (sourceCache.SyncRoot) {
            lock (targetCache.SyncRoot) {
                if (sourceCache.FieldsCompiled) {
                    targetCache.Fields = (WorldFieldsSection.MatchesState(
                        composite: sourceCache.Fields,
                        state: target.StateRaw
                    )
                        ? sourceCache.Fields
                        : WorldFieldsSection.Compile(state: target.StateRaw)
                    );
                    Volatile.Write(
                        location: ref targetCache.FieldsCompiled,
                        value: true
                    );
                }

                if (sourceCache.StateCatalog is not null) {
                    targetCache.StateCatalog = (sourceCache.StateCatalog.MatchesShape(section: target.StateRaw)
                        ? sourceCache.StateCatalog
                        : StateCatalog.Compile(section: target.StateRaw)
                    );
                }

                targetCache.FieldPrograms = sourceCache.FieldPrograms;
                targetCache.FieldProgramFields = sourceCache.FieldProgramFields;
            }
        }
    }
    private static bool TryGetCompilationCache(WorldStateSection? state, out RuntimeCompilationCache cache) {
        if (state is null) {
            cache = AbsentStateCompilation;

            return true;
        }

        return RuntimeCompilationCaches.TryGetValue(
            key: state,
            value: out cache!
        );
    }

    /// <summary>Returns the compiled form of one adjacency row's
    /// <see cref="WorldAdjacency.LivenessGraceSeconds"/> — a <see cref="CompiledTickDuration"/> in simulation ticks,
    /// the unit <c>Server.WorldEventFeed</c>'s link-liveness pass consumes. Lives here rather than on
    /// <see cref="WorldAdjacency"/> itself because compiling a duration needs <see cref="SimulationRateHz"/>, which
    /// only the whole document supplies — the same reason <see cref="PopulationReconnectGraceTicks"/> does.</summary>
    /// <param name="adjacency">The adjacency row.</param>
    /// <returns><see cref="CompiledTickDuration.IsZero"/> for an unauthored (disabled) edge,
    /// <see cref="CompiledTickDuration.Never"/> for a positive grace at rate 0, a finite tick count otherwise.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="adjacency"/> is <see langword="null"/>.</exception>
    public CompiledTickDuration AdjacencyLivenessGraceTicks(WorldAdjacency adjacency) {
        ArgumentNullException.ThrowIfNull(argument: adjacency);

        return WorldSimulationTickConversion.CompiledDuration(
            seconds: adjacency.LivenessGraceSeconds,
            ratePerSecond: ((uint)SimulationRateHz)
        );
    }
    /// <summary>Derives machine cable groups from named machine rows and their display consumers. Members are ordered
    /// by each machine's authored cable position, groups by cable name (ordinal).</summary>
    /// <returns>The derived groups, in cable-name order; empty when no declared machine source names a cable.</returns>
    public IReadOnlyList<WorldMachineCableGroup> MachineCableGroups() {
        SortedDictionary<string, List<(int Position, int Screen)>>? cables = null;

        foreach (var machine in Machines) {
            if (machine?.Cable is not { } cable) {
                continue;
            }

            var screen = Screens.FirstOrDefault(predicate: candidate => ((candidate?.Source is WorldScreenSource.Machine source) && string.Equals(
                a: source.Instance,
                b: machine.Name,
                comparisonType: StringComparison.Ordinal
            )));

            if (screen is null) {
                continue;
            }

            cables ??= new SortedDictionary<string, List<(int, int)>>(comparer: StringComparer.Ordinal);

            if (!cables.TryGetValue(
                key: cable.Name,
                value: out var members
            )) {
                members = [];
                cables[cable.Name] = members;
            }

            members.Add(item: (cable.Position, screen.Index));
        }

        if (cables is null) {
            return [];
        }

        var groups = new List<WorldMachineCableGroup>(capacity: cables.Count);

        foreach (var (name, members) in cables) {
            members.Sort(comparison: static (a, b) => a.Position.CompareTo(value: b.Position));
            groups.Add(item: new WorldMachineCableGroup(
                Name: name,
                Screens: [.. members.Select(selector: static member => member.Screen)]
            ));
        }

        return groups;
    }
    /// <summary>Returns a copy with its document-owned world-state rows replaced while preserving the body and
    /// identity declaration lanes.</summary>
    /// <param name="rows">The authored rows, excluding generated pool storage.</param>
    /// <param name="pools">Captured pool declarations and continuation, or <see langword="null"/> to retain them.</param>
    /// <returns>The updated definition.</returns>
    /// <param name="pairPools">Captured pair-pool continuation, or null to retain it.</param>
    public WorldDefinition WithWorldState(IReadOnlyList<WorldStateRow> rows, IReadOnlyList<StatePool>? pools = null, IReadOnlyList<StatePairPool>? pairPools = null) =>
        WithStateSection(state: ((StateRaw ?? new WorldStateSection()) with { World = rows, Pools = (pools ?? StateRaw?.Pools), PairPools = (pairPools ?? StateRaw?.PairPools) }));
    /// <summary>Returns a copy holding <paramref name="state"/> as its state section, every other section shared, and
    /// the compiled products that read state carried across where the new section keeps their shape.</summary>
    /// <param name="state">The state section; a section that already carries compiled products (an installed
    /// document's own) keeps them.</param>
    /// <returns>The updated definition, or this one when it already holds <paramref name="state"/>.</returns>
    public WorldDefinition WithStateSection(WorldStateSection? state) {
        if (ReferenceEquals(objA: state, objB: StateRaw)) {
            return this;
        }

        var updated = this with { StateRaw = state };

        if (!TryGetCompilationCache(state: state, cache: out _)) {
            PreserveCompatibleCompilation(target: updated);
        }
        WorldStateDocumentValues.CarryReferencedRows(source: this, target: updated);
        WorldFaceCatalog.CarryAcrossState(source: this, target: updated);
        WorldShadeTable.CarryAcrossState(source: this, target: updated);
        WorldPlaces.CarryAcrossState(source: this, target: updated);

        return updated;
    }
    /// <summary>Returns a copy whose named placement rows carry new <see cref="WorldPlacement.Holding"/> masks, every
    /// other row and section shared: the projection a response selection makes of the rows it resolved. The compiled
    /// placement frames and spatial index, which read no mask, carry over, and so does the face catalog when no
    /// creation a named row shows before or after derives a facet.</summary>
    /// <param name="holdings">The rows to change, each as an index into <see cref="Placements"/> and its new mask.</param>
    /// <returns>The updated definition, or this one when <paramref name="holdings"/> is empty.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="holdings"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An index names no placement row.</exception>
    public WorldDefinition WithPlacementHoldings(IReadOnlyList<(int Row, WorldResponseHolding Holding)> holdings) {
        ArgumentNullException.ThrowIfNull(argument: holdings);

        if (holdings.Count == 0) {
            return this;
        }
        if (holdings is (int Row, WorldResponseHolding Holding)[] array) {
            return WithPlacementHoldingSpan(holdings: array.AsSpan());
        }
        if (holdings is List<(int Row, WorldResponseHolding Holding)> list) {
            return WithPlacementHoldingSpan(holdings: CollectionsMarshal.AsSpan(list: list));
        }

        var copy = new (int Row, WorldResponseHolding Holding)[holdings.Count];

        for (var index = 0; (index < copy.Length); index++) {
            copy[index] = holdings[index];
        }
        return WithPlacementHoldingSpan(holdings: copy.AsSpan());
    }

    internal WorldDefinition WithPlacementHoldingSpan(ReadOnlySpan<(int Row, WorldResponseHolding Holding)> holdings) {
        if (holdings.IsEmpty) {
            return this;
        }

        var section = (PlacementsRaw ?? new WorldPlacementsSection());
        var rows = Placements;
        IReadOnlyList<WorldPlacement> next;
        Dictionary<WorldPlacement, WorldPlacement> replaced;

        if (rows.Count > 64) {
            next = PagedPlacementList.From(source: rows).WithHoldings(holdings: holdings, replaced: out replaced);
        } else {
            var flat = new WorldPlacement[rows.Count];

            replaced = new Dictionary<WorldPlacement, WorldPlacement>(capacity: holdings.Length, comparer: ReferenceEqualityComparer.Instance);
            for (var index = 0; (index < rows.Count); index++) {
                flat[index] = rows[index];
            }
            foreach (var (row, holding) in holdings) {
                ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: ((uint)row), other: ((uint)rows.Count), paramName: nameof(holdings));
                flat[row] = (rows[row] with { Holding = holding });
                replaced[rows[row]] = flat[row];
                WorldPlacementStamp.CarryAcrossHolding(rows[row], flat[row]);
            }
            next = flat;
        }

        var placements = (section with { Rows = next });
        var updated = (this with { PlacementsRaw = placements });

        WorldPlacementIndex.CarryAcrossHolding(rows, next);
        WorldPlacementInstances.CarryAcrossHolding(rows, next);
        WorldPlacementFrameCompilation.CarryAcrossHolding(source: section, target: placements);
        WorldPlacementStamp.CarryAcrossHolding(replaced: replaced, source: section, target: placements);
        WorldSpatialQueryCompilation.CarryAcrossHolding(source: section, target: placements);
        WorldStateDocumentValues.CarryReferencedRows(source: this, target: updated);
        Client.WorldPresentationManifest.CarryAcrossHolding(source: this, target: updated);
        WorldFaceCatalog.CarryAcrossHolding(holdings: holdings, source: this, target: updated);
        WorldShadeTable.CarryAcrossHolding(source: this, target: updated);
        WorldPlaces.CarryAcrossHolding(holdings: holdings, source: this, target: updated);
        var move = new HoldingMove(new WeakReference<WorldDefinition>(this), holdings.ToArray());

        HoldingMoves.Add(updated, move);
        HoldingRowMoves.Add(key: next, value: new HoldingRowsMove(Previous: new WeakReference<IReadOnlyList<WorldPlacement>>(target: rows), Rows: move.Rows));

        return updated;
    }

    private sealed record HoldingMove(WeakReference<WorldDefinition> Previous, (int Row, WorldResponseHolding Holding)[] Rows);
    [SideTable(reason: "records which definition a holdings move produced each one from")]
    private static readonly ConditionalWeakTable<WorldDefinition, HoldingMove> HoldingMoves = new();
    // The same move as the placement row list it produced: the list it was produced from and the rows it replaced.
    private sealed record HoldingRowsMove(WeakReference<IReadOnlyList<WorldPlacement>> Previous, (int Row, WorldResponseHolding Holding)[] Rows);
    [SideTable(reason: "records which placement row list a holdings move produced each one from")]
    private static readonly ConditionalWeakTable<IReadOnlyList<WorldPlacement>, HoldingRowsMove> HoldingRowMoves = new();
    // The most holdings moves a reading follows back from one row list to another.
    private const int HoldingRunReach = 64;

    /// <summary>Gets the exact placement changes when this definition came directly from a holding-only edit of
    /// <paramref name="previous"/>. An empty span makes no claim about how the definitions differ.</summary>
    public ReadOnlySpan<(int Row, WorldResponseHolding Holding)> HoldingsFrom(WorldDefinition previous) =>
        HoldingMoves.TryGetValue(this, out var move) && move.Previous.TryGetTarget(out var source) && ReferenceEquals(previous, source)
            ? move.Rows
            : default;
    /// <summary>Reads the holding-only edit this definition came from (<see cref="WithPlacementHoldings"/>): the
    /// definition it was made from, while that one lives, and the rows the edit changed, as indices into
    /// <see cref="Placements"/> with their new masks.</summary>
    /// <param name="previous">The definition the edit was made from.</param>
    /// <param name="rows">The rows the edit changed.</param>
    /// <returns><see langword="false"/> when this definition came from no holding-only edit, or the one it came from is
    /// gone.</returns>
    public bool TryReadHoldingMove([System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldDefinition? previous,
        out ReadOnlyMemory<(int Row, WorldResponseHolding Holding)> rows) {
        if (HoldingMoves.TryGetValue(key: this, value: out var move) && move.Previous.TryGetTarget(target: out previous)) {
            rows = move.Rows;

            return true;
        }

        previous = null;
        rows = default;

        return false;
    }
    /// <summary>Reads the holding-only edit that produced a placement row list (<see cref="WithPlacementHoldings"/>, of
    /// any document): the list it was produced from, while that one lives, and the ordinals the edit replaced. Every other
    /// ordinal holds the very row instance in both lists.</summary>
    /// <param name="current">The later row list.</param>
    /// <param name="previous">The list the edit produced it from.</param>
    /// <param name="rows">The ordinals the edit replaced, with their new masks.</param>
    /// <returns><see langword="false"/> when no holding-only edit produced <paramref name="current"/>, or the list it
    /// came from is gone.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="current"/> is <see langword="null"/>.</exception>
    public static bool TryReadHoldingRowsMove(IReadOnlyList<WorldPlacement> current,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out IReadOnlyList<WorldPlacement>? previous,
        out ReadOnlyMemory<(int Row, WorldResponseHolding Holding)> rows) {
        ArgumentNullException.ThrowIfNull(argument: current);

        if (HoldingRowMoves.TryGetValue(key: current, value: out var move) && move.Previous.TryGetTarget(target: out previous)) {
            rows = move.Rows;

            return true;
        }

        previous = null;
        rows = default;

        return false;
    }
    /// <summary>Reads the ordinals at which a placement row list can hold another row than an earlier list, when a run
    /// of holding-only edits (<see cref="WithPlacementHoldings"/>, of any document: a source or a disclosure composed
    /// from one) produced the later list from the earlier. Every ordinal not read holds the very row instance in both
    /// lists, since a holdings move shares every row it does not replace.</summary>
    /// <param name="held">The earlier row list.</param>
    /// <param name="current">The later row list.</param>
    /// <param name="into">Cleared, then handed each ordinal once, in no order.</param>
    /// <returns><see langword="false"/>, with <paramref name="into"/> empty, when no run of at most 64 holdings moves
    /// leads from <paramref name="held"/> to <paramref name="current"/>: the lists can differ at any ordinal.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static bool TryReadHoldingRows(IReadOnlyList<WorldPlacement> held, IReadOnlyList<WorldPlacement> current, Puck.Abstractions.Collections.MarkedIndexSet into) {
        ArgumentNullException.ThrowIfNull(argument: held);
        ArgumentNullException.ThrowIfNull(argument: current);
        ArgumentNullException.ThrowIfNull(argument: into);

        into.Clear();

        var at = current;

        for (var steps = 0; !ReferenceEquals(objA: at, objB: held); steps++) {
            if ((steps == HoldingRunReach) || !HoldingRowMoves.TryGetValue(key: at, value: out var move) || !move.Previous.TryGetTarget(target: out var previous)) {
                into.Clear();

                return false;
            }
            foreach (var (row, _) in move.Rows) {
                _ = into.Add(index: row);
            }
            at = previous;
        }

        return true;
    }

    private static readonly RuntimeCompilationCache AbsentStateCompilation = new();
    [SideTable(reason: "holds the state catalog the running arena was created against; a recompiled catalog would mint keys that arena cannot resolve")]
    private static readonly ConditionalWeakTable<WorldStateSection, RuntimeCompilationCache> RuntimeCompilationCaches = new();

    private sealed class RuntimeCompilationCache {
        public IReadOnlyList<WorldFieldProgram> FieldPrograms { get; set; } = [];
        public IReadOnlyList<WorldFieldsSection> FieldProgramFields { get; set; } = [];
        public object SyncRoot { get; } = new();
        public IReadOnlyList<WorldFieldsSection> Fields = [];

        public bool FieldsCompiled;
        public StateCatalog? StateCatalog;
        public IReadOnlyList<WorldStateRow>? StateRows;
    }
}
