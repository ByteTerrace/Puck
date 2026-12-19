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

    internal static string HostPath => Path.Combine(Paths.Vectors, "abi", "host.txt");

    /// <summary>The table of spec/vectors/abi/host.txt, from the HostTable as it is.</summary>
    internal static string HostText() => """
        # The HostTable v1 (spec/abi.md §5). `entry <i> <name> <signature> @<byte offset of its pointer>`, then the table's
        # size in bytes and its interface hash, SHA-256(tag("puck.host.v1") ‖ the text "<i> <name> <signature>\n"...). --write-vectors writes it.

        """.ReplaceLineEndings("\n") + string.Concat(HostTable.Entries.Select((e, i) => $"entry {i} = {e.Name} {e.Signature} @{HostTable.Offset(i)}\n")) + $"size = {HostTable.Size}\nhash = {HostTable.InterfaceHash}\n";

    [Law("abi/host")]
    public static void Host() {
        foreach (var entry in HostTable.Entries) {
            Signature.Parse(entry.Signature);
        }
        Assert.Equal(File.ReadAllText(HostPath).ReplaceLineEndings("\n"), HostText(), "spec/vectors/abi/host.txt (if the HostTable was meant to change, rerun --write-vectors)");
        Assert.Refuses("ABI01", () => HostTable.Check(Digest.Zero), "a node given a HostTable with another hash");
        Assert.Refuses("ABI04", () => Abi.GateClass(7, true), "a gate class of 7 arguments");
        Assert.Equal(0x104u, Abi.GateClass(4, true), "the window procedure's gate class");
    }
}
