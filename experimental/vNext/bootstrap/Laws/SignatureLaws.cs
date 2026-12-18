using System.Security.Cryptography;
using Puck.Crypto;

namespace Puck.Laws;

/// <summary>
/// The two signature schemes of spec/release.md against NIST's test vectors: ML-DSA-87 (FIPS 204) through .NET's MLDsa,
/// and SLH-DSA-SHA2-128s (FIPS 205) as Puck writes it in C#, plus SLH-DSA cases signed by OpenSSL 3.5 on Puck's keys.
/// </summary>
public static class SignatureLaws {
    [LawSource]
    public static IEnumerable<Law> Tables() {
        foreach (var dir in new[] { "ml-dsa-87", "slh-dsa-sha2-128s" }) {
            foreach (var file in Directory.GetFiles(Path.Combine(Paths.Vectors, dir), "*.txt").Order(StringComparer.Ordinal)) {
                yield return new Law($"{dir}/{Path.GetFileNameWithoutExtension(file)}", () => RunTable(dir, file));
            }
        }
    }

    static void RunTable(string dir, string file) {
        if (dir == "ml-dsa-87" && !MLDsa.IsSupported) {
            throw new LawFailure("not run: .NET's MLDsa is not supported here (Windows CNG with ML-DSA, or OpenSSL 3.5 or later on Linux)");
        }
        var cases = 0;
        var lineNo = 0;
        foreach (var raw in File.ReadAllLines(file)) {
            lineNo++;
            var line = raw.Split('#')[0].Trim();
            if (line.Length == 0) {
                continue;
            }
            var eq = line.LastIndexOf(" = ", StringComparison.Ordinal);
            Assert.True(eq > 0, $"{Path.GetFileName(file)}:{lineNo} has no ' = '");
            var a = line[..eq].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var want = line[(eq + 3)..].Trim();
            var b = a.Skip(1).Select(Bytes).ToArray();
            string Pair((byte[] X, byte[] Y) p) => $"{Convert.ToHexStringLower(p.X)} {Convert.ToHexStringLower(p.Y)}";
            var got = (dir, a[0], b.Length) switch {
                ("ml-dsa-87", "keygen", 1) => Pair((MlDsa87.PublicKey(b[0]), MlDsa87.SecretKey(b[0]))),
                ("ml-dsa-87", "verify", 4) => MlDsa87.Verify(b[0], b[1], b[3], b[2]) ? "ok" : "bad",
                ("ml-dsa-87", "sign", 4) => MlDsa87.Verify(b[1], b[2], MlDsa87.SignWithSecretKey(b[0], b[2], b[3]), b[3]) ? "verifies" : "does not verify",
                ("slh-dsa-sha2-128s", "keygen", 3) => Pair(SlhDsaSha2128s.KeyGen(b[0], b[1], b[2])),
                ("slh-dsa-sha2-128s", "sign", 4) => Convert.ToHexStringLower(SlhDsaSha2128s.Sign(b[0], b[1], b[2], b[3])),
                ("slh-dsa-sha2-128s", "sign-internal", 3) => Convert.ToHexStringLower(SlhDsaSha2128s.SignInternal(b[0], b[1], b[2])),
                ("slh-dsa-sha2-128s", "verify", 4) => SlhDsaSha2128s.Verify(b[0], b[1], b[2], b[3]) ? "ok" : "bad",
                ("slh-dsa-sha2-128s", "verify-internal", 3) => SlhDsaSha2128s.VerifyInternal(b[0], b[1], b[2]) ? "ok" : "bad",
                _ => throw new LawFailure($"{Path.GetFileName(file)}:{lineNo} '{a[0]}' with {b.Length} operands is not an operation of {dir}"),
            };
            if (got != want) {
                throw new LawFailure($"{Path.GetFileName(file)}:{lineNo} {a[0]} gives {(got.Length > 80 ? got[..80] + "..." : got)}, the vector says {(want.Length > 80 ? want[..80] + "..." : want)}");
            }
            cases++;
        }
        Assert.True(cases > 0, $"{file} holds no case");
    }

    static byte[] Bytes(string hex) => hex == "-" ? [] : Convert.FromHexString(hex);
}
