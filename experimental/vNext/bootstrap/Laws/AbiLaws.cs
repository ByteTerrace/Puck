using Puck.Formats;

namespace Puck.Laws;

/// <summary>spec/abi.md: argument locations, signature hashes and the HostTable, against spec/vectors/abi.</summary>
public static class AbiLaws {
    static IEnumerable<(int Line, string Lhs, string Rhs)> Table(string name) {
        var lineNo = 0;
        foreach (var raw in File.ReadAllLines(Path.Combine(Paths.Vectors, "abi", name))) {
            lineNo++;
            var line = raw.Split('#')[0].Trim();
            if (line.Length == 0) {
                continue;
            }
            var eq = line.IndexOf(" = ", StringComparison.Ordinal);
            Assert.True(eq > 0, $"abi/{name}:{lineNo} has no ' = '");
            yield return (lineNo, line[..eq], line[(eq + 3)..].Trim());
        }
    }

    [Law("abi/locate")]
    public static void Locate() {
        var n = 0;
        foreach (var (line, lhs, rhs) in Table("locate.txt")) {
            var space = lhs.IndexOf(' ');
            var kind = lhs[..space];
            var sig = Signature.Parse(lhs[(space + 1)..]);
            string got;
            if (kind == "al") {
                got = Abi.VectorRegisters(sig.Args).ToString();
            } else {
                var (args, result) = Abi.Locate(sig.Convention, sig.Args, sig.Result);
                got = (string.Join(' ', args) + " ; " + result).TrimStart();
            }
            var want = rhs.StartsWith(';') ? rhs : rhs;
            Assert.Equal(want, got, $"abi/locate.txt:{line} {lhs}");
            n++;
        }
        Assert.True(n > 10, "abi/locate.txt holds too few cases");
    }

    [Law("abi/signatures")]
    public static void Signatures() {
        foreach (var (line, lhs, rhs) in Table("signatures.txt")) {
            var space = lhs.IndexOf(' ');
            var kind = lhs[..space];
            var text = lhs[(space + 1)..];
            string got;
            try {
                var sig = Signature.Parse(text);
                got = kind == "hash" ? sig.Hash.ToString() : "accept";
            } catch (Refusal r) {
                got = $"refuse {r.Code}";
            }
            Assert.Equal(rhs, got, $"abi/signatures.txt:{line} {lhs}");
        }
    }

    [Law("abi/host")]
    public static void Host() {
        var lines = Table("host.txt").ToList();
        var entries = lines.Where(l => l.Lhs.StartsWith("entry ", StringComparison.Ordinal)).ToList();
        Assert.Equal(HostTable.Entries.Count, entries.Count, "HostTable entries in abi/host.txt");
        foreach (var (line, lhs, rhs) in lines) {
            var parts = lhs.Split(' ');
            switch (parts[0]) {
                case "entry":
                    var i = int.Parse(parts[1]);
                    Assert.Equal($"{HostTable.Entries[i].Name} {HostTable.Entries[i].Signature} @{HostTable.Offset(i)}", rhs, $"abi/host.txt:{line}");
                    Signature.Parse(HostTable.Entries[i].Signature);
                    break;
                case "size":
                    Assert.Equal(rhs, HostTable.Size.ToString(), $"abi/host.txt:{line} size");
                    break;
                case "hash":
                    Assert.Equal(rhs, HostTable.InterfaceHash.ToString(), $"abi/host.txt:{line} interface hash");
                    break;
            }
        }
        Assert.Refuses("ABI01", () => HostTable.Check(Digest.Zero), "a node given a HostTable with another hash");
        Assert.Refuses("ABI04", () => Abi.GateClass(7, true), "a gate class of 7 arguments");
        Assert.Equal(0x104u, Abi.GateClass(4, true), "the window procedure's gate class");
    }
}
