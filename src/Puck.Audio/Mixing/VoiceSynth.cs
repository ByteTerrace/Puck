using Puck.Maths;

namespace Puck.Audio.Mixing;

/// <summary>Specifies the oscillator a synth voice renders — the deterministic fixed-point repertoire of the world
/// voice synth (sine as a complex rotor, phase-accumulator pulse/saw/triangle, a seeded pseudo-random noise
/// stream, seeded scattered strikes). The document-side oscillator enum mirrors these ordinals; the two are separate types (Puck.Audio
/// parses no document) and the host's patch factory maps between them.</summary>
public enum SynthOscillator {
    /// <summary>A rectangular pulse wave; <see cref="VoicePatch.DutyThresholdQ32"/> sets its duty cycle.</summary>
    Pulse,
    /// <summary>A sawtooth wave.</summary>
    Saw,
    /// <summary>A triangle wave.</summary>
    Triangle,
    /// <summary>A sine wave.</summary>
    Sine,
    /// <summary>A seeded pseudo-random noise stream; <see cref="VoicePatch.Polynomial"/> selects its
    /// character.</summary>
    Noise,
    /// <summary>Scattered strikes: single-frame impulses at moments the trigger's seeded stream draws, the pitch's
    /// frequency of them a second on average, so the pitch (and its vibrato) sets how often, never a rhythm. The
    /// voice's filter gives each strike its ring: rain on a roof, drips, splashes.</summary>
    Dust,
}
/// <summary>The per-voice state-variable filter response. <see cref="Bypass"/> is the neutral default, which a
/// <c>puck.synthesizer-patch.v1</c> patch that names no filter converts to.</summary>
public enum VoiceFilterMode {
    /// <summary>No filtering — the voice output is the oscillator/envelope product unchanged.</summary>
    Bypass,
    /// <summary>The SVF low-pass tap.</summary>
    LowPass,
    /// <summary>The SVF band-pass tap.</summary>
    BandPass,
    /// <summary>The SVF high-pass tap.</summary>
    HighPass,
}
/// <summary>
/// The flat runtime parameter block one trigger voices from — converted once at registration (never per sample)
/// from a normalized <c>puck.synthesizer-patch.v1</c> document by the host's patch factory:
/// duty is pre-scaled to a Q32 phase threshold with its DC term precomputed, and all frame/millihertz fields ride
/// verbatim (they are already runtime units by the document's design). A patch's filter cutoff and resonance become
/// the filter's two coefficients through <see cref="FilterCoefficientOf"/> and <see cref="FilterDampingOf"/>.
/// </summary>
/// <param name="Oscillator">The oscillator kind.</param>
/// <param name="DutyThresholdQ32">The pulse duty as a Q32 phase threshold (phase below = high half).</param>
/// <param name="DutyDcOffsetQ16">The pulse wave's DC term, Q16, subtracted so off-center duties stay zero-mean.</param>
/// <param name="Polynomial">The noise character byte (0 = white passthrough; 1..127 darken, 128..255 brighten).</param>
/// <param name="AttackFrames">Envelope attack, frames.</param>
/// <param name="DecayFrames">Envelope decay, frames.</param>
/// <param name="SustainQ16">Envelope sustain level, Q16.</param>
/// <param name="ReleaseFrames">Envelope release, frames.</param>
/// <param name="PitchMillihertz">Base pitch, millihertz.</param>
/// <param name="SweepMillihertzPerFrame">Linear pitch sweep, millihertz per frame (0 = none).</param>
/// <param name="VibratoDepthMillihertz">Vibrato peak deviation, millihertz (0 = none).</param>
/// <param name="VibratoRateMillihertz">Vibrato rate, millihertz.</param>
/// <param name="DurationFrames">Total voice length in frames; 0 = loop until stolen or released.</param>
/// <param name="FilterMode">The SVF response tap.</param>
/// <param name="FilterCoefficientQ16">The SVF frequency coefficient <c>f ≈ 2·sin(π·fc/fs)</c>, Q16; stable below
/// ~fs/6.</param>
/// <param name="FilterDampingQ16">The SVF damping <c>q = 1/Q</c>, Q16 (65536 = critically plain; smaller rings).</param>
/// <param name="PitchFromCueArgument">Whether the mixer reads a cue's argument as base pitch.</param>
public readonly record struct VoicePatch(
    SynthOscillator Oscillator,
    uint DutyThresholdQ32,
    int DutyDcOffsetQ16,
    int Polynomial,
    int AttackFrames,
    int DecayFrames,
    int SustainQ16,
    int ReleaseFrames,
    int PitchMillihertz,
    int SweepMillihertzPerFrame,
    int VibratoDepthMillihertz,
    int VibratoRateMillihertz,
    int DurationFrames,
    VoiceFilterMode FilterMode,
    int FilterCoefficientQ16,
    int FilterDampingQ16,
    bool PitchFromCueArgument = false
) {
    /// <summary>Returns the filter's frequency coefficient for a cutoff, <c>2·sin(π·fc/fs)</c> in Q16, in fixed point
    /// so every machine derives the same filter.</summary>
    /// <param name="cutoffMillihertz">The cutoff, in millihertz; at most a sixth of the mixer's rate, above which the
    /// filter is unstable.</param>
    /// <returns>The coefficient, Q16.</returns>
    public static int FilterCoefficientOf(int cutoffMillihertz) =>
        ((int)(2L * FixedQ4816.SinCos(angle: FixedQ4816.FromRawBits(value: ((((long)cutoffMillihertz) * FixedQ4816.Tau.Value) / (2000L * MachineAudioRate.SampleRate)))).Sin.Value));
    /// <summary>Returns the filter's damping for a resonance, <c>1/Q</c> in Q16.</summary>
    /// <param name="resonanceThousandths">The resonance (the filter's Q), in thousandths; positive.</param>
    /// <returns>The damping, Q16.</returns>
    public static int FilterDampingOf(int resonanceThousandths) => ((int)((65536L * 1000L) / resonanceThousandths));
}
/// <summary>
/// The world's deterministic voice synth: 32 voices in a fixed struct array, zero steady-state
/// allocation, fixed-point end to end. Sine is a <see cref="FixedComplex"/> rotor (one complex multiply per
/// sample, renormalized at control ticks); pulse/saw/triangle are Q32 phase accumulators; noise is a
/// <see cref="Pcg32XshRr"/> stream created from the trigger seed plus a one-pole tilt keyed by the patch's
/// polynomial byte. The envelope runs in sample units; pitch (base + linear sweep + triangle-LFO vibrato, the
/// hardware-kin choice) is re-evaluated every <see cref="ControlIntervalFrames"/> samples. Each voice ends in one
/// Chamberlin state-variable filter: <c>low += f·band; high = x − low − q·band;
/// band += f·high</c> per sample, tap selected by mode, integer Q16 throughout.
/// The same pure <see cref="Render"/> executes on the audio thread and the offline proof.
/// Voice allocation: a free voice first; otherwise steal the quietest (current envelope level weighted by gain), ties
/// broken oldest-first — the policy that never robs a fresh attack to keep a dying tail.
/// </summary>
public sealed class VoiceSynth {
    // Mirrors the synth-patch document's MaxPitchMillihertz bound (KEEP IN SYNC) — the synth's own
    // overflow ceiling on a pitch already summed from base + sweep + vibrato, owned here so the synth needs no
    // document-layer reference (Puck.Audio parses no document); kept numerically identical by convention, not by
    // a shared constant, since the two live on opposite sides of the layering rank the document validator sits above.
    internal const long MaxPitchMillihertz = 24_000_000L;
    private const long PeakQ32 = (65536L << 16);
    // 2π and the phase→radians bridge in Q16: rotor step angle = phaseIncrementQ32 · 2π >> 32.
    private static readonly long TwoPiRawQ16 = FixedQ4816.Tau.Value;

    /// <summary>The control-rate interval in samples: pitch/rotor updates and rotor renormalization run once per
    /// interval — vibrato and sweeps move at millihertz scales, so 64 samples (1.33 ms) is inaudibly coarse and
    /// keeps the per-sample path multiply-only.</summary>
    public const int ControlIntervalFrames = 64;
    /// <summary>The fixed voice count.</summary>
    public const int VoiceCount = 32;

    private ulong m_nextTriggerOrdinal;

    private readonly Voice[] m_voices = new Voice[VoiceCount];
    private readonly int[] m_monoAccumulator = new int[AudioMixer.MaxBlockFrames];

    private enum EnvelopePhase {
        Attack,
        Decay,
        Sustain,
        Release,
    }
    private struct Voice {
        public bool Active;
        public int EmitterId;
        public VoicePatch Patch;
        public int GainQ16;
        public int StealGainQ16;
        public ulong TriggerOrdinal;
        public long TotalFrames;
        public EnvelopePhase Envelope;
        public long EnvelopeLevelQ32;
        public long EnvelopeStepQ32;
        public uint Phase;
        public uint PhaseIncrement;
        public FixedComplex Rotor;
        public FixedComplex RotorStep;
        public uint VibratoPhase;
        public uint VibratoIncrement;
        public Pcg32XshRr Noise;
        public int NoiseTiltState;
        public int FilterLow;
        public int FilterBand;
        public int ControlCountdown;
    }

    /// <summary>Gets the number of currently sounding voices.</summary>
    public int ActiveVoiceCount {
        get {
            var count = 0;

            for (var i = 0; (i < VoiceCount); i++) {
                if (m_voices[i].Active) {
                    count++;
                }
            }

            return count;
        }
    }

    /// <summary>Returns whether any live voice is bound to an emitter.</summary>
    /// <param name="emitterId">The emitter's id.</param>
    /// <returns><see langword="true"/> when a voice bound to the emitter is sounding or releasing.</returns>
    public bool Sounds(int emitterId) {
        for (var i = 0; (i < VoiceCount); i++) {
            if (m_voices[i].Active && (m_voices[i].EmitterId == emitterId)) {
                return true;
            }
        }

        return false;
    }
    /// <summary>Frees every emitter-bound voice whose emitter is absent from <paramref name="snapshot"/> — a row
    /// that left the table takes its voices with it (they would otherwise sound from nowhere forever).</summary>
    /// <param name="snapshot">The current snapshot.</param>
    internal void ReleaseUnbound(AudioSnapshot snapshot) {
        for (var i = 0; (i < VoiceCount); i++) {
            ref var voice = ref m_voices[i];

            if (
                !voice.Active ||
                (voice.EmitterId < 0)
            ) {
                continue;
            }

            if (!snapshot.ContainsEmitter(id: voice.EmitterId)) {
                voice.Active = false;
            }
        }
    }
    /// <summary>Renders the voices bound to one emitter additively into an int accumulator (s16 domain, unsaturated)
    /// — the mixer's per-emitter tap. Advances only those voices.</summary>
    /// <param name="emitterId">The emitter binding to render.</param>
    /// <param name="accumulator">The pre-cleared mono accumulator.</param>
    internal void RenderBound(int emitterId, Span<int> accumulator) {
        for (var i = 0; (i < VoiceCount); i++) {
            if (
                m_voices[i].Active &&
                (m_voices[i].EmitterId == emitterId)
            ) {
                RenderVoice(
                    voice: ref m_voices[i],
                    accumulator: accumulator
                );
            }
        }
    }

    private int AllocateVoice() {
        var quietest = 0;
        var quietestLevel = long.MaxValue;
        var quietestOrdinal = ulong.MaxValue;

        for (var i = 0; (i < VoiceCount); i++) {
            ref var voice = ref m_voices[i];

            if (!voice.Active) {
                return i;
            }

            var level = voice.EnvelopeLevelQ32 * voice.StealGainQ16;
            if (
                (level < quietestLevel) ||
                ((level == quietestLevel) && (voice.TriggerOrdinal < quietestOrdinal))
            ) {
                quietest = i;
                quietestLevel = level;
                quietestOrdinal = voice.TriggerOrdinal;
            }
        }

        return quietest;
    }
    private static int ApplyFilter(ref Voice voice, int sample) {
        if (voice.Patch.FilterMode == VoiceFilterMode.Bypass) {
            return sample;
        }

        // Chamberlin SVF, Q16: one integrator pair per voice, taps low/band/high.
        var f = ((long)voice.Patch.FilterCoefficientQ16);
        var q = ((long)voice.Patch.FilterDampingQ16);

        voice.FilterLow += ((int)((f * voice.FilterBand) >> 16));

        var high = ((sample - voice.FilterLow) - ((int)((q * voice.FilterBand) >> 16)));

        voice.FilterBand += ((int)((f * high) >> 16));

        return (voice.Patch.FilterMode switch {
            VoiceFilterMode.LowPass => voice.FilterLow,
            VoiceFilterMode.BandPass => voice.FilterBand,
            _ => high,
        });
    }
    // Ceiling division keeps every envelope phase within its DECLARED frame count — a truncated step would leave a
    // sub-step residue that overstays the phase by several samples.
    private static long CeilingStep(long travelQ32, int frames) =>
        travelQ32.CeilingDivide(divisor: ((long)frames));
    private static void EnterPostAttack(ref Voice voice) {
        if (voice.Patch.DecayFrames > 0) {
            voice.Envelope = EnvelopePhase.Decay;
            voice.EnvelopeLevelQ32 = PeakQ32;
            voice.EnvelopeStepQ32 = CeilingStep(
                travelQ32: (PeakQ32 - (((long)voice.Patch.SustainQ16) << 16)),
                frames: voice.Patch.DecayFrames
            );
        } else {
            voice.Envelope = EnvelopePhase.Sustain;
            voice.EnvelopeLevelQ32 = (((long)voice.Patch.SustainQ16) << 16);
        }
    }
    private static void EnterRelease(ref Voice voice) {
        if (
            (voice.Patch.ReleaseFrames > 0) &&
            (voice.EnvelopeLevelQ32 > 0L)
        ) {
            voice.Envelope = EnvelopePhase.Release;
            voice.EnvelopeStepQ32 = CeilingStep(
                travelQ32: voice.EnvelopeLevelQ32,
                frames: voice.Patch.ReleaseFrames
            );
        } else {
            voice.Active = false;
        }
    }
    private static int OscillatorSample(ref Voice voice) {
        switch (voice.Patch.Oscillator) {
            case SynthOscillator.Sine:
                voice.Rotor *= voice.RotorStep;

                return ((int)voice.Rotor.Imaginary.Value);
            case SynthOscillator.Saw: {
                    voice.Phase += voice.PhaseIncrement;

                    return ((int)(((long)(voice.Phase >> 15)) - 65536L));
                }
            case SynthOscillator.Triangle: {
                    voice.Phase += voice.PhaseIncrement;

                    var saw = (((long)(voice.Phase >> 15)) - 65536L);

                    return ((int)(65536L - (2L * Math.Abs(value: saw))));
                }
            case SynthOscillator.Noise: {
                    var draw = voice.Noise.NextUInt32();
                    var white = ((((int)(draw >> 16)) - 32768) * 2);
                    var polynomial = voice.Patch.Polynomial;

                    if (polynomial == 0) {
                        return white;
                    }

                    // One-pole tilt: k darkens as the low seven bits rise; the top bit flips to the high-pass
                    // complement (bright family). A minimum-viable character map — liftable when patches want more.
                    var k = ((128 - (polynomial & 127)) << 9);

                    voice.NoiseTiltState += ((int)((((long)k) * (white - voice.NoiseTiltState)) >> 16));

                    return ((polynomial < 128)
                        ? voice.NoiseTiltState
                        : (white - voice.NoiseTiltState)
                    );
                }
            case SynthOscillator.Dust:
                // A strike this frame with the chance the pitch is of the mixer rate: the phase increment over a whole
                // turn, drawn from the trigger's seeded stream.
                return ((voice.Noise.NextUInt32() < voice.PhaseIncrement) ? 65536 : 0);
            case SynthOscillator.Pulse:
            default: {
                    voice.Phase += voice.PhaseIncrement;

                    var raw = ((voice.Phase < voice.Patch.DutyThresholdQ32)
                        ? 65536
                        : -65536
                    );

                    return (raw - voice.Patch.DutyDcOffsetQ16);
                }
        }
    }
    private static void RenderVoice(ref Voice voice, Span<int> accumulator) {
        for (var n = 0; (n < accumulator.Length); n++) {
            if (voice.ControlCountdown <= 0) {
                UpdateControlRate(voice: ref voice);
            }

            var level = StepEnvelope(voice: ref voice);

            if (!voice.Active) {
                return;
            }

            var oscillator = OscillatorSample(voice: ref voice);
            var shaped = ApplyFilter(
                sample: ((int)((((long)oscillator) * level) >> 16)),
                voice: ref voice
            );
            var scaled = ((int)((((long)shaped) * voice.GainQ16) >> 16));

            accumulator[n] += ((int)((((long)scaled) * 32767L) >> 16));
            voice.VibratoPhase += voice.VibratoIncrement;
            voice.TotalFrames++;
            voice.ControlCountdown--;
        }
    }
    // Advances the envelope by one sample; returns the level Q16 (0 with Active cleared once done).
    private static int StepEnvelope(ref Voice voice) {
        if (
            (voice.Patch.DurationFrames > 0) &&
            (voice.TotalFrames >= voice.Patch.DurationFrames) &&
            (voice.Envelope != EnvelopePhase.Release)
        ) {
            EnterRelease(voice: ref voice);

            if (!voice.Active) {
                return 0;
            }
        }

        switch (voice.Envelope) {
            case EnvelopePhase.Attack:
                voice.EnvelopeLevelQ32 += voice.EnvelopeStepQ32;

                if (voice.EnvelopeLevelQ32 >= PeakQ32) {
                    EnterPostAttack(voice: ref voice);
                }

                break;
            case EnvelopePhase.Decay:
                voice.EnvelopeLevelQ32 -= voice.EnvelopeStepQ32;

                if (voice.EnvelopeLevelQ32 <= (((long)voice.Patch.SustainQ16) << 16)) {
                    voice.Envelope = EnvelopePhase.Sustain;
                    voice.EnvelopeLevelQ32 = (((long)voice.Patch.SustainQ16) << 16);
                }

                break;
            case EnvelopePhase.Release:
                voice.EnvelopeLevelQ32 -= voice.EnvelopeStepQ32;

                if (voice.EnvelopeLevelQ32 <= 0L) {
                    voice.EnvelopeLevelQ32 = 0L;
                    voice.Active = false;

                    return 0;
                }

                break;
            case EnvelopePhase.Sustain:
            default:
                break;
        }

        return ((int)(voice.EnvelopeLevelQ32 >> 16));
    }
    // Re-evaluates pitch (base + sweep + triangle vibrato) and rebuilds the phase increment + sine rotor step;
    // renormalizes the rotor against multiply drift. Runs once per control interval.
    private static void UpdateControlRate(ref Voice voice) {
        var pitch = ((long)voice.Patch.PitchMillihertz);

        if (voice.Patch.SweepMillihertzPerFrame != 0) {
            pitch += (voice.Patch.SweepMillihertzPerFrame * voice.TotalFrames);
        }

        if (voice.Patch.VibratoDepthMillihertz > 0) {
            // Triangle LFO from the Q32 phase: saw in [-65536, 65536), folded to the zero-mean triangle.
            var saw = (((long)(voice.VibratoPhase >> 15)) - 65536L);
            var triangle = (65536L - (2L * Math.Abs(value: saw)));

            pitch += ((voice.Patch.VibratoDepthMillihertz * triangle) >> 16);
        }

        pitch = Math.Clamp(
            max: MaxPitchMillihertz,
            min: 1L,
            value: pitch
        );
        voice.PhaseIncrement = ((uint)((((ulong)pitch) << 32) / (1000UL * MachineAudioRate.SampleRate)));

        if (voice.Patch.Oscillator == SynthOscillator.Sine) {
            var stepAngleRaw = ((long)((((ulong)voice.PhaseIncrement) * ((ulong)TwoPiRawQ16)) >> 32));

            voice.RotorStep = FixedComplex.FromAngle(angle: FixedQ4816.FromRawBits(value: stepAngleRaw));
            voice.Rotor = voice.Rotor.Normalize();
        }

        voice.ControlCountdown = ControlIntervalFrames;
    }

    /// <summary>Renders every active voice, summed and saturated, into a mono span — the pure surface both the
    /// audio thread and the offline proof drive. Advances all voice state by <paramref name="frames"/>.</summary>
    /// <param name="destination">The mono s16 destination (at least <paramref name="frames"/> long).</param>
    /// <param name="frames">The frame count (at most <see cref="AudioMixer.MaxBlockFrames"/>).</param>
    public void Render(Span<short> destination, int frames) {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            value: frames,
            other: AudioMixer.MaxBlockFrames
        );

        var accumulator = m_monoAccumulator.AsSpan(
            length: frames,
            start: 0
        );

        accumulator.Clear();

        for (var i = 0; (i < VoiceCount); i++) {
            if (m_voices[i].Active) {
                RenderVoice(
                    voice: ref m_voices[i],
                    accumulator: accumulator
                );
            }
        }

        for (var n = 0; (n < frames); n++) {
            destination[n] = ((short)Math.Clamp(
                value: accumulator[n],
                min: -32767,
                max: 32767
            ));
        }
    }
    /// <summary>Starts a voice. Allocation prefers a free slot, then steals the quietest (oldest on ties).</summary>
    /// <param name="patch">The runtime parameter block.</param>
    /// <param name="seed">The trigger seed — noise voices reproduce bit for bit from it.</param>
    /// <param name="gainQ16">The voice gain, Q16.</param>
    /// <param name="emitterId">The emitter the voice is bound to, or -1 for an unbound (proof-driven) voice.</param>
    /// <param name="stealGainQ16">The gain used to rank the voice for stealing, when its emitter supplies the gain.</param>
    /// <returns>The voice slot used.</returns>
    public int Trigger(in VoicePatch patch, ulong seed, int gainQ16, int emitterId = -1, int? stealGainQ16 = null) {
        var slot = AllocateVoice();
        ref var voice = ref m_voices[slot];

        voice = default;
        voice.Active = true;
        voice.EmitterId = emitterId;
        voice.Patch = patch;
        voice.GainQ16 = gainQ16;
        voice.StealGainQ16 = stealGainQ16 ?? gainQ16;
        voice.TriggerOrdinal = m_nextTriggerOrdinal++;
        voice.Rotor = FixedComplex.MultiplicativeIdentity;
        // Start the triangle LFO at its zero crossing (quarter turn) so vibrato onsets at the base pitch.
        voice.VibratoPhase = (1U << 30);
        voice.VibratoIncrement = ((patch.VibratoDepthMillihertz > 0)
            ? ((uint)((((ulong)patch.VibratoRateMillihertz) << 32) / (1000UL * MachineAudioRate.SampleRate)))
            : 0U
        );
        voice.Noise = Pcg32XshRr.Create(
            state: seed,
            stream: 1UL
        );

        if (patch.AttackFrames > 0) {
            voice.Envelope = EnvelopePhase.Attack;
            voice.EnvelopeLevelQ32 = 0L;
            voice.EnvelopeStepQ32 = CeilingStep(
                travelQ32: PeakQ32,
                frames: patch.AttackFrames
            );
        } else {
            EnterPostAttack(voice: ref voice);
        }

        UpdateControlRate(voice: ref voice);

        return slot;
    }
}
