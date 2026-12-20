using System.Security.Cryptography;
using System.Numerics;
using System.Text;
using Puck.Formats;

namespace Puck.Laws;

// src/std, in the language: each module linked into a small program by puckc and checked against a reference.
public static class StdLaws {
    const string Sha384Check = """
        raw module Sha384Check takes Bytes, Gates, Os
        import Os
        import Bytes
        import Sha384
        import Texts
        const pieces: [u64; 6] = [1, 3, 64, 127, 128, 129]
        fn say(digest: [u8; 48]) {
          let w = stack(Texts.Writer)
          w.to = stack([u8; 97])
          Texts.put_hex(w = &w, bytes = digest)
          Texts.put(w = &w, text = "\n")
          let line = w.to[0..w.used] else { return }
          let _ = Os.out(text = line)
        }
        entry(start: ptr) -> u32 {
          let mode = stack([u8; 1024])
          let path = stack([u8; 1024])
          let a = Os.argument(start = start, index = 1, to = mode) else { return 2 }
          let b = Os.argument(start = start, index = 2, to = path) else { return 2 }
          let file = Os.open_read(path = address(path))
          if file == 0 { return 3 }
          let size = Os.file_size(file = file) else { return 4 }
          if size > 0x10000000 { return 4 }
          let data = Os.reserve(bytes = max(size, 1))
          var at: u64 = 0
          while at < size bound 4294967295 {
            let got = Os.read(file = file, to = claim(&[u8], data + at, min(wrap(size - at), 1048576))) else { return 5 }
            if got == 0 { return 5 }
            at = wrap(at + got)
          }
          let out = stack([u8; 48])
          if Bytes.equal(a = address(mode), b = "whole", count = 6) {
            Sha384.hash(data = claim([u8], data, min(size, 4294967295)), out = out)
            say(digest = out)
            return 0
          }
          let h = stack(Sha384.Hash)
          for n in 0..min(size, 4096) + 1 bound 4097 {
            Sha384.begin(h = &h)
            var done: u64 = 0
            var k: u64 = n % 6
            while done < n bound 4096 {
              let part = min(pieces[k % 6], wrap(n - done))
              Sha384.update(h = &h, data = claim([u8], data + done, part))
              done = wrap(done + part)
              k = wrap(k + 1)
            }
            Sha384.finish(h = &h, out = out)
            say(digest = out)
          }
          return 0
        }
        """;

    // SHA-384 (FIPS 180-4): every message of 0 to 600 bytes, fed in pieces of 1 to 129 bytes, against .NET's SHA384; NIST's
    // two-block message and a million a's; 3 MiB of random bytes in one call.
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
        for (var n = 0; n <= 600; n++) Assert.Equal(Hex(random[..n]), got[n], $"SHA-384 of the first {n} bytes, in pieces");
        Assert.Equal("cb00753f45a35e8bb5a03d699ac65007272c32ab0eded1631a8b605a43ff5bed8086072ba1e7cc2358baeca134c825a7", Whole("abc"u8.ToArray(), "abc"), "NIST's abc");
        Assert.Equal("09330c33f71147e83d192fc782cd1b4753111b173b3b05d22fa08086e3b0f712fcc7c71a557e2db966c3e9fa91746039",
            Whole(Encoding.ASCII.GetBytes("abcdefghbcdefghicdefghijdefghijkefghijklfghijklmghijklmnhijklmnoijklmnopjklmnopqklmnopqrlmnopqrsmnopqrstnopqrstu"), "two blocks"), "NIST's two-block message");
        Assert.Equal("9d0e1809716474cb086e834e310a4a1ced149e9c00f248527972cec5704c2a5b07b8b3dc38ecc4ebae97ddd87f3d8985",
            Whole(Enumerable.Repeat((byte)'a', 1_000_000).ToArray(), "a million a's"), "NIST's million a's");
        var big = new byte[3 << 20];
        new Random(7).NextBytes(big);
        Assert.Equal(Hex(big), Whole(big, "3 MiB"), "3 MiB of random bytes");
    }

    const string P384Check = """
        raw module P384Check takes Bytes, Gates, Os
        import Os
        import P384
        entry(start: ptr) -> u32 {
          let path = stack([u8; 1024])
          let a = Os.argument(start = start, index = 1, to = path) else { return 9 }
          // Cases one after another: u32 key length, the key, u32 signature length, the signature, u32 message length,
          // the message; one line each, 1 verified or 0 not.
          let all = Os.reserve(bytes = 16777216)
          let file = Os.open_read(path = address(path))
          var total: u64 = 0
          while total < 16777216 bound 4294967295 {
            let got = Os.read(file = file, to = claim(&[u8], all + total, min(wrap(16777216 - total), 1048576))) else { break }
            if got == 0 { break }
            total = wrap(total + got)
          }
          var at: u64 = 0
          while at < total and wrap(total - at) >= 12 bound 1000000 {
            let key_length = u64(load(u32, all + at))
            let key = all + at + 4
            at = wrap(at + 4 + key_length)
            let signature_length = u64(load(u32, all + at))
            let signature = all + at + 4
            at = wrap(at + 4 + signature_length)
            let message_length = u64(load(u32, all + at))
            let message = all + at + 4
            at = wrap(at + 4 + message_length)
            let ok = key_length == 97 and signature_length == 96 and P384.verify(message = claim([u8], message, min(message_length, 4294967295)), signature = claim([u8], signature, 96), key = claim([u8], key, 97))
            let _ = Os.out(text = if ok then "1\n" else "0\n")
          }
          return 0
        }
        """;

    // The verifier against outside references (spec/vectors/ecdsa-p384-sha384/provenance.txt): NIST CAVP's SigVer cases
    // for P-384 with SHA-384 and Project Wycheproof's ecdsa_secp384r1_sha384_p1363 cases, edge cases and invalid
    // encodings included. Every case's verdict is the reference's, except a signature the reference accepts with s above
    // floor(n / 2), which our rules refuse on purpose (spec/release.md §0) and the law counts as such.
    public static void P384References() {
        var program = StubLaws.LinkProgram("p384-references", P384Check);
        var dir = Path.GetDirectoryName(program)!;
        var folder = Path.Combine(Paths.Vectors, "ecdsa-p384-sha384");
        var half = BigInteger.Parse("0FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFC7634D81F4372DDF581A0DB248B0A77AECEC196ACCC52973", System.Globalization.NumberStyles.HexNumber) / 2;
        byte[] Pad(string hex) {
            var b = Convert.FromHexString(hex.Length % 2 == 1 ? "0" + hex : hex);
            return b.Length >= 48 ? b[^48..] : [.. new byte[48 - b.Length], .. b];
        }
        var cases = new List<(string Name, byte[] Key, byte[] Signature, byte[] Message, bool Valid)>();
        // NIST CAVP SigVer: Msg, Qx, Qy, R, S, Result = P or F (reason).
        var fields = new Dictionary<string, string>();
        foreach (var line in File.ReadLines(Path.Combine(folder, "cavp-sigver-p384-sha384.rsp")).Append("")) {
            var eq = line.IndexOf(" = ", StringComparison.Ordinal);
            if (eq > 0) fields[line[..eq]] = line[(eq + 3)..].Trim();
            if (fields.ContainsKey("Result")) {
                cases.Add(($"CAVP {cases.Count + 1} ({fields["Result"]})", [0x04, .. Pad(fields["Qx"]), .. Pad(fields["Qy"])], [.. Pad(fields["R"]), .. Pad(fields["S"])],
                    Convert.FromHexString(fields["Msg"]), fields["Result"].StartsWith('P')));
                fields.Clear();
            }
        }
        Assert.Equal(15, cases.Count, "CAVP's 15 P-384 SHA-384 cases");
        // Wycheproof: groups of one key, tests of msg, sig (P1363) and result valid, invalid or acceptable.
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "wycheproof-ecdsa_secp384r1_sha384_p1363_test.json")));
        var wycheproof = 0;
        foreach (var g in json.RootElement.GetProperty("testGroups").EnumerateArray()) {
            Assert.Equal("SHA-384", g.GetProperty("sha").GetString(), "every group hashes with SHA-384");
            var key = Convert.FromHexString(g.GetProperty("publicKey").GetProperty("uncompressed").GetString()!);
            foreach (var t in g.GetProperty("tests").EnumerateArray()) {
                var result = t.GetProperty("result").GetString();
                Assert.True(result is "valid" or "invalid", $"Wycheproof {t.GetProperty("tcId").GetInt32()} is {result}; this law has no rule for 'acceptable'");
                cases.Add(($"Wycheproof {t.GetProperty("tcId").GetInt32()} ({t.GetProperty("comment").GetString()})", key, Convert.FromHexString(t.GetProperty("sig").GetString()!),
                    Convert.FromHexString(t.GetProperty("msg").GetString()!), result == "valid"));
                wycheproof++;
            }
        }
        Assert.Equal(280, wycheproof, "Wycheproof's 280 cases");
        var input = new MemoryStream();
        foreach (var c in cases) {
            foreach (var part in new[] { c.Key, c.Signature, c.Message }) {
                input.Write(BitConverter.GetBytes((uint)part.Length));
                input.Write(part);
            }
        }
        var batch = Path.Combine(dir, "batch");
        File.WriteAllBytes(batch, input.ToArray());
        var (exit, output) = StubLaws.RunProgram(program, batch);
        Assert.Equal(0, exit, "the batch run's exit code");
        var verdicts = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(cases.Count, verdicts.Length, "one verdict per case");
        var byRule = new List<string>();
        for (var i = 0; i < cases.Count; i++) {
            var c = cases[i];
            var verified = verdicts[i] == "1";
            var highS = c.Signature.Length == 96 && new BigInteger(c.Signature.AsSpan(48), isUnsigned: true, isBigEndian: true) > half;
            if (c.Valid && !verified && highS) {
                byRule.Add(c.Name);
                continue;
            }
            Assert.Equal(c.Valid, verified, $"{c.Name}: the reference's verdict");
        }
        Console.WriteLine($"std/p384-references: {cases.Count} cases, {cases.Count - byRule.Count} with the reference's verdict, {byRule.Count} valid there refused by rule here (s above floor(n/2), spec/release.md section 0)");
        Assert.True(byRule.Count < cases.Count / 2, "high-s refusals are the exception");
    }

    internal static Dictionary<string, Pir.Module> StdModules() {
        var dir = Path.Combine(Paths.Root, "src", "std");
        var c = new Compiler.Session().Compile([.. Directory.GetFiles(dir, "*.puck").Order(StringComparer.Ordinal).Select(f => new Compiler.Source(Path.GetFileName(f), File.ReadAllText(f)))], false);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        return c.Modules.Values.ToDictionary(m => m.Name, m => m.Pir!, StringComparer.Ordinal);
    }
}
