using Puck.Crypto;

namespace Puck.Laws;

/// <summary>
/// Ed25519 against the table vectors in spec/vectors/ed25519: RFC 8032 §7.1's five test vectors with refusals made
/// from them (rfc8032.txt), and cases signed by an independent implementation, OpenSSL (openssl.txt).
/// </summary>
public static class Ed25519Laws {
    [LawSource]
    public static IEnumerable<Law> Tables() {
        foreach (var file in Directory.GetFiles(Path.Combine(Paths.Vectors, "ed25519"), "*.txt").Order(StringComparer.Ordinal)) {
            yield return new Law($"ed25519/{Path.GetFileNameWithoutExtension(file)}", () => RunTable(file));
        }
    }

    static void RunTable(string file) {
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
            var got = a[0] switch {
                "public" when a.Length == 2 => Convert.ToHexStringLower(Ed25519.PublicKey(Bytes(a[1]))),
                "sign" when a.Length == 3 => Convert.ToHexStringLower(Ed25519.Sign(Bytes(a[1]), Bytes(a[2]))),
                "verify" when a.Length == 4 => Ed25519.Verify(Bytes(a[1]), Bytes(a[2]), Bytes(a[3])) ? "ok" : "bad",
                _ => throw new LawFailure($"{Path.GetFileName(file)}:{lineNo} '{a[0]}' with {a.Length - 1} operands is not public, sign or verify"),
            };
            if (got != want) {
                throw new LawFailure($"{Path.GetFileName(file)}:{lineNo} {a[0]} gives {got}, the vector says {want}");
            }
            cases++;
        }
        Assert.True(cases > 0, $"{file} holds no case");
    }

    static byte[] Bytes(string hex) => hex == "-" ? [] : Convert.FromHexString(hex);
}
