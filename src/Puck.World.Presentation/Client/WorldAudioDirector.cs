using System.Globalization;
using System.Numerics;
using System.Text;
using Puck.Abstractions.Machines;
using Puck.Abstractions;
using Puck.Maths;
using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.Audio.Mixing;
using Puck.Audio.Simulation;
using Puck.World.Audio;
using Puck.World.Protocol;

namespace Puck.World.Client;

/// <summary>
/// The client-side audio director — the seam between the world document and the mixer's emitter vocabulary.
/// <see cref="ReconcileSpeakers"/> derives the emitter table from the delivered definition (speaker rows by
/// kind, emission facets keyed by row family, creation-sound emitters per placement of a sound-bearing creation) with
/// stable emitter ids — diff-by-key: a property edit keeps its id (the mixer's coefficient ramps survive), an
/// identity change (kind, anchor kind, source identity, or the referenced asset's content hash — the restart
/// discriminator) releases the id and re-enters from silence. <see cref="Publish"/> resolves each emitter's pose per
/// produced frame — entity roots from the snapshot view, entity parts from the active look's published transform
/// slots, and placements
/// from the stamped transform (the animator's current frame for animated rows) — and publishes a
/// <see cref="AudioSnapshot"/> over a ≥4-deep slab rotation.
/// </summary>
/// <remarks>
/// <para><b>The v1 trigger policy (deliberate, documented):</b> every synth-fed emitter fires exactly one seeded
/// trigger on emitter arrival (a new or identity-recreated key) — a looping patch (no duration) sustains until the
/// emitter departs (the mixer frees unbound voices); a one-shot patch plays once. Periodic/behavioral retriggering
/// of an ORDINARY emitter is still deferred. Seeds derive from the emitter key + content signature, so a voice
/// reproduces bit for bit across runs. A pending trigger rides the next <see cref="TriggerPublishRetention"/>
/// published snapshots: the publish buffer keeps only the latest, so retention ≥ two device quanta guarantees a
/// consumer sees the event once, and the mixer's high-water sequence makes repeats free. <see cref="TriggerBabble"/>
/// is this policy's one N-per-utterance exception: given an identity, an estimated syllable count, and an utterance
/// ordinal, it drives <see cref="VoiceBabbler.ComputeTriggerTicks"/> for a cadence-jittered per-syllable tick
/// schedule, converts each tick offset to a deterministic audio-frame delay (<see cref="AudioMixer.FramesPerSimStep"/>),
/// and fires one seeded trigger PER SYLLABLE as its delay elapses (<see cref="AdvanceBabbleSchedule"/>) — never one
/// sustained tone for a whole utterance. Every syllable's seed folds the identity id, the utterance ordinal, and the
/// syllable index (never wall-clock), so a babbled utterance reproduces bit-identically across runs the same way an
/// ordinary emitter's arrival trigger does.</para>
/// <para><b>Source hosting:</b> patch registration and headless tune hosting (acquire while referenced, release when
/// orphaned, the tune hash as the restart discriminator) activate when a mixer is attached
/// (<see cref="AttachMixer"/> — the offline proof and the device pump); unattached, the director only derives and
/// publishes. Machine sources bind through <see cref="MachineSourceResolver"/> on demand: <see cref="InvalidateMachineBindings"/>
/// (wired to the binder's <c>MachinesChanged</c> event, plus attach and reconcile) marks bindings dirty and the next
/// <see cref="Publish"/> diffs the binder's live machines by reference — zero per-frame polling when no machine changed —
/// keeping the keys (<see cref="AudioSourceKey.Machine(string, string)"/>) stable across swaps.</para>
/// <para><b>Threading:</b> derivation and publishing stay on the window-pump thread, and the resolver is only
/// ever invoked there (it reads the binder's pump-owned slot table). The device pump adds two cross-thread callers —
/// <see cref="AttachMixer"/>/<see cref="DetachMixer"/> from the render service's governor and
/// <see cref="TryMixBlock"/> from the endpoint's fill thread. Snapshots cross to the audio thread through a
/// factory-backed <see cref="PublishBuffer{T}"/> (<c>AudioSnapshot</c> images filled in place and reference-counted
/// while read), so the audio thread can never see a torn slab and never contends on <c>m_gate</c>. A separate
/// <c>m_mixerGate</c> serializes mixer attachment, source binding, and <see cref="TryMixBlock"/>; strict lock order
/// is always <c>m_gate</c> then <c>m_mixerGate</c>. On steady frames <see cref="Publish"/> takes neither lock for the
/// plan walk and publishes directly into a reserved unread slab.</para>
/// </remarks>
public sealed partial class WorldAudioDirector : IWorldAudioLever, IWorldAudioFrameFeed {
    /// <summary>The <c>speaker:</c>/<c>placement:</c> derived-plan key prefixes' sibling for a music-layer bed —
    /// the tune id follows.</summary>
    private const string MusicLayerKeyPrefix = "musicLayer:";

    /// <summary>The default per-publish clock advance for cue aging: one 240 Hz sim step (the offline drivers'
    /// cadence — one publish per mixed 200-frame block). The live frame source passes its real presentation delta.</summary>
    public const float DefaultPublishDeltaSeconds = (1f / 240f);
    /// <summary>The life cap for a cue voicing a looping patch (no authored duration): 2 s of audio frames. A cue is
    /// a transient by definition — a finite patch's life derives from its own envelope (data); only the loop cap is
    /// an invariant.</summary>
    public const long LoopingCueLifeFrames = (2L * AudioMixer.SampleRate);
    /// <summary>The music-layer bed's support radius: a music layer carries no world position (it is presence
    /// everywhere, not a region), so its derived <see cref="AudioEmitterKind.Bed"/> emitter is anchored at the world
    /// origin with a radius many orders larger than any authored world extent — forcing the listener's distance
    /// always inside the full-presence band, an approximation of "no envelope" rather than an authorable value
    /// (every genre wants layered music equally global).</summary>
    public const long MusicLayerBedRadius = 1_000_000L;
    /// <summary>The transient cue-emitter pool size — capacity structure like the snapshot's emitter cap, an
    /// engine invariant rather than world data: these slots are reserved off <see cref="AudioSnapshot.DefaultMaxEmitters"/>
    /// (the reconcile overflow warning charges them), so a full derived plan can never starve a cue. A cue arriving
    /// with the pool full evicts the transient nearest its own expiry (its voice releases with the departed emitter).</summary>
    public const int TransientCueCapacity = VoiceSynth.VoiceCount + 1;
    /// <summary>How many published snapshots a pending trigger rides (see the type remarks).</summary>
    public const int TriggerPublishRetention = 8;

    private readonly WorldCreationInstances? m_animator;
    private readonly WorldClient? m_client;
    private readonly IOverlayPredicateEvaluator? m_evaluator;
    private readonly WorldPerceptionAnchor? m_perception;
    private readonly WorldSpeechClock? m_speech;
    private readonly WorldStateMirror m_gainMirror;

    private readonly WorldValueDomainGuard m_gainDomains = new() { Report = static report => EngineDiagnostics.For(source: "Puck.World.Presentation")?.WriteLine(value: report) };

    // The cumulative babble-syllable fire count this session — the voice.state echo's one monotone fact (never
    // reset), so a caller can prove multiple distinct syllables fired without racing the live transient pool's own
    // expiry.
    private ulong m_babbleFiredTotal;
    private ulong m_cueOrdinal;
    private WorldDefinition? m_definition;
    // Set on attach, reconcile with machines, resolver change, or machine-host event; cleared before syncing.
    private bool m_machineBindingsDirty;
    private bool m_hasControlWork;
    private volatile bool m_hasPublished;
    private AudioSnapshot? m_lastPublishedSlab;
    private Func<string, string, IAudioMachine?>? m_machineSourceResolver;
    private AudioMixer? m_mixer;
    private ulong m_nextTriggerSequence;
    // The world.volume session lever (the render-levers asymmetry): null until touched — the document's
    // MasterGain then owns the live gain (reconcile follows it; the offline drivers stay purely document-driven);
    // once set, the lever owns "now" for the session and world.save folds it back into an authored audio section.
    private float? m_sessionMasterVolume;

    // Revision gates for gain and pose resolution on steady frames.
    private bool m_gainsInitialized;
    private int m_lastGainRevision;
    private int m_lastGainInstalls;
    private int m_lastGainLifetime;
    private ulong m_lastGainEngineTick;
    private ulong m_lastGainPreviousEngineTick;
    private float m_lastGainFraction;
    private bool m_posesInitialized;
    private long m_lastClientPoseRevision;
    private long m_lastAnimatorPoseRevision;

    private readonly PublishBuffer<AudioSnapshot> m_buffer = new(create: static () => new AudioSnapshot());
    private readonly AudioEmitter[] m_stagedEmitters = new AudioEmitter[AudioSnapshot.DefaultMaxEmitters];
    private readonly int[] m_stagedTriggerPlans = new int[AudioSnapshot.DefaultMaxEmitters];
    // Looping synth emitter ids that were culled outside support (so a reconcile while culled re-arms arrival trigger).
    private readonly HashSet<int> m_culledLoopingIds = [];
    private readonly List<EmitterPlan> m_plan = new();
    // The stable-id registry: emitter key → (id, identity signature). Survives reconciles so property edits keep
    // their mixer ramp state; an identity change re-keys (a fresh id ramps in from silence).
    private readonly Dictionary<string, EmitterIdentity> m_registry = new(comparer: StringComparer.Ordinal);
    private readonly List<PendingTrigger> m_pendingTriggers = new();
    // The pending voice-babble syllable schedule, aged by AdvanceBabbleSchedule — one entry per syllable still
    // waiting to fire.
    private readonly List<ScheduledBabbleTrigger> m_scheduledBabble = new();
    // The mixer-facing patch registration set (world patch rows by id + inline creation-sound patches by emitter
    // key) — applied on attach and on every reconcile while attached.
    private readonly List<(string Id, VoicePatch Patch)> m_patchSet = new();
    // The headless tune hosts, by tune id (live only while a mixer is attached).
    private readonly Dictionary<string, TuneHost> m_tuneHosts = new(comparer: StringComparer.Ordinal);
    // The live machine bindings by named output: each distinct key drains once per mix block.
    // Guarded by m_mixerGate (SyncMachineSources syncs it under m_gate -> m_mixerGate, DetachMixer clears it).
    private readonly Dictionary<AudioSourceKey, MachineBinding> m_machineBindings = new();
    private readonly List<AudioSourceKey> m_machineBindingScratch = new();
    // Director control/cue/plan gate. Strict lock order: ALWAYS m_gate before m_mixerGate; TryMixBlock never takes m_gate.
    private readonly Lock m_gate = new();
    // Mixer mutation & TryMixBlock gate: taken on attach/detach/reconcile/speech/machine-rebind and by TryMixBlock.
    private readonly Lock m_mixerGate = new();
    // THE CUE TABLE, derived at reconcile: event token → its cue rows (gain in Q16, placement resolved to a
    // kind + optional speaker name). Cue patches are world patch rows, so the ordinary patch-set registration covers them.
    private readonly Dictionary<string, List<CueRow>> m_cueRows = new(comparer: StringComparer.Ordinal);
    // The live transient cue emitters (bounded by TransientCueCapacity; aged by the publish clock).
    private readonly List<TransientCue> m_transients = new(capacity: TransientCueCapacity);
    // The last patch fired per cue token — the speaker.state echo's monotone cue fact (never reset, ordinal-sorted
    // for a stable echo), so a caller can prove a cue FIRED without racing the live transient pool's own expiry —
    // the same anti-race posture m_babbleFiredTotal takes for voice.state.
    private readonly SortedDictionary<string, string> m_lastCueByToken = new(comparer: StringComparer.Ordinal);
    private int m_nextEmitterId = 1;
    private FixedQ4816 m_defaultCueRadius = FixedQ4816.FromInteger(value: 8L);
    private FixedComplex m_lastListenerYaw = FixedComplex.MultiplicativeIdentity;
    // The seat slot the listener last resolved to, or -1 when it follows a camera or no seat: a delivered cue is heard
    // only when that seat's own view admitted it (WorldGameplayCue.AdmitsSeat).
    private int m_listenerSeat = -1;
    // The delivered score's active layers as of the last delivered tick (PresentDeliveredCues): the derived layer-bed
    // plan is re-reconciled against them whenever they change, without waiting for the next definition delivery.
    private IReadOnlyList<MusicActiveLayer> m_activeMusicLayers = [];

    /// <summary>The live master gain in Q16 — the value an attached mixer's <c>MasterGainQ16</c> follows: the
    /// document master gain until the <c>world.volume</c> session lever engages, the lever thereafter (see
    /// <see cref="SetMasterVolume"/>).</summary>
    public int MasterGainQ16 { get; private set; } = 65536;
    /// <summary>Gets where the latest publish placed the listener, in world space, or <see langword="null"/> before the
    /// first: the point a presentation asks the renderer for the listener's shelter about.</summary>
    public Vector3? ListenerPosition { get; private set; }
    /// <summary>Gets or sets the listener's shelter (<c>listener.sheltered</c>): the share of the world's shelter layer
    /// about the listener that is covered, from zero in the open to one wholly covered, which a feed that names an
    /// <see cref="WorldSpeakerFeed.Open"/> or <see cref="WorldSpeakerFeed.Sheltered"/> share scales its gain by from the
    /// next publish. A presentation sets it from the renderer's reading; zero, the default, reads open, so an offline
    /// mix and a world with no shelter hear every feed in the open.</summary>
    public float ListenerSheltered { get; set; }

    /// <summary>Gets the synthesizer a world's <c>tunes</c> row plays through, made from the tune's audio document; the
    /// composition root supplies the machine that synthesizes it. Without one a tune plays silent and is reported.</summary>
    public Func<Puck.Assets.Documents.AudioDocument, IAudioBlockSource>? TuneSources { get; init; }

    /// <summary>Initializes the director over the client view and the animated-placement pool. Both are nullable so
    /// the offline driver (the audio-mix proof) runs the same derivation headlessly: without a client, entity-anchored
    /// emitters resolve absent (honest silence); without an animator, placements resolve through the static stamp math.</summary>
    /// <param name="client">The snapshot-fed entity view, or <see langword="null"/> headless.</param>
    /// <param name="animator">The animated-placement replay pool, or <see langword="null"/> headless.</param>
    /// <param name="perception">The per-seat perception anchor a seat-relative anchor resolves through, or
    /// <see langword="null"/> headless (such anchors then resolve absent).</param>
    /// <param name="speech">The speech clock a recent-speaker anchor reads, or <see langword="null"/> headless.</param>
    /// <param name="evaluator">The predicate evaluator a ranked camera anchor list selects through, or
    /// <see langword="null"/> (every candidate condition then holds).</param>
    public WorldAudioDirector(WorldClient? client, WorldCreationInstances? animator, WorldPerceptionAnchor? perception = null, WorldSpeechClock? speech = null, IOverlayPredicateEvaluator? evaluator = null) {
        m_client = client;
        m_animator = animator;
        m_perception = perception;
        m_speech = speech;
        m_evaluator = evaluator;
        m_gainMirror = (client?.StateMirror ?? new WorldStateMirror(view: new WorldDocumentStateView(definition: () => m_definition!)));
    }

    /// <summary>The live master volume — the session lever when engaged, else the document master gain, which the
    /// <c>world.volume</c> echo reports.</summary>
    public float EffectiveMasterVolume {
        get {
            lock (m_gate) {
                return (m_sessionMasterVolume ?? (m_definition?.Audio.MasterGain ?? 1f));
            }
        }
    }
    /// <summary>The derived emitter count (the plan's row count, before any capacity refusal).</summary>
    public int EmitterCount => m_plan.Count;
    /// <summary>The live transient-cue count (the <c>speaker.state</c> echo's cue meter).</summary>
    public int LiveCueCount {
        get {
            lock (m_gate) {
                return m_transients.Count;
            }
        }
    }
    /// <summary>The machine-source resolver: screen slot → the live <see cref="IAudioMachine"/>, or
    /// <see langword="null"/> for an empty (or capability-less) slot. Wired once by the frame source to
    /// <see cref="WorldScreenBinder.AudioOutput"/>; invoked only from <see cref="Publish"/> (the pump thread) when
    /// bindings are dirty — it reads pump-owned binder state. Null headless: machine-fed emitters then render honest silence.</summary>
    public Func<string, string, IAudioMachine?>? MachineSourceResolver {
        get => m_machineSourceResolver;
        set {
            if (!ReferenceEquals(objA: m_machineSourceResolver, objB: value)) {
                m_machineSourceResolver = value;
                InvalidateMachineBindings();
            }
        }
    }
    /// <inheritdoc/>
    public void InvalidateMachineBindings() => Volatile.Write(location: ref m_machineBindingsDirty, value: true);
    /// <summary>Whether a mixer is currently attached (the device pump's live/silent echo).</summary>
    public bool MixerAttached => (Volatile.Read(location: ref m_mixer) is not null);
    /// <inheritdoc/>
    public float? SessionMasterVolume {
        get {
            lock (m_gate) {
                return m_sessionMasterVolume;
            }
        }
    }

    // Admit one plan row: resolve its stable id against the registry (keep on identical signature; retire + reissue
    // on an identity change — the fresh id re-enters the mixer from silence), classify its pose and gain revision
    // requirements, pre-resolve static placements and literal gains, and arm the arrival trigger for synth-fed rows
    // (staged when the emitter enters support so culled rows do not drop their arrival trigger).
    private void Admit(EmitterPlan plan, string signatureToken) {
        var signature = ProbeHash.Compute(values: signatureToken);
        var arrived = true;

        if (m_registry.TryGetValue(
            key: plan.Key,
            value: out var existing
        )) {
            if (existing.Signature == signature) {
                plan.Id = existing.Id;
                arrived = false;
            } else {
                _ = m_culledLoopingIds.Remove(item: existing.Id);
                plan.Id = m_nextEmitterId++;
                m_registry[plan.Key] = new EmitterIdentity(
                    Id: plan.Id,
                    Signature: signature
                );
            }
        } else {
            plan.Id = m_nextEmitterId++;
            m_registry[plan.Key] = new EmitterIdentity(
                Id: plan.Id,
                Signature: signature
            );
        }

        var maxRadius = (plan.MaxRadius.Value / 65536f);

        plan.MaxRadiusSquared = (maxRadius * maxRadius);
        ClassifyPose(plan: ref plan);
        ClassifyGain(plan: ref plan);

        if (
            (plan.Source.Kind == AudioSourceKind.Synth) &&
            (plan.Source.Id is { } patchId)
        ) {
            // The seed folds the key and the identity signature: the same authored content reproduces the voice bit
            // for bit; a content change re-seeds with the new identity.
            plan.SynthSeed = (ProbeHash.Compute(values: plan.Key) ^ signature);
            plan.IsLoopingSynth = (TryFindPatch(patchId: patchId, patch: out var patch) && (patch.DurationFrames == 0));
            plan.NeedsArrivalTrigger = (arrived || (plan.IsLoopingSynth && m_culledLoopingIds.Contains(item: plan.Id)));
        }

        m_plan.Add(item: plan);
    }
    private void ClassifyPose(ref EmitterPlan plan) {
        if (plan.Anchor.Kind == EmitterAnchorKind.Fixed) {
            plan.PoseKind = EmitterPoseKind.Static;
            plan.LastPosition = plan.Anchor.Position;
            plan.LastResolved = true;

            return;
        }

        switch (plan.Anchor.Anchor) {
            case null:
                plan.PoseKind = EmitterPoseKind.Static;
                plan.LastPosition = plan.Anchor.Offset;
                plan.LastResolved = true;

                break;
            case WorldAnchor.Placement placementAnchor when (m_definition is { } definition): {
                    var row = WorldDefinitionRows.FindPlacement(
                        id: placementAnchor.PlacementId,
                        placements: definition.Placements
                    );

                    if ((row is null) || (row.Deal is not null)) {
                        plan.PoseKind = EmitterPoseKind.Static;
                        plan.LastResolved = false;
                    } else if (
                        (row.Attach is null) &&
                        (row.Inhabit is null) &&
                        !(m_animator?.HasPlacementRegistration(placementId: placementAnchor.PlacementId) ?? false)
                    ) {
                        plan.PoseKind = EmitterPoseKind.Static;
                        if (WorldAnchorPoses.TryRestPlacement(
                            definition: definition,
                            placementId: placementAnchor.PlacementId,
                            pose: out var restPose,
                            shapeId: placementAnchor.ShapeId
                        )) {
                            plan.LastPosition = (restPose.Position + Vector3.Transform(value: plan.Anchor.Offset, rotation: restPose.Orientation));
                            plan.LastResolved = true;
                        } else {
                            plan.LastResolved = false;
                        }
                    } else {
                        plan.PoseKind = EmitterPoseKind.Tracked;
                    }

                    break;
                }
            case WorldAnchor.Entity or WorldAnchor.Group:
                plan.PoseKind = EmitterPoseKind.Tracked;

                break;
            default:
                plan.PoseKind = EmitterPoseKind.Always;

                break;
        }
    }
    private void ClassifyGain(ref EmitterPlan plan) {
        if (plan.Gain is not { } gain) {
            plan.GainKind = EmitterGainKind.Literal;
            plan.GainInitialized = true;

            return;
        }

        if (gain.Keys is not null) {
            plan.GainKind = EmitterGainKind.Keyed;
            plan.GainInitialized = false;
        } else if (gain.Binding is not null) {
            plan.GainKind = EmitterGainKind.Bound;
            plan.GainInitialized = false;
        } else {
            plan.GainQ16 = GainQ16(gain: m_gainDomains.Resolve(
                mirror: m_gainMirror,
                field: WorldValueFields.SpeakerGain,
                scalar: in gain,
                value: m_gainMirror.Scalar(scalar: in gain, fallback: 1f),
                fallback: 1f,
                site: in plan.GainSite
            ));
            plan.GainKind = EmitterGainKind.Literal;
            plan.GainInitialized = true;
        }
    }
    private bool TryFindPatch(string patchId, out VoicePatch patch) {
        foreach (var (id, candidate) in m_patchSet) {
            if (string.Equals(
                a: id,
                b: patchId,
                comparisonType: StringComparison.Ordinal
            )) {
                patch = candidate;

                return true;
            }
        }

        patch = default;

        return false;
    }
    private void AdmitEmission(string key, EmitterAnchor anchor, WorldEmission emission, WorldAudioDefaults audio, WorldDefinition definition) {
        Admit(
            plan: new EmitterPlan {
                Key = key,
                Kind = AudioEmitterKind.Point,
                Anchor = anchor,
                MinRadius = FixedQ4816.Zero,
                MaxRadius = FixedQ4816.FromDouble(value: (emission.Radius ?? audio.DefaultSpeakerRadius)),
                Curve = CurveOf(token: audio.DefaultCurve),
                FadeFrames = 0,
                GainQ16 = GainQ16(gain: emission.Level),
                Channel = AudioChannel.Mix,
                Source = AudioSourceKey.Synth(patchId: emission.PatchId),
            },
            signatureToken: $"emission|{PatchHash(
                definition: definition,
                patchId: emission.PatchId
            )}"
        );
    }
    // Ages the pending babble schedule by this publish's clock advance (see ElapsedFrames) and fires every syllable
    // whose scheduled delay has elapsed — one FireBabbleSyllable call per syllable, never a single collapsed
    // trigger for the whole utterance. Runs BEFORE PublishTransients so a syllable firing this publish lands in the
    // SAME snapshot's transient emission.
    private void AdvanceBabbleSchedule(float deltaSeconds) {
        if (m_scheduledBabble.Count == 0) {
            return;
        }

        var elapsedFrames = ElapsedFrames(deltaSeconds: deltaSeconds);

        for (var index = (m_scheduledBabble.Count - 1); (index >= 0); index--) {
            var pending = m_scheduledBabble[index];

            pending.RemainingFrames -= elapsedFrames;

            if (pending.RemainingFrames > 0) {
                m_scheduledBabble[index] = pending;

                continue;
            }

            m_scheduledBabble.RemoveAt(index: index);
            FireBabbleSyllable(
                patchId: pending.PatchId,
                seed: pending.Seed
            );
        }
    }
    private static string AnchorKindToken(WorldAnchor anchor) => anchor switch {
        WorldAnchor.Entity => "entity",
        WorldAnchor.EntityPart => "entityPart",
        WorldAnchor.Seat => "seat",
        WorldAnchor.RecentSpeaker => "recentSpeaker",
        _ => "placement",
    };
    // ---- small shared derivations ----------------------------------------------------------------------------------

    // An anchored emitter resolves its anchor's pose every publish through the one resolver (WorldAnchorPoses), and its
    // offset in that pose's axes; a seat-relative anchor resolves for seat 1, since a speaker has no enclosing seat.
    private static EmitterAnchor AnchorOf(WorldAnchor? anchor, Vector3 offset) => EmitterAnchor.Anchored(anchor: anchor, offset: offset);
    // ---- source hosting --------------------------------------------------------------------------------------------

    // Apply the derived bindings to the attached mixer: master gain, the patch set, and tune acquire/release with
    // the tune HASH as the restart discriminator. No mixer attached = derivation only. Caller holds m_gate and m_mixerGate.
    private void ApplyMixerBindingsLocked() {
        if (
            (m_mixer is not { } mixer) ||
            (m_definition is not { } definition)
        ) {
            return;
        }

        mixer.MasterGainQ16 = MasterGainQ16;

        // Retire patch slots whose id left the derived plan BEFORE re-registering the live set,
        // so the bounded table is not filled by the carcasses of churned sound emitters across reconciles.
        var livePatchIds = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var (id, _) in m_patchSet) {
            _ = livePatchIds.Add(item: id);
        }

        mixer.RetirePatches(live: livePatchIds);

        foreach (var (id, patch) in m_patchSet) {
            mixer.RegisterPatch(
                id: id,
                patch: in patch
            );
        }

        // The referenced-tune set: acquire a headless host per tune some plan row taps; release orphans; a hash
        // change restarts the host honestly, the same release+recreate approach the placement animator uses.
        List<string>? orphaned = null;
        List<string>? unloadable = null;

        foreach (var (tuneId, host) in m_tuneHosts) {
            if (FindReferencedTune(
                definition: definition,
                tuneId: tuneId
            ) is not { } tune) {
                (orphaned ??= new List<string>()).Add(item: tuneId);
            } else if (!string.Equals(
                a: tune.Hash,
                b: host.Hash,
                comparisonType: StringComparison.Ordinal
            )) {
                (host.Source as IDisposable)?.Dispose();
                if (CreateTuneHost(documentDirectory: definition.DocumentDirectory, mixer: mixer, tune: tune) is { } replacement) {
                    m_tuneHosts[tuneId] = replacement;
                } else {
                    (unloadable ??= new List<string>()).Add(item: tuneId);
                }
            }
        }

        foreach (var tuneId in (orphaned ?? [])) {
            mixer.RemoveSource(key: AudioSourceKey.Tune(id: tuneId));
            (m_tuneHosts[tuneId].Source as IDisposable)?.Dispose();
            _ = m_tuneHosts.Remove(key: tuneId);
        }
        foreach (var tuneId in (unloadable ?? [])) {
            mixer.RemoveSource(key: AudioSourceKey.Tune(id: tuneId));
            _ = m_tuneHosts.Remove(key: tuneId);
        }

        foreach (var plan in m_plan) {
            if (
                (plan.Source.Kind == AudioSourceKind.Tune) &&
                (plan.Source.Id is { } tuneId) &&
                !m_tuneHosts.ContainsKey(key: tuneId) &&
                (FindTune(
                definition: definition,
                tuneId: tuneId
            ) is { } tune) &&
                (CreateTuneHost(documentDirectory: definition.DocumentDirectory, mixer: mixer, tune: tune) is { } created)
            ) {
                m_tuneHosts[tuneId] = created;
            }
        }
    }
    // Rebuild the event → cue-row table from the delivered Audio section (called under the gate from reconcile).
    private void BuildCueTable(WorldAudioDefaults audio) {
        m_cueRows.Clear();

        foreach (var cue in audio.Cues) {
            CuePlacement placement;
            string? speakerName = null;

            if (string.Equals(
                a: cue.Placement,
                b: WorldAudioCue.PlacementListener,
                comparisonType: StringComparison.Ordinal
            )) {
                placement = CuePlacement.Listener;
            } else if (cue.Placement.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: WorldAudioCue.PlacementEmitterPrefix
            )) {
                placement = CuePlacement.Emitter;
                speakerName = cue.Placement[WorldAudioCue.PlacementEmitterPrefix.Length..];
            } else {
                placement = CuePlacement.AtSite;
            }

            if (!m_cueRows.TryGetValue(
                key: cue.Event,
                value: out var rows
            )) {
                m_cueRows[cue.Event] = rows = new List<CueRow>();
            }

            rows.Add(item: new CueRow(
                PatchId: cue.PatchId,
                GainQ16: ((int)((((long)(cue.GainThousandths ?? 1000)) * 65536L) / 1000L)),
                Placement: placement,
                SpeakerName: speakerName
            ));
        }
    }
    private static string ChannelToken(AudioChannel channel) => channel switch {
        AudioChannel.Left => "left",
        AudioChannel.Right => "right",
        _ => "mix",
    };
    // The distinct external (machine/tune) source identities the derived plan taps — the mixer binds one source slot
    // per identity, so this is the plan's real demand on the bounded source table. Synth-fed rows register a patch,
    // not a source, so they do not count here.
    private int CountDistinctExternalSources() {
        var seen = new HashSet<AudioSourceKey>();

        foreach (var plan in m_plan) {
            if (plan.Source.Kind is AudioSourceKind.Machine or AudioSourceKind.Tune) {
                _ = seen.Add(item: plan.Source);
            }
        }

        return seen.Count;
    }
    // A cue's life derives from its own patch envelope (data): a finite patch lives its duration + release plus one
    // sim step of slack; a looping patch takes the invariant cap (a cue is a transient by definition). A patch the
    // table no longer carries gets one step (its trigger would drop in the mixer anyway).
    private long CueLifeFrames(string patchId) => (TryFindPatch(patchId: patchId, patch: out var patch)
        ? ((patch.DurationFrames > 0)
            ? ((((long)patch.DurationFrames) + patch.ReleaseFrames) + AudioMixer.FramesPerSimStep)
            : LoopingCueLifeFrames)
        : AudioMixer.FramesPerSimStep);
    private static AudioAttenuationCurve CurveOf(string token) =>
        (string.Equals(
            a: token,
            b: WorldAudioDefaults.CurveLinear,
            comparisonType: StringComparison.Ordinal
        )
            ? AudioAttenuationCurve.Linear
            : AudioAttenuationCurve.Smoothstep
        );
    private static string CurveToken(AudioAttenuationCurve curve) =>
        ((curve == AudioAttenuationCurve.Linear)
            ? WorldAudioDefaults.CurveLinear
            : WorldAudioDefaults.CurveSmoothstep
        );
    private void DeriveCreationSounds(WorldDefinition definition, WorldAudioDefaults audio) {
        foreach (var placement in definition.Placements) {
            // A dealt template sounds nothing itself; its dealt children carry its creation and emission.
            if (
                (placement.Deal is not null) ||
                (WorldDefinitionRows.FindCreation(
                creations: definition.Creations,
                id: placement.ShownPrototypeId
            ) is not { } creation) ||
                (creation.Document.Behavior?.Sounds is not { Count: > 0 } sounds)
            ) {
                continue;
            }

            foreach (var sound in sounds) {
                // The inline patch registers under the emitter key itself — a per-emitter voice identity that can
                // never collide with a world patch row's id (the "sound:" prefix is not a legal row reference).
                var key = $"sound:{placement.Id}:{sound.Name}";

                m_patchSet.Add(item: (Id: key, Patch: WorldVoicePatchFactory.FromDocument(document: sound.Patch)));
                Admit(
                    plan: new EmitterPlan {
                        Key = key,
                        Kind = AudioEmitterKind.Point,
                        Anchor = AnchorOf(anchor: new WorldAnchor.Placement(PlacementId: placement.Id, ShapeId: sound.ShapeId), offset: Vector3.Zero),
                        MinRadius = FixedQ4816.Zero,
                        MaxRadius = FixedQ4816.FromDouble(value: (sound.Radius ?? audio.DefaultSpeakerRadius)),
                        Curve = CurveOf(token: audio.DefaultCurve),
                        FadeFrames = 0,
                        GainQ16 = GainQ16(gain: (sound.Level ?? 1f)),
                        Channel = AudioChannel.Mix,
                        Source = AudioSourceKey.Synth(patchId: key),
                    },
                    signatureToken: $"sound|{creation.Hash}"
                );
            }
        }
    }
    private void DeriveEmissionFacets(WorldDefinition definition, WorldAudioDefaults audio) {
        foreach (var placement in definition.Placements) {
            if (
                (placement.Emission is { } emission) &&
                (placement.Deal is null)
            ) {
                // Root-only under Pattern (documented on WorldPlacement): the emission binds the placement root, and an
                // attached row whose carrier is not live this frame resolves no pose, so it goes silent.
                AdmitEmission(
                    key: $"placement:{placement.Id}",
                    anchor: AnchorOf(anchor: new WorldAnchor.Placement(PlacementId: placement.Id, ShapeId: null), offset: Vector3.Zero),
                    emission: emission,
                    audio: audio,
                    definition: definition
                );
            }
        }
    }
    // One continuous Bed emitter per sounding layer's tune — a tune not (yet) declared on this definition is skipped
    // rather than admitted silent (a defensive skip, never a policy). A key that drops out because its tune left the
    // active set also drops out of m_plan, and ApplyMixerBindings releases the tune's host, so the NEXT time the layer
    // joins (on its authored grid point, MusicLayer.At) its tune starts again from its head and ramps in from silence.
    private void DeriveMusicLayers(WorldDefinition definition, WorldAudioDefaults audio) {
        foreach (var active in m_activeMusicLayers) {
            var layer = active.Layer;
            var tuneId = layer.TuneId;
            if (FindTune(
                definition: definition,
                tuneId: tuneId
            ) is not { } tune) {
                continue;
            }

            Admit(
                plan: new EmitterPlan {
                    Key = $"{MusicLayerKeyPrefix}{tuneId}",
                    Kind = AudioEmitterKind.Bed,
                    Anchor = EmitterAnchor.FixedPoint(position: Vector3.Zero),
                    MinRadius = FixedQ4816.FromInteger(value: MusicLayerBedRadius),
                    MaxRadius = FixedQ4816.FromInteger(value: MusicLayerBedRadius),
                    FadeFrames = FadeFrames(seconds: audio.DefaultBedFadeSeconds),
                    GainQ16 = GainQ16(layer.GainThousandths / 1000f),
                    Channel = AudioChannel.Mix,
                    Source = AudioSourceKey.Tune(id: tuneId),
                },
                signatureToken: $"musicLayer|tune:{tuneId}:{tune.Hash}"
            );
        }
    }
    // ---- derivation ------------------------------------------------------------------------------------------------

    private void DeriveSpeakers(WorldDefinition definition, WorldAudioDefaults audio) {
        for (var index = 0; (index < definition.Speakers.Count); index++) {
            var speaker = definition.Speakers[index];
            var key = $"speaker:{speaker.Name}";
            var source = SourceKey(source: speaker.Feed.Source);
            var gain = GainQ16(gain: (speaker.Feed.Gain.Literal ?? 1f));
            var channel = (speaker.Feed.Channel switch {
                WorldSpeakerFeed.ChannelLeft => AudioChannel.Left,
                WorldSpeakerFeed.ChannelRight => AudioChannel.Right,
                _ => AudioChannel.Mix,
            });

            switch (speaker) {
                case WorldSpeaker.Bed bed:
                    AdmitSpeaker(
                        speaker: speaker,
                        index: index,
                        plan: new EmitterPlan {
                            Key = key,
                            Kind = AudioEmitterKind.Bed,
                            Anchor = EmitterAnchor.FixedPoint(position: bed.Center),
                            MinRadius = FixedQ4816.FromDouble(value: bed.InnerRadius),
                            MaxRadius = FixedQ4816.FromDouble(value: bed.Radius),
                            FadeFrames = FadeFrames(seconds: (bed.FadeSeconds ?? audio.DefaultBedFadeSeconds)),
                            GainQ16 = gain,
                            Channel = channel,
                            Source = source,
                        },
                        signatureToken: $"bed|{SourceSignature(
                            source: speaker.Feed.Source,
                            definition: definition
                        )}"
                    );

                    break;
                case WorldSpeaker.Fixed fixedSpeaker:
                    AdmitSpeaker(
                        speaker: speaker,
                        index: index,
                        plan: PointPlan(
                            key: key,
                            anchor: EmitterAnchor.FixedPoint(position: fixedSpeaker.Position),
                            attenuation: speaker.Attenuation,
                            audio: audio,
                            gain: gain,
                            channel: channel,
                            source: source
                        ),
                        signatureToken: $"fixed|{SourceSignature(
                            source: speaker.Feed.Source,
                            definition: definition
                        )}"
                    );

                    break;
                case WorldSpeaker.Anchored anchored:
                    AdmitSpeaker(
                        speaker: speaker,
                        index: index,
                        plan: PointPlan(
                            key: key,
                            anchor: AnchorOf(
                                anchor: anchored.Anchor,
                                offset: anchored.Offset
                            ),
                            attenuation: speaker.Attenuation,
                            audio: audio,
                            gain: gain,
                            channel: channel,
                            source: source
                        ),
                        signatureToken: $"anchored|{AnchorKindToken(anchor: anchored.Anchor)}|{SourceSignature(
                            source: speaker.Feed.Source,
                            definition: definition
                        )}"
                    );

                    break;
            }
        }
    }
    private void AdmitSpeaker(EmitterPlan plan, WorldSpeaker speaker, int index, string signatureToken) {
        plan.Gain = speaker.Feed.Gain;
        plan.Shelter = (speaker.Feed.FollowsShelter ? speaker.Feed : null);
        plan.GainSite = new WorldValueSite(Index: index, Inner: "feed", Section: "speakers");
        Admit(plan: plan, signatureToken: signatureToken);
    }
    // The publish clock's real-time advance in audio frames — shared by PublishTransients (ages the live cue pool)
    // and AdvanceBabbleSchedule (ages the pending syllable schedule).
    private static long ElapsedFrames(float deltaSeconds) => ((long)MathF.Round(x: (MathF.Max(
        x: deltaSeconds,
        y: 0f
    ) * AudioMixer.SampleRate)));
    private void EvictNearestExpiry() {
        var victim = 0;

        for (var index = 1; (index < m_transients.Count); index++) {
            if (m_transients[index].RemainingFrames < m_transients[victim].RemainingFrames) {
                victim = index;
            }
        }

        m_transients.RemoveAt(index: victim);
    }
    private static int FadeFrames(float seconds) => ((int)MathF.Round(x: (seconds * AudioMixer.SampleRate)));
    private WorldTune? FindReferencedTune(WorldDefinition definition, string tuneId) {
        foreach (var plan in m_plan) {
            if (
                (plan.Source.Kind == AudioSourceKind.Tune) &&
                string.Equals(
                a: plan.Source.Id,
                b: tuneId,
                comparisonType: StringComparison.Ordinal
            )
            ) {
                return FindTune(
                    definition: definition,
                    tuneId: tuneId
                );
            }
        }

        return null;
    }
    private static WorldTune? FindTune(WorldDefinition definition, string tuneId) {
        foreach (var tune in definition.Tunes) {
            if (string.Equals(
                a: tune.Name,
                b: tuneId,
                comparisonType: StringComparison.Ordinal
            )) {
                return tune;
            }
        }

        return null;
    }
    // Fires one babble syllable through the same transient-cue mechanism SubmitEmbellishment uses for a
    // fire-time-chosen patch: a short-lived listener-placed emitter plus one seeded trigger, recorded under
    // WorldAudioCue.VoiceBabble so speaker.state's live cue tail (and a future HUD caption reading the same cue —
    // see the type remarks) resolve it the same way every other cue resolves. No per-syllable world site is
    // resolvable yet (an identity is not correlated to a live body here), so every syllable is listener-placed —
    // the same honest simplification SubmitEmbellishment already takes.
    private void FireBabbleSyllable(string patchId, ulong seed) {
        var id = m_nextEmitterId++;

        if (m_transients.Count >= TransientCueCapacity) {
            EvictNearestExpiry();
        }

        m_transients.Add(item: new TransientCue {
            Id = id,
            Token = WorldAudioCue.VoiceBabble,
            PatchId = patchId,
            GainQ16 = 65536,
            Placement = CuePlacement.Listener,
            Site = default,
            SpeakerName = null,
            RemainingFrames = CueLifeFrames(patchId: patchId),
        });
        m_lastCueByToken[key: WorldAudioCue.VoiceBabble] = patchId;
        SubmitTrigger(
            emitterId: id,
            gainQ16: 65536,
            patchId: patchId,
            seed: seed
        );
        m_babbleFiredTotal++;
    }
    private static int GainQ16(float gain) => ((int)FixedQ4816.FromDouble(value: gain).Value);
    // A Q16 gain scaled by its feed's share at the listener's shelter, the share itself quantized to Q16.
    private static int ShelteredGainQ16(int gainQ16, float share) => ((int)((((long)gainQ16) * GainQ16(gain: share)) >> 16));
    private bool HasPatch(string patchId) => TryFindPatch(patchId: patchId, patch: out _);
    private static string PatchHash(WorldDefinition definition, string patchId) {
        foreach (var patch in definition.Patches) {
            if (string.Equals(
                a: patch.Name,
                b: patchId,
                comparisonType: StringComparison.Ordinal
            )) {
                return patch.Hash;
            }
        }

        return string.Empty;
    }
    private EmitterPlan PointPlan(string key, EmitterAnchor anchor, WorldSpeakerAttenuation? attenuation, WorldAudioDefaults audio, int gain, AudioChannel channel, AudioSourceKey source) => new() {
        Key = key,
        Kind = AudioEmitterKind.Point,
        Anchor = anchor,
        // Points shoulder from their center (min 0); the attenuation radius (row or audio-defaults) is the finite
        // support edge — a full-gain inner band is a bed concept.
        MinRadius = FixedQ4816.Zero,
        MaxRadius = FixedQ4816.FromDouble(value: (attenuation?.Radius ?? audio.DefaultSpeakerRadius)),
        Curve = CurveOf(token: (attenuation?.Curve ?? audio.DefaultCurve)),
        FadeFrames = 0,
        GainQ16 = gain,
        Channel = channel,
        Source = source,
    };
    // Emit the live transient cue emitters into the slab (FIRST — the reserved pool always lands) and age them by
    // this publish's clock advance. Placement resolution per kind: at-site holds the event position; listener rides
    // the slab's already-resolved listener (distance 0 = full gain, and the mixer's on-top-of-listener pan hold
    // centers it); emitter follows the named speaker's live plan pose and support radius (falling back to the
    // listener while the speaker is absent).
    private void PublishTransients(AudioSnapshot slab, ReadOnlySpan<DynamicTransform> transforms, float deltaSeconds) {
        if (m_transients.Count == 0) {
            return;
        }

        var elapsedFrames = ElapsedFrames(deltaSeconds: deltaSeconds);

        for (var index = (m_transients.Count - 1); (index >= 0); index--) {
            var transient = m_transients[index];
            var position = slab.Listener.Position;
            var minRadius = FixedQ4816.Zero;
            var maxRadius = m_defaultCueRadius;
            var curve = CurveOf(token: (m_definition?.Audio.DefaultCurve ?? WorldAudioDefaults.CurveSmoothstep));

            switch (transient.Placement) {
                case CuePlacement.AtSite:
                    position = FixedVector3.FromVector3(value: transient.Site);

                    break;
                case CuePlacement.Emitter:
                    if (
                        TryFindSpeakerPlan(
                        name: transient.SpeakerName,
                        plan: out var speakerPlan
                    ) &&
                        TryResolvePosition(
                        plan: in speakerPlan,
                        position: out var resolved,
                        transforms: transforms
                    )
                    ) {
                        position = FixedVector3.FromVector3(value: resolved);
                        minRadius = speakerPlan.MinRadius;
                        maxRadius = speakerPlan.MaxRadius;
                        curve = speakerPlan.Curve;
                    }

                    break;
                case CuePlacement.Listener:
                default:
                    break;
            }

            _ = slab.TryAddEmitter(emitter: new AudioEmitter(
                Id: transient.Id,
                Kind: AudioEmitterKind.Point,
                Position: position,
                MinRadius: minRadius,
                MaxRadius: maxRadius,
                Curve: curve,
                FadeFrames: 0,
                GainQ16: transient.GainQ16,
                Channel: AudioChannel.Mix,
                Source: AudioSourceKey.Synth(patchId: transient.PatchId)
            ));

            transient.RemainingFrames -= elapsedFrames;

            if (transient.RemainingFrames <= 0) {
                m_transients.RemoveAt(index: index);
            } else {
                m_transients[index] = transient;
            }
        }
    }
    private (Vector3 Eye, Vector3 Forward)? ResolveCameraListener(string name, ReadOnlySpan<DynamicTransform> transforms) {
        if (m_definition is not { } definition) {
            return null;
        }

        foreach (var camera in definition.Cameras) {
            if (!string.Equals(
                a: camera.Name,
                b: name,
                comparisonType: StringComparison.Ordinal
            )) {
                continue;
            }

            // Only a program that stays on its own reference pose has a listener pose this derivation can resolve: an
            // anchor op re-seats the eye on a subject only the render path resolves.
            if (camera.Rig.AnchorOp is not null) {
                return null;
            }

            // The anchor the camera rides for seat 1: the bare anchor or the winning ranked candidate.
            var cameraAnchor = WorldSeatAnchors.SelectAnchor(
                camera: camera,
                candidateIndex: out _,
                evaluator: m_evaluator,
                slot: 0
            );

            // An unanchored world-axis offset aimed at a world point has a directly resolvable listener pose.
            if (cameraAnchor is null) {
                return (((camera.Rig.OffsetOp is { WorldAxes: true } fixedOffset) && (camera.Rig.LookAtOp is { Subject: WorldCameraSubject.WorldPoint aim }))
                    ? (Eye: fixedOffset.Value.Value, Forward: (aim.Point.Value - fixedOffset.Value.Value))
                    : ((Vector3 Eye, Vector3 Forward)?)null
                );
            }

            // An offset in the anchor's own axes places the eye on the anchor's pose, facing its forward.
            if (
                (camera.Rig.OffsetOp is not { WorldAxes: false } follow) ||
                !TryResolveAnchorPose(anchor: cameraAnchor, pose: out var pose, transforms: transforms)
            ) {
                return null;
            }

            return (
                Eye: (pose.Position + Vector3.Transform(value: follow.Value, rotation: pose.Orientation)),
                Forward: Vector3.Transform(value: -Vector3.UnitZ, rotation: pose.Orientation)
            );
        }

        return null;
    }
    private AudioListener ResolveListener(ReadOnlySpan<WorldSeatCameraPose> seats, ReadOnlySpan<DynamicTransform> transforms) {
        var (eye, forward) = ResolveListenerPose(
            seats: seats,
            transforms: transforms
        );
        // The yaw rotor maps listener-local (X = right, Y = forward) into world (X, Z); building it from the planar
        // RIGHT vector r = (−fz, fx) makes an emitter on the listener's geometric right pan right (front/back fold
        // to center in the mixer's pan law, so only the right axis carries meaning).
        var planar = new Vector2(
            x: forward.X,
            y: forward.Z
        );

        if (planar.LengthSquared() > 1e-6f) {
            planar = Vector2.Normalize(value: planar);
            m_lastListenerYaw = new FixedComplex(
                Real: FixedQ4816.FromDouble(value: -planar.Y),
                Imaginary: FixedQ4816.FromDouble(value: planar.X)
            ).Normalize();
        }

        return new AudioListener(
            Position: FixedVector3.FromVector3(value: eye),
            Yaw: m_lastListenerYaw
        );
    }
    // The listener policy: focus = the first joined seat's resolved view camera (the editor rig when that
    // seat edits — the frame source resolves the SAME rig the seat renders through); seat<n> pins that seat (falling
    // back to focus while it is unjoined); a camera name resolves the declared camera row. No candidate at all
    // (headless, no seats) listens from the origin facing -Z.
    //
    private (Vector3 Eye, Vector3 Forward) ResolveListenerPose(ReadOnlySpan<WorldSeatCameraPose> seats, ReadOnlySpan<DynamicTransform> transforms) {
        var listener = (m_definition?.Audio.Listener ?? WorldAudioDefaults.ListenerFocus);

        if (
            PrincipalTokens.TryParseSeat(
            number: out var seat,
            token: listener
        ) &&
            ((seat - 1) is var slot) &&
            (((uint)slot) < ((uint)seats.Length)) &&
            seats[slot].Joined
        ) {
            m_listenerSeat = slot;

            return (Eye: seats[slot].Eye, Forward: seats[slot].Forward);
        }

        if (
            !string.Equals(
            a: listener,
            b: WorldAudioDefaults.ListenerFocus,
            comparisonType: StringComparison.Ordinal
        ) &&
            !PrincipalTokens.TryParseSeat(
            number: out _,
            token: listener
        ) &&
            (ResolveCameraListener(
            name: listener,
            transforms: transforms
        ) is { } pinned)
        ) {
            m_listenerSeat = -1;

            return pinned;
        }

        for (var candidateSlot = 0; (candidateSlot < seats.Length); candidateSlot++) {
            if (seats[candidateSlot].Joined) {
                m_listenerSeat = candidateSlot;

                return (Eye: seats[candidateSlot].Eye, Forward: seats[candidateSlot].Forward);
            }
        }

        m_listenerSeat = -1;

        return (Eye: Vector3.Zero, Forward: new Vector3(
            x: 0f,
            y: 0f,
            z: -1f
        ));
    }
    // Drop registry rows whose key left the derived plan, so a re-authored row later re-enters from silence with a
    // fresh id rather than inheriting a stale ramp. The plan's keys are hashed once (regardless of registry size) so
    // the whole retire pass is O(registry + plan), never O(registry * plan).
    private void RetireDepartedKeys() {
        var live = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var plan in m_plan) {
            _ = live.Add(item: plan.Key);
        }

        List<string>? departed = null;

        foreach (var key in m_registry.Keys) {
            if (!live.Contains(item: key)) {
                (departed ??= new List<string>()).Add(item: key);
            }
        }

        foreach (var key in (departed ?? [])) {
            if (m_registry.Remove(key: key, value: out var removed)) {
                _ = m_culledLoopingIds.Remove(item: removed.Id);
            }
        }
    }
    private static AudioSourceKey SourceKey(WorldSpeakerSource source) => source switch {
        WorldSpeakerSource.Machine machine => AudioSourceKey.Machine(
        instance: machine.Instance,
        output: machine.Output
    ),
        WorldSpeakerSource.Tune tune => AudioSourceKey.Tune(id: tune.TuneId),
        WorldSpeakerSource.Synth synth => AudioSourceKey.Synth(patchId: synth.PatchId),
        _ => AudioSourceKey.None,
    };
    // The source half of an emitter's identity signature: the source shape plus the referenced asset's content HASH
    // (the restart discriminator — a tune/patch content change re-keys the emitter; a gain edit does not).
    private static string SourceSignature(WorldSpeakerSource source, WorldDefinition definition) => source switch {
        WorldSpeakerSource.Machine machine => $"machine:{machine.Instance}:{machine.Output}",
        WorldSpeakerSource.Tune tune => $"tune:{tune.TuneId}:{FindTune(
        definition: definition,
        tuneId: tune.TuneId
    )?.Hash}",
        WorldSpeakerSource.Synth synth => $"synth:{synth.PatchId}:{PatchHash(
        definition: definition,
        patchId: synth.PatchId
    )}",
        _ => "none",
    };
    // One speaker row's live binding status: what its source identity resolves to RIGHT NOW (under the gate).
    private string SourceStatus(in AudioSourceKey source) => source.Kind switch {
        AudioSourceKind.Machine => (m_machineBindings.ContainsKey(key: source)
        ? "bound"
        : "silent(no-machine)"),
        AudioSourceKind.Tune => (((source.Id is { } tuneId) && m_tuneHosts.ContainsKey(key: tuneId))
        ? "bound"
        : ((m_mixer is null)
            ? "silent(no-device)"
            : "silent(no-tune)")),
        AudioSourceKind.Synth => (((source.Id is { } patchId) && HasPatch(patchId: patchId))
        ? "bound"
        : "faulted(no-patch)"),
        _ => "silent(no-source)",
    };
    private static string SourceToken(in AudioSourceKey source) => source.Kind switch {
        AudioSourceKind.Machine => $"machine:{source.Slot}",
        AudioSourceKind.Tune => $"tune:{source.Id}",
        AudioSourceKind.Synth => $"synth:{source.Id}",
        _ => "none",
    };
    // Diff the binder's live machines against the cached bindings for every machine-fed plan row — invoked from
    // Publish ONLY when m_machineBindingsDirty is set (by attach, reconcile, resolver change, or the binder's
    // MachinesChanged event). Zero work on steady frames.
    private void SyncMachineSources() {
        Volatile.Write(location: ref m_machineBindingsDirty, value: false);

        var resolver = m_machineSourceResolver;

        if ((resolver is null) || (Volatile.Read(location: ref m_mixer) is null)) {
            return;
        }

        lock (m_gate) {
            lock (m_mixerGate) {
                if (m_mixer is not { } mixer) {
                    return;
                }

                foreach (var plan in m_plan) {
                    if (plan.Source.Kind != AudioSourceKind.Machine) {
                        continue;
                    }

                    if (
                        (plan.Source.MachineInstance is not { } instance) ||
                        (plan.Source.MachineOutput is not { } output)
                    ) {
                        continue;
                    }

                    var live = resolver(
                        instance,
                        output
                    );
                    var bound = m_machineBindings.TryGetValue(
                        key: plan.Source,
                        value: out var binding
                    );

                    if (live is null) {
                        if (bound) {
                            mixer.RemoveSource(key: plan.Source);
                            _ = m_machineBindings.Remove(key: plan.Source);
                        }
                    } else if (
                        !bound ||
                        !ReferenceEquals(
                        objA: binding.Machine,
                        objB: live
                    )
                    ) {
                        var source = new MachineBlockSource(machine: live);

                        m_machineBindings[plan.Source] = new MachineBinding(
                            Machine: live,
                            Source: source
                        );
                        mixer.SetSource(
                            key: plan.Source,
                            source: source
                        );
                    } else {
                        mixer.SetSource(
                            key: plan.Source,
                            source: binding.Source
                        );
                    }
                }

                // Retire bindings whose slot no longer feeds any plan row (an eject, or the speaker rows departed).
                foreach (var slot in m_machineBindings.Keys) {
                    var referenced = false;

                    foreach (var plan in m_plan) {
                        if (
                            (plan.Source.Kind == AudioSourceKind.Machine) &&
                            (plan.Source == slot)
                        ) {
                            referenced = true;

                            break;
                        }
                    }

                    if (!referenced) {
                        m_machineBindingScratch.Add(item: slot);
                    }
                }

                foreach (var slot in m_machineBindingScratch) {
                    mixer.RemoveSource(key: slot);
                    _ = m_machineBindings.Remove(key: slot);
                }

                m_machineBindingScratch.Clear();
            }
        }
    }
    private bool TryFindSpeakerPlan(string? name, out EmitterPlan plan) {
        if (name is not null) {
            var key = $"speaker:{name}";

            foreach (var candidate in m_plan) {
                if (string.Equals(
                    a: candidate.Key,
                    b: key,
                    comparisonType: StringComparison.Ordinal
                )) {
                    plan = candidate;

                    return true;
                }
            }
        }

        plan = default;

        return false;
    }
    // ---- pose resolution -------------------------------------------------------------------------------------------

    // An emitter's position this publish: a fixed point, or its anchor's pose with the offset in the anchor's own axes
    // (WorldSpeaker.Anchored's contract), absent while the anchored thing is not drawn.
    private bool TryResolvePosition(in EmitterPlan plan, ReadOnlySpan<DynamicTransform> transforms, out Vector3 position) {
        var anchor = plan.Anchor;

        if (anchor.Kind == EmitterAnchorKind.Fixed) {
            position = anchor.Position;

            return true;
        }

        if (!TryResolveAnchorPose(anchor: anchor.Anchor, pose: out var pose, transforms: transforms)) {
            position = default;

            return false;
        }

        position = (pose.Position + Vector3.Transform(value: anchor.Offset, rotation: pose.Orientation));

        return true;
    }
    // An anchor's pose through the one resolver, for seat 1. Without a client to read body poses from, only a placement
    // (at rest) and the world frame resolve.
    private bool TryResolveAnchorPose(WorldAnchor? anchor, ReadOnlySpan<DynamicTransform> transforms, out SdfAnchor pose) {
        if (m_client is { } client) {
            return WorldAnchorPoses.TryResolve(
                anchor: anchor,
                pose: out pose,
                scope: new WorldAnchorScope(
                    Perception: m_perception,
                    Source: client,
                    Speech: m_speech,
                    Stamps: m_animator,
                    Transforms: transforms
                )
            );
        }

        switch (anchor) {
            case null:
                pose = new SdfAnchor(Position: Vector3.Zero, Orientation: Quaternion.Identity);

                return true;
            case WorldAnchor.Placement placement when (m_definition is { } definition):
                return WorldAnchorPoses.TryRestPlacement(
                    definition: definition,
                    placementId: placement.PlacementId,
                    pose: out pose,
                    shapeId: placement.ShapeId
                );
            default:
                pose = default;

                return false;
        }
    }

    /// <summary>Attaches a mixer: registers the current patch set, sets its master gain, and activates tune
    /// acquire/release hosting (sources bind now and follow every reconcile until detached). Machine sources apply
    /// on the next pump-thread publish (their resolver reads pump-owned binder state) — at most one frame of
    /// machine silence after an attach.</summary>
    /// <param name="mixer">The mixer to bind sources into.</param>
    public void AttachMixer(AudioMixer mixer) {
        ArgumentNullException.ThrowIfNull(argument: mixer);

        lock (m_gate) {
            lock (m_mixerGate) {
                Volatile.Write(location: ref m_mixer, value: mixer);
                Volatile.Write(location: ref m_machineBindingsDirty, value: true);
                ApplyMixerBindingsLocked();
                StartStandingLoopsLocked(mixer: mixer);
                foreach (var playback in m_textSpeech.Values) {
                    mixer.SetSource(key: playback.Key, source: playback.Source);
                }
            }
        }
    }
    // A looping voice is triggered once, when its emitter arrives, and the trigger rides a few published snapshots.
    // A mixer that joins after those (a device that opened late, an offline render) would never sound it, so a joining
    // mixer is given every loop whose trigger has already gone by. A loop still waiting on its trigger is left to it.
    private void StartStandingLoopsLocked(AudioMixer mixer) {
        foreach (var plan in m_plan) {
            if (
                !plan.IsLoopingSynth ||
                plan.NeedsArrivalTrigger ||
                (plan.Source.Id is not { } patchId) ||
                mixer.Synth.Sounds(emitterId: plan.Id) ||
                m_pendingTriggers.Exists(match: pending => (pending.Trigger.EmitterId == plan.Id)) ||
                !TryFindPatch(patchId: patchId, patch: out var patch)
            ) {
                continue;
            }

            _ = mixer.Synth.Trigger(patch: in patch, seed: plan.SynthSeed, gainQ16: 65536, emitterId: plan.Id);
        }
    }
    /// <summary>Mixes the latest published snapshot through a mixer of the caller's own, outside the device: the
    /// world's synthesized voices as they stand, held still for as many blocks as the caller asks. A machine's, a
    /// tune's and a speech source's samples are drained once, by the device's mixer, so they are silent here.</summary>
    /// <param name="mixer">The caller's mixer, which is given the world's patches and every standing loop it does not
    /// sound yet.</param>
    /// <param name="stereoInterleaved">The block to fill, at most <see cref="AudioMixer.MaxBlockFrames"/> frames.</param>
    /// <returns><see langword="false"/> when nothing has been published yet; the block is then untouched.</returns>
    public bool TryMixOffline(AudioMixer mixer, Span<short> stereoInterleaved) {
        ArgumentNullException.ThrowIfNull(argument: mixer);

        if (!m_hasPublished) {
            return false;
        }

        lock (m_gate) {
            mixer.MasterGainQ16 = MasterGainQ16;
            foreach (var (id, patch) in m_patchSet) {
                mixer.RegisterPatch(id: id, patch: in patch);
            }

            StartStandingLoopsLocked(mixer: mixer);
        }

        return m_buffer.Read(
            state: new MixReadState(Mixer: mixer, StereoInterleaved: stereoInterleaved),
            read: static (scoped in AudioSnapshot snapshot, long _, scoped MixReadState state) => {
                state.Mixer.MixBlock(snapshot: snapshot, stereoInterleaved: state.StereoInterleaved);

                return true;
            }
        );
    }
    /// <summary>The deterministic <c>audio.emitters</c> listing: one segment per derived emitter — id, key, kind,
    /// source token, channel, last published gain, and radii (never live poses).</summary>
    public string DescribeEmitters() {
        lock (m_gate) {
            if (m_plan.Count == 0) {
                return "[audio.emitters: none derived]";
            }

            var builder = new StringBuilder(value: "[audio.emitters:");

            for (var index = 0; (index < m_plan.Count); index++) {
                var plan = m_plan[index];

                _ = builder.Append(
                    provider: CultureInfo.InvariantCulture,
                    handler: $"{((index == 0)
                    ? " "
                    : " | ")}{plan.Id} {plan.Key} {((plan.Kind == AudioEmitterKind.Bed)
                    ? "bed"
                    : "point")} {SourceToken(source: plan.Source)} {ChannelToken(channel: plan.Channel)} gain={(((double)plan.GainQ16) / 65536.0):0.###} min={((double)plan.MinRadius):0.###} max={((double)plan.MaxRadius):0.###} curve={CurveToken(curve: plan.Curve)}"
                );
            }

            return builder.Append(value: ']').ToString();
        }
    }
    /// <summary>The <c>speaker.state</c> echo — the live per-row status joining <c>audio.state</c>'s device facts:
    /// for every derived speaker row, every placement emission facet (the two point-position facts a live pose
    /// can drive; a placement's attach facet is what makes the latter move), and every active music-layer bed
    /// its kind, source token, binding status (bound / silent-with-reason / faulted), the last published resolved
    /// position (or <c>unresolved</c> for an absent anchor — the verdict for an inactive attach carrier too, since an
    /// unresolvable anchor is an absent emitter), and whether the listener currently sits inside its finite support
    /// (<c>inMix</c>) — always <c>y</c> for a music-layer bed, whose radius is engineered to be unconditional; then
    /// the live transient-cue tail (token + remaining life, an embellishment included) and the monotone
    /// <c>lastCue:&lt;token&gt;=&lt;patch&gt;</c> tail (the last patch fired per cue token, never reset — the fact a
    /// proof reads to show a cue fired without racing the live pool's expiry). Live facts move frame to
    /// frame — a proof asserts presence/shape, never exact poses.</summary>
    public string DescribeSpeakerState() {
        lock (m_gate) {
            lock (m_mixerGate) {
                var builder = new StringBuilder(value: "[speaker.state:");
                var wrote = false;

                foreach (var plan in m_plan) {
                    var isSpeaker = plan.Key.StartsWith(
                        comparisonType: StringComparison.Ordinal,
                        value: "speaker:"
                    );
                    var isEmission = plan.Key.StartsWith(
                        comparisonType: StringComparison.Ordinal,
                        value: "placement:"
                    );
                    var isMusicLayer = plan.Key.StartsWith(
                        comparisonType: StringComparison.Ordinal,
                        value: MusicLayerKeyPrefix
                    );

                    if (
                        !isSpeaker &&
                        !isEmission &&
                        !isMusicLayer
                    ) {
                        continue;
                    }

                    var name = (isSpeaker
                        ? plan.Key["speaker:".Length..]
                        : plan.Key
                    );
                    var position = (plan.LastResolved
                        ? VectorText.Compact(decimals: 1, padded: true, parenthesised: true, value: plan.LastPosition).ToString()
                        : "unresolved"
                    );

                    _ = builder.Append(
                        provider: CultureInfo.InvariantCulture,
                        handler: $"{(wrote
                        ? " | "
                        : " ")}{name} {((plan.Kind == AudioEmitterKind.Bed)
                        ? "bed"
                        : "point")} {SourceToken(source: plan.Source)} {SourceStatus(source: plan.Source)} pos={position} inMix={((plan.LastResolved && plan.LastInSupport)
                        ? "y"
                        : "n")}"
                    );
                    wrote = true;
                }

                if (!wrote) {
                    _ = builder.Append(value: " none declared");
                }

                _ = builder.Append(
                    provider: CultureInfo.InvariantCulture,
                    handler: $" | cues {m_transients.Count}"
                );

                foreach (var transient in m_transients) {
                    _ = builder.Append(
                        provider: CultureInfo.InvariantCulture,
                        handler: $" cue:{transient.Token}={transient.PatchId}"
                    );
                }

                foreach (var lastCue in m_lastCueByToken) {
                    _ = builder.Append(
                        provider: CultureInfo.InvariantCulture,
                        handler: $" lastCue:{lastCue.Key}={lastCue.Value}"
                    );
                }

                return builder.Append(value: ']').ToString();
            }
        }
    }
    /// <summary>The <c>voice.state</c> echo — the live voice-babble status beside <c>audio.state</c>'s device facts
    /// and <c>speaker.state</c>'s per-row facts: the delivered definition's single identity id (or <c>none</c>),
    /// its authored voice selectors (<c>none</c> or <c>patch:&lt;id&gt;/cadence:&lt;ticks&gt;</c>), how many
    /// syllable triggers remain scheduled, how many <c>voice.babble</c> cue transients are currently live, and the
    /// cumulative fired count (monotone — never resets, so a caller can prove multiple distinct syllables fired
    /// without racing the live pool's own expiry). A pure presentation read — no server routing needed, the same
    /// local-read posture <c>speaker.state</c>/<c>audio.emitters</c> already take.</summary>
    public string DescribeVoiceState() {
        lock (m_gate) {
            var identityId = (m_definition?.Identity?.Id.Value ?? "none");
            var voiceToken = ((m_definition?.Identity?.Voice is { PatchId: { } patchId, CadenceTicks: { } cadenceTicks })
                ? $"patch:{patchId}/cadence:{cadenceTicks}"
                : "none"
            );
            var liveCount = 0;

            foreach (var transient in m_transients) {
                if (string.Equals(
                    a: transient.Token,
                    b: WorldAudioCue.VoiceBabble,
                    comparisonType: StringComparison.Ordinal
                )) {
                    liveCount++;
                }
            }

            return string.Create(
                provider: CultureInfo.InvariantCulture,
                handler: $"[voice.state: identity={identityId} voice={voiceToken} scheduled={m_scheduledBabble.Count} live={liveCount} fired={m_babbleFiredTotal} textStarted={m_textSpeechStarted} textSources={m_textSpeech.Count}]"
            );
        }
    }
    /// <summary>Releases every hosted tune source, unbinds every machine source, and detaches the mixer.</summary>
    public void DetachMixer() {
        lock (m_gate) {
            lock (m_mixerGate) {
                foreach (var host in m_tuneHosts.Values) {
                    m_mixer?.RemoveSource(key: AudioSourceKey.Tune(id: host.TuneId));
                    (host.Source as IDisposable)?.Dispose();
                }

                m_tuneHosts.Clear();

                foreach (var slot in m_machineBindings.Keys) {
                    m_mixer?.RemoveSource(key: slot);
                }

                m_machineBindings.Clear();
                foreach (var playback in m_textSpeech.Values) {
                    m_mixer?.RemoveSource(key: playback.Key);
                }
                Volatile.Write(location: ref m_mixer, value: null);
            }
        }
    }
    /// <summary>The at-site position a mutation's cue can derive, or <see langword="null"/>: upserts carry their
    /// row's authored pose in the mutation payload; removals and section-wide edits have no single site (their cues
    /// fall back to the listener placement — honest, documented).</summary>
    /// <remarks>The payload is the row as its submitter wrote it. The document resolves a row's state-backed values
    /// in a private copy on the way to applying it. A missing or state-backed position has no site in this payload,
    /// applied or refused. A parented, attached or surface-projected placement likewise needs a document or live
    /// frame unavailable in this payload, so it has no site here. References in unrelated fields do not hide a literal position.</remarks>
    /// <param name="mutation">The mutation the edit echo answered, or <see langword="null"/>.</param>
    public static Vector3? MutationSite(WorldMutation? mutation) => mutation switch {
        WorldMutation.UpsertScreen { Screen.Origin: { Reference: null } origin } => origin.Value,
        WorldMutation.UpsertPlacement { Placement: { Parent: null, Attach: null, Surface: null, Position.Reference: null } placement } =>
            WorldPlacementFrameCompilation.LocalFrame(inheritScale: out _, parent: null, row: placement, worldSeed: 0UL).Position,
        WorldMutation.UpsertSpeaker { Speaker: WorldSpeaker.Fixed { Position: { Reference: null } position } } => position.Value,
        WorldMutation.UpsertSpeaker { Speaker: WorldSpeaker.Bed { Center: { Reference: null } center } } => center.Value,
        WorldMutation.UpsertCamera { Camera: { Anchor: null, Rig: { } rig } } when ((rig.OrbitOp is { } orbit)
            ? (orbit.PivotOffset?.Reference is null)
            : (rig.OffsetOp is null or { Value: { Reference: null } })) => WorldCameraRigCompiler.AuthoredPosition(program: rig),
        _ => null,
    };
    /// <summary>Resolves this frame's listener and emitter poses and publishes one snapshot from the slab rotation.
    /// Returns the published snapshot (the offline driver mixes it directly).</summary>
    /// <param name="transforms">The frame's packed dynamic transforms (empty headless — entity-part anchors then resolve
    /// absent).</param>
    /// <param name="seats">The per-slot resolved view-camera poses (the listener policy's candidates).</param>
    /// <param name="deltaSeconds">The clock advance since the previous publish — ages the transient cue pool. The
    /// default is one sim step (the offline drivers publish once per mixed block); the live frame source passes its
    /// clamped presentation delta.</param>
    public AudioSnapshot Publish(ReadOnlySpan<DynamicTransform> transforms, ReadOnlySpan<WorldSeatCameraPose> seats, float deltaSeconds = DefaultPublishDeltaSeconds) {
        if (Volatile.Read(location: ref m_machineBindingsDirty)) {
            SyncMachineSources();
        }

        var listener = ResolveListener(
            seats: seats,
            transforms: transforms
        );
        var listenerEye = new Vector3(
            x: (listener.Position.X.Value / 65536f),
            y: (listener.Position.Y.Value / 65536f),
            z: (listener.Position.Z.Value / 65536f)
        );
        ListenerPosition = listenerEye;
        var elapsedFrames = ElapsedFrames(deltaSeconds: deltaSeconds);

        // Gain revision gate: literal gains never re-resolve; bound gains re-resolve only when mirror revision/installs/
        // lifetime move (or while moving slots interpolate across a new fraction); keyed gains also follow clock motion.
        var gainRevision = m_gainMirror.Revision;
        var gainInstalls = m_gainMirror.Installs;
        var gainLifetime = m_gainMirror.Lifetime;
        var gainEngineTick = m_gainMirror.EngineTick;
        var gainPrevEngineTick = m_gainMirror.PreviousEngineTick;
        var gainFraction = m_gainMirror.PresentationFraction;
        var gainStateMoved = (
            !m_gainsInitialized ||
            (gainRevision != m_lastGainRevision) ||
            (gainInstalls != m_lastGainInstalls) ||
            (gainLifetime != m_lastGainLifetime)
        );
        var gainFractionMoved = (gainFraction != m_lastGainFraction);
        var gainClockMoved = (
            gainFractionMoved ||
            (gainEngineTick != m_lastGainEngineTick) ||
            (gainPrevEngineTick != m_lastGainPreviousEngineTick)
        );
        var boundGainDirty = (gainStateMoved || (m_gainMirror.HasMovingSlots && gainFractionMoved));
        var keyedGainDirty = (gainStateMoved || gainClockMoved);

        m_gainsInitialized = true;
        m_lastGainRevision = gainRevision;
        m_lastGainInstalls = gainInstalls;
        m_lastGainLifetime = gainLifetime;
        m_lastGainEngineTick = gainEngineTick;
        m_lastGainPreviousEngineTick = gainPrevEngineTick;
        m_lastGainFraction = gainFraction;

        // Pose revision gate: static placements and fixed points never re-resolve; entity/group/animated-placement
        // anchors re-resolve only when the client's render-pose revision or the animator's pose revision moves.
        var clientPoseRev = (m_client?.RenderPoseRevision ?? 0L);
        var animatorPoseRev = (m_animator?.PoseRevision ?? 0L);
        var trackedPosesDirty = (
            !m_posesInitialized ||
            (clientPoseRev != m_lastClientPoseRevision) ||
            (animatorPoseRev != m_lastAnimatorPoseRevision)
        );

        m_posesInitialized = true;
        m_lastClientPoseRevision = clientPoseRev;
        m_lastAnimatorPoseRevision = animatorPoseRev;

        var stagedCount = 0;
        var stagedTriggerCount = 0;

        for (var index = 0; (index < m_plan.Count); index++) {
            var plan = m_plan[index];
            var planChanged = false;

            if (
                (plan.PoseKind == EmitterPoseKind.Always) ||
                ((plan.PoseKind == EmitterPoseKind.Tracked) && trackedPosesDirty)
            ) {
                if (TryResolvePosition(
                    plan: in plan,
                    position: out var resolvedPosition,
                    transforms: transforms
                )) {
                    if (!plan.LastResolved || (plan.LastPosition != resolvedPosition)) {
                        plan.LastResolved = true;
                        plan.LastPosition = resolvedPosition;
                        planChanged = true;
                    }
                } else {
                    if (plan.LastResolved || plan.LastInSupport) {
                        plan.LastResolved = false;
                        plan.LastInSupport = false;
                        planChanged = true;
                    }

                    if (plan.FadeOutRemainingFrames > 0) {
                        plan.FadeOutRemainingFrames = 0;
                        planChanged = true;
                    }
                    if (plan.WasInSlab) {
                        plan.WasInSlab = false;
                        if (plan.IsLoopingSynth) {
                            plan.NeedsArrivalTrigger = true;
                            _ = m_culledLoopingIds.Add(item: plan.Id);
                        }
                        planChanged = true;
                    }

                    if (planChanged) {
                        m_plan[index] = plan;
                    }

                    continue;
                }
            } else if (!plan.LastResolved) {
                continue;
            }

            var position = plan.LastPosition;
            var inSupport = (Vector3.DistanceSquared(
                value1: position,
                value2: listenerEye
            ) < plan.MaxRadiusSquared);

            if (plan.LastInSupport != inSupport) {
                plan.LastInSupport = inSupport;
                planChanged = true;
            }

            // Cull outside support before resolving dynamic gains or building an emitter. A previously active emitter
            // keeps a brief fade-out grace (FadeFrames for beds, plus one sim step of ramp slack) so its mixer channel
            // ramps smoothly to silence before leaving the slab.
            var emitToSlab = inSupport;

            if (inSupport) {
                var grace = ((plan.Kind == AudioEmitterKind.Bed)
                    ? (plan.FadeFrames + AudioMixer.FramesPerSimStep)
                    : AudioMixer.FramesPerSimStep);

                if (plan.FadeOutRemainingFrames != grace) {
                    plan.FadeOutRemainingFrames = grace;
                    planChanged = true;
                }
            } else if (plan.FadeOutRemainingFrames > 0) {
                emitToSlab = true;
                plan.FadeOutRemainingFrames = Math.Max(val1: 0L, val2: (plan.FadeOutRemainingFrames - elapsedFrames));
                planChanged = true;
            }

            if (!emitToSlab) {
                if (plan.GainKind != EmitterGainKind.Literal && plan.GainInitialized) {
                    plan.GainInitialized = false;
                    planChanged = true;
                }
                if (plan.WasInSlab) {
                    plan.WasInSlab = false;
                    if (plan.IsLoopingSynth) {
                        plan.NeedsArrivalTrigger = true;
                        _ = m_culledLoopingIds.Add(item: plan.Id);
                    }
                    planChanged = true;
                }

                if (planChanged) {
                    m_plan[index] = plan;
                }

                continue;
            }

            if (
                (plan.GainKind != EmitterGainKind.Literal) &&
                (plan.Gain is { } gain) &&
                (!plan.GainInitialized || ((plan.GainKind == EmitterGainKind.Keyed) ? keyedGainDirty : boundGainDirty))
            ) {
                var resolvedGainQ16 = GainQ16(gain: m_gainDomains.Resolve(
                    mirror: m_gainMirror,
                    field: WorldValueFields.SpeakerGain,
                    scalar: in gain,
                    value: m_gainMirror.Scalar(scalar: in gain, fallback: 1f),
                    fallback: 1f,
                    site: in plan.GainSite
                ));

                if ((plan.GainQ16 != resolvedGainQ16) || !plan.GainInitialized) {
                    plan.GainQ16 = resolvedGainQ16;
                    plan.GainInitialized = true;
                    planChanged = true;
                }
            }

            if (!plan.WasInSlab) {
                plan.WasInSlab = true;
                planChanged = true;
            }

            if (plan.NeedsArrivalTrigger) {
                plan.NeedsArrivalTrigger = false;
                _ = m_culledLoopingIds.Remove(item: plan.Id);
                if (stagedTriggerCount < m_stagedTriggerPlans.Length) {
                    m_stagedTriggerPlans[stagedTriggerCount++] = index;
                }
                planChanged = true;
            }

            if (planChanged) {
                m_plan[index] = plan;
            }

            if (stagedCount < m_stagedEmitters.Length) {
                m_stagedEmitters[stagedCount++] = new AudioEmitter(
                    Id: plan.Id,
                    Kind: plan.Kind,
                    Position: FixedVector3.FromVector3(value: position),
                    MinRadius: plan.MinRadius,
                    MaxRadius: plan.MaxRadius,
                    Curve: plan.Curve,
                    FadeFrames: plan.FadeFrames,
                    GainQ16: ((plan.Shelter is { } feed) ? ShelteredGainQ16(gainQ16: plan.GainQ16, share: feed.ShareAt(sheltered: ListenerSheltered)) : plan.GainQ16),
                    Channel: plan.Channel,
                    Source: plan.Source
                );
            }
        }

        m_buffer.Publish(
            state: new PublishState(
                Director: this,
                Listener: listener,
                Transforms: transforms,
                DeltaSeconds: deltaSeconds,
                StagedCount: stagedCount,
                StagedTriggerCount: stagedTriggerCount
            ),
            fill: static (ref AudioSnapshot slab, scoped PublishState state) => state.Director.FillSlab(
                slab: slab,
                state: in state
            )
        );
        m_hasPublished = true;

        return m_lastPublishedSlab!;
    }
    private void FillSlab(AudioSnapshot slab, in PublishState state) {
        slab.Reset(listener: state.Listener);

        if (Volatile.Read(location: ref m_hasControlWork) || (state.StagedTriggerCount > 0)) {
            lock (m_gate) {
                PublishTextSpeech(slab: slab);
                // Babble firings BEFORE transients — a syllable due this publish must already be in the pool by the
                // time transients emit.
                AdvanceBabbleSchedule(deltaSeconds: state.DeltaSeconds);
                // Transients FIRST — the reserved pool must land even when the derived plan overfills the table.
                PublishTransients(
                    deltaSeconds: state.DeltaSeconds,
                    slab: slab,
                    transforms: state.Transforms
                );

                for (var index = 0; (index < state.StagedCount); index++) {
                    _ = slab.TryAddEmitter(emitter: in m_stagedEmitters[index]);
                }

                for (var index = 0; (index < state.StagedTriggerCount); index++) {
                    var plan = m_plan[m_stagedTriggerPlans[index]];

                    if (plan.Source.Id is { } patchId) {
                        // Gain stays unity — the emitter's own gain spatializes; a voice gain here would double-scale.
                        EnqueueTriggerLocked(
                            patchId: patchId,
                            seed: plan.SynthSeed,
                            gainQ16: 65536,
                            emitterId: plan.Id
                        );
                    }
                }

                // Pending triggers ride ASCENDING-sequence order — the mixer's once-only high-water mark walks the snapshot
                // array in order, so a descending append would fire only the newest event and skip the rest.
                var write = 0;

                for (var index = 0; (index < m_pendingTriggers.Count); index++) {
                    var pending = m_pendingTriggers[index];
                    if ((pending.Trigger.EmitterId >= 0) && !slab.ContainsEmitter(id: pending.Trigger.EmitterId)) {
                        continue;
                    }

                    if (slab.TryAddTrigger(trigger: pending.Trigger)) {
                        pending.RemainingPublishes--;
                    }

                    // A capacity refusal keeps the event pending (untouched) for the next publish.
                    if (pending.RemainingPublishes > 0) {
                        m_pendingTriggers[write++] = pending;
                    }
                }

                m_pendingTriggers.RemoveRange(
                    index: write,
                    count: (m_pendingTriggers.Count - write)
                );

                Volatile.Write(
                    location: ref m_hasControlWork,
                    value: ((m_textSpeech.Count > 0) || (m_scheduledBabble.Count > 0) || (m_transients.Count > 0) || (m_pendingTriggers.Count > 0))
                );
            }
        } else {
            for (var index = 0; (index < state.StagedCount); index++) {
                _ = slab.TryAddEmitter(emitter: in m_stagedEmitters[index]);
            }
        }

        m_lastPublishedSlab = slab;
    }
    /// <summary>Reconciles the derived emitter table against a delivered definition — call at the delivery boundary
    /// after <see cref="WorldScreenBinder.ReconcileScreens"/> (the chiasmus ordering: speakers consume screen slots)
    /// and after the animator's own reconcile (placement anchors read its registrations).</summary>
    /// <param name="definition">The delivered definition.</param>
    public void ReconcileSpeakers(WorldDefinition definition) {
        lock (m_gate) {
            m_bootAudioDefinition = definition;
            if (m_routedAudio is null) { ReconcileDefinition(definition); }
        }
    }

    private void ReconcileDefinition(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        lock (m_gate) {
            m_definition = definition;

            if (m_client is null) {
                m_gainMirror.Install(engineTick: 0UL, tick: 0UL);
            }

            var audio = definition.Audio;

            // The lever precedence: the document master gain owns boot and every reconcile UNTIL world.volume
            // engages the session lever; from then on the lever owns "now" (world.save folds it back).
            MasterGainQ16 = GainQ16(gain: (m_sessionMasterVolume ?? audio.MasterGain));
            m_defaultCueRadius = FixedQ4816.FromDouble(value: audio.DefaultSpeakerRadius);
            m_plan.Clear();
            m_patchSet.Clear();
            BuildCueTable(audio: audio);

            foreach (var patch in definition.Patches) {
                // The row passed a validating door, but its file can change on disk after validation and reconcile
                // runs on the frame thread: a row that no longer loads plays silent and is reported, never thrown.
                if (!WorldAssetRowLoader.TryLoadPatch(
                    document: out var document,
                    documentDirectory: definition.DocumentDirectory,
                    error: out var loadError,
                    row: patch
                )) {
                    EngineDiagnostics.For(source: "Puck.World.Presentation")?.WriteLine(value: $"[world.audio: patch[{patch.Name}] skipped: {loadError}]");

                    continue;
                }

                m_patchSet.Add(item: (Id: patch.Name, Patch: WorldVoicePatchFactory.FromDocument(document: document!)));
            }

            DeriveSpeakers(
                audio: audio,
                definition: definition
            );
            DeriveEmissionFacets(
                audio: audio,
                definition: definition
            );
            DeriveCreationSounds(
                audio: audio,
                definition: definition
            );
            DeriveMusicLayers(
                audio: audio,
                definition: definition
            );
            RetireDepartedKeys();

            // Speech and cues publish before the plan, each with a bounded reserved pool.
            if (m_plan.Count > ((AudioSnapshot.DefaultMaxEmitters - TransientCueCapacity) - SpeechCapacity)) {
                EngineDiagnostics.For(source: "Puck.World.Presentation")?.WriteLine(value: $"[world.audio: {m_plan.Count} derived emitters exceed the {((AudioSnapshot.DefaultMaxEmitters - TransientCueCapacity) - SpeechCapacity)}-row plan budget ({AudioSnapshot.DefaultMaxEmitters}-row snapshot table minus {TransientCueCapacity} cue and {SpeechCapacity} speech slots) — the overflow renders silent]");
            }

            // Validate the WHOLE derived plan against the mixer's bounded registries at the compose
            // boundary — the patch set (per-emitter synth voices) and the distinct external-source identities the plan
            // taps — so an overfull registry is a loud, contained warn here rather than a silent drop the mixer only
            // discovers row-by-row at bind time.
            if (m_patchSet.Count > AudioMixer.MaxPatches) {
                EngineDiagnostics.For(source: "Puck.World.Presentation")?.WriteLine(value: $"[world.audio: {m_patchSet.Count} derived synth patches exceed the {AudioMixer.MaxPatches}-slot mixer patch table — the overflow renders silent]");
            }

            var distinctSources = CountDistinctExternalSources();

            if (distinctSources > AudioMixer.MaxSources) {
                EngineDiagnostics.For(source: "Puck.World.Presentation")?.WriteLine(value: $"[world.audio: {distinctSources} derived machine/tune sources exceed the {AudioMixer.MaxSources}-slot mixer source table — the overflow renders silent]");
            }

            m_gainsInitialized = false;
            m_posesInitialized = false;

            var hasMachines = false;
            foreach (var plan in m_plan) {
                if (plan.Source.Kind == AudioSourceKind.Machine) {
                    hasMachines = true;
                    break;
                }
            }

            lock (m_mixerGate) {
                if (hasMachines || (m_machineBindings.Count > 0)) {
                    Volatile.Write(location: ref m_machineBindingsDirty, value: true);
                }

                ApplyMixerBindingsLocked();
            }
        }
    }
    /// <summary>Applies the delivered score's active conditional layers — layers are level-triggered, so this is
    /// called with every delivered tick's set, never once per definition delivery. A no-op when the set is unchanged; otherwise re-runs <see cref="ReconcileSpeakers"/>
    /// against the cached definition so the derived layer-bed plan tracks it immediately (fading in/out over the
    /// existing Bed presence slew — see <see cref="DeriveMusicLayers"/>), without waiting for the next document
    /// mutation. A no-op before the first <see cref="ReconcileSpeakers"/> call (nothing to re-derive against yet;
    /// the coming first reconcile picks up whatever was last applied here).</summary>
    private void SetActiveMusicLayers(IReadOnlyList<MusicActiveLayer> layers) {
        if (layers.SequenceEqual(m_activeMusicLayers)) { return; }
        m_activeMusicLayers = [.. layers];
        if (m_definition is { } definition) { ReconcileDefinition(definition); }
    }
    // ---- the master-volume session lever --------------------------------------------------------------------------

    /// <summary>Engages the <c>world.volume</c> session lever: the live mix gain applies now and owns every later
    /// reconcile; the document's <see cref="WorldAudioDefaults.MasterGain"/> keeps owning boot, and
    /// <c>world.save</c> folds the lever into it when the document authors an <c>audio</c> section (the render-levers
    /// asymmetry). Until first engaged, the document value flows live (so the offline document-driven proofs and
    /// <c>world.row.set audio</c>'s live master gain keep flowing from the document).</summary>
    /// <param name="value">The master volume (1 = unity), validated by the verb against the shared gain ceiling.</param>
    public void SetMasterVolume(float value) {
        lock (m_gate) {
            m_sessionMasterVolume = value;
            MasterGainQ16 = GainQ16(gain: value);

            lock (m_mixerGate) {
                if (m_mixer is { } mixer) {
                    mixer.MasterGainQ16 = MasterGainQ16;
                }
            }
        }
    }
    // ---- the cue engine ----------------------------------------------------------------------------------------------

    /// <summary>Fires a world-event cue — the producers' one entry (the edit-echo lane, the binder lifecycle, the
    /// music director, the gait derivation, the seat roster), gate-safe from any thread: every cue row bound to
    /// <paramref name="eventToken"/> allocates a short-lived transient point emitter (placed per the row) and one
    /// seeded trigger. The trigger and its transient land in the same next published snapshot, so the mixer's
    /// unbound-voice release can never race the voice's own emitter. An unknown or cue-less token is a no-op — cue
    /// coverage is world data, never engine policy.</summary>
    /// <param name="eventToken">The published event token (<see cref="WorldAudioCue.EventTokens"/>).</param>
    /// <param name="site">The event's world position, or <see langword="null"/> when none is derivable — an
    /// <c>at-site</c> row then falls back to the listener placement (documented on <see cref="WorldAudioCue"/>).</param>
    public void SubmitCue(string eventToken, Vector3? site) => SubmitCue(eventToken, site, null);

    internal void SubmitCue(string eventToken, Vector3? site, long? argument) {
        lock (m_gate) {
            if (!m_cueRows.TryGetValue(
                key: eventToken,
                value: out var rows
            )) {
                return;
            }

            foreach (var row in rows) {
                var placement = (((row.Placement == CuePlacement.AtSite) && (site is null))
                    ? CuePlacement.Listener
                    : row.Placement
                );
                var id = m_nextEmitterId++;

                if (m_transients.Count >= TransientCueCapacity) {
                    EvictNearestExpiry();
                }

                m_transients.Add(item: new TransientCue {
                    Id = id,
                    Token = eventToken,
                    PatchId = row.PatchId,
                    GainQ16 = row.GainQ16,
                    Placement = placement,
                    Site = (site ?? default),
                    SpeakerName = row.SpeakerName,
                    RemainingFrames = CueLifeFrames(patchId: row.PatchId),
                });
                m_lastCueByToken[key: eventToken] = row.PatchId;
                // Voice gain stays unity — the transient emitter's own gain carries the cue level; a voice gain here
                // would double-scale. The seed folds the token with a session ordinal:
                // repeated cues of one event get distinct noise streams.
                SubmitTrigger(
                    patchId: row.PatchId,
                    seed: ProbeHash.Compute(values: eventToken) ^ ++m_cueOrdinal,
                    gainQ16: 65536,
                    emitterId: id,
                    cueArgument: argument,
                    stealGainQ16: row.GainQ16
                );
            }
        }
    }
    /// <summary>Fires a director embellishment — the same transient-cue mechanism <see cref="SubmitCue(string, Vector3?)"/> uses,
    /// generalized to a patch chosen at FIRE time (the compiled <c>MusicEmbellishment.PatchId</c>, authored per
    /// embellishment) rather than looked up from a fixed <c>audio.cues</c> row keyed on a shared token: several
    /// embellishments in one world can each voice a different patch, which the token→row cue table cannot express.
    /// Listener-placed, like <see cref="WorldAudioCue.MusicTransition"/> — a director embellishment carries no world
    /// site. Recorded under <see cref="WorldAudioCue.MusicEmbellishment"/> so <c>speaker.state</c>'s live transient-
    /// cue tail (<c>cue:&lt;token&gt;=&lt;patch&gt;</c>) reads it the same way every other cue reads.</summary>
    /// <param name="patchId">The patch to voice (must resolve to a declared <c>WorldPatch</c> row — an unresolved id
    /// renders silent, the same posture an emission facet or speaker feed already takes for a dangling reference).</param>
    public void SubmitEmbellishment(string patchId) {
        ArgumentException.ThrowIfNullOrEmpty(argument: patchId);

        lock (m_gate) {
            var id = m_nextEmitterId++;

            if (m_transients.Count >= TransientCueCapacity) {
                EvictNearestExpiry();
            }

            m_transients.Add(item: new TransientCue {
                Id = id,
                Token = WorldAudioCue.MusicEmbellishment,
                PatchId = patchId,
                GainQ16 = 65536,
                Placement = CuePlacement.Listener,
                Site = default,
                SpeakerName = null,
                RemainingFrames = CueLifeFrames(patchId: patchId),
            });
            m_lastCueByToken[key: WorldAudioCue.MusicEmbellishment] = patchId;
            SubmitTrigger(
                patchId: patchId,
                seed: ProbeHash.Compute(values: WorldAudioCue.MusicEmbellishment) ^ ++m_cueOrdinal,
                gainQ16: 65536,
                emitterId: id
            );
        }
    }
    /// <summary>Submits one seeded synth trigger request — the one trigger-production seam: stamps the
    /// strictly-increasing sequence and rides the pending ring onto the next published snapshots. Emitter-arrival
    /// policy is just this seam's first caller; the cue producers (world-event cues, footstep derivation, screen
    /// lifecycle) feed the same sequence-stamped path.</summary>
    /// <param name="patchId">The registered patch the voice plays.</param>
    /// <param name="seed">The noise seed — the same seed reproduces the voice bit for bit.</param>
    /// <param name="gainQ16">The voice gain, Q16 (65536 = unity).</param>
    /// <param name="emitterId">The emitter the voice spatializes through.</param>
    /// <param name="cueArgument">An optional argument supplied by a delivered cue.</param>
    /// <param name="stealGainQ16">The authored gain used for stealing when the emitter carries the gain.</param>
    public void SubmitTrigger(string patchId, ulong seed, int gainQ16, int emitterId, long? cueArgument = null, int? stealGainQ16 = null) {
        lock (m_gate) {
            EnqueueTriggerLocked(
                patchId: patchId,
                seed: seed,
                gainQ16: gainQ16,
                emitterId: emitterId,
                cueArgument: cueArgument,
                stealGainQ16: stealGainQ16
            );
        }
    }
    private void EnqueueTriggerLocked(string patchId, ulong seed, int gainQ16, int emitterId, long? cueArgument = null, int? stealGainQ16 = null) {
        m_pendingTriggers.Add(item: new PendingTrigger {
            Trigger = new SynthTrigger(
                Sequence: ++m_nextTriggerSequence,
                PatchId: patchId,
                Seed: seed,
                GainQ16: gainQ16,
                EmitterId: emitterId,
                CueArgument: cueArgument,
                StealGainQ16: stealGainQ16
            ),
            RemainingPublishes = TriggerPublishRetention,
        });
        Volatile.Write(location: ref m_hasControlWork, value: true);
    }
    /// <summary>Schedules one babbled utterance's syllable triggers: resolves the world's single authored
    /// <see cref="WorldIdentityDefinition.Voice"/> selectors off the delivered definition, drives
    /// <see cref="VoiceBabbler.ComputeTriggerTicks"/> for the utterance's cadence-jittered per-syllable tick
    /// schedule, and stages one <see cref="FireBabbleSyllable"/> firing per syllable at its own deterministic delay
    /// — never one sustained tone for the whole utterance (see the type remarks). HUD text instead drives
    /// <see cref="SpeakText"/>'s audio-frame source. Correlating the babbling identity to a live body for spatial placement
    /// remains later work: every syllable voices listener-placed, the same simplification <see cref="SubmitEmbellishment"/>
    /// already takes for a fire-time-chosen patch with no world site.</summary>
    /// <param name="identityId">The babbling identity — must match the delivered definition's own
    /// <see cref="WorldIdentityDefinition.Id"/> (a world carries at most one). Any other value, an undeclared
    /// identity, an unauthored <see cref="WorldVoiceProfile"/> (either field left <see langword="null"/>), or a
    /// dangling patch reference all resolve to silence — the same posture every other dangling-reference case in
    /// this director already takes.</param>
    /// <param name="syllableCount">The caller's estimated syllable count (non-negative). Zero schedules
    /// nothing.</param>
    /// <param name="utteranceOrdinal">This utterance's ordinal within the identity's own babble history — folds
    /// into both <see cref="VoiceBabbler"/>'s jitter draw and every syllable's voice seed (with the identity id and
    /// the syllable index — never wall-clock), so the SAME utterance replays bit-identically while a fresh one
    /// draws a fresh sequence.</param>
    public void TriggerBabble(string identityId, int syllableCount, ulong utteranceOrdinal) {
        ArgumentException.ThrowIfNullOrEmpty(argument: identityId);
        ArgumentOutOfRangeException.ThrowIfNegative(value: syllableCount);

        if (syllableCount == 0) {
            return;
        }

        lock (m_gate) {
            if (
                (m_definition?.Identity is not { } identity) ||
                !string.Equals(
                a: identity.Id.Value,
                b: identityId,
                comparisonType: StringComparison.Ordinal
            ) ||
                (identity.Voice is not { PatchId: { } patchId, CadenceTicks: { } cadenceTicks }) ||
                !HasPatch(patchId: patchId)
            ) {
                return;
            }

            // Masked to Pcg32XshRr.MaxStream: VoiceBabbler feeds this straight through as the jitter stream id,
            // which refuses past 2^63-1 — a raw 64-bit hash can set that top bit.
            var identitySeed = ProbeHash.Compute(values: identityId) & Pcg32XshRr.MaxStream;
            var ticks = new ulong[syllableCount];

            VoiceBabbler.ComputeTriggerTicks(
                baseTick: 0UL,
                cadenceTicks: cadenceTicks,
                destination: ticks,
                identitySeed: identitySeed,
                syllableCount: syllableCount,
                utteranceOrdinal: utteranceOrdinal
            );

            for (var syllableIndex = 0; (syllableIndex < syllableCount); syllableIndex++) {
                var seedHash = ProbeHash.Create();

                seedHash.Add(value: identitySeed);
                seedHash.Add(value: utteranceOrdinal);
                seedHash.Add(value: ((ulong)syllableIndex));

                m_scheduledBabble.Add(item: new ScheduledBabbleTrigger {
                    PatchId = patchId,
                    Seed = seedHash.Value,
                    RemainingFrames = (((long)ticks[syllableIndex]) * AudioMixer.FramesPerSimStep),
                });
            }

            Volatile.Write(location: ref m_hasControlWork, value: true);
        }
    }
    /// <summary>Mixes one block from the latest published snapshot into the attached mixer — the device pump's
    /// per-quantum entry, callable from any thread. Returns <see langword="false"/> (leaving the span untouched —
    /// the caller writes silence) while no mixer is attached or nothing has been published yet. Reads the published
    /// slab through <see cref="PublishBuffer{T}.Read{TState, TResult}"/> under <c>m_mixerGate</c> only (never
    /// contending on <c>m_gate</c>), so the audio thread can never see a torn slab.</summary>
    /// <param name="stereoInterleaved">The output block; fully overwritten on <see langword="true"/>.</param>
    public bool TryMixBlock(Span<short> stereoInterleaved) {
        if (!m_hasPublished) {
            return false;
        }

        lock (m_mixerGate) {
            if (m_mixer is not { } mixer) {
                return false;
            }

            return m_buffer.Read(
                state: new MixReadState(
                    Mixer: mixer,
                    StereoInterleaved: stereoInterleaved
                ),
                read: static (scoped in AudioSnapshot snapshot, long _, scoped MixReadState state) => {
                    state.Mixer.MixBlock(
                        snapshot: snapshot,
                        stereoInterleaved: state.StereoInterleaved
                    );

                    return true;
                }
            );
        }
    }
    /// <summary>Resolves a speaker row's live gizmo pose — Fixed/Bed directly, an anchored row through the same
    /// anchor resolution the emitter derivation uses (entity roots/leaves off the frame's packed transforms,
    /// placements off the stamp/animator math). The editor-gizmo feed's read; gate-locked and cheap.</summary>
    /// <param name="speaker">The (possibly drag-composed) speaker row.</param>
    /// <param name="transforms">The frame's packed dynamic transforms.</param>
    /// <param name="position">The resolved world position.</param>
    /// <returns><see langword="false"/> when the anchor is unresolvable this frame (the chip then hides).</returns>
    public bool TryResolveSpeakerPose(WorldSpeaker speaker, ReadOnlySpan<DynamicTransform> transforms, out Vector3 position) {
        switch (speaker) {
            case WorldSpeaker.Fixed fixedSpeaker:
                position = fixedSpeaker.Position;

                return true;
            case WorldSpeaker.Bed bed:
                position = bed.Center;

                return true;
            case WorldSpeaker.Anchored anchored: {
                    lock (m_gate) {
                        var plan = new EmitterPlan {
                            Anchor = AnchorOf(
                            anchor: anchored.Anchor,
                            offset: anchored.Offset
                        ),
                        };

                        return TryResolvePosition(
                            plan: in plan,
                            position: out position,
                            transforms: transforms
                        );
                    }
                }
            default:
                position = default;

                return false;
        }
    }
    /// <summary>Copies the latest published snapshot, when one exists (the raw consumer seam; the device pump uses
    /// <see cref="TryMixBlock"/>, which holds the slab through <see cref="PublishBuffer{T}.Read{TState, TResult}"/>).</summary>
    /// <param name="snapshot">The latest snapshot.</param>
    public bool TrySnapshot(out AudioSnapshot snapshot) {
        if (!m_hasPublished) {
            snapshot = null!;

            return false;
        }

        return m_buffer.TrySnapshot(value: out snapshot);
    }

    private readonly ref struct MixReadState(AudioMixer Mixer, Span<short> StereoInterleaved) {
        public AudioMixer Mixer { get; } = Mixer;
        public Span<short> StereoInterleaved { get; } = StereoInterleaved;
    }
    private readonly ref struct PublishState(WorldAudioDirector Director, AudioListener Listener, ReadOnlySpan<DynamicTransform> Transforms, float DeltaSeconds, int StagedCount, int StagedTriggerCount) {
        public WorldAudioDirector Director { get; } = Director;
        public AudioListener Listener { get; } = Listener;
        public ReadOnlySpan<DynamicTransform> Transforms { get; } = Transforms;
        public float DeltaSeconds { get; } = DeltaSeconds;
        public int StagedCount { get; } = StagedCount;
        public int StagedTriggerCount { get; } = StagedTriggerCount;
    }
    private enum EmitterPoseKind : byte {
        Static,
        Tracked,
        Always,
    }
    private enum EmitterGainKind : byte {
        Literal,
        Bound,
        Keyed,
    }
    private enum EmitterAnchorKind : byte {
        Fixed,
        Anchored,
    }
    // Where one derived emitter rides: a fixed point, or an anchor whose pose TryResolvePosition reads each publish,
    // with an offset in that pose's axes.
    private readonly struct EmitterAnchor {
        public WorldAnchor? Anchor { get; init; }
        public EmitterAnchorKind Kind { get; init; }
        public Vector3 Offset { get; init; }
        public Vector3 Position { get; init; }

        public static EmitterAnchor Anchored(WorldAnchor? anchor, Vector3 offset) => new() { Anchor = anchor, Kind = EmitterAnchorKind.Anchored, Offset = offset };
        public static EmitterAnchor FixedPoint(Vector3 position) => new() { Kind = EmitterAnchorKind.Fixed, Position = position };
    }
    // One derived emitter row — the document-derived stable facts Publish resolves a pose for when revisions move, plus
    // the last publish's LIVE status (the speaker.state echo: where the row resolved and whether the listener sits
    // inside its finite support) and support-cull / arrival-trigger state.
    private struct EmitterPlan {
        public string Key;
        public int Id;
        public AudioEmitterKind Kind;
        public EmitterAnchor Anchor;
        public EmitterPoseKind PoseKind;
        public EmitterGainKind GainKind;
        public FixedQ4816 MinRadius;
        public FixedQ4816 MaxRadius;
        public float MaxRadiusSquared;
        public AudioAttenuationCurve Curve;
        public int FadeFrames;
        public long FadeOutRemainingFrames;
        public int GainQ16;
        public BindableScalar? Gain;
        // The feed whose share of the gain follows the listener's shelter (WorldSpeakerFeed.ShareAt), or null for one
        // that plays its gain wherever the listener stands.
        public WorldSpeakerFeed? Shelter;
        public WorldValueSite GainSite;
        public bool GainInitialized;
        public AudioChannel Channel;
        public AudioSourceKey Source;
        public ulong SynthSeed;
        public bool IsLoopingSynth;
        public bool NeedsArrivalTrigger;
        public bool WasInSlab;
        public Vector3 LastPosition;
        public bool LastResolved;
        public bool LastInSupport;
    }
    private readonly record struct EmitterIdentity(int Id, ulong Signature);
    private struct PendingTrigger {
        public SynthTrigger Trigger;
        public int RemainingPublishes;
    }
    private enum CuePlacement : byte {
        AtSite,
        Listener,
        Emitter,
    }
    // One cue-table row, placement pre-parsed (BuildCueTable) so SubmitCue allocates nothing per event.
    private readonly record struct CueRow(string PatchId, int GainQ16, CuePlacement Placement, string? SpeakerName);
    // One live transient cue emitter (the reserved pool's unit): its stable id, its voice's patch/gain, where it
    // rides, and its remaining life in audio frames (aged by the publish clock).
    private struct TransientCue {
        public int Id;
        public string Token;
        public string PatchId;
        public int GainQ16;
        public CuePlacement Placement;
        public Vector3 Site;
        public string? SpeakerName;
        public long RemainingFrames;
    }
    // One scheduled babble-syllable firing: the patch, a seed already folded from identity + utterance + syllable
    // index (never re-derived at fire time), and its remaining delay in audio frames — aged by the same publish
    // clock PublishTransients ages the live transient pool by (see AdvanceBabbleSchedule).
    private struct ScheduledBabbleTrigger {
        public string PatchId;
        public ulong Seed;
        public long RemainingFrames;
    }
    private readonly record struct TuneHost(string TuneId, string Hash, IAudioBlockSource Source);
    // One live machine binding: the drained machine (reference identity — the swap detector) and its block-source
    // wrapper (reused across attaches so a rebind is one SetSource, no allocation).
    private readonly record struct MachineBinding(IAudioMachine Machine, MachineBlockSource Source);
}
