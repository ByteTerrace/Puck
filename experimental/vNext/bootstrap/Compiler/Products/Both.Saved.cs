using System.Collections.Concurrent;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

static partial class Both {
    internal const string SavedWorlds = "PUCK_BOTH_WORLDS";

    // Only the reference play of a standalone case gets the saved plan. The rival runs freshly compiled code.
    internal static Compiled? Playback(string home, Source[] sources) =>
        Environment.GetEnvironmentVariable(SavedWorlds) is { Length: > 0 } folder ? new Saved(home, folder).Worlds(sources) : null;

    /// <summary>Only the parser is needed to identify declarations, including several modules in one file.</summary>
    sealed class Saved(string home, string folder) : Answers {
        public override string Folder => folder;

        public Compiled Worlds(Source[] sources) {
            var rows = Verify(sources);
            var objects = new Dictionary<Digest, byte[]>();
            foreach (var file in rows.Where(r => r[1] == "object").Select(r => r[2]).Distinct()) {
                var bytes = Bytes(file);
                var hash = Digest.Of(bytes);
                if (hash.ToString() != file) throw new IOException($"The object {file} differs from its digest in {folder}.");
                objects.Add(hash, bytes);
            }
            var worlds = rows.Where(r => r[1] == "world").Select(r => {
                var hash = Digest.Parse(r[3], "PKM20", "plan");
                return Files.LoadPlan(folder, r[2], hash.ToString()) with { Bytes = objects };
            }).ToArray();
            if (worlds.Length == 0) throw new IOException($"No saved worlds for {sources[0].Path} in {folder}.");
            return new Compiled([], new Dictionary<string, ModuleProduct>(), worlds, [], new Stages()) { Words = [], Remarks = [], Interfaces = new Dictionary<string, DeclaredInterface>() };
        }

        readonly ILookup<string, string[]> lines = File.ReadLines(Path.Combine(folder, ListName)).Where(s => s.Length > 0)
            .Select(Row).ToLookup(row => row[0], StringComparer.Ordinal);
        readonly ConcurrentDictionary<string, ModuleProduct> products = new(StringComparer.Ordinal);
        readonly ConcurrentDictionary<string, Lazy<Original>> code = new(StringComparer.Ordinal);

        static string[] Row(string text) {
            var row = text.Split('\t');
            if (row.Length >= 2 && row.Length == (row[1] switch {
                "source" or "module" or "code" or "world" => 4,
                "object" or "report" => 3, "function" => 5, "interface" => 6, "error" => 9, _ => 0,
            })) return row;
            throw new IOException($"Invalid entry in {ListName}. Write the comparison again.");
        }

        // If the checker itself has changed, say so before trying to compile it. Verify the full set of imports
        // again with the actual sources of each program in the child process.
        public override void BeforeGrowth(IReadOnlyList<string> asked) {
            var paths = Paths(home, asked);
            if (paths.Length == 0 && Named(asked).Count == 0)
                paths = [Path.Combine(home, "src", "compiler"), Path.Combine(home, "src", "std")];
            var expected = lines.SelectMany(group => group).Where(r => r[1] == "source").ToLookup(r => r[3], r => r[2], StringComparer.Ordinal);
            foreach (var file in Files.Given(paths)) {
                var source = Files.Read(home, file);
                var name = FileOf(home, source);
                if (expected.Contains(name) && !expected[name].Contains(Bodies.Hash(source.Text).ToString())) throw Changed(name);
            }
        }

        IOException Changed(string name) => new($"The source digest of {name} differs from {folder}. Write the comparison again for these sources.");

        string FileAt(string file) => Path.GetFileName(file) == file && file.Length > 0 ? Path.Combine(folder, file)
            : throw new IOException($"Invalid file name in {ListName}.");
        byte[] Bytes(string file) => File.ReadAllBytes(FileAt(file));

        public override void Share(Source[][] programs) {
            foreach (var sources in programs) Verify(sources);
        }

        string[][] Verify(Source[] sources) {
            var key = ProgramOf(home, sources);
            var input = sources.ToDictionary(s => FileOf(home, s), StringComparer.Ordinal);
            var rows = lines[key].ToArray();
            if (rows.Length == 0) throw new IOException($"No comparison for these sources in {folder}, including {input.Keys.First()}.");
            foreach (var row in rows.Where(r => r[1] == "source")) {
                if (!input.Remove(row[3], out var s) || Bodies.Hash(s.Text).ToString() != row[2])
                    throw Changed(row[3]);
            }
            if (input.Count > 0) throw new IOException($"No digest for {input.Keys.First()} in {folder}.");
            return rows;
        }

        public override Reference Check(Source[] sources, Source? alone = null) {
            var rows = Verify(sources);
            var files = sources.ToDictionary(s => FileOf(home, s), StringComparer.Ordinal);
            var declarations = new Dictionary<string, DeclaredInterface>(StringComparer.Ordinal);
            var modules = new Dictionary<string, ModuleProduct>(StringComparer.Ordinal);
            var originals = new Dictionary<string, Lazy<Original>>(StringComparer.Ordinal);
            var tests = rows.Where(r => r[1] == "code").ToDictionary(r => r[2], r => r[3] == "tests", StringComparer.Ordinal);
            foreach (var r in rows.Where(r => r[1] == "interface")) {
                var syntax = Front.Parse(files[r[2]], new Diagnostics()).Root.All(SyntaxKind.Interface).First(i => i.Name(1) == r[3]);
                declarations.Add(r[3], new(r[3], bool.Parse(r[4]), ModuleInterface.Decode(Bytes(r[5])), syntax));
            }
            foreach (var r in rows.Where(r => r[1] == "module")) {
                var stem = r[3];
                var m = products.GetOrAdd(stem, file => Records.Product(Bytes(file + ".product"), _ => true, coded: false)!) with { Source = files[r[2]] };
                if (tests.TryGetValue(stem, out var hasTests)) {
                    var original = code.GetOrAdd(stem, _ => new(() => OriginalOf(stem, m, hasTests, declarations)));
                    originals.Add(m.Name, original);
                    m = m with { LateSymbol = () => original.Value.Signatures };
                }
                modules.Add(m.Name, m);
            }
            var errors = rows.Where(r => r[1] == "error").Select(r => new Fault(files[r[2]], new(int.Parse(r[5]), int.Parse(r[6])), r[3], Uri.UnescapeDataString(r[8]), bool.Parse(r[7]))).ToArray();
            var report = rows.FirstOrDefault(r => r[1] == "report") is { } said ? File.ReadAllText(FileAt(said[2])) : "  (nothing)";
            return new(new Compiled([], modules, [], [], new Stages()) { Words = [], Remarks = [], Interfaces = declarations }, originals, errors, report);
        }

        Original OriginalOf(string stem, ModuleProduct product, bool tests, Dictionary<string, DeclaredInterface> declarations) {
            Module Read(string file) {
                var pir = Parser.Parse(File.ReadAllText(FileAt(file)));
                if (pir.Name != product.Name) throw new IOException($"Expected module {product.Name} in {file}.");
                return Records.Marked(pir, Bytes(file + ".marks")) ?? throw new IOException($"The number of steps differs in {file}.");
            }
            var face = ModuleInterface.Decode(Bytes(stem + ".signatures"));
            var tree = Front.Parse(product.Source!, new Diagnostics());
            var syntax = tree.Root.All(SyntaxKind.Module).First(n => n.Name(1) == product.Name);
            var symbol = new ModuleSymbol(product.Name, syntax) {
                Declared = product.Implements is { } name ? declarations[name] : null
            };
            var positions = lines[stem].ToArray();
            if (positions.Length != face.Exports.Count) throw new IOException($"Missing declarations for {product.Name} in {ListName}.");
            foreach (var (f, position) in face.Exports.Zip(positions)) {
                var node = syntax.Nodes.FirstOrDefault(n => n.Span.Start == int.Parse(position[2]), syntax);
                var function = new FunctionSymbol(f.Name, node) {
                    Result = f.Result, Facts = f.Facts, Effect = f.Effect,
                    Test = position[4] == "0" ? null : (position[3], int.Parse(position[4]))
                };
                for (var i = 0; i < f.Parameters.Count; i++)
                    function.Parameters.Add(new Variable(f.Names![i], f.Parameters[i], VariableKind.Parameter, node.Span, i));
                symbol.Functions.Add(function);
            }
            return new(Read(stem + ".pir"), tests ? Read(stem + ".tests.pir") : null, symbol);
        }
    }
}
