using System.Security.Cryptography;
using System.Numerics;
using System.Text;
using Puck.Formats;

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

    const string P384Check = """
        module P384Check
        import Os
        import Bytes
        import P384
        entry(start: ptr) -> u32 {
          let mode = stack(64)
          let path = stack(1024)
          if Os.argument(start, 1, mode, 64) == 18446744073709551615 or Os.argument(start, 2, path, 1024) == 18446744073709551615 { return 9 }
          let file = Os.open_read(path)
          if file == 0 { return 8 }
          let bytes = stack(256)
          let size = Os.read(file, bytes, 256)
          if size == 18446744073709551615 { return 7 }
          if Bytes.equal(mode, "signature", 10) { return P384.check_signature(bytes, size) }
          if Bytes.equal(mode, "curve", 6) { return if P384.on_curve(bytes, size) then 0 else 1 }
          if Bytes.equal(mode, "batch", 6) {
            // Cases one after another: u32 key length, the key, u32 signature length, the signature, u32 message length,
            // the message; one line each, 1 verified or 0 not.
            let all = Os.reserve(16777216)
            let file2 = Os.open_read(path)
            var total: u64 = 0
            while total < 16777216 bound 4294967295 {
              let got = Os.read(file2, all + total, wrap(16777216 - total))
              if got == 0 or got == 18446744073709551615 { break }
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
              let ok = key_length == 97 and signature_length == 96 and P384.verify(message, message_length, signature, key)
              Os.out(if ok then "1\n" else "0\n", 2)
            }
            return 0
          }
          if Bytes.equal(mode, "bench", 6) {
            // The batch file's first case, verified repeat times; one line each, its nanoseconds.
            let all = Os.reserve(1048576)
            let file3 = Os.open_read(path)
            let total = Os.read(file3, all, 1048576)
            let repeat_text = stack(32)
            if Os.argument(start, 3, repeat_text, 32) == 18446744073709551615 { return 9 }
            let repeats = Bytes.number(repeat_text, Bytes.length(repeat_text, 20))
            let key_length = u64(load(u32, all))
            let key = all + 4
            let signature = key + key_length + 4
            let signature_length = u64(load(u32, key + key_length))
            let message = signature + signature_length + 4
            let message_length = u64(load(u32, signature + signature_length))
            let text = stack(32)
            for i in 0..min(repeats, 100000) bound 100000 {
              let before = Os.now_ns()
              let ok = P384.verify(message, message_length, signature, key)
              let after = Os.now_ns()
              if not ok { return 6 }
              Bytes.decimal(text, wrap(after - before))
              Os.out(text, Bytes.length(text, 30))
              Os.out("\n", 1)
            }
            return 0
          }
          if Bytes.equal(mode, "verify", 7) {
            let message_path = stack(1024)
            let signature_path = stack(1024)
            if Os.argument(start, 3, message_path, 1024) == 18446744073709551615 or Os.argument(start, 4, signature_path, 1024) == 18446744073709551615 { return 9 }
            let message_file = Os.open_read(message_path)
            if message_file == 0 { return 8 }
            let message = Os.reserve(1048576)
            let message_size = Os.read(message_file, message, 1048576)
            let signature_file = Os.open_read(signature_path)
            if signature_file == 0 { return 8 }
            let signature = stack(128)
            let signature_size = Os.read(signature_file, signature, 128)
            if size != 97 or signature_size != 96 { return 7 }
            return if P384.verify(message, message_size, signature, bytes) then 0 else 1
          }
          return P384.check_point(bytes, size)
        }
        """;

    /// <summary>
    /// P-384's encodings (spec/release.md §0), checked before any arithmetic and against Formats' P384Signature: the
    /// test fixtures' signature and keys pass; a signature of the wrong length (REL03), with r or s zero, n or all ones
    /// (REL20), or with high S (REL19), and a key of the wrong length, tag or a coordinate not below p are refused.
    /// </summary>
    [Law("std/p384-encodings", Slow = true)]
    public static void P384Encodings() {
        var program = StubLaws.LinkProgram("p384", P384Check);
        var dir = Path.GetDirectoryName(program)!;
        int Code(string mode, byte[] bytes) {
            var file = Path.Combine(dir, "input");
            File.WriteAllBytes(file, bytes);
            return StubLaws.RunProgram(program, mode, file).Exit;
        }
        var order = BigInteger.Parse("0FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFC7634D81F4372DDF581A0DB248B0A77AECEC196ACCC52973", System.Globalization.NumberStyles.HexNumber);
        byte[] Be(BigInteger x) {
            var b = x.ToByteArray(isUnsigned: true, isBigEndian: true);
            return [.. new byte[48 - b.Length], .. b];
        }
        var signature = Convert.FromHexString(Releases.First.Signature);
        var (r, s) = (signature[..48], signature[48..]);
        var s0 = new BigInteger(s, isUnsigned: true, isBigEndian: true);
        var zero = new byte[48];
        var ones = Enumerable.Repeat((byte)0xFF, 48).ToArray();
        foreach (var (what, bytes, code, refusal) in new (string, byte[], int, string?)[] {
            ("manifest-1's signature", signature, 0, null),
            ("r zero", [.. zero, .. s], 2, "REL20"), ("s zero", [.. r, .. zero], 2, "REL20"),
            ("r = n", [.. Be(order), .. s], 2, "REL20"), ("s = n", [.. r, .. Be(order)], 2, "REL20"),
            ("r all ones", [.. ones, .. s], 2, "REL20"), ("s all ones", [.. r, .. ones], 2, "REL20"),
            ("high s (n - s)", [.. r, .. Be(order - s0)], 3, "REL19"),
            ("s = floor(n / 2) + 1", [.. r, .. Be(order / 2 + 1)], 3, "REL19"),
            ("s = floor(n / 2)", [.. r, .. Be(order / 2)], 0, null),
            ("95 bytes", signature[..95], 1, "REL03"), ("97 bytes", [.. signature, 0], 1, "REL03"),
        }) {
            Assert.Equal(code, Code("signature", bytes), $"the stub's check of {what}");
            if (refusal is null) {
                P384Signature.CheckRelease(bytes);
            } else {
                Assert.Refuses(refusal, () => P384Signature.CheckRelease(bytes), $"Formats refuses {what}");
            }
        }
        var prime = (BigInteger.One << 384) - (BigInteger.One << 128) - (BigInteger.One << 96) + (BigInteger.One << 32) - 1;
        var key = Convert.FromHexString(Releases.Cert.Key);
        var root = Convert.FromHexString(Releases.Root);
        foreach (var (what, bytes, code) in new (string, byte[], int)[] {
            ("the signer's key", key, 0), ("the test root", root, 0),
            ("96 bytes", key[..96], 1), ("98 bytes", [.. key, 0], 1),
            ("a compressed tag", [0x02, .. key[1..]], 2),
            ("X = p", [0x04, .. Be(prime), .. key[49..]], 2), ("Y = p", [.. key[..49], .. Be(prime)], 2),
        }) {
            Assert.Equal(code, Code("point", bytes), $"the stub's check of {what}");
        }
    }

    /// <summary>
    /// ECDSA P-384 with SHA-384 in the language (FIPS 186-5 §6.4.2), against .NET's signer: the release vectors' manifest
    /// and certificate signatures verify, as do 32 random messages under random keys and one under the key d = 1 (Q = G,
    /// the sum's doubling case); a high-s twin, r or s out of range, another key's signature, one changed byte and r + 1
    /// do not; the test keys lie on the curve, and the origin and a changed y do not.
    /// </summary>
    [Law("std/p384-verify", Slow = true)]
    public static void P384Verify() {
        var program = StubLaws.LinkProgram("p384-verify", P384Check);
        var dir = Path.GetDirectoryName(program)!;
        int Verify(byte[] key, byte[] message, byte[] signature) {
            var (k, m, s) = (Path.Combine(dir, "key"), Path.Combine(dir, "message"), Path.Combine(dir, "signature"));
            File.WriteAllBytes(k, key);
            File.WriteAllBytes(m, message);
            File.WriteAllBytes(s, signature);
            return StubLaws.RunProgram(program, "verify", k, m, s).Exit;
        }
        int Curve(byte[] point) {
            var file = Path.Combine(dir, "point");
            File.WriteAllBytes(file, point);
            return StubLaws.RunProgram(program, "curve", file).Exit;
        }
        var vectors = Path.Combine(Paths.Vectors, "release");
        foreach (var (name, key) in new[] { ("manifest-1.txt", Releases.Cert.Key), ("certificate.txt", Releases.Root) }) {
            var text = File.ReadAllText(Path.Combine(vectors, name));
            var at = text.IndexOf("signature ", StringComparison.Ordinal);
            var signature = Convert.FromHexString(text[(at + "signature ecdsa-p384-sha384 ".Length)..].Trim());
            Assert.Equal(0, Verify(Convert.FromHexString(key), Encoding.ASCII.GetBytes(text[..at]), signature), $"{name}'s signature verifies");
        }
        var random = new Random(384);
        var order = BigInteger.Parse("0FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFC7634D81F4372DDF581A0DB248B0A77AECEC196ACCC52973", System.Globalization.NumberStyles.HexNumber);
        byte[] Be(BigInteger x) {
            var b = x.ToByteArray(isUnsigned: true, isBigEndian: true);
            return [.. new byte[48 - b.Length], .. b];
        }
        var one = new byte[48];
        one[^1] = 1;
        var secrets = Enumerable.Range(0, 32).Select(_ => Puck.Crypto.EcdsaP384.NewSecretKey()).Append(one).ToList();
        for (var i = 0; i < secrets.Count; i++) {
            var message = new byte[random.Next(0, 300)];
            random.NextBytes(message);
            var key = Puck.Crypto.EcdsaP384.PublicKey(secrets[i]);
            var signature = Puck.Crypto.EcdsaP384.Sign(secrets[i], message);
            Assert.Equal(0, Verify(key, message, signature), $"random signature {i} verifies");
            if (i < 4) {
                var s = new BigInteger(signature.AsSpan(48), isUnsigned: true, isBigEndian: true);
                var r = new BigInteger(signature.AsSpan(0, 48), isUnsigned: true, isBigEndian: true);
                var changed = (byte[])message.Clone();
                if (changed.Length == 0) {
                    changed = [1];
                } else {
                    changed[changed.Length / 2] ^= 1;
                }
                var other = Puck.Crypto.EcdsaP384.PublicKey(secrets[(i + 1) % secrets.Count]);
                foreach (var (what, k, m, sig) in new[] {
                    ("its high-s twin", key, message, [.. signature[..48], .. Be(order - s)]),
                    ("r = n", key, message, [.. Be(order), .. signature[48..]]),
                    ("s = 0", key, message, [.. signature[..48], .. new byte[48]]),
                    ("another key", other, message, signature),
                    ("one byte changed", key, changed, signature),
                    ("r + 1", key, message, [.. Be((r + 1) % order), .. signature[48..]]),
                }) {
                    Assert.Equal(1, Verify(k, m, sig), $"random signature {i}: {what} does not verify");
                }
            }
        }
        var root = Convert.FromHexString(Releases.Root);
        Assert.Equal(0, Curve(root), "the test root lies on the curve");
        Assert.Equal(0, Curve(Convert.FromHexString(Releases.Cert.Key)), "the test signer lies on the curve");
        Assert.Equal(1, Curve([0x04, .. new byte[96]]), "the origin does not");
        Assert.Equal(1, Curve([.. root[..96], (byte)(root[96] ^ 1)]), "nor does the root with y changed");
    }

    /// <summary>
    /// The verifier against outside references (spec/vectors/ecdsa-p384-sha384/provenance.txt): NIST CAVP's SigVer cases
    /// for P-384 with SHA-384 and Project Wycheproof's ecdsa_secp384r1_sha384_p1363 cases, edge cases and invalid
    /// encodings included. Every case's verdict is the reference's, except a signature the reference accepts with s above
    /// floor(n / 2), which our rules refuse on purpose (spec/release.md §0) and the law counts as such.
    /// </summary>
    [Law("std/p384-references", Slow = true)]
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
            if (eq > 0) {
                fields[line[..eq]] = line[(eq + 3)..].Trim();
            }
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
        var (exit, output) = StubLaws.RunProgram(program, "batch", batch);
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

    /// <summary>
    /// A measurement for M9 (src/std/README.md): one P-384 verification in the language against .NET's ECDsa on this
    /// machine, each the median of 400 after 20 warm-up runs, printed with its spread. The bar it holds: the language's
    /// median within 20 times .NET's.
    /// </summary>
    [Law("std/p384-bench", Alone = true, Slow = true)]
    public static void P384Bench() {
        var program = StubLaws.LinkProgram("p384-bench", P384Check);
        var dir = Path.GetDirectoryName(program)!;
        var secret = Puck.Crypto.EcdsaP384.NewSecretKey();
        var key = Puck.Crypto.EcdsaP384.PublicKey(secret);
        var message = Encoding.ASCII.GetBytes(File.ReadAllText(Path.Combine(Paths.Vectors, "release", "manifest-1.txt")));
        var signature = Puck.Crypto.EcdsaP384.Sign(secret, message);
        var input = new MemoryStream();
        foreach (var part in new[] { key, signature, message }) {
            input.Write(BitConverter.GetBytes((uint)part.Length));
            input.Write(part);
        }
        var file = Path.Combine(dir, "bench");
        File.WriteAllBytes(file, input.ToArray());
        var (exit, output) = StubLaws.RunProgram(program, "bench", file, "420");
        Assert.Equal(0, exit, "the bench run's exit code (6: a verification failed)");
        var language = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(20).Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture) / 1e3).Order().ToArray();
        using var ecdsa = System.Security.Cryptography.ECDsa.Create(new System.Security.Cryptography.ECParameters {
            Curve = System.Security.Cryptography.ECCurve.NamedCurves.nistP384,
            Q = new System.Security.Cryptography.ECPoint { X = key[1..49], Y = key[49..] },
        });
        var dotnet = new List<double>();
        for (var i = 0; i < 420; i++) {
            var t = System.Diagnostics.Stopwatch.GetTimestamp();
            var ok = ecdsa.VerifyData(message, signature, System.Security.Cryptography.HashAlgorithmName.SHA384, System.Security.Cryptography.DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            var us = System.Diagnostics.Stopwatch.GetElapsedTime(t).TotalMicroseconds;
            Assert.True(ok, ".NET verifies it");
            if (i >= 20) {
                dotnet.Add(us);
            }
        }
        var net = dotnet.Order().ToArray();
        string Row(string who, double[] v) => $"{who,-10} median {v[v.Length / 2],8:0.0} us   p10 {v[v.Length / 10],8:0.0}   p90 {v[v.Length * 9 / 10],8:0.0}   min {v[0],8:0.0}   max {v[^1],9:0.0}";
        Console.WriteLine($"std/p384-bench: one P-384 SHA-384 verification of a {message.Length}-byte manifest, 400 runs after 20 warm-up");
        Console.WriteLine(Row("language", language));
        Console.WriteLine(Row(".NET", net));
        Console.WriteLine($"ratio      {language[language.Length / 2] / net[net.Length / 2]:0.00}");
        Assert.True(language[language.Length / 2] < 20 * net[net.Length / 2], "the language's median is within 20 times .NET's");
    }

    const string Sha256Bench = """
        module Sha256Bench
        import Os
        import Bytes
        import Sha256
        entry(start: ptr) -> u32 {
          let repeat_text = stack(32)
          let size_text = stack(32)
          if Os.argument(start, 1, size_text, 32) == 18446744073709551615 or Os.argument(start, 2, repeat_text, 32) == 18446744073709551615 { return 9 }
          let size = Bytes.number(size_text, Bytes.length(size_text, 20))
          let repeats = Bytes.number(repeat_text, Bytes.length(repeat_text, 20))
          let data = Os.reserve(max(min(size, 16777216), 1))
          for i in 0..min(size, 16777216) bound 16777216 {
            store(u8, data + i, u8(i & 255))
          }
          let out = stack(32)
          let text = stack(32)
          for i in 0..min(repeats, 100000) bound 100000 {
            let before = Os.now_ns()
            Sha256.hash(data, min(size, 16777216), out)
            let after = Os.now_ns()
            Bytes.decimal(text, wrap(after - before))
            Os.out(text, Bytes.length(text, 30))
            Os.out("\n", 1)
          }
          Bytes.hex(text, out, 8)
          Os.out(text, 16)
          Os.out("\n", 1)
          return 0
        }
        """;

    /// <summary>
    /// A record of scale (src/std/README.md): std's SHA-256 of one 4 KiB block, 2,000 runs after
    /// 200 warm-up, against .NET's SHA256 on the same bytes, printed with its spread; the digest checked against .NET's.
    /// </summary>
    [Law("std/sha256-bench", Alone = true, Slow = true)]
    public static void Sha256BenchLaw() {
        var program = StubLaws.LinkProgram("sha256-bench", Sha256Bench);
        var (exit, output) = StubLaws.RunProgram(program, "4096", "2200");
        Assert.Equal(0, exit, "the bench run's exit code");
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var data = Enumerable.Range(0, 4096).Select(i => (byte)i).ToArray();
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(data))[..16], lines[^1], "the language's digest is .NET's");
        var language = lines[..^1].Skip(200).Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture) / 1e3).Order().ToArray();
        var dotnet = new List<double>();
        for (var i = 0; i < 2200; i++) {
            var t = System.Diagnostics.Stopwatch.GetTimestamp();
            SHA256.HashData(data);
            var us = System.Diagnostics.Stopwatch.GetElapsedTime(t).TotalMicroseconds;
            if (i >= 200) {
                dotnet.Add(us);
            }
        }
        var net = dotnet.Order().ToArray();
        string Row(string who, double[] v) => $"{who,-10} median {v[v.Length / 2],7:0.00} us   p10 {v[v.Length / 10],7:0.00}   p90 {v[v.Length * 9 / 10],7:0.00}   min {v[0],7:0.00}   max {v[^1],8:0.00}";
        Console.WriteLine("std/sha256-bench: SHA-256 of one 4 KiB block, 2,000 runs after 200 warm-up");
        Console.WriteLine(Row("language", language));
        Console.WriteLine(Row(".NET", net));
        Console.WriteLine($"ratio      {language[language.Length / 2] / net[net.Length / 2]:0.00}");
    }

    /// <summary>
    /// SHA-384 of one 4 KiB block, 2,000 runs after 200 warm-up, against .NET's SHA384 on the same bytes, printed with its
    /// spread (src/std/README.md); the digest checked against .NET's.
    /// </summary>
    [Law("std/sha384-bench", Alone = true, Slow = true)]
    public static void Sha384BenchLaw() {
        var program = StubLaws.LinkProgram("sha384-bench", Sha256Bench.Replace("module Sha256Bench", "module Sha384Bench", StringComparison.Ordinal)
            .Replace("import Sha256", "import Sha384", StringComparison.Ordinal).Replace("Sha256.hash", "Sha384.hash", StringComparison.Ordinal)
            .Replace("let out = stack(32)", "let out = stack(48)", StringComparison.Ordinal));
        var (exit, output) = StubLaws.RunProgram(program, "4096", "2200");
        Assert.Equal(0, exit, "the bench run's exit code");
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var data = Enumerable.Range(0, 4096).Select(i => (byte)i).ToArray();
        Assert.Equal(Convert.ToHexStringLower(SHA384.HashData(data))[..16], lines[^1], "the language's digest is .NET's");
        var language = lines[..^1].Skip(200).Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture) / 1e3).Order().ToArray();
        var dotnet = new List<double>();
        for (var i = 0; i < 2200; i++) {
            var t = System.Diagnostics.Stopwatch.GetTimestamp();
            SHA384.HashData(data);
            var us = System.Diagnostics.Stopwatch.GetElapsedTime(t).TotalMicroseconds;
            if (i >= 200) {
                dotnet.Add(us);
            }
        }
        var net = dotnet.Order().ToArray();
        string Row(string who, double[] v) => $"{who,-10} median {v[v.Length / 2],7:0.00} us   p10 {v[v.Length / 10],7:0.00}   p90 {v[v.Length * 9 / 10],7:0.00}   min {v[0],7:0.00}   max {v[^1],8:0.00}";
        Console.WriteLine("std/sha384-bench: SHA-384 of one 4 KiB block, 2,000 runs after 200 warm-up");
        Console.WriteLine(Row("language", language));
        Console.WriteLine(Row(".NET", net));
        Console.WriteLine($"ratio      {language[language.Length / 2] / net[net.Length / 2]:0.00}");
    }
}
