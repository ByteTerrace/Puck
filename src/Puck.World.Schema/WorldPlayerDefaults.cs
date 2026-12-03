using Puck.Abstractions.Documents;
using System.Text.Json.Serialization;
using System.Collections.Immutable;

namespace Puck.World;

/// <summary>The authored seed identities and player presentation tuning. Every field is optional; the resolved
/// (non-"Raw") property of each field's own name states its ABSENT semantics. <see cref="SeatLook"/> is read per
/// seat from whichever document owns it: the world's for an unclaimed seat, the joined identity's own for a claimed
/// one, which is how a player's feel travels with their profile (see <see cref="WorldSeatCameraFeel"/>).
/// <para><see cref="IdentityTemplate"/> names the document every character this world's account mints is seeded from: a
/// path resolved beside the document that authors it, like every document path (<see cref="WorldDocumentPaths"/>). The
/// template's own <c>identity</c> section is the account's first character when the account holds none and the world
/// authors no <see cref="Identities"/>; its <c>state</c> is what every character starts with. A world naming no template
/// seeds characters holding nothing but their identity section, so no host world's sections ever enter a character.</para>
/// <para><see cref="Avatars"/> are the avatars the world exports as modules a character claims, and <see cref="Admit"/>
/// how the world admits the module a visiting character claims (<see cref="WorldAvatarInstall"/>); a world authoring no
/// admission gives every visitor its own avatar.</para></summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldPlayerDefaults(
    // ABSENT semantics below hold for every raw field: the document declares only what it wants to state; a raw
    // field's resolved sibling property (same name, no "Raw" suffix) is what every consumer reads.
    [property: JsonPropertyName("identities"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldIdentitySeed>? IdentitiesRaw = null,
    [property: DocumentText("a color literal")]
    [property: JsonPropertyName("neutralColor"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? NeutralColorRaw = null,
    [property: JsonPropertyName("colorSequence"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldSequence? ColorSequenceRaw = null,
    float Saturation = 0f,
    float Value = 0f,
    int ColorSearchLimit = 1,
    float NoseFactor = 0f,
    float PickerThreshold = 0f,
    [property: DocumentText("a color literal")]
    [property: JsonPropertyName("pickerNeutralColor"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PickerNeutralColorRaw = null,
    float PickerNeutralBlend = 0f,
    [property: JsonPropertyName("seatCameraFeel"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldSeatCameraFeel? SeatLookRaw = null,
    [property: DocumentText("a document path")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? IdentityTemplate = null,
    [property: JsonPropertyName("avatars"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldAvatarExport>? AvatarsRaw = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldAvatarAdmission? Admit = null,
    WorldDeviceSeating DeviceSeating = WorldDeviceSeating.Explicit,
    WorldStickResponse? LeftStick = null,
    WorldStickResponse? RightStick = null,
    [property: DocumentText("a console toggle input source")] string? ConsoleToggle = null,
    [property: DocumentText("controller indicator color literals")] IReadOnlyList<string>? ControllerColors = null
) {
    /// <summary>Gets the avatars this world exports as modules (<see cref="WorldAvatarModule.TryExport"/>): the ones a
    /// character may claim here and carry to other worlds. ABSENT resolves to none.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldAvatarExport> Avatars => (AvatarsRaw ?? []);
    /// <summary>The multiplicative identity (white) used for every color field an absent document leaves unauthored.</summary>
    private const string InertColor = "#FFFFFF";

    /// <summary>Gets the identities used to seed an absent owned-world directory — ABSENT resolves to no seed
    /// identities.</summary>
    [JsonIgnore]
    public IReadOnlyList<WorldIdentitySeed> Identities => (IdentitiesRaw ?? []);
    /// <summary>Gets the placeholder color used when no profile identity is available — ABSENT resolves to a
    /// multiplicative identity (white).</summary>
    [JsonIgnore]
    public string NeutralColor => (NeutralColorRaw ?? InertColor);
    /// <summary>Gets the deterministic sequence used for generated profile colors — ABSENT resolves to the inert
    /// additive sequence.</summary>
    [JsonIgnore]
    public WorldSequence ColorSequence => (ColorSequenceRaw ?? WorldSequence.AdditiveDefault);
    /// <summary>Gets the pending-avatar desaturation target — ABSENT resolves to a multiplicative identity (white).</summary>
    [JsonIgnore]
    public string PickerNeutralColor => (PickerNeutralColorRaw ?? InertColor);
    /// <summary>Gets the control feel a seat of this document wakes with — ABSENT resolves to
    /// <see cref="WorldSeatCameraFeel.Default"/>.</summary>
    [JsonIgnore]
    public WorldSeatCameraFeel SeatLook => (SeatLookRaw ?? WorldSeatCameraFeel.Default);
    /// <summary>Gets the inert player-presentation defaults.</summary>
    public static WorldPlayerDefaults Default { get; } = new();
}
/// <summary>How an unclaimed local device is offered a seat on its first bound input.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldDeviceSeating>))]
public enum WorldDeviceSeating {
    /// <summary>Waits for an explicit device assignment.</summary>
    Explicit,
    /// <summary>Shares the first active seat among the first device of each kind.</summary>
    SharedFirstSeat,
    /// <summary>Seats gamepads individually and shares a keyboard and mouse at a seat.</summary>
    SeparateGamepads,
}

/// <summary>Shapes a calibrated stick in physical input routing before it reaches a binding.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldStickResponse(float Deadzone = 0f, float Exponent = 1f, bool Axial = false);

/// <summary>One authored identity used to seed an owned world.</summary>
/// <param name="Id">The stable profile id.</param>
/// <param name="Name">The display name.</param>
/// <param name="Color">The body color as <c>#RRGGBB</c>.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldIdentitySeed(
    SafeName Id,
    [property: DocumentText("an identity display name")] string Name,
    [property: DocumentText("a color literal")] string Color
);
/// <summary>The person or character identity an owned world represents.</summary>
/// <param name="Id">The stable owned-world id.</param>
/// <param name="Name">The display name.</param>
/// <param name="Color">The body color as <c>#RRGGBB</c>.</param>
/// <param name="MoveSpeedState">The fixed state row supplying locomotion speed.</param>
/// <param name="TurnSpeedState">The fixed state row supplying turn speed.</param>
/// <param name="Controllers">Machine/device state-slot references used for controller pre-selection.</param>
/// <param name="Voice">The identity's authored voice-babble selectors, or <see langword="null"/> for none (see
/// <see cref="WorldVoiceProfile"/>).</param>
/// <param name="Facts">The facts row this identity carries and its capacity, or <see langword="null"/> for
/// <see cref="WorldIdentityFacts.Default"/>.</param>
/// <param name="Travel">The travel class of each record pool this identity's document declares that crosses an
/// authority seam (<see cref="WorldIdentityPool"/>). A declared pool this list does not name is
/// <see cref="WorldIdentityTravel.Home"/>: it stays with the account and never enters a projection.</param>
/// <param name="HomeScoped">The facts (by their full, namespaced key) and pools that only the identity's own owner
/// writes, through the console's home doors: no world's rule writes one, whatever its package.</param>
/// <param name="Avatar">The content key of the avatar module the identity claims (<see cref="WorldAvatarModule.Key"/>),
/// or <see langword="null"/> for none: the world a body enters then seats it in its own avatar.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldIdentityDefinition(
    SafeName Id,
    [property: DocumentText("an identity display name")] string Name,
    [property: DocumentText("a color literal")] string Color,
    [property: DocumentText("an identity-lane slot name")] CellName MoveSpeedState,
    [property: DocumentText("an identity-lane slot name")] CellName TurnSpeedState,
    IReadOnlyList<WorldControllerStateSlots>? Controllers = null,
    WorldVoiceProfile? Voice = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldIdentityFacts? Facts = null,
    IReadOnlyList<WorldIdentityPool>? Travel = null,
    IReadOnlyList<CellName>? HomeScoped = null,
    [property: DocumentText("an avatar module's content key")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Avatar = null
) {
    /// <summary>Gets the immutable travel classes of the identity's crossing pools.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<WorldIdentityPool>? Travel { get => field; init => field = value?.ToImmutableArray(); } = Travel?.ToImmutableArray();
    /// <summary>Gets the immutable list of home-scoped facts and pools.</summary>
    [DocumentText("a fact key or pool name on the identity's own document")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CellName>? HomeScoped { get => field; init => field = value?.ToImmutableArray(); } = HomeScoped?.ToImmutableArray();
    /// <summary>Gets the facts row and capacity — <see cref="Facts"/>, or <see cref="WorldIdentityFacts.Default"/>
    /// when the section authors none.</summary>
    [JsonIgnore]
    public WorldIdentityFacts FactsOrDefault => (Facts ?? WorldIdentityFacts.Default);
    /// <summary>Returns the travel class of one of the identity's pools.</summary>
    /// <param name="pool">The pool's name on the identity's document.</param>
    /// <returns><see cref="WorldIdentityTravel.Crossing"/> when <see cref="Travel"/> names the pool crossing, else
    /// <see cref="WorldIdentityTravel.Home"/>.</returns>
    public WorldIdentityTravel TravelOf(CellName pool) {
        foreach (var entry in (Travel ?? [])) {
            if (entry.Pool == pool) {
                return entry.Class;
            }
        }

        return WorldIdentityTravel.Home;
    }
    /// <summary>Returns whether only the identity's own owner writes a fact or pool.</summary>
    /// <param name="name">The fact's full key, or the pool's name.</param>
    /// <returns><see langword="true"/> when <see cref="HomeScoped"/> names it.</returns>
    public bool IsHomeScoped(CellName name) => (HomeScoped?.Contains(value: name) == true);
}
/// <summary>Where one of an identity's record pools may go: whether a projection carries it across an authority
/// seam.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldIdentityTravel>))]
public enum WorldIdentityTravel : byte {
    /// <summary>The pool stays with the account: the player's own notes, tags and arrangement. A world on this account's
    /// host reads and writes it through the bound owned identity; a projection never carries it.</summary>
    Home,
    /// <summary>The pool crosses with the identity: discovered facts, marks, quest progress. A projection carries it to
    /// every world the identity enters, and its owner adopts what a colocated traveller carried home.</summary>
    Crossing,
}
/// <summary>The travel class of one identity record pool.</summary>
/// <param name="Pool">The pool's name on the identity's document.</param>
/// <param name="Class">Its travel class.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldIdentityPool(
    [property: DocumentName(WorldNameKind.Pool, WorldNameRole.Names)] CellName Pool,
    WorldIdentityTravel Class
);
/// <summary>Two text state rows that identify one reconnect-stable controller.</summary>
/// <param name="MachineState">The row containing the machine id.</param>
/// <param name="DeviceState">The row containing the device id.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldControllerStateSlots(
    [property: DocumentText("an identity-lane slot name")] CellName MachineState,
    [property: DocumentText("an identity-lane slot name")] CellName DeviceState
);
/// <summary>A character voice over an existing synth patch or an authored syllable sample set. HUD Text elements speak their resolved text on visible
/// arrival or change. Pitch and formant scales distinguish speakers; cadence and pace determine the integer audio-frame
/// schedule. Identity babble also uses the patch and cadence selectors; absent selectors mean no identity babble.</summary>
/// <param name="PatchId">The referenced <see cref="WorldPatch.Name"/> (must resolve when declared).</param>
/// <param name="CadenceTicks">The base spacing in 240 Hz audio ticks: 1..240 for HUD text, any positive value
/// for count-based identity babble.</param>
/// <param name="PitchThousandths">Pitch relative to the patch, 250..4000; 1000 leaves it unchanged.</param>
/// <param name="FormantThousandths">Vowel formant frequency scale, 250..4000.</param>
/// <param name="PaceThousandths">Speech speed, 250..4000; 2000 halves each character's interval.</param>
/// <param name="SampleSet">Optional syllable-bank document path, replacing synthesis for HUD text.</param>
/// <param name="Hash">Optional SHA-256 content pin of the canonical <paramref name="SampleSet"/> manifest so a
/// delivered world with no document directory resolves its voice samples through <see cref="WorldProjectionContent.Resolver"/>.</param>
/// <param name="Sounds">The optional pronunciation and pause groups.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldVoiceProfile(
    [property: DocumentText("a synth patch id")] string? PatchId = null,
    int? CadenceTicks = null,
    int PitchThousandths = 1000,
    int FormantThousandths = 1000,
    int PaceThousandths = 1000,
    [property: DocumentText("a sample set id")] string? SampleSet = null,
    [property: DocumentText("a content hash")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Hash = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldSpeechSound>? Sounds = null
);

/// <summary>Pronunciation or pause for a group of Unicode scalars. An omitted group supplies the voiced fallback.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldSpeechSound(
    [property: DocumentText("Unicode characters in this speech group")] string? Characters = null,
    int Slots = 1,
    bool Rest = false,
    int FirstHz = 0,
    int SecondHz = 0,
    int OnsetHz = 0
);
