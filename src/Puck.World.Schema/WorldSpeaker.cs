using Puck.Abstractions.Documents;
using Puck.Assets.Documents;
using System.Text.Json.Serialization;
using Puck.World.Authoring;
using Puck.Abstractions.Collections;

namespace Puck.World;

/// <summary>
/// The signal a <see cref="WorldSpeaker"/>'s feed taps — a shared source identity, never an inline
/// payload: the runtime drains each distinct source once per mix block and every feed tapping it shares that one
/// pull, so "stereo = two rows sharing a source" costs one drain. The <c>$type</c> string is the JSON discriminator,
/// matching <see cref="WorldScreenSource"/>'s convention; a new source kind is a new derived record plus its
/// <see cref="JsonDerivedTypeAttribute"/> line.
/// </summary>
[JsonDerivedType(typeof(WorldSpeakerSource.None), typeDiscriminator: "none")]
[JsonDerivedType(typeof(WorldSpeakerSource.Machine), typeDiscriminator: "machine")]
[JsonDerivedType(typeof(WorldSpeakerSource.Tune), typeDiscriminator: "tune")]
[JsonDerivedType(typeof(WorldSpeakerSource.Synth), typeDiscriminator: "synth")]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
public abstract record WorldSpeakerSource {
    private WorldSpeakerSource() {
    }

    /// <summary>No signal is bound — honest silence (the emitter holds its place; <c>audio.emitters</c> reads the
    /// state).</summary>
    public sealed record None() : WorldSpeakerSource;
    /// <summary>A named machine audio output. The source is a consumer reference only: the named machine host owns
    /// preparation, advancement, and the single drain shared by every speaker feed that names this output.</summary>
    /// <param name="Instance">The declared <see cref="WorldMachine.Name"/> instance.</param>
    /// <param name="Output">The provider audio output name exposed by that instance.</param>
    public sealed record Machine(
        [property: DocumentName(WorldNameKind.Machine, WorldNameRole.Names)] string Instance,
        [property: DocumentText("a selector in the machine provider vocabulary")] string Output
    ) : WorldSpeakerSource;
    /// <summary>A tune asset (<see cref="WorldTune"/>) played through a headless machine host — acquired while any
    /// speaker references it, released when orphaned (a runtime derivation, never a data concept).</summary>
    /// <param name="TuneId">The referenced <see cref="WorldTune.Name"/> (must resolve).</param>
    public sealed record Tune([property: DocumentText("a tune id")] string TuneId) : WorldSpeakerSource;
    /// <summary>The world voice synth playing a patch asset (<see cref="WorldPatch"/>). Patches are mono by
    /// construction: the feed's channel selectors degenerate to <c>mix</c> — documented, never rejected.</summary>
    /// <param name="PatchId">The referenced <see cref="WorldPatch.Name"/> (must resolve).</param>
    public sealed record Synth([property: DocumentText("a synth patch id")] string PatchId) : WorldSpeakerSource;
}
/// <summary>A speaker's feed — what it plays: a shared source identity, a stereo channel selector,
/// and a gain. Stereo separation is two independent speaker rows sharing one source with <c>left</c>/<c>right</c>
/// selectors and different geometry — no group/attachment construct. Mono sources (the synth) degenerate every
/// selector to <see cref="ChannelMix"/>.</summary>
/// <param name="Source">The shared source identity this feed taps.</param>
/// <param name="Channel">The stereo channel selector — <see cref="ChannelMix"/>, <see cref="ChannelLeft"/>, or
/// <see cref="ChannelRight"/>.</param>
/// <param name="Gain">The feed gain (1 = unity), as a literal, state binding or keys on a clock, bounded by
/// <see cref="CreationSoundDocument.MaxLevel"/>. Publication resolves the live value without restarting the emitter.</param>
/// <param name="Open">The share of <paramref name="Gain"/> heard while the listener stands in the open
/// (<c>listener.sheltered</c> of zero), in <c>[0, 1]</c>. Absent is one.</param>
/// <param name="Sheltered">The share of <paramref name="Gain"/> heard while the listener stands wholly sheltered
/// (<c>listener.sheltered</c> of one), in <c>[0, 1]</c>; between the two the share follows the listener's shelter
/// linearly. Absent is one, so a feed that names neither plays its gain wherever the listener stands.
/// <c>listener.sheltered</c> is the share of the world's shelter layer about the listener that is covered from the way
/// a landing particle field drifts (<c>WorldRenderParticleLanding</c>), zero in a world with none.</param>
public sealed record WorldSpeakerFeed(
    WorldSpeakerSource Source,
    [property: DocumentText("an audio channel")] string Channel,
    BindableScalar Gain,
    [property: DocumentUnit("%")] float Open = 1f,
    [property: DocumentUnit("%")] float Sheltered = 1f
) {
    /// <summary>Gets whether the feed's gain follows the listener's shelter: its <see cref="Open"/> and
    /// <see cref="Sheltered"/> shares differ from one.</summary>
    [JsonIgnore]
    public bool FollowsShelter => ((Open != 1f) || (Sheltered != 1f));

    /// <summary>Returns the share of the gain heard at a shelter.</summary>
    /// <param name="sheltered">The listener's shelter, from zero in the open to one wholly covered; clamped.</param>
    /// <returns>The share, <see cref="Open"/> blended toward <see cref="Sheltered"/> by the shelter.</returns>
    public float ShareAt(float sheltered) {
        var s = (float.IsFinite(f: sheltered) ? Math.Clamp(value: sheltered, min: 0f, max: 1f) : 0f);

        return (Open + ((Sheltered - Open) * s));
    }

    /// <summary>The left-channel selector.</summary>
    public const string ChannelLeft = "left";
    /// <summary>The mix selector — the average of both source channels.</summary>
    public const string ChannelMix = "mix";
    /// <summary>The right-channel selector.</summary>
    public const string ChannelRight = "right";
}
/// <summary>A point speaker's distance-attenuation policy, or <see langword="null"/> on the row to coalesce to the
/// <see cref="WorldAudioDefaults"/> section (<c>DefaultSpeakerRadius</c>/<c>DefaultCurve</c>).</summary>
/// <param name="Radius">The finite audible support radius in world units — at or beyond it the emitter is culled
/// (finite support is the cull).</param>
/// <param name="Curve">The falloff curve token (<see cref="WorldAudioDefaults.CurveSmoothstep"/> or
/// <see cref="WorldAudioDefaults.CurveLinear"/>), or <see langword="null"/> for the audio-defaults curve.</param>
public sealed record WorldSpeakerAttenuation([property: DocumentUnit("m")] float Radius, [property: DocumentText("a curve name")] string? Curve);
/// <summary>
/// One placeable speaker in the world — the camera family's sibling: abstract, name-keyed,
/// <c>$type</c>-discriminated, whole-row <c>UpsertSpeaker</c>/<c>RemoveSpeaker</c>. Routing chiasmus: screens
/// consume cameras; speakers consume audio sources. Omni-only v1 (no cones — stereo separation is already the feed
/// model). A new speaker kind is a new derived record plus its <see cref="JsonDerivedTypeAttribute"/> line.
/// </summary>
/// <param name="Name">The speaker's stable name — its mutation address.</param>
/// <param name="Feed">The feed it plays (source + channel + gain).</param>
/// <param name="Attenuation">The point-attenuation policy, or <see langword="null"/> to coalesce to the
/// <see cref="WorldAudioDefaults"/> section. Beds carry their own radii instead and leave this null.</param>
[JsonDerivedType(typeof(WorldSpeaker.Fixed), typeDiscriminator: "fixed")]
[JsonDerivedType(typeof(WorldSpeaker.Anchored), typeDiscriminator: "anchored")]
[JsonDerivedType(typeof(WorldSpeaker.Bed), typeDiscriminator: "bed")]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
public abstract record WorldSpeaker(
    [property: DocumentText("a speaker name")] string Name,
    WorldSpeakerFeed Feed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldSpeakerAttenuation? Attenuation
) {
    /// <summary>A speaker posed directly in world space.</summary>
    /// <param name="Name">The speaker's stable name.</param>
    /// <param name="Position">The emitter position, world space.</param>
    /// <param name="Feed">The feed it plays.</param>
    /// <param name="Attenuation">The attenuation policy, or <see langword="null"/> for the audio defaults.</param>
    public sealed record Fixed(string Name, [property: DocumentUnit("m")] DocumentVector3 Position, WorldSpeakerFeed Feed, WorldSpeakerAttenuation? Attenuation = null)
        : WorldSpeaker(
        Name: Name,
        Feed: Feed,
        Attenuation: Attenuation
    );
    /// <summary>A speaker anchored to a <see cref="WorldAnchor"/> — the entity/part/placement pose it rides supplies
    /// the live position; <paramref name="Offset"/> is the exact attachment point in the anchor's local axes on top
    /// of that. Unlike cameras, speakers resolve every anchor kind, placements included (the placement's stamped
    /// transform is reachable client-side from the definition plus the animator state).</summary>
    /// <param name="Name">The speaker's stable name.</param>
    /// <param name="Anchor">What the speaker rides (see <see cref="WorldAnchor"/>).</param>
    /// <param name="Offset">The attachment point relative to the anchor's resolved pose, in anchor-local axes.</param>
    /// <param name="Feed">The feed it plays.</param>
    /// <param name="Attenuation">The attenuation policy, or <see langword="null"/> for the audio defaults.</param>
    public sealed record Anchored(string Name, WorldAnchor Anchor, DocumentVector3 Offset, WorldSpeakerFeed Feed, WorldSpeakerAttenuation? Attenuation = null)
        : WorldSpeaker(
        Name: Name,
        Feed: Feed,
        Attenuation: Attenuation
    );
    /// <summary>An ambient bed — a region presence, not a position: center-panned, its gain an envelope of the listener's distance from
    /// <paramref name="Center"/> — full inside <paramref name="InnerRadius"/>, zero at <paramref name="Radius"/> —
    /// with its presence slew bounded by <paramref name="FadeSeconds"/>. Box extents become a later <c>$type</c>
    /// only if a sphere proves dishonest.</summary>
    /// <param name="Name">The speaker's stable name.</param>
    /// <param name="Center">The region's extent center, world space.</param>
    /// <param name="Radius">The region's outer radius — the envelope's zero and the cull edge.</param>
    /// <param name="InnerRadius">The full-presence inner radius; <c>0</c> shoulders the envelope from the center.</param>
    /// <param name="Feed">The feed it plays.</param>
    /// <param name="FadeSeconds">The presence slew bound in seconds (null = the audio defaults'
    /// <c>DefaultBedFadeSeconds</c>).</param>
    public sealed record Bed(
        string Name,
        [property: DocumentUnit("m")] DocumentVector3 Center,
        [property: DocumentUnit("m")] float Radius,
        [property: DocumentUnit("m")] float InnerRadius,
        WorldSpeakerFeed Feed,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? FadeSeconds = null
    ) : WorldSpeaker(
        Name: Name,
        Feed: Feed,
        Attenuation: null
    );
}
/// <summary>
/// One tune asset reference row — a <c>puck.tune.v1</c> document's stable name, its file path (resolved beside the
/// document that authors the row, the same rule <see cref="WorldMusicRow"/> follows), and the SHA-256 hex64 pin of the referenced document's own canonical bytes. Never embedded: the document is loaded,
/// canonicalized, and hash-verified where it is compiled, the same load-then-pin discipline <see cref="WorldMusicRow"/>
/// already applies. The hash doubles as the runtime restart discriminator: a content change restarts the tune's
/// headless host, a rename does not.
/// </summary>
/// <param name="Name">The row's stable name — its mutation address and the handle a speaker's
/// <see cref="WorldSpeakerSource.Tune"/> references.</param>
/// <param name="Source">The referenced document's file path.</param>
/// <param name="Hash">The SHA-256 hex64 of the referenced document's canonical bytes.</param>
public sealed record WorldTune(
    [property: DocumentText("a tune name")] string Name,
    [property: DocumentText("a tune's source is a document path")] string Source,
    [property: DocumentText("a content digest")] string Hash
);
/// <summary>
/// One synth-patch asset reference row — the <c>puck.synthesizer-patch.v1</c> twin of <see cref="WorldTune"/>, same
/// name/source/hash shape and load-then-pin discipline.
/// </summary>
/// <param name="Name">The row's stable name — its mutation address; referenced by
/// <see cref="WorldSpeakerSource.Synth"/> and by <see cref="WorldEmission.PatchId"/> facets.</param>
/// <param name="Source">The referenced document's file path.</param>
/// <param name="Hash">The SHA-256 hex64 of the referenced document's canonical bytes.</param>
public sealed record WorldPatch(
    [property: DocumentText("a patch name")] string Name,
    [property: DocumentText("a patch's source is a document path")] string Source,
    [property: DocumentText("a content digest")] string Hash
);
/// <summary>An emission facet — a synth voice a world row itself makes (phenomena sound like
/// themselves; a creek is not a speaker). Nullable on <see cref="WorldPlacement"/>
/// — a facet edit is the row's existing whole-row upsert. Under a repeat facet the
/// emission binds to the placement root only (an 8×8 lattice must not become 64 voices; a per-copy flag is a future
/// facet field, not a schema fork).</summary>
/// <param name="PatchId">The referenced <see cref="WorldPatch.Name"/> (must resolve).</param>
/// <param name="Level">The emitter level (1 = unity), bounded by <see cref="CreationSoundDocument.MaxLevel"/>.</param>
/// <param name="Radius">The audible support radius in world units, or <see langword="null"/> for the audio
/// defaults' <c>DefaultSpeakerRadius</c>.</param>
public sealed record WorldEmission([property: DocumentText("a synth patch id")] string PatchId, float Level, float? Radius = null);
/// <summary>
/// One world-event → sound binding — a row of the Audio section's cue table: when the named engine
/// event fires, the referenced patch voices through a short-lived transient emitter placed per <see cref="Placement"/>.
/// Event tokens are either a published engine mechanism (<see cref="EventTokens"/>) or a cue name emitted by one of
/// the same world's rules. A genre can therefore bind authored rule events without widening the engine vocabulary.
/// </summary>
/// <param name="Event">The published engine token or rule-emitted cue name.</param>
/// <param name="PatchId">The referenced <see cref="WorldPatch.Name"/> the cue voices (must resolve).</param>
/// <param name="Placement">Where the cue sounds: <see cref="PlacementAtSite"/> (spatial, at the event's world
/// position — the shimmer's audio twin; events with no derivable site fall back to the listener),
/// <see cref="PlacementListener"/> (UI feedback — rides the listener pose, so distance 0 renders full gain and the
/// mixer's on-top-of-listener pan hold centers it), or <c>emitter:&lt;name&gt;</c> (sounds from the named speaker's
/// resolved pose and support radius).</param>
/// <param name="GainThousandths">The cue's voice gain in thousandths (1000 = unity), or <see langword="null"/> for
/// unity. Bounded by <see cref="CreationSoundDocument.MaxLevel"/> × 1000 — the shared audio gain ceiling in the cue
/// table's integer unit.</param>
public sealed record WorldAudioCue(
    [property: DocumentText("an audio event")] string Event,
    [property: DocumentText("a synth patch id")] string PatchId,
    [property: DocumentText("where a cue sounds: a site, the listener, or a named speaker")] string Placement,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? GainThousandths = null
) {
    /// <summary>A capability denial — a mutate attempt without its grant, or a refused grant acquisition.</summary>
    public const string GrantDenied = "grant.denied";
    /// <summary>A director embellishment fired — fired the tick <c>MusicDirector</c> voices it, listener-placed (an
    /// embellishment carries no world site). This token is never targeted by an authored <c>audio.cues</c> row (see
    /// <see cref="ProducerBypassedTokens"/>): the voiced patch is chosen per embellishment in the <c>puck.music.v1</c>
    /// document itself (<c>MusicEmbellishmentDocument.PatchId</c>), so <c>WorldAudioDirector.SubmitEmbellishment</c>
    /// fires the transient directly rather than resolving this token against the cue table. A <c>puck.music.v1</c>
    /// transition/layer/embellishment's own <c>when</c> field never uses this token — it names the embellishment
    /// FIRING, not a condition anything arms on.</summary>
    public const string MusicEmbellishment = "music.embellishment";
    /// <summary>A music segment transition committed — fired the tick <c>MusicDirector</c> commits it, listener-
    /// placed (a transition carries no world site). A <c>puck.music.v1</c> transition's own <c>when</c> field never
    /// uses this token — it names the transition FIRING, not a condition a transition arms on.</summary>
    public const string MusicTransition = "music.transition";
    /// <summary>A world mutation applied (the edit-echo lane — fired beside the loud accept line).</summary>
    public const string MutationApplied = "mutation.applied";
    /// <summary>A world mutation rejected (validator/guard/capacity — never a grant denial).</summary>
    public const string MutationRejected = "mutation.rejected";
    /// <summary>The spatial placement token — the cue sounds at the event's world position.</summary>
    public const string PlacementAtSite = "at-site";
    /// <summary>The named-speaker placement prefix (<c>emitter:&lt;speaker-name&gt;</c>).</summary>
    public const string PlacementEmitterPrefix = "emitter:";
    /// <summary>The listener placement token — the cue rides the listener pose (centered, full gain).</summary>
    public const string PlacementListener = "listener";
    /// <summary>A local seat avatar's footstep — derived from the presentation gait phase (one footfall per half
    /// gait cycle; distance-driven, so an idle avatar is silent). Presentation-side by design.</summary>
    public const string PlayerFootstep = "player.footstep";
    /// <summary>A local seat avatar's jump takeoff. Reserved: no producer is wired yet (the client view carries no
    /// grounded/airborne signal; deriving one from Y heuristics would misfire on flying/swimming kits).</summary>
    public const string PlayerJump = "player.jump";
    /// <summary>A local seat avatar's landing. Reserved (see <see cref="PlayerJump"/>).</summary>
    public const string PlayerLand = "player.land";
    /// <summary>A body entered a named region — a <c>puck.music.v1</c> transition's <c>when</c> field names this to
    /// arm on the region-events feed's <c>RegionEnter</c> family.</summary>
    public const string RegionEnter = "region.enter";
    /// <summary>A body left a named region. See <see cref="RegionEnter"/>.</summary>
    public const string RegionExit = "region.exit";
    /// <summary>A local seat joined the roster.</summary>
    public const string SeatJoin = "seat.join";
    /// <summary>One syllable of an identity's synthesized voice babble firing — see
    /// <c>Puck.Audio.Simulation.VoiceBabbler</c> for the trigger-tick schedule and
    /// <see cref="WorldIdentityDefinition.Voice"/> for the authored per-identity selectors. Fired directly by
    /// <c>WorldAudioDirector.FireBabbleSyllable</c>, one seeded trigger per syllable, driven by
    /// <c>WorldAudioDirector.TriggerBabble</c>. Like <see cref="MusicEmbellishment"/>, this token is never targeted
    /// by an authored <c>audio.cues</c> row (see <see cref="ProducerBypassedTokens"/>) — the producer resolves it
    /// itself, per syllable, rather than through the cue table.</summary>
    public const string VoiceBabble = "voice.babble";

    /// <summary>The closed cue-event vocabulary: the validator rejects any token outside it, and this list is the
    /// published contract — new tokens appear only
    /// when the engine grows new mechanisms, never per feature.</summary>
    public static readonly IReadOnlyList<string> EventTokens = [
        MutationApplied,
        MutationRejected,
        GrantDenied,
        PlayerJump,
        PlayerLand,
        PlayerFootstep,
        SeatJoin,
        MusicTransition,
        MusicEmbellishment,
        RegionEnter,
        RegionExit,
        VoiceBabble,
    ];
    /// <summary>The sense-mappable subset of <see cref="EventTokens"/> a <c>puck.music.v1</c>
    /// transition/layer/embellishment <c>when</c> field may name — exactly the tokens the score compiler
    /// (<c>Puck.World.Server.MusicDirectorFactory.ParseFamily</c>) maps to a sense family. Single-sourced
    /// here so the validator's refusal and the compiler's mapping cannot drift: a cue-only token
    /// (<see cref="GrantDenied"/>, <see cref="MutationApplied"/>, <see cref="PlayerJump"/>, …) refuses at world
    /// validation instead of validating cleanly and then compiling to a lane that can never fire. Extend this list
    /// and that mapping together, in the same change.</summary>
    public static readonly IReadOnlyList<string> MusicWhenTokens = [
        RegionEnter,
        RegionExit,
        SeatJoin,
    ];
    /// <summary>The subset of <see cref="EventTokens"/> a producer fires directly rather than resolving against an
    /// authored <c>audio.cues</c> row: <see cref="MusicEmbellishment"/> (<c>WorldAudioDirector.SubmitEmbellishment</c>,
    /// the <c>puck.music.v1</c>-authored patch) and <see cref="VoiceBabble"/>
    /// (<c>WorldAudioDirector.FireBabbleSyllable</c>, driven by <see cref="WorldIdentityDefinition.Voice"/>).
    /// Single-sourced here so the validator's refusal and each producer's bypass cannot drift: extend this list and
    /// its producer together, in the same change.</summary>
    public static readonly IReadOnlyList<string> ProducerBypassedTokens = [
        MusicEmbellishment,
        VoiceBabble,
    ];

    /// <summary>Determines whether <paramref name="token"/> is one of the published <see cref="EventTokens"/>.</summary>
    /// <param name="token">The candidate token.</param>
    public static bool IsEventToken(string? token) => StringLists.Holds(
        value: token,
        items: EventTokens
    );
    /// <summary>Determines whether <paramref name="token"/> is one of the <see cref="MusicWhenTokens"/> a
    /// <c>puck.music.v1</c> <c>when</c> field may name.</summary>
    /// <param name="token">The candidate token.</param>
    public static bool IsMusicWhenToken(string? token) => MusicCueName(token) is not null || StringLists.Holds(
        value: token,
        items: MusicWhenTokens
    );
    /// <summary>Extracts a valid authored rule cue name from a score condition.</summary>
    public static string? MusicCueName(string? token) => token is not null && token.StartsWith("cue:", StringComparison.Ordinal) &&
        WorldGameplayCue.IsValidName(token[4..]) ? token[4..] : null;
    /// <summary>Determines whether <paramref name="token"/> is one of the <see cref="ProducerBypassedTokens"/> a
    /// producer fires directly, so an authored <c>audio.cues</c> row can never target it.</summary>
    /// <param name="token">The candidate token.</param>
    public static bool IsProducerBypassedToken(string? token) => StringLists.Holds(
        value: token,
        items: ProducerBypassedTokens
    );
}
/// <summary>
/// The world's audio host-section defaults — document defaults with the same absence-coalesce convention every
/// defaults section uses (see <see cref="WorldStorageDefaults"/>): absent-in-JSON coalesces to <see cref="Absent"/>
/// (silent); a world authors its own or inherits its basis's.
/// These are document data, not editor policy; live master volume is the <c>world.volume</c> session lever: the lever
/// owns "now" once touched, <see cref="MasterGain"/> owns boot, and <c>world.save</c> folds the lever back into
/// <see cref="MasterGain"/> (the render-levers asymmetry).
/// </summary>
/// <param name="MasterGain">The master gain the mix path applies over every emitter (1 = unity), bounded by
/// <see cref="CreationSoundDocument.MaxLevel"/>.</param>
/// <param name="DefaultSpeakerRadius">The audible support radius a point emitter coalesces to when its row declares
/// no attenuation/radius.</param>
/// <param name="DefaultCurve">The falloff curve a point emitter coalesces to: <see cref="CurveSmoothstep"/> or
/// <see cref="CurveLinear"/>.</param>
/// <param name="DefaultBedFadeSeconds">The presence slew bound a bed coalesces to when it declares none.</param>
/// <param name="Listener">The listener policy: <see cref="ListenerFocus"/> (the active view
/// camera's pose listens), <c>seat&lt;n&gt;</c> (that seat's view camera), or a declared camera name — so a stage
/// or museum world can pin its listener without touching the runtime.</param>
/// <param name="Cues">The cue table (default empty): world events tied to sound as data —
/// see <see cref="WorldAudioCue"/>.</param>
public sealed record WorldAudioDefaults(
    float MasterGain,
    float DefaultSpeakerRadius,
    [property: DocumentText("a curve name")] string DefaultCurve,
    float DefaultBedFadeSeconds,
    [property: DocumentText("a listener policy")] string Listener,
    IReadOnlyList<WorldAudioCue> Cues
) {
    /// <summary>The distance-linear finite-support falloff.</summary>
    public const string CurveLinear = "linear";
    /// <summary>The squared-smoothstep finite-support falloff.</summary>
    public const string CurveSmoothstep = "smoothstep";
    /// <summary>The focus listener policy token — the active view camera's pose listens.</summary>
    public const string ListenerFocus = "focus";

    private readonly IReadOnlyList<WorldAudioCue> m_cues = (Cues ?? []);

    /// <summary>Gets the inert absence — zero master gain (silent), zero speaker radius, no fade, no cues. The
    /// engine holds no audio posture of its own: a world AUTHORS its values or inherits them from
    /// its basis.</summary>
    public static WorldAudioDefaults Absent { get; } = new WorldAudioDefaults(
        Cues: [],
        DefaultBedFadeSeconds: 0f,
        DefaultCurve: CurveLinear,
        DefaultSpeakerRadius: 0f,
        Listener: ListenerFocus,
        MasterGain: 0f
    );
    /// <summary>Gets the cue table. The absence-coalesce lives in the accessor for the same reason
    /// <see cref="WorldHudPanel.Elements"/>'s does.</summary>
    public IReadOnlyList<WorldAudioCue> Cues {
        get => m_cues;
        init => m_cues = (value ?? []);
    }
}
