using System.Globalization;
using System.Text;
using Puck.Commands;
using Puck.World.Client;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

/// <summary>
/// The audio sections' READ-BACK + LEVER surface: <c>world.speakers</c> (the document rows), <c>audio.state</c> +
/// <c>speaker.state</c> (live device/per-row status), <c>audio.emitters</c> (the derived emitter table),
/// <c>audio.mix</c> (what the director last handed the mixer),
/// <c>voice.state</c> + <c>voice.babble</c> (the live voice-babble status and its debug/test trigger — see
/// <see cref="WorldAudioDirector.TriggerBabble"/>) and <c>world.volume</c> (the master-volume session lever);
/// <see cref="WorldMusicCommandModule"/> holds the music read-backs, which need no device. This module WRITES no
/// DOCUMENT section: the four document sections it reads are authored through the general
/// <see cref="WorldRowCommandModule"/> — <c>world.row.set</c>/<c>world.row.remove</c> over
/// <c>speakers</c>/<c>tunes</c>/<c>patches</c>, and <c>world.row.set audio &lt;json&gt;</c> for the keyless defaults
/// row (<c>music</c> is boot-only — no live write door exists yet) — so no section is reachable through two doors.
/// <c>voice.babble</c> is the one
/// exception, and a narrower one: it mutates only the director's own presentation-side scheduled-trigger state
/// (never a document field, nothing <c>world.save</c> folds back), so it carries no grant check — there is nothing
/// to gate a session lever over. A SEPARATE module from <see cref="WorldMutationCommandModule"/> to keep every
/// class under its analyzer ceilings.
/// </summary>
/// <remarks><c>world.volume</c> is a session LEVER rather than a mutation, but the same grant discipline reaches it:
/// it routes through <c>WorldServer.ApplySessionLever</c>, which applies the per-section
/// <see cref="WorldCapability.Mutate"/> check over <c>section:audio</c> — the section the lever folds into — before
/// the gain moves, exactly as <c>world.shadows</c>, <c>world.ao</c>, and <c>world.target</c> do. A principal whose
/// <c>mutate section:audio</c> grant has been revoked has its volume change refused, not applied; on accept,
/// <c>world.save</c> folds the live gain into the document's <c>audio.masterGain</c>.</remarks>
internal sealed class WorldAudioCommandModule(WorldServer server, IServerLink link, WorldAudioDirector director, Audio.WorldAudioRenderService device) : ICommandModule {
    private static readonly CommandForms VoiceBabbleForms = CommandForms.Of(verb: "voice.babble", "<identityId> <syllableCount> <utteranceOrdinal>");
    private static readonly CommandForms WorldVolumeForms = CommandForms.Of(verb: "world.volume", $"<level 0..{Puck.World.Authoring.CreationSoundDocument.MaxLevel}>");
    private static readonly CommandForms MixRenderForms = CommandForms.Of(verb: "audio.mix.render", $"<seconds 0..{MixRenderMaxSeconds}> <output.wav>");
    private const float MixRenderMaxSeconds = 600f;

    // Renders the mix as it stands through a mixer of the verb's own, so it works where no device plays (a headless
    // World, a platform with no audio backend) and never disturbs a device that does. It reads the latest published
    // snapshot on the thread that publishes it, so the mix holds still for the whole file.
    private CommandResult MixRenderHandler(CommandContext context, WireArgs args) {
        if (
            (args.Count != 2) ||
            !args.TryFloat(index: 0, value: out var seconds) ||
            !(seconds > 0f) ||
            (seconds > MixRenderMaxSeconds)
        ) {
            return MixRenderForms.Refuse();
        }

        var frames = ((long)MathF.Round(x: (seconds * Puck.Audio.Mixing.AudioMixer.SampleRate)));
        var mixer = new Puck.Audio.Mixing.AudioMixer();
        var peak = 0;
        var squares = 0.0;
        var mixed = 0L;

        try {
            var path = Puck.Abstractions.PuckPaths.Normalize(path: args[1].ToString());

            if (Path.GetDirectoryName(path: path) is { Length: > 0 } directory) {
                Directory.CreateDirectory(path: directory);
            }
            using (var output = File.Create(path: path)) {
                Audio.WorldWaveFile.Write(output: output, frames: frames, fill: block => {
                    if (!director.TryMixOffline(mixer: mixer, stereoInterleaved: block)) {
                        return 0;
                    }
                    foreach (var sample in block) {
                        peak = Math.Max(val1: peak, val2: Math.Abs(value: ((int)sample)));
                        squares += (((double)sample) * sample);
                    }
                    mixed += (block.Length / 2);

                    return (block.Length / 2);
                });
            }

            return ((mixed == 0L)
                ? CommandResult.Error(output: "[audio.mix.render: nothing has been published to mix yet]")
                : new CommandResult(Output: string.Create(
                    provider: CultureInfo.InvariantCulture,
                    handler: $"[audio.mix.render: '{path}' frames={mixed} peak={(peak / 32768f):0.####} rms={(Math.Sqrt(d: (squares / (mixed * 2L))) / 32768.0):0.####} voices={mixer.Synth.ActiveVoiceCount}]"
                )));
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or ArgumentException or OverflowException or NotSupportedException)) {
            return CommandResult.Error(output: $"[audio.mix.render: {exception.Message}]");
        }
    }
    // The count-based identity-babble debug/test trigger. HUD text instead uses WorldHudSpeechFeed and the
    // sample-frame TextSpeechSource. <identityId> <syllableCount> <utteranceOrdinal>. Echoes its OWN confirmation (never
    // voice.state's bracket text) so the two verbs' occurrences are never conflated by a piped proof.
    private CommandResult BabbleHandler(CommandContext context, WireArgs args) {
        if (
            (args.Count != 3) ||
            (args[0].Length == 0) ||
            !args.TryInt(
            index: 1,
            value: out var syllableCount
        ) ||
            (syllableCount < 0) ||
            !args.TryUnsignedDigits(
            index: 2,
            value: out var utteranceOrdinal
        )
        ) {
            return VoiceBabbleForms.Refuse();
        }

        var identityId = args[0].ToString();

        director.TriggerBabble(
            identityId: identityId,
            syllableCount: syllableCount,
            utteranceOrdinal: utteranceOrdinal
        );

        return new CommandResult(Output: string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $"[voice.babble: identity={identityId} syllables={syllableCount} utterance={utteranceOrdinal}]"
        ));
    }
    // The world.speakers listing: one segment per declared row off the LIVE definition, so a speaker mutation's new
    // source narrates honestly, the same live-definition read world.screens uses.
    private CommandResult SpeakersHandler(CommandContext context, WireArgs args) {
        if (CommandResult.RequireNoArguments(
            args: args,
            verb: "world.speakers"
        ) is { } refusal) {
            return refusal;
        }

        var speakers = server.ReadView(context).Definition.Speakers;

        if (speakers.Count == 0) {
            return new CommandResult(Output: "[world.speakers: none declared]");
        }

        var builder = new StringBuilder(value: "[world.speakers:");

        for (var index = 0; (index < speakers.Count); index++) {
            var speaker = speakers[index];
            var kind = (speaker switch {
                WorldSpeaker.Bed => "bed",
                WorldSpeaker.Anchored => "anchored",
                _ => "fixed",
            });
            var source = (speaker.Feed.Source switch {
                WorldSpeakerSource.Machine machine => $"machine:{machine.Instance}:{machine.Output}",
                WorldSpeakerSource.Tune tune => $"tune:{tune.TuneId}",
                WorldSpeakerSource.Synth synth => $"synth:{synth.PatchId}",
                _ => "none",
            });

            _ = builder.Append(
                provider: CultureInfo.InvariantCulture,
                handler: $"{((index == 0)
                ? " "
                : " | ")}{speaker.Name} {kind} {source} {speaker.Feed.Channel} gain={speaker.Feed.Gain}"
            );
        }

        return new CommandResult(Output: builder.Append(value: ']').ToString());
    }
    // The audio.state echo: device lifecycle facts off the render service (its own counters are cross-thread-safe
    // reads), mixer meters off the service-owned mixer, and the derived-emitter count off the director. The fault
    // detail is a free-form tail so its spaces never split the machine-read fields before it.
    private CommandResult StateHandler(CommandContext context, WireArgs args) {
        if (CommandResult.RequireNoArguments(
            args: args,
            verb: "audio.state"
        ) is { } refusal) {
            return refusal;
        }

        var mixer = device.Mixer;

        return new CommandResult(Output: string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $"[audio.state: device={device.StateToken} frames={device.FramesDelivered} rebinds={device.RebindAttempts} fillFaults={device.FillFaults} sources={mixer.BoundSourceCount} voices={mixer.Synth.ActiveVoiceCount} peak={mixer.OutputPeak} droppedTriggers={mixer.DroppedTriggerCount} emitters={director.EmitterCount} fault={(device.Fault ?? "none")}]"
        ));
    }
    // The audio.mix echo: what the director last handed the mixer, which audio.state's device facts and
    // audio.emitters' document-derived table do not show. It runs on the pump thread, as Publish does, so the snapshot
    // it reads is not being refilled under it.
    private CommandResult MixHandler(CommandContext context, WireArgs args) {
        if (CommandResult.RequireNoArguments(
            args: args,
            verb: "audio.mix"
        ) is { } refusal) {
            return refusal;
        }

        var builder = new StringBuilder();

        _ = builder.Append(
            provider: CultureInfo.InvariantCulture,
            handler: $"[audio.mix: mixer={(director.MixerAttached ? "attached" : "detached")} cues={director.LiveCueCount}"
        );
        if (!director.TrySnapshot(snapshot: out var snapshot)) {
            return new CommandResult(Output: builder.Append(value: " snapshot=none]").ToString());
        }

        var loudest = 0;

        foreach (ref readonly var emitter in snapshot.Emitters) {
            loudest = Math.Max(val1: loudest, val2: emitter.GainQ16);
        }

        _ = builder.Append(
            provider: CultureInfo.InvariantCulture,
            handler: $" emitters={snapshot.Emitters.Length} triggers={snapshot.Triggers.Length} loudest={(loudest / 65536f):0.###}"
        );
        foreach (var kind in Enum.GetValues<Puck.Audio.Mixing.AudioEmitterKind>()) {
            var count = 0;

            foreach (ref readonly var emitter in snapshot.Emitters) {
                count += ((emitter.Kind == kind) ? 1 : 0);
            }
            if (count != 0) {
                _ = builder.Append(
                    provider: CultureInfo.InvariantCulture,
                    handler: $" {kind}={count}"
                );
            }
        }

        return new CommandResult(Output: builder.Append(value: ']').ToString());
    }
    // The world.volume lever: one float argument engages the session lever (bounded by the shared audio gain
    // ceiling); no argument reads the effective volume and which side owns it.
    private CommandResult VolumeHandler(CommandContext context, WireArgs args) {
        if (args.Count == 0) {
            return new CommandResult(Output: string.Create(
                provider: CultureInfo.InvariantCulture,
                handler: $"[world.volume: {director.EffectiveMasterVolume:0.###} ({((director.SessionMasterVolume is not null)
                ? "session lever; world.save folds into an authored audio.masterGain"
                : "document audio.masterGain")})]"
            ));
        }

        if (
            (args.Count != 1) ||
            !args.TryFloat(
            index: 0,
            value: out var volume
        ) ||
            (volume < 0f) ||
            (volume > Puck.World.Authoring.CreationSoundDocument.MaxLevel)
        ) {
            return WorldVolumeForms.Refuse(got: ((args.Count == 1) ? args[0].ToString() : null));
        }

        // Routed, not written: the server checks Mutate over section:audio — the section this lever folds into — and the
        // client applies it on accept (WorldServer.ApplySessionLever). Writing director.SetMasterVolume straight through
        // from here is the ungated-lever idiom this replaces. Over loopback DeliverSessionLever runs synchronously
        // inside SubmitSessionLever, so the echo below — read only AFTER the submit call returns, not before or
        // independently of it — honestly reports the unchanged volume when the lever was denied.
        return link.SubmitSynchronous(
            onAccepted: () => new CommandResult(Output: string.Create(
                provider: CultureInfo.InvariantCulture,
                handler: $"[world.volume: {director.EffectiveMasterVolume:0.###} (session lever; world.save folds into an authored audio.masterGain)]"
            )),
            payload: new WorldSubmissionPayload.Lever(Value: new WorldSessionLever(
                Section: WorldSection.Audio,
                Name: WorldSessionLevers.MasterVolume,
                A: volume
            )),
            principal: context.Principal,
            verb: "world.volume"
        );
    }

    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.speakers",
            description: "Lists every declared speaker, one segment each — name, kind (fixed|anchored|bed), source token (none|machine:<slot>|tune:<id>|synth:<id>), channel, and gain. The document rows (the LIVE definition); audio.emitters lists the derived emitter table. A query — always echoes.",
            handler: SpeakersHandler
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "audio.state",
            description: "Echoes the live speaker-device state (the device-state half; speaker.state joins it with per-row facts): device token (playing|silent|rebinding|unsupported|stopped), last fault, frames delivered across device generations, rebind attempts, fill faults, bound mixer sources, live synth voices, the running output peak (monotone — nonzero proves the mix has produced signal), dropped triggers, and derived emitters. A query — always echoes.",
            handler: StateHandler
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "audio.mix",
            description: "Echoes what the audio director last handed the mixer (beside audio.state's device facts and audio.emitters' derived table): whether a mixer is attached, the live transient cues (a rule's cue, a music transition, an embellishment), and from the latest published snapshot the emitters in the mix, the synth triggers riding it, the loudest emitter's gain and a count per emitter kind, so a music layer joining or leaving the mix reads as its bed emitter arriving or going. snapshot=none before the first publish. A query — always echoes.",
            handler: MixHandler
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Host,
            bindability: CommandBindability.Unbindable,
            name: "audio.mix.render",
            description: $"Renders the world's synthesized mix as it stands to a WAV file, with no audio device: {MixRenderForms.Spelling} mixes the latest published snapshot (the listener, the emitters and their gains held still) for that long through a mixer of its own and echoes the frames, the peak and RMS level (1 is full scale) and the voices sounding. A machine's, a tune's and a speech source's samples are drained by the device alone and are silent in the file.",
            forms: MixRenderForms,
            handler: MixRenderHandler
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "speaker.state",
            description: "Echoes every speaker row's, every placement Emission facet's, AND every active music-layer bed's LIVE status (the per-row runtime half beside audio.state's device facts): kind, source token, binding status (bound | silent(no-machine|no-tune|no-device|no-source) | faulted(no-patch)), the last published resolved position (unresolved for an absent anchor — an inactive Attach carrier included), and inMix=y|n (whether the listener sits inside the row's finite support), plus the live transient-cue tail (cue:<token>=<patch>, an embellishment included) and the monotone last-fired tail (lastCue:<token>=<patch>, never reset — the fact that proves a cue fired without racing the live pool's expiry). A query — always echoes.",
            handler: (context, args) => ((CommandResult.RequireNoArguments(
                args: args,
                verb: "speaker.state"
            ) is { } refusal)
            ? refusal
            : new CommandResult(Output: director.DescribeSpeakerState()))
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.volume",
            description: $"The master-volume SESSION lever (the render-levers asymmetry): {WorldVolumeForms.Spelling} applies the live mix gain NOW and owns it for the session (world.save folds it into audio.masterGain when the world authors an audio section; world.status names 'audio' drift); no argument reads the effective volume. Until first engaged, the document's audio.masterGain flows live. A query/lever — always echoes.",
            forms: WorldVolumeForms,
            handler: VolumeHandler
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "audio.emitters",
            description: "Dumps the derived audio emitter table, one segment each — stable id, key (speaker:<name>|scene:<id>|placement:<id>|sound:<placement>:<name>), kind, source token, channel, gain, and support radii. Deterministic document-derived facts (never live poses), so a piped proof asserts the derivation. A query — always echoes.",
            handler: (context, args) => ((CommandResult.RequireNoArguments(
                args: args,
                verb: "audio.emitters"
            ) is { } refusal)
            ? refusal
            : new CommandResult(Output: director.DescribeEmitters()))
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "voice.state",
            description: "Echoes the live voice-babble status (presentation-derived, beside audio.state's device facts and speaker.state's per-row facts): the delivered definition's identity id (or none), its authored voice selectors (none | patch:<id>/cadence:<ticks>), how many syllable triggers remain scheduled for the current utterance, how many voice.babble cue transients are currently live, and the cumulative fired count (monotone — never resets). A query — always echoes.",
            handler: (context, args) => ((CommandResult.RequireNoArguments(
                args: args,
                verb: "voice.state"
            ) is { } refusal)
            ? refusal
            : new CommandResult(Output: director.DescribeVoiceState()))
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "voice.babble",
            description: $"Count-based identity-babble debug/test trigger: {VoiceBabbleForms.Spelling} schedules one babbled utterance off the delivered identity's voice profile. HUD Text elements use their authored voice and the text-aware source instead. Echoes what it scheduled; read voice.state separately for live status. A lever — always echoes.",
            forms: VoiceBabbleForms,
            handler: BabbleHandler
        );
    }
}
