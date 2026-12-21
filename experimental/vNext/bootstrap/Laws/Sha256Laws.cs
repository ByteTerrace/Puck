using System.Runtime.Intrinsics.X86;
using System.Security.Cryptography;
using Puck.Pir;

namespace Puck.Laws;

public static unsafe class Sha256Laws {
    // SHA-NI support: CPUID leaf 7, EBX bit 29 (Intel SDM vol. 2, CPUID).
    public static bool Supported => X86Base.IsSupported && X86Base.CpuId(0, 0).Eax >= 7 && (X86Base.CpuId(7, 0).Ebx >> 29 & 1) == 1;

    // Compares native SHA-256 with .NET on 2 standard messages plus 0..=300, 4,096, and 100,000 bytes (whole
    // and chunked). For 0..=5 blocks compares compression paths with interpreted `compress_software`. Runs native
    // `compress_sha_ni` only when SHA-NI is present. Checks 2 native feature reads against CPUID.
    public static void Paths() {
        var std = StdLaws.StdModules();
        var whole = Compiler.X64.Linker.Merge([std["Sha256"], std["Cpu"], std["Views"]]);
        using var native = Native.Enter([std["Sha256"], std["Cpu"], std["Views"]], ["hash", "begin", "update", "finish", "compress_software", "compress_sha_ni", "compress"]);
        var rng = new Random(180);
        var messages = new List<byte[]> { "abc"u8.ToArray(), "abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq"u8.ToArray() };
        messages.AddRange(Enumerable.Range(0, 301).Append(4096).Append(100_000).Select(n => {
            var b = new byte[n];
            rng.NextBytes(b);
            return b;
        }));
        var digest = stackalloc byte[32];
        var context = stackalloc byte[112];
        foreach (var message in messages) {
            var want = SHA256.HashData(message);
            fixed (byte* at = (byte[])[.. message, 0]) {
                native.Call("hash", (nint)at, message.Length, (nint)digest);
                Assert.Bytes(want, new ReadOnlySpan<byte>(digest, 32).ToArray(), $"hash of {message.Length} bytes");
                native.Call("begin", (nint)context);
                for (var done = 0; done < message.Length;) {
                    var part = Math.Min(message.Length - done, rng.Next(0, 200));
                    native.Call("update", (nint)context, (nint)(at + done), part);
                    done += part;
                }
                native.Call("finish", (nint)context, (nint)digest);
                Assert.Bytes(want, new ReadOnlySpan<byte>(digest, 32).ToArray(), $"{message.Length} bytes in parts");
            }
        }
        for (var blocks = 0; blocks <= 5; blocks++) {
            var data = new byte[(64 * blocks) + 1];
            var start = new uint[8];
            rng.NextBytes(data);
            for (var i = 0; i < 8; i++) { start[i] = (uint)rng.NextInt64(); }
            uint[] Run(string path) {
                var state = (uint[])start.Clone();
                fixed (uint* s = state) fixed (byte* d = data) { native.Call(path, (nint)s, (nint)d, 64 * blocks); }
                return state;
            }
            var memory = new byte[1024];
            System.Buffer.BlockCopy(start, 0, memory, 0, 32);
            data.CopyTo(memory, 64);
            var (copy, chosen) = ((byte[])memory.Clone(), (byte[])memory.Clone());
            new Interpreter(whole, memory).Call("compress_software", [0], [64], [64 * blocks]);
            new Interpreter(whole, copy).Call("compress_sha_ni", [0], [64], [64 * blocks]);
            new Interpreter(whole, chosen).Call("compress", [0], [64], [64 * blocks]);
            Assert.Bytes(memory, chosen, $"{blocks} blocks on a processor that claims nothing");
            var want = string.Join(' ', Enumerable.Range(0, 8).Select(i => BitConverter.ToUInt32(memory, 4 * i)));
            Assert.Equal(want, string.Join(' ', Enumerable.Range(0, 8).Select(i => BitConverter.ToUInt32(copy, 4 * i))), $"SHA-NI interpreter mismatch for {blocks} blocks");
            Assert.Equal(want, string.Join(' ', Run("compress_software")), $"native compress_software mismatch for {blocks} blocks");
            Assert.Equal(want, string.Join(' ', Run("compress")), $"native compress dispatch mismatch for {blocks} blocks");
            if (Supported) Assert.Equal(want, string.Join(' ', Run("compress_sha_ni")), $"native compress_sha_ni mismatch for {blocks} blocks");
        }
        using var cpu = Native.Enter([std["Cpu"]], ["features"]);
        Assert.Equal((Supported ? 1L : 0, Supported ? 1L : 0), (cpu.Call("features"), cpu.Call("features")), "two Cpu.features results against CPUID");
    }
}
