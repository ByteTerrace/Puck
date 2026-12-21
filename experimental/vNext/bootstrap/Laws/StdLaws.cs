using System.Security.Cryptography;
using System.Numerics;
using System.Text;
using Puck.Formats;

namespace Puck.Laws;

// Links src/std modules into small native executables via puckc and verifies them against external references.
public static class StdLaws {
    const string Sha384Check = """
        raw module Sha384Check takes Bytes, Faults, Gates, Os
        import Os
        import Bytes
        import Sha384
        import Texts
        const pieces: [u64; 6] = [1, 3, 64, 127, 128, 129]
        fn say(digest: [u8; 48]) {
          let w = stack(Texts.Writer)
          w.to = stack([u8; 97])
          Texts.write_hex(w = &w, bytes = digest)
          Texts.write(w = &w, text = "\n")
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
            let got = Os.read(file = file, to = view_from_pointer(&[u8], data + at, min(wrap(size - at), 1048576))) else { return 5 }
            if got == 0 { return 5 }
            at = wrap(at + got)
          }
          let out = stack([u8; 48])
          if Bytes.equal(a = address(mode), b = "whole", count = 6) {
            Sha384.hash(data = view_from_pointer([u8], data, min(size, 4294967295)), out = out)
            say(digest = out)
            return 0
          }
          let h = stack(Sha384.Hasher)
          for n in 0..min(size, 4096) + 1 bound 4097 {
            Sha384.begin(h = &h)
            var done: u64 = 0
            var k: u64 = n % 6
            while done < n bound 4096 {
              let part = min(pieces[k % 6], wrap(n - done))
              Sha384.update(h = &h, data = view_from_pointer([u8], data + done, part))
              done = wrap(done + part)
              k = wrap(k + 1)
            }
            Sha384.finish(h = &h, out = out)
            say(digest = out)
          }
          return 0
        }
        """;

    // Compare SHA-384 with .NET for prefixes of 0..=600 bytes (cycle chunks of 1, 3, 64, 127, 128, 129 bytes)
    // and for 3 MiB in one call. Check the NIST abc, two-block and million-'a' messages against known digests.
    public static void Sha384() {
        var program = StubLaws.LinkProgram("sha384", Sha384Check);
        var dir = Path.GetDirectoryName(program)!;
        string Hex(byte[] b) => Convert.ToHexStringLower(SHA384.HashData(b));
        string Whole(byte[] b, string what) {
            var file = Path.Combine(dir, "message");
            File.WriteAllBytes(file, b);
            var (exit, output) = StubLaws.RunProgram(program, "whole", file);
            Assert.Equal(0, exit, $"{what}: exit code");
            return output.TrimEnd('\n');
        }
        var random = new byte[600];
        new Random(384).NextBytes(random);
        var path = Path.Combine(dir, "prefixes");
        File.WriteAllBytes(path, random);
        var (code, lines) = StubLaws.RunProgram(program, "prefixes", path);
        Assert.Equal(0, code, "prefix run exit code");
        var got = lines.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(601, got.Length, "expected 601 digests for lengths 0..=600");
        for (var n = 0; n <= 600; n++) Assert.Equal(Hex(random[..n]), got[n], $"chunked SHA-384 mismatch for length {n}");
        Assert.Equal("cb00753f45a35e8bb5a03d699ac65007272c32ab0eded1631a8b605a43ff5bed8086072ba1e7cc2358baeca134c825a7", Whole("abc"u8.ToArray(), "abc"), "NIST abc vector");
        Assert.Equal("09330c33f71147e83d192fc782cd1b4753111b173b3b05d22fa08086e3b0f712fcc7c71a557e2db966c3e9fa91746039",
            Whole(Encoding.ASCII.GetBytes("abcdefghbcdefghicdefghijdefghijkefghijklfghijklmghijklmnhijklmnoijklmnopjklmnopqklmnopqrlmnopqrsmnopqrstnopqrstu"), "two blocks"), "NIST two-block vector");
        Assert.Equal("9d0e1809716474cb086e834e310a4a1ced149e9c00f248527972cec5704c2a5b07b8b3dc38ecc4ebae97ddd87f3d8985",
            Whole(Enumerable.Repeat((byte)'a', 1_000_000).ToArray(), "a million a's"), "NIST million-'a' vector");
        var big = new byte[3 << 20];
        new Random(7).NextBytes(big);
        Assert.Equal(Hex(big), Whole(big, "3 MiB"), "3 MiB random bytes");
    }

    const string P384Check = """
        raw module P384Check takes Bytes, Faults, Gates, Os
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
            let got = Os.read(file = file, to = view_from_pointer(&[u8], all + total, min(wrap(16777216 - total), 1048576))) else { break }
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
            let ok = key_length == 97 and signature_length == 96 and P384.verify(message = view_from_pointer([u8], message, min(message_length, 4294967295)), signature = view_from_pointer([u8], signature, 96), key = view_from_pointer([u8], key, 97))
            let _ = Os.out(text = if ok then "1\n" else "0\n")
          }
          return 0
        }
        """;

    // Compares 15 NIST CAVP and 280 Wycheproof verdicts (spec/vectors/ecdsa-p384-sha384/provenance.txt).
    // Rejects wrong lengths before `P384.verify`. Counts refusals of upstream-valid high-S signatures as
    // allowed differences (spec/release.md §0). Note that acceptance also matches upstream, so this test
    // alone does not enforce low S.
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
        // Parse NIST CAVP SigVer response entries (Msg, Qx, Qy, R, S, Result = P|F).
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
        Assert.Equal(15, cases.Count, "expected 15 CAVP P-384 SHA-384 cases");
        // Parse Wycheproof testGroups (one public key per group, P1363 signature encoding).
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "wycheproof-ecdsa_secp384r1_sha384_p1363_test.json")));
        var wycheproof = 0;
        foreach (var g in json.RootElement.GetProperty("testGroups").EnumerateArray()) {
            Assert.Equal("SHA-384", g.GetProperty("sha").GetString(), "expected SHA-384 group hash");
            var key = Convert.FromHexString(g.GetProperty("publicKey").GetProperty("uncompressed").GetString()!);
            foreach (var t in g.GetProperty("tests").EnumerateArray()) {
                var result = t.GetProperty("result").GetString();
                Assert.True(result is "valid" or "invalid", $"Wycheproof case {t.GetProperty("tcId").GetInt32()} has unhandled result '{result}'");
                cases.Add(($"Wycheproof {t.GetProperty("tcId").GetInt32()} ({t.GetProperty("comment").GetString()})", key, Convert.FromHexString(t.GetProperty("sig").GetString()!),
                    Convert.FromHexString(t.GetProperty("msg").GetString()!), result == "valid"));
                wycheproof++;
            }
        }
        Assert.Equal(280, wycheproof, "expected 280 Wycheproof cases");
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
        Assert.Equal(0, exit, "batch run exit code");
        var verdicts = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(cases.Count, verdicts.Length, "expected one verdict line per case");
        var byRule = new List<string>();
        for (var i = 0; i < cases.Count; i++) {
            var c = cases[i];
            var verified = verdicts[i] == "1";
            var highS = c.Signature.Length == 96 && new BigInteger(c.Signature.AsSpan(48), isUnsigned: true, isBigEndian: true) > half;
            if (c.Valid && !verified && highS) {
                byRule.Add(c.Name);
                continue;
            }
            Assert.Equal(c.Valid, verified, $"{c.Name}: verdict mismatch against reference");
        }
        Console.WriteLine($"std/p384-references: {cases.Count} cases, {cases.Count - byRule.Count} matched reference, {byRule.Count} upstream-valid high-S cases rejected (s > floor(n/2), spec/release.md §0)");
        Assert.True(byRule.Count < cases.Count / 2, "expected fewer than half the cases to be upstream-valid high-S rejections");
    }

    internal static Dictionary<string, Pir.Module> StdModules() {
        var dir = Path.Combine(Paths.Root, "src", "std");
        var c = new Compiler.Session().Compile([.. Directory.GetFiles(dir, "*.puck").Order(StringComparer.Ordinal).Select(f => new Compiler.Source(Path.GetFileName(f), File.ReadAllText(f)))], false);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        return c.Modules.Values.ToDictionary(m => m.Name, m => m.Pir!, StringComparer.Ordinal);
    }
}
