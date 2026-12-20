using System.Text;
using System.Text.Json;
using Puck.Executables;

namespace Puck.Compiler;

/// <summary>Command-line entry point for <c>puckc</c>.</summary>
public static class Program {
    const string Usage = """
        puckc run <path>... [--fresh] [--ticks n] [--dice d] [--frames]
                                                  Play one world watching edits (writes to <dir>/run/<world>), or run n
                                                  headless ticks and print final state. --fresh starts a new world; --dice
                                                  replays a seed reported by run. Prints frame summaries when degraded, or
                                                  every 300 frames with --frames.
        puckc check <path>... [--fix] [--json]    Check sources, run examples, and test every properties. --fix applies
                                                  meaning-preserving edits in place; --json emits JSON Lines.
        puckc convert <path>...                   Rewrite deprecated syntax in place.
        puckc format <path>... [--check]          Format .puck files in place, or list unformatted files with --check
                                                  without changing them.
        puckc ask <name> [<path>... [--and <path>...]...]
                                                  Describe a symbol, its doc comment, calls, and references (reads src and
                                                  worlds when no paths are given; modifies no files).
        puckc prices [--keep]                     Report estimated worst-case times on Steam Deck compared with
                                                  spec/prices.txt. --keep replaces spec/prices.txt.
        puckc rename <name> <new> [<path>... [--and <path>...]...]
                                                  Rename a module, declaration, parameter (Bytes.copy.count), or local
                                                  (File.puck:12:7) in place. Writes nothing if machine code would change.
        puckc change <function> <parameters> [<path>... [--and <path>...]...]
                                                  Change a function's parameters (for example "(to: &[u8], count: u64 = 4)")
                                                  and update call sites in place. New parameters require values; omitted
                                                  parameters are removed.
        puckc move <Module.name>... <Module> [<path>... [--and <path>...]...]
                                                  Move declarations, doc comments, examples, and exclusive helpers to
                                                  another module and update imports and references in place.
        puckc reference <path>... [--and <path>...]... [--out <dir>] [--all]
                                                  Write Markdown reference pages into <dir>. --all includes file and line
                                                  for every reference.
        puckc build <path>... [--out <dir>]       Compile modules to <dir>/o/ (images, interfaces, layouts, and shaders).
        puckc compose <path>... [--out <dir>]     Build modules and compose world/node plans into <dir>/o/ and <dir>/w/,
                                                  migrating from existing plans in <dir>.
        puckc serve <path>... [--out <dir>]       Watch sources and recompose into <dir> on every save.
        puckc link <path>... --platform <p> [--out <file>] [--subsystem gui|console]
                   [--product <name> --company <name> --version <a.b.c.d> [--version-text <text>] [--description <text>]]
                                                  Link an entry module and its imports into a Windows or Linux executable.
                                                  --subsystem and identity flags apply only to --platform windows.
        A path is a .puck file or a directory of them; <dir> defaults to 'out'.
        """;

    public static int Main(string[] args) {
        var paths = new List<string>();
        var programs = new List<List<string>> { paths };
        var (output, platform, subsystem, fix, json) = ("out", "", "", args is ["format", ..], false);
        var identity = new Dictionary<string, string>(StringComparer.Ordinal);
        ulong ticks = 0;
        var (fresh, frames, dice) = (false, false, (string?)null);
        for (var i = 1; i < args.Length; i++) {
            switch (args[i]) {
                case "--fresh" when args[0] == "run": fresh = true; break;
                case "--frames" when args[0] == "run": frames = true; break;
                case "--dice" when args[0] == "run":
                    if (++i >= args.Length || args[i].Length is 0 or > 32 || !args[i].All(char.IsAsciiHexDigit)) {
                        Console.Error.WriteLine("puckc: --dice requires 1 to 32 hexadecimal digits (0-9, a-f)");
                        return 2;
                    }
                    dice = args[i].ToLowerInvariant();
                    break;
                case "--ticks" when args[0] == "run":
                    if (++i >= args.Length || !ulong.TryParse(args[i], out ticks) || ticks == 0) {
                        Console.Error.WriteLine("puckc: --ticks requires a positive integer");
                        return 2;
                    }
                    break;
                case "--out" when i + 1 < args.Length: output = args[++i]; break;
                case "--platform" when args[0] == "link" && i + 1 < args.Length: platform = args[++i]; break;
                case "--subsystem" when args[0] == "link" && i + 1 < args.Length: subsystem = args[++i]; break;
                case "--product" or "--company" or "--version" or "--version-text" or "--description" when args[0] == "link" && i + 1 < args.Length: identity[args[i]] = args[++i]; break;
                case "--fix" when args[0] == "check": fix = true; break;
                case "--and" when args[0] is "reference" or "ask" or "rename" or "change" or "move": programs.Add(paths = []); break;
                case "--all" when args[0] == "reference": fix = true; break;
                case "--check" when args[0] == "format": fix = false; break;
                case "--keep" when args[0] == "prices": fix = true; break;
                case "--json" when args[0] == "check": json = true; break;
                case var option when option.StartsWith("--", StringComparison.Ordinal):
                    Console.Error.WriteLine($"puckc: unknown option '{option}' for '{args[0]}'\n{Usage}");
                    return 2;
                default: paths.Add(args[i]); break;
            }
        }
        var asked = args is ["ask", ..] && programs[0].Count > 0 || args is ["rename" or "change" or "move", ..] && programs[0].Count > 1 ? programs[0][..(args[0] switch { "ask" => 1, "move" => programs[0].TakeWhile(p => !Directory.Exists(p) && !File.Exists(p)).Count(), _ => 2 })] : [];
        programs[0].RemoveRange(0, asked.Count);
        if ((asked.Count > 0 || args is ["reference", ..]) && programs[0].Count == 0 && Programs.Home() is { } home) {
            programs = [.. Programs.All(home).Select(p => p.ToList())];
            paths = [.. programs[0]];
        }
        if (args is ["prices", ..] && paths.Count == 0) {
            return Programs.Home() is { } at ? Report(Prices.Say(at, fix, Console.WriteLine), false) : throw new IOException("puckc prices must be run inside a Puck vNext checkout");
        }
        if (args.Length == 0 || args[0] is not ("run" or "ask" or "rename" or "change" or "move" or "check" or "convert" or "format" or "reference" or "build" or "compose" or "serve" or "link") || paths.Count == 0 || (args[0] == "link" && platform is not ("windows" or "linux"))) {
            Console.Error.WriteLine(Usage);
            return 2;
        }
        if (subsystem != "" && (platform != "windows" || subsystem is not ("gui" or "console"))) {
            Console.Error.WriteLine(platform != "windows" ? $"puckc: --subsystem applies only to --platform windows (not {platform})" : $"puckc: --subsystem must be 'gui' or 'console', not '{subsystem}'");
            return 2;
        }
        if (identity.Count > 0 && (platform != "windows" || !(identity.ContainsKey("--product") && identity.ContainsKey("--company") && identity.ContainsKey("--version")))) {
            Console.Error.WriteLine(platform != "windows" ? $"puckc: {identity.Keys.First()} applies only to --platform windows (not {platform})" : "puckc: --product, --company, and --version must be specified together");
            return 2;
        }
        if (programs.SelectMany(p => p).FirstOrDefault(p => !File.Exists(p) && !Directory.Exists(p)) is { } missing) {
            Console.Error.WriteLine($"puckc: path not found: '{missing}'");
            return 2;
        }
        if (args[0] != "format") Ahead.Start();
        var shelf = Shelf.Of(output);
        try {
            if (args[0] == "run") return LocalPlayer.Run(paths, output, fresh, dice, ticks, frames, shelf);
            if (args[0] == "ask") {
                return Report(ReferencePages.Ask(programs, asked[0], Console.WriteLine), false);
            }
            if (args[0] is "rename" or "change" or "move") {
                return (args[0] == "rename" ? ReferencePages.Rename : args[0] == "change" ? ReferencePages.Change : (Func<IReadOnlyList<IReadOnlyList<string>>, string, string, Action<string>, int>)ReferencePages.Move)(programs, string.Join(' ', asked[..^1]), asked[^1], Console.WriteLine);
            }
            if (args[0] == "reference") {
                return Report(ReferencePages.Write(programs, output, fix, p => Console.WriteLine($"wrote {p}")), false);
            }
            if (args[0] == "serve") {
                using var stop = new CancellationTokenSource();
                Console.CancelKeyPress += (_, e) => {
                    e.Cancel = true;
                    stop.Cancel();
                };
                new Serve(paths, output, Console.WriteLine, shelf).Run(stop.Token);
                return 0;
            }
            return Compile(args[0], paths, output, platform, subsystem == "gui" ? PeSubsystem.WindowsGui : PeSubsystem.WindowsConsole, identity, fix, json, shelf);
        } catch (Exception r) when (r is Formats.Refusal or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {
            Console.Error.WriteLine($"puckc: {r.Message}");
            return 1;
        } finally {
            shelf.Write();
        }
    }

    static int Compile(string verb, List<string> paths, string output, string platform, PeSubsystem subsystem, Dictionary<string, string> identity, bool fix, bool json, Shelf shelf) {
        var files = verb == "format" ? Files.Given(paths) : Files.Find(paths);
        var root = Files.Root(files);
        var sources = files.Select(f => Files.Read(root, f)).ToList();
        if (verb == "check") {
            return Check(sources, root, fix, json, shelf);
        }
        if (verb == "format") {
            var (wrong, other) = (new List<Diagnostic>(), false);
            foreach (var s in sources) {
                var d = new Diagnostics();
                var tree = Parser.Parse(s, d);
                wrong.AddRange(d.All);
                if (!d.Any && Formatter.Format(tree) is var now && now != s.Text) {
                    other = true;
                    Console.WriteLine($"{(fix ? "formatted" : "needs formatting:")} {s.Path}");
                    if (fix) {
                        File.WriteAllText(Path.Combine(root, s.Path), now, new UTF8Encoding(false));
                    }
                }
            }
            return wrong.Count > 0 ? Report(wrong, false) : other && !fix ? 1 : 0;
        }
        if (verb == "convert") {
            var (converted, left) = Session.Convert(sources);
            foreach (var (was, now) in sources.Zip(converted).Where(p => p.First.Text != p.Second.Text)) {
                File.WriteAllText(Path.Combine(root, was.Path), now.Text, new UTF8Encoding(false));
                Console.WriteLine($"converted {now.Path}");
            }
            return left.Count == 0 ? 0 : Report(left, false);
        }
        if (verb == "link") {
            return Link(sources, platform == "windows" ? ExecutablePlatform.Windows : ExecutablePlatform.Linux, subsystem, identity, output == "out" ? null : output);
        }
        var session = Files.Resume(output, shelf);
        var result = session.Compile(sources, verb == "compose");
        Report(result.Said, json);
        if (result.All.Count > 0) {
            return 1;
        }
        Files.Write(output, result);
        foreach (var m in result.Modules.Values) {
            Console.WriteLine($"module {m.Name} {(m.Code is null ? "no image (imports OS libraries; link as an executable)" : $"image {m.Image}")} interface {m.Interface.Hash} build {m.BuildKey}");
        }
        foreach (var w in result.Worlds) {
            Console.WriteLine(w.Plan.Kind == Formats.PlanKind.Node ? $"node {w.World} plan {w.Plan.Hash} os {w.Plan.Os.ToString().ToLowerInvariant()}, stack {w.Plan.Budget.StackBytes}, pools {string.Join(", ", w.Plan.Budget.Pools.Select(p => $"{p.Name} {p.Bytes}"))}"
                : $"world {w.World} plan {w.Plan.Hash} sim {w.Plan.SimPlan} cpu {w.Plan.Budget.CpuNeed} of {w.Plan.Budget.CpuDeclared}, tick {w.Plan.Budget.TickTime / 1000} ns, stack {w.Plan.Budget.StackBytes}");
            foreach (var (key, module, time) in w.Ticks) {
                Console.WriteLine($"  {module}{(key == module ? "" : $" of {key}")}: tick {time / 1000.0:0.0} ns");
            }
            foreach (var d in w.Dropped) {
                Console.WriteLine($"  switching to this plan will drop {d}");
            }
        }
        Console.WriteLine($"{result.Stages} ms");
        return 0;
    }

    internal static int Link(List<Source> sources, ExecutablePlatform platform, PeSubsystem subsystem, Dictionary<string, string> identity, string? output, Shelf? shelf = null) {
        var result = new Session(shelf).Compile(sources, false);
        if (result.All.Count > 0) {
            return Report(result.All, false);
        }
        var programs = result.Modules.Values.Where(m => m.Symbol!.Entry is not null).ToList();
        if (programs.Count != 1) {
            Console.Error.WriteLine($"puckc: expected 1 program entry point, found {programs.Count}{(programs.Count == 0 ? "" : $" ({string.Join(", ", programs.Select(p => p.Name))})")}");
            return 1;
        }
        try {
            var windows = platform == ExecutablePlatform.Windows;
            var path = output ?? (windows ? programs[0].Name + ".exe" : programs[0].Name);
            var image = Builder.Executable(programs[0], result.Modules, platform) with {
                Subsystem = subsystem,
                Identity = identity.Count == 0 ? null : new ProgramIdentity(identity["--product"], identity["--company"], identity["--version"], identity.GetValueOrDefault("--description", identity["--product"]), Path.GetFileName(path), identity.GetValueOrDefault("--version-text")),
            };
            var bytes = windows ? PeWriter.Write(image) : ElfWriter.Write(image);
            Files.Program(path, bytes, !windows);
            Console.WriteLine($"program {programs[0].Name} {Formats.Digest.Of(bytes)} {bytes.Length} bytes, {path}");
            return 0;
        } catch (Formats.Refusal r) {
            Console.Error.WriteLine($"puckc: {r.Message}");
            return 1;
        }
    }

    static int Check(List<Source> sources, string root, bool fix, bool json, Shelf shelf) {
        var all = Shelf.Of(sources);
        if (shelf.Take("clean", all) is not null) {
            return 0;
        }
        var session = new Session(shelf);
        var result = session.Check(sources);
        // Run examples and property tests once the sources type-check.
        Diagnostic[] Wrong() => [.. result.All.Count > 0 ? result.All : new Trials().Try(result), .. result.Remarks];
        if (!fix) {
            var wrong = Wrong();
            if (wrong.Length == 0) {
                shelf.Keep("clean", all, () => []);
            }
            return Report(wrong, json);
        }
        // Re-check until fixed point or round limit because one fix can expose another.
        for (var round = 0; round < 20 && result.Said.Count > 0; round++) {
            var next = sources.Select(s => new Source(s.Path, Diagnostics.Apply(s, result.Said, false))).ToList();
            if (next.Zip(sources).All(p => p.First.Text == p.Second.Text)) {
                break;
            }
            foreach (var (now, _) in next.Zip(sources).Where(p => p.First.Text != p.Second.Text)) {
                File.WriteAllText(Path.Combine(root, now.Path), now.Text, new UTF8Encoding(false));
                if (!json) {
                    Console.WriteLine($"fixed {now.Path}");
                }
            }
            sources = next;
            result = session.Check(sources);
        }
        return Report(Wrong(), json);
    }

    /// <summary>Prints diagnostics for humans, or one JSON object per line with <c>--json</c>. Returns 1 if any diagnostic is an error.</summary>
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
                if (d.Message.For is { } of) {
                    w.WriteStartArray("types");
                    foreach (var type in of.Types) {
                        w.WriteStringValue(type);
                    }
                    w.WriteEndArray();
                }
                if (d.Message.Note is { } note) {
                    w.WriteString("note", note);
                }
                if (d.Message.Help is { } help) {
                    w.WriteString("help", help);
                }
                if (d.Message.Places.Count > 0) {
                    w.WriteStartArray("places");
                    foreach (var (at, label) in d.Message.Places) {
                        w.WriteStartObject();
                        Where(w, d.Source, at);
                        w.WriteString("label", label);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
                w.WriteString("severity", d.Remark ? "info" : "error");
                if (d.Also.Count > 0) {
                    w.WriteStartArray("also");
                    foreach (var a in d.Also) {
                        w.WriteStartObject();
                        w.WriteString("path", a.Source.Path);
                        Where(w, a.Source, a.Span);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
                w.WriteString("trust", d.Trust switch { Trust.Fix => "fix", Trust.Suggestion => "suggestion", _ => "placeholder" });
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
        return diagnostics.All(d => d.Remark) ? 0 : 1;
    }

    static void Where(Utf8JsonWriter w, Source source, Span span) {
        var (line, column) = source.Position(span.Start);
        w.WriteNumber("line", line);
        w.WriteNumber("column", column);
        w.WriteNumber("start", span.Start);
        w.WriteNumber("end", span.End);
    }
}
