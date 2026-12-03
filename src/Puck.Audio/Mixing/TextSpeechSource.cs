using Puck.Abstractions.Text;
using System.Text;
using Puck.Maths;

namespace Puck.Audio.Mixing;

/// <summary>One character's sample-frame interval. A rest has no synth trigger.</summary>
public readonly record struct SpeechSyllable(int Character, long StartFrame, int Frames, bool Rest);
/// <summary>The cadence and optional filter frequencies for one group of characters.</summary>
public readonly record struct SpeechPhoneme(int Slots = 1, bool Rest = false, int FirstHz = 0, int SecondHz = 0, int OnsetHz = 0);

/// <summary>Text voiced by <see cref="VoiceSynth"/> or authored PCM syllables. The audio pull advances an integer frame
/// clock; neither the schedule nor the noise seeds depend on presentation cadence or utterance history.</summary>
public sealed class TextSpeechSource : IAudioBlockSource {
    private readonly VoicePatch m_patch;
    private readonly int m_pitch;
    private readonly int m_formant;
    private readonly ulong m_seed;
    private readonly RuneGroupMap<short[]>? m_samples;
    private readonly RuneGroupMap<SpeechPhoneme>? m_sounds;
    private readonly long m_sampleStep;

    private short[]? m_sample;
    private int m_sampleFrame;
    private int m_sampleDuration;

    private readonly VoiceSynth m_synth = new();
    private readonly short[] m_mono = new short[AudioMixer.MaxBlockFrames];

    private int m_next;
    private long m_frame;

    /// <summary>Builds the complete text-derived schedule. Cadence uses the existing 240 Hz audio tick.</summary>
    public TextSpeechSource(string text, VoicePatch patch, int cadenceTicks, int pitchThousandths = 1000,
        int formantThousandths = 1000, int paceThousandths = 1000, RuneGroupMap<short[]>? samples = null,
        int sampleRateThousandths = 1500, RuneGroupMap<SpeechPhoneme>? sounds = null) {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfLessThan(cadenceTicks, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(cadenceTicks, 240);
        CheckScale(value: pitchThousandths);
        CheckScale(value: formantThousandths);
        CheckScale(value: paceThousandths);
        CheckScale(value: sampleRateThousandths);
        m_samples = samples;
        m_sounds = sounds;
        m_sampleStep = (((long)pitchThousandths) * sampleRateThousandths);
        m_patch = patch;
        m_pitch = pitchThousandths;
        m_formant = formantThousandths;
        m_seed = ProbeHash.Compute(values: text);
        var cadence = (((cadenceTicks * AudioMixer.FramesPerSimStep) * 1000) / paceThousandths);
        var schedule = new List<SpeechSyllable>();
        var frame = 0L;

        foreach (var rune in text.EnumerateRunes()) {
            var word = Rune.IsLetterOrDigit(rune);
            var hasSound = TrySound(rune, word, out var sound);
            var rest = hasSound ? sound.Rest
                : m_samples is { } bank ? !bank.TryGet(rune, word, out _) : !word;
            if (hasSound) {
                ArgumentOutOfRangeException.ThrowIfLessThan(sound.Slots, 1);
                ArgumentOutOfRangeException.ThrowIfGreaterThan(sound.Slots, 240);
            }
            var frames = cadence * (hasSound ? sound.Slots : 1);
            schedule.Add(new SpeechSyllable(rune.Value, frame, frames, rest));
            frame += frames;
        }
        Schedule = schedule.AsReadOnly();
        TotalFrames = frame;
    }

    /// <summary>Gets the immutable character/rest schedule.</summary>
    public IReadOnlyList<SpeechSyllable> Schedule { get; }
    /// <summary>Gets the exact utterance length including its rests.</summary>
    public long TotalFrames { get; }
    /// <summary>Gets whether every scheduled frame has been pulled.</summary>
    public bool Finished => (m_frame >= TotalFrames);

    private static void CheckScale(int value) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value, 250);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 4000);
    }
    private bool TrySound(Rune rune, bool word, out SpeechPhoneme sound) {
        sound = default;
        return m_sounds?.TryGet(rune, word, out sound) == true;
    }

    private void Start(SpeechSyllable syllable, int ordinal) {
        m_sample = null;
        if (syllable.Rest) {
            return;
        }
        var rune = new Rune(syllable.Character);
        var word = Rune.IsLetterOrDigit(rune);
        if (m_samples is { } bank) {
            if (!bank.TryGet(rune, word, out var sample) || sample.Length == 0) {
                return;
            }
            m_sample = sample;
            m_sampleFrame = 0;
            m_sampleDuration = ((int)Math.Min(val1: ((syllable.Frames * 3L) / 4),
                val2: (sample.Length * 1_000_000L).CeilingDivide(divisor: m_sampleStep)));
            return;
        }

        _ = TrySound(rune, word, out var sound);
        var duration = ((syllable.Frames * 3) / 4);
        var release = Math.Min(val1: m_patch.ReleaseFrames, val2: (duration / 4));
        var patch = m_patch with {
            PitchMillihertz = ((int)Math.Clamp(((((long)m_patch.PitchMillihertz) * m_pitch) / 1000), 1, 24_000_000)),
            AttackFrames = Math.Min(val1: m_patch.AttackFrames, val2: (duration / 4)),
            DecayFrames = Math.Min(val1: m_patch.DecayFrames, val2: (duration / 4)),
            DurationFrames = (duration - release),
            ReleaseFrames = release,
        };
        var seed = m_seed ^ ((ulong)ordinal);
        if ((sound.FirstHz == 0) && (sound.SecondHz == 0)) {
            m_synth.Trigger(patch, seed, 32000);
        } else {
            var filter = patch with { FilterMode = VoiceFilterMode.BandPass, FilterDampingQ16 = 12000 };
            if (sound.FirstHz != 0) {
                m_synth.Trigger(filter with { FilterCoefficientQ16 = Coefficient(sound.FirstHz) }, seed, 20000);
            }
            if (sound.SecondHz != 0) {
                m_synth.Trigger(filter with { FilterCoefficientQ16 = Coefficient(sound.SecondHz) }, seed, 12000);
            }
        }
        if (sound.OnsetHz != 0) {
            var onset = patch with {
                FilterDampingQ16 = 12000,
                Oscillator = SynthOscillator.Noise,
                FilterMode = VoiceFilterMode.HighPass,
                DurationFrames = Math.Min(val1: 384, val2: (duration / 4)),
                AttackFrames = 0,
                DecayFrames = 0,
                ReleaseFrames = Math.Min(val1: 96, val2: (duration / 8)),
                FilterCoefficientQ16 = Coefficient(frequency: sound.OnsetHz),
            };

            m_synth.Trigger(onset, seed, 8000);
        }
    }
    private int Coefficient(int frequency) => ((int)((411775L * Math.Min(val1: 7000, val2: ((frequency * m_formant) / 1000))) / AudioMixer.SampleRate));

    /// <inheritdoc/>
    public int Pull(Span<short> interleavedStereo, int frames) {
        ArgumentOutOfRangeException.ThrowIfNegative(frames);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(frames, (interleavedStereo.Length / 2));
        interleavedStereo[..(frames * 2)].Clear();
        var written = 0;

        while ((written < frames) && !Finished) {
            if ((m_next < Schedule.Count) && (Schedule[m_next].StartFrame == m_frame)) {
                Start(Schedule[m_next], m_next);
                m_next++;
            }
            var boundary = ((m_next < Schedule.Count) ? Schedule[m_next].StartFrame : TotalFrames);
            var count = ((int)Math.Min(val1: Math.Min(val1: (frames - written), val2: AudioMixer.MaxBlockFrames), val2: (boundary - m_frame)));

            if (m_samples is null) {
                m_synth.Render(destination: m_mono, frames: count);
            } else {
                RenderSample(output: m_mono.AsSpan(length: count, start: 0));
            }
            for (var index = 0; (index < count); index++) {
                interleavedStereo[((written + index) * 2)] = m_mono[index];
                interleavedStereo[(((written + index) * 2) + 1)] = m_mono[index];
            }
            m_frame += count;
            written += count;
        }
        return written;
    }

    private void RenderSample(Span<short> output) {
        output.Clear();
        if (m_sample is null) { return; }
        for (var index = 0; ((index < output.Length) && (m_sampleFrame < m_sampleDuration)); index++, m_sampleFrame++) {
            var position = (m_sampleFrame * m_sampleStep);
            var frame = ((int)(position / 1_000_000));
            var fraction = (position % 1_000_000);
            var first = m_sample[frame];
            var second = m_sample[Math.Min(val1: (frame + 1), val2: (m_sample.Length - 1))];
            var value = (((first * (1_000_000 - fraction)) + (second * fraction)) / 1_000_000);
            // A short release prevents a clipped authored sample from clicking at the character boundary.
            output[index] = ((short)((value * Math.Min(val1: 48, val2: (m_sampleDuration - m_sampleFrame))) / 48));
        }
    }
}
