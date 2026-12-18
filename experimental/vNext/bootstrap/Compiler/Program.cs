using System.Text;
using System.Text.Json;

namespace Puck.Compiler;

/// <summary>The command line: <c>puckc check | build | compose | serve</c>.</summary>
public static class Program {
    const string Usage = """
        puckc check <path>... [--fix] [--json]    read and check the sources; --fix applies every diagnostic's fix
        puckc build <path>... [--out <dir>]       compile the modules to images, interfaces and shaders, by hash
        puckc compose <path>... [--out <dir>]     build, then plan each world; a plan already in <dir> is migrated from
        puckc serve <path>... [--out <dir>]       stay, watch the sources, and compose on every save
        A path is a .puck file or a directory of them; <dir> is 'out' unless given.
        """;

    /// <summary>
    /// The SPIR-V back end, P2's <c>Puck.SpirV</c>. Until it is in this build there is none, and a plan whose world has a
    /// pass carries no frame program rather than a pretended one.
    /// </summary>
    static ShaderBackEnd? Shaders => null;

    public static int Main(string[] args) {
        var paths = new List<string>();
        var (output, fix, json) = ("out", false, false);
        for (var i = 1; i < args.Length; i++) {
            switch (args[i]) {
                case "--out" when i + 1 < args.Length: output = args[++i]; break;
                case "--fix" when args[0] == "check": fix = true; break;
                case "--json" when args[0] == "check": json = true; break;
                case var option when option.StartsWith("--", StringComparison.Ordinal):
                    Console.Error.WriteLine($"puckc: '{option}' is not an option of {args[0]}\n{Usage}");
                    return 2;
                default: paths.Add(args[i]); break;
            }
        }
        if (args.Length == 0 || args[0] is not ("check" or "build" or "compose" or "serve") || paths.Count == 0) {
            Console.Error.WriteLine(Usage);
            return 2;
        }
        if (paths.FirstOrDefault(p => !File.Exists(p) && !Directory.Exists(p)) is { } missing) {
            Console.Error.WriteLine($"puckc: there is no '{missing}'");
            return 2;
        }
        if (args[0] == "serve") {
            using var stop = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => {
                e.Cancel = true;
                stop.Cancel();
            };
            new Serve(paths, output, Shaders, Console.WriteLine).Run(stop.Token);
            return 0;
        }
        var files = Files.Find(paths);
        var root = Files.Root(files);
        var sources = files.Select(f => Files.Read(root, f)).ToList();
        if (args[0] == "check") {
            return Check(sources, root, fix, json);
        }
        var session = new Session(Shaders);
        foreach (var world in Directory.Exists(Path.Combine(output, "w")) ? Directory.GetFiles(Path.Combine(output, "w")) : []) {
            if (Files.Load(output, Path.GetFileName(world)) is { } running) {
                session.Accept(running);
            }
        }
        var result = session.Compile(sources, args[0] == "compose");
        if (!result.Succeeded) {
            return Report(result.Diagnostics, json);
        }
        Files.Write(output, result);
        foreach (var m in result.Modules.Values) {
            Console.WriteLine($"module {m.Name} image {m.Image} interface {m.Interface.Hash} build {m.BuildKey}");
        }
        foreach (var w in result.Worlds) {
            Console.WriteLine($"world {w.World} plan {w.Plan.Hash} sim {w.Plan.SimPlan} cpu {w.Plan.Budget.CpuNeed} of {w.Plan.Budget.CpuDeclared}, tick {w.Plan.Budget.TickOps} operations, stack {w.Plan.Budget.StackBytes}");
            foreach (var d in w.Dropped) {
                Console.WriteLine($"  a switch drops {d}");
            }
            if (w.Frame is null && result.Modules.Values.Any(m => m.Pass is not null)) {
                Console.WriteLine("  no frame program: this build of puckc has no SPIR-V back end");
            }
        }
        Console.WriteLine($"{result.Stages} ms");
        return 0;
    }

    static int Check(List<Source> sources, string root, bool fix, bool json) {
        var result = new Session().Compile(sources, false);
        if (!fix) {
            return Report(result.Diagnostics, json);
        }
        // One fix can uncover the next, so check again until nothing is left or nothing changes.
        for (var round = 0; round < 20 && !result.Succeeded; round++) {
            var next = sources.Select(s => new Source(s.Path, Diagnostics.Apply(s, result.Diagnostics))).ToList();
            if (next.Zip(sources).All(p => p.First.Text == p.Second.Text)) {
                break;
            }
            foreach (var (now, _) in next.Zip(sources).Where(p => p.First.Text != p.Second.Text)) {
                File.WriteAllText(Path.Combine(root, now.Path), now.Text, new UTF8Encoding(false));
                Console.WriteLine($"fixed {now.Path}");
            }
            sources = next;
            result = new Session().Compile(sources, false);
        }
        return Report(result.Diagnostics, json);
    }

    /// <summary>Prints diagnostics for a person, or with --json one object per line for a tool; 1 when there are any.</summary>
    static int Report(IReadOnlyList<Diagnostic> diagnostics, bool json) {
        foreach (var d in diagnostics) {
            if (!json) {
                Console.WriteLine(d);
                continue;
            }
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream)) {
                w.WriteStartObject();
                w.WriteString("code", d.Code);
                w.WriteString("path", d.Source.Path);
                Where(w, d.Source, d.Span);
                w.WriteString("problem", d.Problem);
                w.WriteStartArray("fix");
                foreach (var e in d.Fix) {
                    w.WriteStartObject();
                    Where(w, d.Source, e.Span);
                    w.WriteString("text", e.Text);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            Console.WriteLine(Encoding.UTF8.GetString(stream.ToArray()));
        }
        return diagnostics.Count == 0 ? 0 : 1;
    }

    static void Where(Utf8JsonWriter w, Source source, Span span) {
        var (line, column) = source.Position(span.Start);
        w.WriteNumber("line", line);
        w.WriteNumber("column", column);
        w.WriteNumber("start", span.Start);
        w.WriteNumber("end", span.End);
    }
}
