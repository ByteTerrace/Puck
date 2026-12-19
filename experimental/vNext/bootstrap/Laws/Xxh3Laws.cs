using System.Globalization;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>XXH3's 128-bit form, the per-tick state hash's: the C# reference against xxHash's published values, and std's against both.</summary>
public static unsafe class Xxh3Laws {
    const int Context = 408;

    /// <summary>spec/vectors/xxh3-128/values.txt: each length with the value xxHash publishes, and the bytes all the inputs begin.</summary>
    static (byte[] Sequence, List<(int Length, string Value)> Values) Published() {
        var values = File.ReadAllLines(Path.Combine(Paths.Vectors, "xxh3-128", "values.txt")).Where(l => !l.StartsWith('#')).Select(l => l.Split(' '))
            .Select(w => (int.Parse(w[0], CultureInfo.InvariantCulture), w[1])).ToList();
        int[] turns = [0, 1, 3, 4, 8, 9, 16, 17, 128, 129, 240, 241, 1023, 1024, 1025, 1088, 1089, 4096];
        Assert.True(turns.All(n => values.Any(v => v.Item1 == n)), "a value at every length where the function changes");
        var bytes = new byte[values.Max(v => v.Item1)];
        var g = 2654435761UL;
        for (var i = 0; i < bytes.Length; i++) {
            bytes[i] = (byte)(g >> 56);
            g = unchecked(g * 11400714785074694797UL);
        }
        return (bytes, values);
    }

    [Law("xxh3/reference")]
    public static void Reference() {
        var (sequence, values) = Published();
        foreach (var (length, value) in values) {
            var got = Xxh3.Of(sequence.AsSpan(0, length));
            Assert.Equal(value, got.ToString(), $"XXH3 of the sequence's first {length} bytes");
            Assert.Equal(got, Fingerprint.Read(got.Bytes), "its bytes read back");
            Assert.Equal(value, Convert.ToHexStringLower(got.Bytes), "its bytes are in canonical order");
        }
    }

    /// <summary>
    /// std's XXH3 gives every published value, whole and streamed in uneven parts; the reference's for random bytes at lengths to 3,000 and
    /// beyond; and in the interpreter, whose memory ends with the input, it reads nothing past it.
    /// </summary>
    [Law("std/xxh3")]
    public static void Language() {
        var module = CodeQuality.StdModules()["Xxh3"];
        using var native = Native.Enter([module], ["hash", "begin", "update", "finish"]);
        var rng = new Random(128);
        var (context, result) = (new byte[Context + 16], new byte[32]);
        fixed (byte* held = context, to = result) {
            var (at, output) = ((nint)held, (nint)to);
            void Both(byte[] message, string want, string what) {
                fixed (byte* m = (byte[])[0, .. message, 0]) {      // off every alignment
                    var from = (nint)m + 1;
                    native.Call("hash", from, message.Length, output);
                    Assert.Equal(want, Convert.ToHexStringLower(result.AsSpan(0, 16)), $"{what}, whole");
                    foreach (var most in new[] { 2, 80, 300, 2100 }) {
                        Array.Fill(context, (byte)0xA5);
                        native.Call("begin", at);
                        for (var done = 0; done < message.Length;) {
                            var part = Math.Min(message.Length - done, rng.Next(0, most));
                            native.Call("update", at, from + done, part);
                            done += part;
                        }
                        native.Call("finish", at, output);
                        Assert.Equal(want, Convert.ToHexStringLower(result.AsSpan(0, 16)), $"{what}, in parts of fewer than {most}");
                    }
                }
                Assert.True(context.AsSpan(Context).IndexOfAnyExcept((byte)0xA5) < 0, $"{what}: the context is {Context} bytes");
                Assert.True(result.AsSpan(16).IndexOfAnyExcept((byte)0) < 0, $"{what}: 16 bytes are written");
            }
            var (sequence, values) = Published();
            foreach (var (length, value) in values) {
                Both(sequence[..length], value, $"the sequence's first {length} bytes");
            }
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
            Assert.Equal(Xxh3.Of(memory.AsSpan(16)).ToString(), Convert.ToHexStringLower(memory.AsSpan(0, 16)), $"{length} bytes that end the memory, in the interpreter");
        }
    }
}
