using System.Text;
using Puck.Audio.Mixing;

namespace Puck.World.Audio;

/// <summary>Fills one block of interleaved stereo samples for <see cref="WorldWaveFile.Write"/>.</summary>
/// <param name="interleavedStereo">The block to fill: two samples a frame.</param>
/// <returns>The frames written, at most the block's; fewer ends the file there.</returns>
public delegate int WorldWaveFill(Span<short> interleavedStereo);

/// <summary>Writes the mixer's sample format as a WAV file, with no audio device.</summary>
public static class WorldWaveFile {
    /// <summary>Writes <paramref name="frames"/> frames of 48 kHz, stereo, signed 16-bit PCM, asking
    /// <paramref name="fill"/> for each block of at most <see cref="AudioMixer.MaxBlockFrames"/> frames. A fill that
    /// comes up short ends the samples there and the rest of the declared length is silence.</summary>
    /// <param name="output">The stream to write; left open.</param>
    /// <param name="frames">The file's length, in frames.</param>
    /// <param name="fill">Fills each block.</param>
    public static void Write(Stream output, long frames, WorldWaveFill fill) {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(fill);
        var bytes = checked((uint)(frames * 4));
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);

        writer.Write(buffer: "RIFF"u8);
        writer.Write(value: checked((36u + bytes)));
        writer.Write(buffer: "WAVEfmt "u8);
        writer.Write(value: 16u);
        writer.Write(value: ((ushort)1));
        writer.Write(value: ((ushort)2));
        writer.Write(value: AudioMixer.SampleRate);
        writer.Write(value: (AudioMixer.SampleRate * 4));
        writer.Write(value: ((ushort)4));
        writer.Write(value: ((ushort)16));
        writer.Write(buffer: "data"u8);
        writer.Write(value: bytes);
        var block = new short[(AudioMixer.MaxBlockFrames * 2)];
        var remaining = frames;
        var live = true;

        while (remaining > 0) {
            var asked = ((int)Math.Min(val1: remaining, val2: AudioMixer.MaxBlockFrames));
            var span = block.AsSpan(start: 0, length: (asked * 2));
            var written = (live ? fill(interleavedStereo: span) : 0);

            if (written < asked) {
                live = false;
                span[(written * 2)..].Clear();
            }

            for (var index = 0; (index < (asked * 2)); index++) {
                writer.Write(value: block[index]);
            }

            remaining -= asked;
        }
    }
}

/// <summary>Device-free WAV export over the same text source the world mixer pulls.</summary>
public static class WorldSpeechRenderer {
    /// <summary>Writes the unconsumed utterance as 48 kHz, stereo, signed 16-bit PCM. The source must be fresh.</summary>
    /// <param name="output">The stream to write; left open.</param>
    /// <param name="source">The utterance.</param>
    public static void WriteWave(Stream output, TextSpeechSource source) {
        ArgumentNullException.ThrowIfNull(source);
        WorldWaveFile.Write(output: output, frames: source.TotalFrames, fill: block => source.Pull(frames: (block.Length / 2), interleavedStereo: block));
    }
}
