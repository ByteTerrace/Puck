# Audio mixer, synthesis, and music direction

Puck.Audio owns the world's deterministic mixer core and voice synth in the
`Puck.Audio.Mixing` namespace: `AudioMixer` (fixed-point mixing—s16
samples × Q16 composite gains, int32 accumulate, a deterministic polynomial
soft-clip, per-block linear coefficient ramping), `VoiceSynth` (32
fixed-struct voices—sine as a complex rotor, phase-accumulator pulse/saw/
triangle, seeded noise, ADSR, control-rate pitch sweep/vibrato, one
state-variable filter per voice), `AudioSnapshot` (the immutable
per-block input: listener pose, emitter table, seeded synth triggers), and
`MachineAudioRate` (the mixer's rate, which a machine synthesizes its audio
at when its host has an audio device; a headless or offscreen host gives its
machines rate zero, and they synthesize nothing).

A `puck.synthesizer-patch.v1` patch sets its voice's filter with `filter`
(`LowPass`, `BandPass` or `HighPass`), `filterCutoffMillihertz` and
`filterResonanceThousandths` (`SynthPatchDocument`); a patch that names none
sounds unfiltered. A looping voice is triggered once, when its emitter
arrives, and a mixer that joins later is given the loops already standing
(`WorldAudioDirector.AttachMixer`).

This is presentation-adjacent state: it carries no replay/hash contract of
its own, and its own byte-identity proofs (when they exist) are
self-referential—two fresh runs agreeing, never a pinned historical value.

`Puck.Audio.Simulation` holds the music primitives. `MusicClock`
(tick-denominated tempo-map position—plain integer tick accumulation, since
an authored `ticksPerBeat` is already a whole engine-tick count with no
fractional remainder to carry) is simulation state: the authority advances it
before the tick's rules, checkpoints it, and delivers the boundary it crossed
with the tick's cues. `MusicDirector` is an event-driven segment state machine
each listener runs over what it is delivered: a transition arms on a matching
`MusicSenseEdge` and commits on the next boundary the delivered tick reports; a
segment's conditional audio layers sound on the ticks their condition holds,
each joining on its authored grid point (`MusicLayer.At`: the next beat, the
next bar, or at once) and keeping its join tick while it holds, so a layer's
tune starts on the score's grid; a segment's embellishments fire instantly on a
matching edge, recorded in `LastEmbellishmentPatchId`/`LastEmbellishmentTick`.
Neither type references the world's event feed (the project that declares it
sits above this one in the layering)—`Puck.World.Server.MusicDirectorFactory`
compiles an authored `puck.music.v1` document into the director's segment graph
and names the ambient events (`SenseOf`) the authority discloses per recipient
as the delivered tick's `MusicSenses`. A rhythm hit
window is an authored `compareState` range over the `$clock:<music>:phaseError`
world-rule operand (the signed tick distance from `MusicClock`'s current
position to the nearest beat) rather than a dedicated grader type; the
[clock operands](#clock-operands) below hold the rest of the family. The standard
package's [`rhythm.puck`](../../worlds/standard/rhythm.puck) writes that range once
as data: windows, grades and a phrase of steps on beats.

A world names its score, tunes and patches by rows (`music`, `tunes`,
`patches`, like `tables`), each a name, a `source` and a SHA-256 pin of the
referenced document's canonical bytes. `WorldAssetRowLoader` reads the source
beside the world document that authored the row
([paths a document names](../overview.md)),
so a fixture three directories below the repository root names the debug world's press tune as
`../../../worlds/debug/tunes/press-bed.audio.json`, and a
fixture-only score sits beside the fixture.

`VoiceBabbler` is the same tier's third primitive: `ComputeTriggerTicks`
turns a caller-estimated syllable count plus an identity's authored cadence
into the trigger tick of each syllable's short pitched voice—cadence-spaced,
with a bounded forward-only jitter drawn from one `Pcg32XshRr` stream seeded
`(state: utteranceOrdinal, stream: identitySeed)`. Like `MusicClock` it
never estimates a syllable count from text or chooses which
`VoicePatch` a trigger voices—both are the caller's job. Playback wiring is
landed on top of it: `Puck.World.Client.WorldAudioDirector.TriggerBabble`
resolves the delivered definition's single `WorldIdentityDefinition.Voice`
selectors, drives `ComputeTriggerTicks` for the utterance's tick schedule, and
fires one seeded `VoiceSynth` trigger per syllable as its delay elapses
(`AdvanceBabbleSchedule`) through the reserved `voice.babble` cue token
(`WorldAudioCue.EventTokens`)—never one sustained tone for the whole
utterance. `voice.state`/`voice.babble` are its read-back/debug-trigger verbs.
HUD text uses the text-aware source below rather than estimating a syllable
count. A babbling identity has no live-body correlation yet, so every syllable
voices listener-placed rather than at a resolved world position—the same
simplification `WorldAudioDirector.SubmitEmbellishment` already takes for a
fire-time-chosen patch with no world site.

Built on `Puck.Hosting` (which itself carries `Puck.Abstractions` and
`Puck.Commands`) plus `Puck.Maths` for every fixed-point primitive; nothing
else. In particular, `Puck.Audio` parses no document—a `puck.synthesizer-patch.v1`
patch crosses into the mixer's `VoicePatch` struct through the host's patch
factory, which stays in `Puck.World` alongside the rest of the presentation glue (the tune host, the
render device) documented in [`Puck.World`'s Audio/ folder](../../src/Puck.World/Audio/README.md).

## Delivered rule cues

`emitCue` takes a name, optional text `payload`, optional integer expression
`argument`, and an optional body `key`. The recipient receives the cue on
the firing tick if it can read the rule's dependencies and see the addressed
body.

A rule's dependencies are everything its judgement and its firing read:
every row it reads or writes, read whole under an audience that does not
follow another row's members, plus what each world fact declares about
itself (`IWorldDisclosedFact`, collected by `WorldRuleDisclosure`). A fact
that finds bodies (a population count, a region occupancy, a distance, an
identity fact, a `$pair:` key, a decision's neighbour perception, an effect
that refuses when its body is inactive) needs a delivery that carries every
body. A sight line, a path or a field paint also needs every field region
read whole. A region or influence read needs the placement in the
recipient's projection. A machine memory byte needs the recipient to hold
the screen's machine (a replica document) and every row its memory bindings
exchange. A host fact whose type declares nothing reaches only the
authority, and the first withheld firing narrates the rule on `world.cue`.

The in-process presentation serves every local seat from one delivery. Each
cue carries the seats whose own views admit it (`WorldGameplayCue.Audience`),
the listener hears it only when its seat is among them, and a look plays it
when any local seat may see it.

A delivered document names its patches, tunes and scores by their content
pins, and a recipient reads each row by its pin: from the file a world this
process loaded names under it, then from its content store, then by a fetch
from the authority (`WorldAssetRowLoader`, `WorldContentIndex`). A remote
client or a routed view therefore opens none of the authority's paths, and a
client that installed the world's package fetches nothing. A recipient
refuses a delivered document, naming the row, when an audio row whose content
it holds fails its family's validation or does not canonicalize to its pin
(`WorldDefinitionValidator.TryValidateDeliveredAudio`); a row whose content it
does not hold is not played, and is not a refusal. The client's audio
director skips and reports a row that does not load rather than throwing on
the frame thread.

A look can use the cue's name as its on-demand frame. An `audio.cues`
row can bind the same name to a patch. A patch with `pitchFromCueArgument`
uses a valid argument as base pitch in millihertz and uses its authored base
pitch when the argument is absent or outside the pitch range.

A score can use `when = "cue:phrase.ready"` in a transition, layer, or
embellishment. The listener evaluates the condition over its own delivered
cues, and the score has no copy on the authority: two seats told different cues
hear different music. Transitions honor the score's boundary, layers use
`gainThousandths` at the bed emitter and join on their `at` grid point
(`BeatEnd`, `BarEnd`, or at once when it is absent), and embellishments fire on
the matching delivery. `music.state` reports the listener's score (each layer
as `<tune>@<joined tick>`) beside the authority's clock, and answers headless.
`VoiceSynth` takes a free slot or replaces the quietest voice by its current
envelope times authored gain. Equal levels replace the oldest voice first.

## Clock operands

A world's `music` row gives its rules the `$clock:<music>:<facet>` operands,
spelled `clock(<music>, <facet>)` in a `.puck` rule. Each facet reads the music
clock in one of two places.

| Facet | Reads | Kind |
|---|---|---|
| `phaseError` | The signed engine-tick distance from the clock's current position to the nearest beat: positive past the beat, negative before the next one, tied toward past at half a beat | Int |
| `beat`, `bar` | The beat or bar index since the music began, at the clock's current position | Int |
| `beatInBar` | The zero-based place of the current beat in its bar | Int |
| `phaseErrorAt:<owner>:<channel>:<kind>:<occurrence>` | The signed distance in seconds from one input event to the nearest beat. The event is read at its captured time plus the owner's calibration, or, when `inputHistory.judgement` is `Admission`, at the start of its admission interval with neither | Fixed |
| `beatAt:…`, `barAt:…`, `beatInBarAt:…` | The index of the beat nearest that event, its bar and its place in the bar. An event before the first beat reads a negative beat | Int |

The current-position facets read the clock after this tick's advance. The
`At` facets read the `music` coordinates the authority recorded in the event's
interval, so a later tempo or segment change leaves the answer as it was, and an
event with no recorded coordinates (a world with no music at capture) reads
absent, which `??` defaults. Neither form accepts a key.

## Speaker gain

A speaker feed's `gain` accepts a number (1 is unity), a numeric state binding
such as `"state.level"`, or keys on a clock, using the same scalar grammar as
lighting and camera operands. Gain resolves for every audio publication through
the state mirror, including eased cells and `.$target` reads. Authored values
start within `0..CreationSoundDocument.MaxLevel`; later bound values are clamped
by the shared value-domain guard. Changing gain preserves emitter identity and
the mixer's coefficient ramps, and does not restart a synth voice.

A feed's gain may follow the listener's shelter, `listener.sheltered`: the share
of the world's shelter layer about the listener that is covered from the way a
landing particle field falls (`lands`, `SdfListenerShelter`), from 0 in the open
to 1 under cover, read back from the renderer a frame or two late. The feed's
`open` and `sheltered` (each in `0..1`, 1 when absent) are the shares of its gain
heard at those two ends, blended linearly between. A feed that names neither
plays its gain wherever the listener stands, and a world with no landing field
reads open. The standard's rain fades its hiss under a roof and drums only
there (`worlds/standard/rainfall.puck`).

## Text speech

A HUD `Text` element may author a `voice`, reusing `WorldVoiceProfile` and a
declared `patches` row referencing a `puck.synthesizer-patch.v1` document:

```puck
{ id: "note", kind: Text, rect { x: 0, y: 0, width: 1, height: 1 }, style: Primary,
  template: "{state.guide.note}",
  voice { patchId: "gallery-guide", cadenceTicks: 16, pitchThousandths: 1100, formantThousandths: 1150, paceThousandths: 1250 } }
```

The patch owns oscillator, pitch, envelope, sweep and vibrato. The voice's
`pitchThousandths` scales that pitch; `formantThousandths` scales authored
formant frequencies; `paceThousandths` scales speed. Each scale is 250..4000, with
1000 neutral. `cadenceTicks` is 1..240 ticks at the audio clock's 240 Hz,
independent of the world's simulation rate. One character's interval is
`cadenceTicks * 200 * 1000 / paceThousandths` audio frames, using integer
division at 48 kHz.

`WorldHudSpeechFeed` observes the visible panels. A visible arrival, resolved
text change or voice change speaks once; a hidden, removed or empty element
stops. Literal `text`, `binding` and `template` resolve through the same HUD
binding resolver and template grammar the screen uses.

Each Unicode scalar has an interval. A voice's `sounds` can name
case-insensitive `characters`, a duration in `slots`, and `rest: true`.
Synthesized groups can name `firstHz`, `secondHz` and `onsetHz` for band-pass
formants and a brief high-pass noise onset. A row with omitted `characters`
is the fallback for unlisted letters and digits. With no authored formants,
synthesized syllables use the patch's filter. Unlisted non-alphanumeric
characters rest for one interval. The standard's `speech.puck` exports
`speechSounds`, a five-vowel preset with punctuation rests.

A syllable releases within three quarters of its interval. The text and
character ordinal seed the noise. The mixer places speech at the listener and
keeps four concurrent utterances, replacing the oldest when a fifth starts. `voice.state` adds `textStarted`
and `textSources` to its read-back.

The operator verb `audio.render <panelId> <elementId> <output.wav>` exports a fresh utterance
through the same source as 48 kHz stereo s16 PCM, without a device. It resolves
the live text but ignores panel visibility, so a headless World can render a
hidden guide or sign. It exports the voice before the mixer's master gain and spatialization.

Two exports of unchanged text and voice are byte-identical. The Windows
`WorldAudioRenderService` remains the device governor; offline export drives
the source directly through `WorldSpeechRenderer`. Authored syllable sample
sets provide the second source below.

## Authored syllable samples

A voice chooses either `patchId` or `sampleSet`, plus `cadenceTicks`. The
sample set replaces synthesis while keeping the same text-derived character
schedule, punctuation rests and quiet tails:

```puck
voice { sampleSet: "voices/gallery.sample-set.json", cadenceTicks: 18,
  pitchThousandths: 800, paceThousandths: 1100 }
```

The set is a JSON asset resolved beside the document authoring the voice;
each WAV path resolves beside the set itself:

```json
{ "name": "gallery-syllables", "syllables": [
    { "characters": "あ", "source": "gallery/a.wav" },
    { "characters": "い", "source": "gallery/i.wav" },
    { "source": "gallery/other.wav" }
  ], "playbackRateThousandths": 1500 }
```

WAV assets must be nonempty signed 16-bit PCM at 48 kHz, mono or stereo,
and at most one second each. Stereo is averaged to mono. Loading refuses
missing files, unsupported formats and malformed chunks by name. Group
characters must be unique across the bank. One clip may omit `characters` to
serve unlisted letters and digits. Unmatched characters are silent. A voice
can still author `sounds` rows for pauses.

`playbackRateThousandths` defaults to 1500 (1.5 times recorded speed), in
250..4000. Playback rate multiplies the speaker's `pitchThousandths`; integer
linear interpolation changes sample speed and pitch together. `paceThousandths`
changes character spacing independently. Playback ends by three quarters of
the character interval and tapers its final 48 frames. `formantThousandths`
controls synthesis only; an authored sample carries its own formants.

The old debug world's guide kept synthesis and its map sign used a committed
sample bank (prior art in `experimental/debug-world/voices/`). Those six assets were created from the
repository's synth through `WorldSpeechRenderer`/`audio.render`, with no
external recording or licensing dependency. See the bank's README for the
reproduction recipe. Live speech and `audio.render` resolve both sources
through `WorldTextSpeechFactory` and pull the same `TextSpeechSource`.

## Layering

`Puck.Audio` sits on Engine services, same row as `Puck.Physics`, with an
exact-equality closure the architecture gate enforces:
`Puck.Abstractions;Puck.Assets;Puck.Commands;Puck.Hosting;Puck.Maths`—no
`Puck.World.Authoring` edge (no document parsing), no presentation
or backend row. The authoritative server references it directly.

## Verifying

`dotnet build Puck.slnx -c Release` plus `puck architecture` (the exact
closure above); `dotnet test tests/Puck.Audio.Tests` for the mixer/synth and
`MusicClock`/`MusicDirector`/`VoiceBabbler` laws. Behavioral verification runs
the real windowed `Puck.World` and reads
`audio.state`/`audio.emitters`/`audio.mix`/`speaker.state`/`voice.state`
over stdin—there is no build-only gate for a world-audio feature; `music.state`
needs no device and answers in a headless World too. `audio.mix`
reads what the director last handed the mixer: whether a mixer is attached, the
live transient cues, and from the latest published snapshot the emitters in the
mix, the synth triggers and a count per emitter kind, so a music layer joining
reads as its bed emitter arriving. `audio.mix.render <seconds> <output.wav>`
renders that mix to a WAV file through a mixer of its own
(`WorldAudioDirector.TryMixOffline`), so the world's synthesized voices can be
measured or heard where no device plays: a headless World, or a platform with
no audio backend. It echoes the peak and RMS level. Sources a device drains (a
machine, a tune, speech) are silent in the file. With no seat joined, as in a
World an agent boots, the `focus` listener stands at the world's origin.
The quarantined script `experimental/tests/Puck.World.Canaries/voice-babble`
describes a check of the playback wiring end to
end: triggering an identity's babble fires four DISTINCT syllable triggers
(never collapsing to one) and the mix produces measurable signal
(`audio.state`'s `peak`); the discriminating leg (no trigger) proves neither
ever happens on its own.
Nothing runs it: it declares the `audio-output` requirement, which the canary
harness (`puck test`) no longer reads, since it runs no audio observation. As
prior art it records the rule such a proof needs: on a machine with no default
render endpoint (`audio.state` reports `device=silent` with an endpoint fault, or
`device=unsupported` where no platform backend exists) the leg is unsupported
rather than failed, and a device that opens but produces no signal fails.
A region crossing fires one segment transition, and the transition fires the
`music.transition` cue token (the listener's own director, stepped from each
delivered tick by `WorldAudioDirector.PresentLocalCues`)—the crossing a
world's `audio.cues` table binds a stinger patch to. No canary or test proves
that crossing end to end.
The quarantined script
`experimental/tests/Puck.World.Canaries/music-conditional-layer-and-embellishment` checks that a
director embellishment fires exactly once off a matching sense edge (the
`music.embellishment` cue token, keyed by the embellishment's own authored
patch id—never an `audio.cues` row, since that table can only bind one
patch per token) and that an unconditional layer stays active throughout; a
conditional layer's own per-tick activation and grid join are proved with
exact tick control by `MusicDirectorTests`, and the press's score following
its cues onto bar lines by `WorldDeliveredScoreLawTests`, not re-proved
against a canary's wall-clock-uncertain pacing.

## Documentation

- [API reference](../api/index.md)
- [Engine overview](../overview.md)
- [Contributing to Puck](../contributing.md)
