using System.Text;
using System.Text.Json;
using Puck.Executables;

namespace Puck.Compiler;

/// <summary>The command line: <c>puckc run | check | convert | format | ask | rename | change | move | reference | build | compose | serve | link</c>.</summary>
public static class Program {
    const string Usage = """
        puckc run <path>... [--fresh] [--ticks n] play one world, watching edits, or print its state after n headless ticks. --fresh begins anew, and with
                  [--dice d] [--frames]           the dice that run said it begins the same world again. It speaks of the frames where they come badly, and with
                                                  --frames of every 300
        puckc check <path>... [--fix] [--json]    check the sources, run examples and try each every. --fix applies only edits that preserve meaning
        puckc convert <path>...                   write each old form of the language in the sources as it is now
        puckc format <path>... [--check]          write the sources in their one form, or name those that are not in it
        puckc ask <name> [<path>... [--and <path>...]...]
                                                  say what a name is, what is said of it, what it calls and what uses it, by line: Bytes.copy, copy, a type, a
                                                  field, a module; over all of src and worlds where no path is given
        puckc prices [--keep]                     say what each function of std and each world's tick takes on the Steam Deck, usually and at the longest,
                                                  and what became dearer or cheaper than on the board in spec/prices.txt, which --keep replaces
        puckc rename <name> <new> [<path>... [--and <path>...]...]
                                                  give a module, a function, a type, a field, a constant or a parameter (Bytes.copy.count) another name, or a
                                                  local (File.puck:12:7), wherever it stands; nothing is written where the machine code would change
        puckc change <function> <parameters> [<path>... [--and <path>...]...]
                                                  give a function these parameters, "(to: &[u8], count: u64 = 4)", and its calls with it: a new one its value, one
                                                  that is not there goes
        puckc move <Module.name>... <Module> [<path>... [--and <path>...]...]
                                                  take an item to another module with its words, its examples and what only it uses, and follow its uses
        puckc reference <path>... [--and <path>...]... [--out <dir>] [--all]
                                                  write a page for each module of these programs: what it exports, what is said of it and what uses it;
                                                  with --all the file and line of each use
        puckc build <path>... [--out <dir>]       compile the modules to images, interfaces and shaders, by hash
        puckc compose <path>... [--out <dir>]     build, then plan each world; a plan already in <dir> is migrated from
        puckc serve <path>... [--out <dir>]       stay, watch the sources, and compose on every save
        puckc link <path>... --platform <p>       link the module with an entry, and what it imports, into a program for
                     [--out <file>]               windows or linux
                     [--subsystem gui|console]    a windows program's kind; console unless given
                     [--product <name> --company <name> --version <a.b.c.d> [--version-text <text>] [--description <text>]]
                                                  a windows program's manifest and version; none unless given
        A path is a .puck file or a directory of them; <dir> is 'out' unless given.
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
                        Console.Error.WriteLine("puckc: --dice needs 1 to 32 digits of 0-9 and a-f, as run says them");
                        return 2;
                    }
                    dice = args[i].ToLowerInvariant();
                    break;
                case "--ticks" when args[0] == "run":
                    if (++i >= args.Length || !ulong.TryParse(args[i], out ticks) || ticks == 0) {
                        Console.Error.WriteLine("puckc: --ticks needs a positive whole number");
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
                    Console.Error.WriteLine($"puckc: '{option}' is not an option of {args[0]}\n{Usage}");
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
            return Programs.Home() is { } at ? Report(Prices.Say(at, fix, Console.WriteLine), false) : throw new IOException("run from the vNext checkout, whose functions these are");
        }
        if (args.Length == 0 || args[0] is not ("run" or "ask" or "rename" or "change" or "move" or "check" or "convert" or "format" or "reference" or "build" or "compose" or "serve" or "link") || paths.Count == 0 || (args[0] == "link" && platform is not ("windows" or "linux"))) {
            Console.Error.WriteLine(Usage);
            return 2;
        }
        if (subsystem != "" && (platform != "windows" || subsystem is not ("gui" or "console"))) {
            Console.Error.WriteLine(platform != "windows" ? $"puckc: --subsystem is for --platform windows; a {platform} program has none, so leave it out" : $"puckc: --subsystem is gui or console, not '{subsystem}'");
            return 2;
        }
        if (identity.Count > 0 && (platform != "windows" || !(identity.ContainsKey("--product") && identity.ContainsKey("--company") && identity.ContainsKey("--version")))) {
            Console.Error.WriteLine(platform != "windows" ? $"puckc: {identity.Keys.First()} is for --platform windows; a {platform} program carries no version, so leave it out" : "puckc: a program's identity is --product, --company and --version together; give all three");
            return 2;
        }
        if (programs.SelectMany(p => p).FirstOrDefault(p => !File.Exists(p) && !Directory.Exists(p)) is { } missing) {
            Console.Error.WriteLine($"puckc: there is no '{missing}'");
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
                    Console.WriteLine($"{(fix ? "formatted" : "not in its form:")} {s.Path}");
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
            Console.WriteLine($"module {m.Name} {(m.Code is null ? "no image (it imports from the OS, so it links into a program)" : $"image {m.Image}")} interface {m.Interface.Hash} build {m.BuildKey}");
        }
        foreach (var w in result.Worlds) {
            Console.WriteLine(w.Plan.Kind == Formats.PlanKind.Node ? $"node {w.World} plan {w.Plan.Hash} os {w.Plan.Os.ToString().ToLowerInvariant()}, stack {w.Plan.Budget.StackBytes}, pools {string.Join(", ", w.Plan.Budget.Pools.Select(p => $"{p.Name} {p.Bytes}"))}"
                : $"world {w.World} plan {w.Plan.Hash} sim {w.Plan.SimPlan} cpu {w.Plan.Budget.CpuNeed} of {w.Plan.Budget.CpuDeclared}, tick at the longest {w.Plan.Budget.TickTime / 1000} ns, stack {w.Plan.Budget.StackBytes}");
            foreach (var (key, module, time) in w.Ticks) {
                Console.WriteLine($"  {module}{(key == module ? "" : $" of {key}")}: tick at the longest {time / 1000.0:0.0} ns");
            }
            foreach (var d in w.Dropped) {
                Console.WriteLine($"  a switch drops {d}");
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
            Console.Error.WriteLine($"puckc: a program has one entry, and these sources have {programs.Count}{(programs.Count == 0 ? "" : $", in {string.Join(", ", programs.Select(p => p.Name))}")}");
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
        // What checks is then run: its examples, and each every at its edges.
        Diagnostic[] Wrong() => [.. result.All.Count > 0 ? result.All : new Trials().Try(result), .. result.Remarks];
        if (!fix) {
            var wrong = Wrong();
            if (wrong.Length == 0) {
                shelf.Keep("clean", all, () => []);
            }
            return Report(wrong, json);
        }
        // One fix can uncover the next, so check again until nothing is left or nothing changes.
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

    /// <summary>Prints diagnostics for a person, or with --json one object per line for a tool; 1 when any is more than a remark.</summary>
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
