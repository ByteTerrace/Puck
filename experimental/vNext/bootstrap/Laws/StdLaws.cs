using System.Security.Cryptography;
using System.Text;

namespace Puck.Laws;

/// <summary>src/std, in the language: each module linked into a small program by puckc and checked against a reference.</summary>
public static class StdLaws {
    const string Sha384Check = """
        module Sha384Check
        import Os
        import Bytes
        import Sha384
        const pieces: [u64; 6] = (1, 3, 64, 127, 128, 129)
        entry(start: ptr) -> u32 {
          let mode = stack(64)
          let path = stack(1024)
          if Os.argument(start, 1, mode, 64) == 18446744073709551615 or Os.argument(start, 2, path, 1024) == 18446744073709551615 { return 2 }
          let file = Os.open_read(path)
          if file == 0 { return 3 }
          let size = Os.file_size(file)
          if size > 0x10000000 { return 4 }
          let data = Os.reserve(max(size, 1))
          var at: u64 = 0
          while at < size bound 4294967295 {
            let got = Os.read(file, data + at, wrap(size - at))
            if got == 0 or got == 18446744073709551615 { return 5 }
            at = wrap(at + got)
          }
          let out = stack(48)
          let text = stack(112)
          if Bytes.equal(mode, "whole", 6) {
            Sha384.hash(data, size, out)
            Bytes.hex(text, out, 48)
            Os.out(text, 96)
            Os.out("\n", 1)
            return 0
          }
          let context = stack(208)
          for n in 0..min(size, 4096) + 1 bound 4097 {
            Sha384.begin(context)
            var done: u64 = 0
            var k: u64 = n % 6
            while done < n bound 4096 {
              let part = min(pieces[k % 6], wrap(n - done))
              Sha384.update(context, data + done, part)
              done = wrap(done + part)
              k = wrap(k + 1)
            }
            Sha384.finish(context, out)
            Bytes.hex(text, out, 48)
            Os.out(text, 96)
            Os.out("\n", 1)
          }
          return 0
        }
        """;

    /// <summary>
    /// SHA-384 (FIPS 180-4): every message of 0 to 600 bytes, fed in pieces of 1 to 129 bytes, against .NET's SHA384; NIST's
    /// two-block message and a million a's; 3 MiB of random bytes in one call.
    /// </summary>
    [Law("std/sha384", Slow = true)]
    public static void Sha384() {
        var program = StubLaws.LinkProgram("sha384", Sha384Check);
        var dir = Path.GetDirectoryName(program)!;
        string Hex(byte[] b) => Convert.ToHexStringLower(SHA384.HashData(b));
        string Whole(byte[] b, string what) {
            var file = Path.Combine(dir, "message");
            File.WriteAllBytes(file, b);
            var (exit, output) = StubLaws.RunProgram(program, "whole", file);
            Assert.Equal(0, exit, $"{what}: the program's exit code");
            return output.TrimEnd('\n');
        }
        var random = new byte[600];
        new Random(384).NextBytes(random);
        var path = Path.Combine(dir, "prefixes");
        File.WriteAllBytes(path, random);
        var (code, lines) = StubLaws.RunProgram(program, "prefixes", path);
        Assert.Equal(0, code, "the prefix run's exit code");
        var got = lines.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(601, got.Length, "one digest per length 0 to 600");
        for (var n = 0; n <= 600; n++) {
            Assert.Equal(Hex(random[..n]), got[n], $"SHA-384 of the first {n} bytes, in pieces");
        }
        Assert.Equal("cb00753f45a35e8bb5a03d699ac65007272c32ab0eded1631a8b605a43ff5bed8086072ba1e7cc2358baeca134c825a7", Whole("abc"u8.ToArray(), "abc"), "NIST's abc");
        Assert.Equal("09330c33f71147e83d192fc782cd1b4753111b173b3b05d22fa08086e3b0f712fcc7c71a557e2db966c3e9fa91746039",
            Whole(Encoding.ASCII.GetBytes("abcdefghbcdefghicdefghijdefghijkefghijklfghijklmghijklmnhijklmnoijklmnopjklmnopqklmnopqrlmnopqrsmnopqrstnopqrstu"), "two blocks"), "NIST's two-block message");
        Assert.Equal("9d0e1809716474cb086e834e310a4a1ced149e9c00f248527972cec5704c2a5b07b8b3dc38ecc4ebae97ddd87f3d8985",
            Whole(Enumerable.Repeat((byte)'a', 1_000_000).ToArray(), "a million a's"), "NIST's million a's");
        var big = new byte[3 << 20];
        new Random(7).NextBytes(big);
        Assert.Equal(Hex(big), Whole(big, "3 MiB"), "3 MiB of random bytes");
    }
}
