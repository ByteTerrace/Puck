using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Puck.Formats;

namespace Puck.Laws;

public static unsafe partial class AgainstClang {
    static void Standard(Bench bench, Native clang, Native scalar) {
        var std = CodeQuality.StdModules();
        var data = new byte[4096];
        new Random(4096).NextBytes(data);
        var state = new byte[48];
        fixed (byte* d = data, s = state) {
            var (input, output) = ((nint)d, (nint)s);
            using var sha = Native.Enter([std["Sha256"], std["Cpu"]], ["by_word", "by_instruction"]);
            Dump("Sha256", sha);
            byte[]? words = null;
            foreach (var path in new[] { "by_word", "by_instruction" }) {
                if (path == "by_instruction" && !Sha256Laws.Supported) {
                    Console.WriteLine("  by_instruction not run: no SHA extensions");
                    continue;
                }
                state.AsSpan().Clear();
                var call = (delegate* unmanaged<nint, nint, ulong, void>)sha.Entry(path);
                call(output, input, 64);
                words ??= state[..32];
                Assert.Bytes(words, state.AsSpan(0, 32), "SHA-256 paths agree");
                state.AsSpan().Clear();
                bench.Compare(sha, path, path == "by_word" ? 12 : 96, 1, state.AsSpan(0, 32),
                    f => ((delegate* unmanaged<nint, nint, ulong, void>)f)(output, input, 64), words);
            }
            using var sha384 = Native.Enter([std["Sha384"]], ["hash"]);
            Dump("Sha384", sha384);
            bench.Compare(sha384, "hash", 16, 1, state,
                f => ((delegate* unmanaged<nint, ulong, nint, void>)f)(input, 4096, output), SHA384.HashData(data));
            using var xxh3 = Native.Enter([std["Xxh3"]], ["hash"]);
            Dump("Xxh3", xxh3);
            bench.Compare(xxh3, "xxh3", 256, 1, state.AsSpan(0, 16),
                f => ((delegate* unmanaged<nint, ulong, nint, void>)f)(input, 4096, output), Xxh3.Of(data).Bytes, "hash");
        }

        using var p384 = Native.Enter([std["P384"], std["Sha384"], std["Bytes"]], ["fmul", "verify"]);
        Dump("P384", p384);
        var cert = Certificate.Parse(File.ReadAllText(Path.Combine(Paths.Vectors, "release", "certificate.txt")));
        var manifest = Manifest.Parse(File.ReadAllText(Path.Combine(Paths.Vectors, "release", "manifest-1.txt")));
        var message = Encoding.ASCII.GetBytes(manifest.SigningInput);
        var signature = Convert.FromHexString(manifest.Signature);
        var point = Convert.FromHexString(cert.Key);

        // The two coordinates are below p. Treat them as Montgomery residues, in little-endian limb order.
        var a = point[1..49];
        var b = point[49..];
        Array.Reverse(a);
        Array.Reverse(b);
        var prime = (BigInteger.One << 384) - (BigInteger.One << 128) - (BigInteger.One << 96) + (BigInteger.One << 32) - 1;
        var product = new BigInteger(a, true) * new BigInteger(b, true) * BigInteger.ModPow(BigInteger.One << 384, prime - 2, prime) % prime;
        var first = new byte[48];
        product.TryWriteBytes(first, out _, isUnsigned: true);
        fixed (byte* x = a, y = b) {
            var (left, right) = ((nint)x, (nint)y);
            bench.Compare(p384, "fmul", 2048, 1, a, f => ((delegate* unmanaged<nint, nint, nint, void>)f)(left, right, left), first);
        }

        fixed (byte* m = message, s = signature, k = point) {
            var (msg, sig, key) = ((nint)m, (nint)s, (nint)k);
            byte Verify(nint f) => ((delegate* unmanaged<nint, ulong, nint, nint, byte>)f)(msg, (ulong)message.Length, sig, key);
            bench.Compare(p384, "verify", 2, 1, state.AsSpan(0, 1), f => state[0] = Verify(f), [1]);
            message[0] ^= 1;
            foreach (var image in new[] { p384, clang, scalar }) {
                Assert.Equal((byte)0, Verify(image.Entry("verify")), "changed manifest refused");
            }
        }

        fixed (byte* p = data) {
            foreach (var image in new[] { clang, scalar }) {
                var hash = (delegate* unmanaged<byte*, ulong, byte*, void>)image.Entry("hash");
                fixed (byte* digest = state) {
                    foreach (var n in new[] { 0, 111, 112, 127, 128, 129 }) {
                        hash(p, (ulong)n, digest);
                        Assert.Bytes(SHA384.HashData(data.AsSpan(0, n)), state, $"SHA-384 length {n}");
                    }
                }
            }
        }
    }
}
