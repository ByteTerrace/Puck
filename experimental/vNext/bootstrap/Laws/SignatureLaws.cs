using System.Security.Cryptography;
using Puck.Crypto;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// The two signature schemes of spec/release.md against NIST's test vectors: ML-DSA-87 (FIPS 204) through .NET's MLDsa,
/// and SLH-DSA-SHA2-256s (FIPS 205) as Puck writes it in C#, plus SLH-DSA cases signed by OpenSSL 3.5 on Puck's keys.
/// </summary>
public static class SignatureLaws {
    [LawSource]
    public static IEnumerable<Law> Tables() {
        foreach (var dir in new[] { "ml-dsa-87", "slh-dsa-sha2-256s", "composite" }) {
            foreach (var file in Directory.GetFiles(Path.Combine(Paths.Vectors, dir), "*.txt").Order(StringComparer.Ordinal)) {
                var name = Path.GetFileNameWithoutExtension(file);
                yield return new Law($"{dir}/{name}", () => RunTable(dir, file), Slow: dir.StartsWith("slh-dsa", StringComparison.Ordinal) || name.StartsWith("slhdsa", StringComparison.Ordinal));
            }
        }
    }

    static void RunTable(string dir, string file) {
        if ((dir == "ml-dsa-87" && !MLDsa.IsSupported) || (dir == "composite" && !MlDsa87EcdsaP384.IsSupported)) {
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
            var composite = dir == "composite" ? Path.GetFileNameWithoutExtension(file) : "";
            var got = (dir == "composite" ? composite : dir, a[0], b.Length) switch {
                ("mldsa87-ecdsa-p384", "public", 1) => Convert.ToHexStringLower(MlDsa87EcdsaP384.PublicKey(b[0])),
                ("mldsa87-ecdsa-p384", "verify", 4) => DraftVerify(b[0], b[1], b[3], b[2]) ? "ok" : "bad",
                ("mldsa87-ecdsa-p384", "sign", 3) => MlDsa87EcdsaP384.Verify(b[1], b[2], MlDsa87EcdsaP384.Sign(b[0], b[2])) == SignatureStatus.Valid ? "verifies" : "does not verify",
                ("slhdsa256s-ecdsa-p384", "public", 1) => Convert.ToHexStringLower(SlhDsa256sEcdsaP384.PublicKey(b[0])),
                ("slhdsa256s-ecdsa-p384", "representative", 2) => Convert.ToHexStringLower(SlhDsa256sEcdsaP384.Representative(b[0], b[1])),
                ("slhdsa256s-ecdsa-p384", "verify", 4) => SlhDsa256sEcdsaP384.Verify(b[0], b[1], b[3], b[2]) == SignatureStatus.Valid ? "ok" : "bad",
                ("slhdsa256s-ecdsa-p384", "sign", 3) => SlhDsa256sEcdsaP384.Verify(b[1], b[2], SlhDsa256sEcdsaP384.Sign(b[0], b[2])) == SignatureStatus.Valid ? "verifies" : "does not verify",
                ("ml-dsa-87", "keygen", 1) => Pair(MlDsaKeys(b[0])),
                ("ml-dsa-87", "verify", 4) => MlDsaVerify(b[0], b[1], b[3], b[2]) ? "ok" : "bad",
                ("ml-dsa-87", "sign", 4) => MlDsaVerify(b[1], b[2], MlDsaSign(b[0], b[2], b[3]), b[3]) ? "verifies" : "does not verify",
                ("slh-dsa-sha2-256s", "keygen", 3) => Pair(SlhDsaSha2256s.KeyGen(b[0], b[1], b[2])),
                ("slh-dsa-sha2-256s", "sign", 4) => Convert.ToHexStringLower(SlhDsaSha2256s.Sign(b[0], b[1], b[2], b[3])),
                ("slh-dsa-sha2-256s", "sign-internal", 3) => Convert.ToHexStringLower(SlhDsaSha2256s.SignInternal(b[0], b[1], b[2])),
                ("slh-dsa-sha2-256s", "verify", 4) => SlhDsaSha2256s.Verify(b[0], b[1], b[2], b[3]) ? "ok" : "bad",
                ("slh-dsa-sha2-256s", "verify-internal", 3) => SlhDsaSha2256s.VerifyInternal(b[0], b[1], b[2]) ? "ok" : "bad",
                _ => throw new LawFailure($"{Path.GetFileName(file)}:{lineNo} '{a[0]}' with {b.Length} operands is not an operation of {dir}"),
            };
            if (got != want) {
                throw new LawFailure($"{Path.GetFileName(file)}:{lineNo} {a[0]} gives {(got.Length > 80 ? got[..80] + "..." : got)}, the vector says {(want.Length > 80 ? want[..80] + "..." : want)}");
            }
            cases++;
        }
        Assert.True(cases > 0, $"{file} holds no case");
    }

    // Appendix E includes two high-S signatures, one with an application context. Preserve the draft bytes
    // and check them with the provider. Then require Puck's narrower profile on the very same messages.
#pragma warning disable SYSLIB5006
    static bool DraftVerify(byte[] pk, byte[] message, byte[] signature, byte[] context) {
        using var key = CompositeMLDsa.ImportCompositeMLDsaPublicKey(CompositeMLDsaAlgorithm.MLDsa87WithECDsaP384, pk);
        bool ok = key.VerifyData(message, signature, context);
        if (ok) {
            Assert.Equal(SignatureStatus.NonCanonical, MlDsa87EcdsaP384.Verify(pk, message, signature, context), "draft high S");
            int pq = Schemes.SignerPqBytes;
            int n = P384Signature.Normalize(signature.AsSpan(pq));
            var expected = context.Length == 0 ? SignatureStatus.Valid : SignatureStatus.Invalid;
            Assert.Equal(expected, MlDsa87EcdsaP384.Verify(pk, message, signature.AsSpan(0, pq + n), context), "draft low S");
        }
        return ok;
    }
#pragma warning restore SYSLIB5006

    static byte[] Bytes(string hex) => hex == "-" ? [] : Convert.FromHexString(hex);

    // ML-DSA-87 alone is checked through .NET's MLDsa, the provider whose CompositeMLDsa signs for every signer and node.
    static (byte[], byte[]) MlDsaKeys(byte[] seed) {
        using var key = MLDsa.ImportMLDsaPrivateSeed(MLDsaAlgorithm.MLDsa87, seed);
        return (key.ExportMLDsaPublicKey(), key.ExportMLDsaPrivateKey());
    }

    static bool MlDsaVerify(byte[] publicKey, byte[] message, byte[] signature, byte[] context) {
        if (signature.Length != MLDsaAlgorithm.MLDsa87.SignatureSizeInBytes) {
            return false;
        }
        using var key = MLDsa.ImportMLDsaPublicKey(MLDsaAlgorithm.MLDsa87, publicKey);
        return key.VerifyData(message, signature, context);
    }

    static byte[] MlDsaSign(byte[] secretKey, byte[] message, byte[] context) {
        using var key = MLDsa.ImportMLDsaPrivateKey(MLDsaAlgorithm.MLDsa87, secretKey);
        return key.SignData(message, context);
    }
}
