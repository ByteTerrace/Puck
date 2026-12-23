using System.Collections.Concurrent;
using System.Text;
using Puck.Pir;

namespace Puck.Compiler;

static partial class Both {

    internal static bool Write(string home, string folder, IReadOnlyList<string> asked, Shelf shelf, Action<string> say) {
        var reference = new Current(shelf);
        if (Checked(home, asked, reference, say, alone: true) is not { } programs) return false;
        var files = Readable(home, Alone(home, Paths(home, asked)), say);
        var each = files.Select(f => Files.Find([f]).Select(x => Files.Read(home, x)).ToArray()).ToArray();
        reference.Share(each);
        Directory.CreateDirectory(folder);
        var list = new ConcurrentDictionary<string, string[]>(StringComparer.Ordinal);
        var saved = new ConcurrentDictionary<string, Lazy<bool>>(StringComparer.Ordinal);
        void Put(string file, byte[] bytes) => Files.Whole(Path.Combine(folder, file), bytes);
        void Text(string file, string text) => Put(file, Encoding.UTF8.GetBytes(text));

        void Save(Source[] sources, Answer result, Source? alone = null) {
            var key = ProgramOf(home, sources);
            var lines = new List<string>();
            void Add(params object[] fields) => lines.Add($"{key}\t{string.Join('\t', fields)}");
            foreach (var s in sources) Add("source", Bodies.Hash(s.Text), FileOf(home, s));
            foreach (var i in result.Interfaces.Values) {
                var file = $"{i.Name}.{i.Face.Hash}.interface";
                _ = saved.GetOrAdd(file, _ => new(() => { Put(file, i.Face.Encode()); return true; })).Value;
                Add("interface", FileOf(home, i.Syntax.Tree.Source), i.Name, i.Platform, file);
            }
            foreach (var m in result.Modules.Values) {
                var source = FileOf(home, m.Source!);
                var stem = $"{m.Name}.{Records.MarksOf(m)}";
                Add("module", source, stem);
                _ = saved.GetOrAdd(stem, _ => new(() => {
                    // The ordinary product holds the encoded interface and layout, passes, imports and linked-body keys.
                    Put(stem + ".product", Records.Of(m));
                    return true;
                })).Value;
                if (alone is not null && result.Errors.Length != 0) continue;
                _ = saved.GetOrAdd(stem + ".pir", _ => new(() => {
                    var original = result.Of(m.Name);
                    void Code(string file, Module pir) {
                        Text(file, Printer.Print(pir));
                        Put(file + ".marks", Records.Marks(pir));
                    }
                    Code(stem + ".pir", original.Main);
                    if (original.Tests is { } tests) Code(stem + ".tests.pir", tests);
                    if (original.Explained() is { } explained) Code(stem + ".explained.pir", explained);
                    Text(stem + ".scripts", original.Scripts.Text);
                    Put(stem + ".names", Records.Of([.. original.Names]));
                    Put(stem + ".signatures", m.Internals!.Encode());
                    return original.Tests is not null;
                })).Value;
                Add("code", stem, saved[stem + ".pir"].Value ? "tests" : "main");
            }
            if (alone is not null && result.Succeeded) {
                foreach (var world in Current.Worlds(sources, alone)) {
                    Add("world", world.World, world.Plan.Hash);
                    foreach (var (hash, bytes) in world.Bytes) {
                        var file = hash.ToString();
                        _ = saved.GetOrAdd(file, _ => new(() => { Put(file, bytes); return true; })).Value;
                        Add("object", file);
                    }
                }
            }
            foreach (var v in result.Versions) {
                var given = v.GivenKey;
                var stem = $"{v.Product.Name}.{Records.MarksOf(v.Product)}.{Bodies.Hash(given)}";
                Add("version", FileOf(home, v.Product.Source!), v.World, v.Instance, given, stem);
                _ = saved.GetOrAdd(stem + ".version", _ => new(() => {
                    Put(stem + ".product", Records.Of(v.Product));
                    var original = v.Original.Value;
                    void Code(string file, Module pir) {
                        Text(file, Printer.Print(pir));
                        Put(file + ".marks", Records.Marks(pir));
                    }
                    Code(stem + ".pir", original.Main);
                    if (original.Explained() is { } explained) Code(stem + ".explained.pir", explained);
                    Text(stem + ".scripts", original.Scripts.Text);
                    Put(stem + ".names", Records.Of([.. original.Names]));
                    Put(stem + ".signatures", v.Product.Internals!.Encode());
                    return true;
                })).Value;
            }
            foreach (var d in result.Errors) {
                Add("error", FileOf(home, d.Source), d.Code, d.Source.Position(d.Span.Start).Line, d.Span.Start, d.Span.End, d.InModule, Uri.EscapeDataString(d.Problem));
            }
            if (result.Report != "  (nothing)") {
                Text(key + ".said", result.Report);
                Add("report", key + ".said");
            }
            list[key] = [.. lines];
        }

        foreach (var program in programs) Save(program.Sources, program.Made);
        Parallel.For(0, files.Length, i => {
            var source = each[i].First(s => s.File == files[i]);
            Save(each[i], reference.Check(each[i], source), source);
            // It is read for its states, though nobody may have asked for its file.
            if (Cases.SourcesBefore(files[i]) is not { } before) return;
            var alone = before.First(s => s.File == Path.GetFullPath(Cases.Before(files[i])!));
            Save(before, reference.Check(before, alone), alone);
        });
        Text(ListName, string.Join('\n', list.OrderBy(p => p.Key, StringComparer.Ordinal).SelectMany(p => p.Value)) + "\n");
        say($"Wrote the comparison for {list.Count} programs in {folder}.");
        return true;
    }
}
