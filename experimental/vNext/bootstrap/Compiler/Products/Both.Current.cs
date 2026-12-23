using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

static partial class Both {
    /// <summary>Checks the original source once. Writing a comparison needs no trial build of the checker in Puck.</summary>
    sealed class Current(Shelf shelf) : Answers {
        Session? shared;

        // A case can specialize a module's numbers when it makes a world. The plan and objects keep those versions.
        public static IReadOnlyList<WorldProduct> Worlds(Source[] sources, Source alone) {
            using var tree = Front.Parse(alone, new Diagnostics());
            if (!tree.Root.All(SyntaxKind.World).Any()) return [];
            var made = new Session { Cuts = true }.Compile(sources, true);
            if (!made.Succeeded) throw new IOException($"Cannot save the worlds of {alone.Path}: {made.Diagnostics.First()}");
            return made.Worlds;
        }

        public override void Share(Source[][] programs) {
            shared = new Session { Uncoded = true };
            shared.Check([.. programs.SelectMany(p => p).Where(s => s.Standard).Distinct()]);
        }

        public override Answer Check(Source[] sources, Source? alone = null) {
            var heard = new HashSet<(Source, string, int)>();
            var silent = new List<(Source, Span)>();
            var session = new Session(alone is null ? shelf : null) {
                Uncoded = true,
                Rechecks = alone is null ? null : (module, said, _) => {
                    foreach (var d in said) heard.Add((d.Source, d.Code, d.Span.Start));
                    if (module.Silent is not null) silent.Add((module.Syntax.Tree.Source, module.Syntax.Span));
                }
            };
            if (alone is not null && shared is not null) session.Follow(shared);
            var before = Cases.Run(alone?.File, session);
            var made = session.Check(sources);
            // Some mistakes only show where code is made.
            if (alone is not null && made.All.Count == 0 && Cases.Speaks(alone)) {
                var again = new Session();
                Cases.Run(alone.File, again);
                made = again.Check(sources);
            }
            var modules = made.Modules.ToDictionary(p => p.Key, p => new Lazy<Original>(() => {
                var m = p.Value;
                var tests = m.Examples ?? m.LateExamples?.Invoke();
                return new(Lowering.Unpassed(m.Symbol!), tests is null ? null : Lowering.Unpassed(tests), [.. m.Symbol!.References, .. tests?.References ?? []],
                    new(WaitsOf(m.Symbol!), Reach.StartsOf(tests ?? m.Symbol!)), () => {
                        try { return Lowering.Explained(m.Symbol!, m.Given); } catch (Refusal) { return null; }
                    });
            }), StringComparer.Ordinal);
            Version[] versions = !made.Succeeded ? [] : [.. session.WorldVersions(made, sources).Select(v => new Version(v.World, v.Instance, v.Product, v.Numbers, new Lazy<Original>(() => {
                var sym = v.Product.Symbol!;
                return new(Lowering.Unpassed(sym, v.Numbers), null, [.. sym.References],
                    new(WaitsOf(sym), Reach.StartsOf(sym)), () => {
                        try { return Lowering.Explained(sym, v.Numbers); } catch (Refusal) { return null; }
                    });
            })))];
            var errors = made.All.SelectMany(d => d.Also.Prepend(d)).Select(d => new Fault(d.Source, d.Span, d.Code, d.Problem,
                heard.Contains((d.Source, d.Code, d.Span.Start)) || silent.Any(s => s.Item1 == d.Source && s.Item2.Start <= d.Span.Start && d.Span.Start < s.Item2.End))).ToArray();
            return new(made, modules, errors, made.Said.Count == 0 ? "  (nothing)" : string.Join("\n", made.Said), versions) { Earlier = States(before?.Modules) };
        }
    }
}
