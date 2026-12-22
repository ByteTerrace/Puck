using System.Globalization;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

// Checks 128-bit XXH3 (used for per-tick state hashes): C# reference vs xxHash vectors, and src/std vs both.
public static unsafe class Xxh3Laws {
    const int Context = 408;

    // Loads published vectors (spec/vectors/xxh3-128/values.txt) and generates the canonical input sequence.
    static (byte[] Sequence, List<(int Length, string Value)> Values) Published() {
        var values = File.ReadAllLines(Path.Combine(Paths.Vectors, "xxh3-128", "values.txt")).Where(l => !l.StartsWith('#')).Select(l => l.Split(' '))
            .Select(w => (int.Parse(w[0], CultureInfo.InvariantCulture), w[1])).ToList();
        int[] turns = [0, 1, 3, 4, 8, 9, 16, 17, 128, 129, 240, 241, 1023, 1024, 1025, 1088, 1089, 4096];
        Assert.True(turns.All(n => values.Any(v => v.Item1 == n)), "missing one or more required XXH3 boundary lengths");
        var bytes = new byte[values.Max(v => v.Item1)];
        var g = 2654435761UL;
        for (var i = 0; i < bytes.Length; i++) {
            bytes[i] = (byte)(g >> 56);
            g = unchecked(g * 11400714785074694797UL);
        }
        return (bytes, values);
    }

    /// <summary>The published values, from the C# that the compiler uses.</summary>
    static void Reference(byte[] sequence, List<(int Length, string Value)> values) {
        foreach (var (length, value) in values) {
            var got = Xxh3.Of(sequence.AsSpan(0, length));
            Assert.Equal(value, got.ToString(), $"XXH3 mismatch for length {length}");
            Assert.Equal(got, Fingerprint.Read(got.Bytes), "Fingerprint round-trip mismatch");
            Assert.Equal(value, Convert.ToHexStringLower(got.Bytes), "Fingerprint byte order must be canonical hex");
        }
    }

    // Check native whole and streamed hashes against published vectors and C# on random messages (lengths
    // below 3,000 plus 4,095, 8,192, 8,193 and 100,000). In PIR, end memory at selected inputs to catch overreads.
    public static void Language() {
        var module = StdLaws.StdModules()["Xxh3"];
        using var native = Native.Enter([module], ["hash", "begin", "update", "finish"]);
        var rng = new Random(128);
        var (context, result) = (new byte[Context + 16], new byte[32]);
        fixed (byte* held = context, to = result) {
            var (at, output) = ((nint)held, (nint)to);
            void Both(byte[] message, string want, string what) {
                fixed (byte* m = (byte[])[0, .. message, 0]) {      // shift by 1 byte to exercise unaligned reads
                    var from = (nint)m + 1;
                    native.Call("hash", from, message.Length, output);
                    Assert.Equal(want, Convert.ToHexStringLower(result.AsSpan(0, 16)), $"{what}: single-call hash mismatch");
                    foreach (var most in new[] { 2, 80, 300, 2100 }) {
                        Array.Fill(context, (byte)0xA5);
                        native.Call("begin", at);
                        for (var done = 0; done < message.Length;) {
                            var part = Math.Min(message.Length - done, rng.Next(0, most));
                            native.Call("update", at, from + done, part);
                            done += part;
                        }
                        native.Call("finish", at, output);
                        Assert.Equal(want, Convert.ToHexStringLower(result.AsSpan(0, 16)), $"{what}: chunked hash mismatch (max chunk {most - 1})");
                    }
                }
                Assert.True(context.AsSpan(Context).IndexOfAnyExcept((byte)0xA5) < 0, $"{what}: sentinel after {Context}-byte context changed");
                Assert.True(result.AsSpan(16).IndexOfAnyExcept((byte)0) < 0, $"{what}: sentinel after 16-byte output changed");
            }
            var (sequence, values) = Published();
            Reference(sequence, values);
            foreach (var (length, value) in values) Both(sequence[..length], value, $"the sequence's first {length} bytes");
            foreach (var length in Enumerable.Range(0, 60).Select(_ => rng.Next(3000)).Concat([4095, 8192, 8193, 100_000])) {
                var message = new byte[length];
                rng.NextBytes(message);
                Both(message, Xxh3.Of(message).ToString(), $"{length} random bytes");
            }
        }
        foreach (var length in Enumerable.Range(0, 20).Concat([32, 33, 64, 128, 129, 160, 161, 240, 241, 256, 257, 1024, 1025, 1100])) {
            var memory = new byte[16 + length];
            rng.NextBytes(memory.AsSpan(16));
            new Interpreter(module, memory).Call("hash", [16], [length], [0]);
            Assert.Equal(Xxh3.Of(memory.AsSpan(16)).ToString(), Convert.ToHexStringLower(memory.AsSpan(0, 16)), $"interpreter XXH3 mismatch for exact-sized buffer of {length} bytes");
        }
    }
}
