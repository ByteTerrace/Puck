using System.Numerics;
using Puck.Formats;

namespace Puck.Laws;

// Links src/std modules into small native executables via puckc and verifies them against external references.
public static class StdLaws {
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

    internal static Dictionary<string, Pir.Module> StdModules() => MappedModules.Std.Value.Modules.Values.ToDictionary(m => m.Name, m => m.Pir!, StringComparer.Ordinal);
}
