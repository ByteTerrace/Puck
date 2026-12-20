using System.Text;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>Checks the Puck ABI (spec/abi.md §1, §4) against <c>spec/vectors/abi</c> and refuses to link images whose call rules differ.</summary>
public static class AbiLaws {
    public static void Calls() {
        Located();
        Hashed();
        Mixed();
    }

    static IEnumerable<(string At, string Kind, string Text, string Right)> Table(string name) {
        var number = 0;
        foreach (var raw in File.ReadAllLines(Path.Combine(Paths.Vectors, "abi", name))) {
            number++;
            if (raw.Split('#')[0].Trim() is not { Length: > 0 } line) continue;
            var (space, equals) = (line.IndexOf(' '), line.IndexOf(" = ", StringComparison.Ordinal));
            Assert.True(0 < space && space < equals, $"abi/{name}:{number}: expected `<kind> <signature> = <answer>`");
            yield return ($"abi/{name}:{number}", line[..space], line[(space + 1)..equals], line[(equals + 3)..]);
        }
    }

    static void Located() {
        foreach (var (at, kind, text, right) in Table("locate.txt")) {
            var s = Signature.Parse(text);
            if (kind == "al") {
                Assert.Equal(right, $"{Abi.VectorRegisters(s.Args)}", at);
                continue;
            }
            var (args, results) = Abi.Locate(s.Convention, s.Args, s.Results);
            static string Listed(string[] places) => places.Length == 0 ? "-" : string.Join(' ', places);
            Assert.Equal(right, $"{Listed(args)} ; {Listed(results)}", at);
        }
    }

    static void Hashed() {
        foreach (var (at, kind, text, right) in Table("signatures.txt")) {
            string got;
            try {
                var s = Signature.Parse(text);
                got = kind == "hash" ? $"{s.Hash}" : "accept";
            } catch (Refusal r) {
                got = $"refuse {r.Code}";
            }
            Assert.Equal(right, got, at);
        }
    }

    /// <summary>Links the node with each called image in turn as a compiler with the former rule wrote it, whose hashes named no locations.</summary>
    static void Mixed() {
        var (node, product) = MappedModules.Headless.Value;
        var modules = node.Modules.Values.DistinctBy(m => m.Image).ToDictionary(m => m.Image);
        var plan = product.Plan;
        Binding.Check(plan, d => modules[d].Code!);
        var called = plan.Code.SelectMany(e => modules[e.Image].Code!.Imports.Zip(e.Slots))
            .Where(x => x.First.Kind == ImportKind.Function).Select(x => plan.Code[(int)x.Second.Target].Image).Distinct().ToList();
        Assert.True(called.Count > 0, "The node plan must hold calls between images");
        foreach (var callee in called) {
            var m = modules[callee];
            var former = m.Code! with {
                Exports = m.Code!.Exports.Zip(m.Interface.Exports, (e, i) => e with {
                    Signature = Hash.Tagged("puck.sig.v1", Encoding.ASCII.GetBytes(i.Signature.Text)),
                }).ToArray(),
            };
            var code = "";
            try {
                Binding.Check(plan, d => d == callee ? former : modules[d].Code!);
            } catch (Refusal r) {
                code = r.Code;
            }
            Assert.Equal("PKM23", code, $"linking `{m.Name}` from a compiler with another call rule");
        }
    }
}
