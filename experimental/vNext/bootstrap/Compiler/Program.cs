using System.Text;
using System.Text.Json;
using Puck.Executables;

namespace Puck.Compiler;

/// <summary>Command-line entry point for <c>puckc</c>.</summary>
public static class Program {
    const string Usage = """
        puckc run <path>... [--out <dir>] [--fresh] [--headless | --ticks n] [--cores k] [--dice d] [--frames]
                                                  [--end low]
                                                  Play the worlds of these paths together and watch edits. --headless
                                                  plays without a window until Ctrl+C. --ticks n advances the fastest
                                                  world by n more ticks as fast as they compute, without a window or
                                                  edits (n > 0). Both save and print the state at the end.
                                                  --cores k lets a tick use at most k cores (1 to 64). They change its
                                                  time and never its result.
                                                  Resume from <dir>/run/<world>[+<world>...].
                                                  --fresh replaces that save. Use --fresh --dice d to repeat a seed
                                                  (1 to 32 hex digits). --frames includes healthy 300-frame reports.
                                                  --end low runs the code that every processor can run,
                                                  also where this one has code of its own.
        puckc why <path> <instance.field> --tick n [--dice d] [--deeper] [--against <dice|path>]
                  [--recording <file>] [--world <name>] [--out <dir>]
        puckc why <path> [--recording <file>] [--world <name>] [--out <dir>]
                                                  Explain the last assignment and the values that led to it.
                                                  Play from a save, from the start with --dice, or with recorded inputs.
                                                  --against finds the first difference in that field through tick n.
                                                  Without a field, tell why the world stopped: the tick that failed, its line
                                                  and the values there.
        puckc check <path>... [--fix] [--json] [--each] [--say]
                                                  Check sources and run examples and `property` tests. --fix applies
                                                  edits marked as fixes in place, even if errors remain.
                                                  --json prints diagnostics as JSON Lines and omits file update notices.
                                                  A file with `// says` comments is a case: it passes when the check says
                                                  what it says, and --fix leaves it. --each checks each file under the
                                                  paths as a program of its own.
                                                  --say writes into each file what the check says of it.
        puckc plant <path>... [--only <function>] [--all]
                                                  Plant simple mistakes in the functions that `property` and `example` reach, one at a time, and tell
                                                  which ones no block notices, each with an input that shows it. Exits with 1 if there are any.
                                                  --all adds those for which no input that shows a difference was found.
        puckc explain [<code>[.<case>]]           Show a rejected program and its correction. For a code with several cases,
                                                  choose one for details, as in puckc explain T011.stack. Omit the code to list all.
        puckc format <path>... [--check]          Format parsable files in place. --check lists files needing formatting
                                                  and exits with 1 if any need changes. It writes nothing.
        puckc ask <name> [<path>... [--and <path>...]...]
                                                  Look up a name such as Bytes.copy or copy, its docs, calls and uses.
                                                  Use a module name such as Chance to list its exports in source order.
        puckc ask <Module.function> --code [--upper] [<path>...]
                                                  Print a function's machine code as compiled for the baseline target (Zen 2), each
                                                  instruction with its Steam Deck latency and uops under its source line, the constant
                                                  that a number in it is, and recorded world call rates. Without a path the function is
                                                  one of the standard library. --upper compiles for the upper target (Zen 4) and
                                                  estimates timing on Zen 4.
        puckc prices [--keep]                     Print estimated usual and longest Steam Deck times for standard functions
                                                  and world ticks, and compare with spec/prices.txt. --keep updates spec/prices.txt.
        puckc prices --weave [--upper] [<Module>...]
                                                  Estimate each `workload` block with inlining and with every call kept separate,
                                                  for the baseline target (Zen 2) or with --upper the upper target (Zen 4),
                                                  and print the difference.
        puckc times [--keep] [--runs n]           Time each compiler stage on std, the node, and each world, cold and warm,
                                                  as the minimum of n builds (default 7), and flag any stage slower than
                                                  spec/times.txt beyond noise. --keep updates spec/times.txt.
        puckc rename <name> <new> [<path>... [--and <path>...]...]
                                                  Rename a declaration, parameter (Bytes.copy.count) or local
                                                  (File.puck:12:7) in place. A module rename can rename its file.
                                                  Detected code or shader changes stop the rename before writing.
        puckc change <function> <parameters> [<path>... [--and <path>...]...]
                                                  Update the parameter list and calls in place, even if errors remain.
                                                  Quote the whole list, e.g. "(to: &[u8], count: u64 = 4)". Give each
                                                  new parameter a value for calls. Omitted parameters are removed.
        puckc move <Module.name>... <Module> [<path>... [--and <path>...]...]
                                                  Move declarations from one module with leading comments, examples
                                                  and exclusive helpers. Update imports and uses in place if checks pass.
        puckc reference [<path>... [--and <path>...]...] [--out <dir>]
                                                  Write Markdown pages for modules and interfaces under <dir>, mirroring
                                                  source directories. Start at index.md.
        puckc build <path>... [--out <dir>]       Store images, interfaces, layouts and shaders by digest under <dir>/o.
        puckc compose <path>... [--out <dir>]     Build and store plans under <dir>/o. Derive migrations from prior plans
                                                  and update plan digests in <dir>/w/<name>. No saves are migrated here.
        puckc serve <path>... [--out <dir>]       Watch sources and recompose changed snapshots into <dir>.
        puckc link <path>... --platform windows|linux [--out <file>] [--subsystem gui|console]
                   [--product <name> --company <name> --version <a.b.c.d> [--version-text <text>] [--description <text>]]
                                                  Link one entry module and its imports. Output defaults to the module
                                                  name (.exe on Windows). Only Windows accepts --subsystem (default
                                                  console) and the optional product identity flags.
        puckc numbers [<path>...] [--most n]      Count the whole numbers that sources write by what they are worth, with each spelling:
                                                  `64`, `0x40` and `1 << 6` are one number written three ways. Without a path, the checkout's src and worlds.
        puckc numbers --made [--upper] [<path>...] [--most n]
                                                  Count the constants of the code after the passes beside the numbers that the sources write, by
                                                  value and shape, and what the machine code holds of each shape: by the bytes of the number, the
                                                  forms that hold none (`xor r, r`), and where a form is longer than the shape needs. Without a
                                                  path, std for the baseline target (Zen 2); --upper counts the code for the upper one (Zen 4).
        puckc seed                                Write src/compiler/seed/front.pir: the lexer, parser and formatter of src/compiler as this
                                                  compiler makes them. puckc reads sources with the seed that it was built with, so build it again after.
        puckc ahead                               Compile what every first run needs before its world: the front end, the launcher, and the
                                                  node with and without a window. Keep it beside puckc, where each command finds it.
                                                  `dotnet build vNext.slnx` runs this.
        A path is a .puck file or directory. The default output directory is out. Standard imports load automatically.
        For ask, rename, change, move and reference, separate complete programs with --and. Omitting paths selects
        the checkout's engine programs and worlds. Refactorings can edit those sources, including imported modules.
        A command that compiles leaves a process ready that answers the next ones sooner. It ends after 5 minutes
        without a command. Set PUCK_ALONE=1 to do without it.
        """;

    public static int Main(string[] args) {
        if (args is [MachineTrials.Verb]) {
            return MachineTrials.Serve();
        }
        if (args is [Standby.Verb, var original, var at, .. var checkedThere]) {
            return Standby.Stay(original, at, checkedThere);
        }
        var directory = Environment.CurrentDirectory;
        if (Standby.Answer(args, directory, Console.Out, Console.Error) is { } answered) {
            return answered;
        }
        if (args is [not ("format" or "explain" or "times" or "prices"), _, ..]) Ahead.Start();
        var exit = Run(args);
        if (exit != Misused) Standby.Leave(args, directory);
        return exit;
    }

    /// <summary>The exit code for a command line that means nothing.</summary>
    const int Misused = 2;

    /// <summary>Does what a command line says in this process and returns the exit code.</summary>
    /// <param name="pieces">What is known of single functions from the commands before, and where this one leaves what it learns.</param>
    internal static int Run(string[] args, Pieces? pieces = null) {
        if (args is ["--help" or "-h" or "help"]) {
            Console.WriteLine(Usage);
            return 0;
        }
        if (args is ["explain", .. var code] && code.Length <= 1) {
            return Explain.Say(code.FirstOrDefault(), Console.WriteLine);
        }
        var paths = new List<string>();
        var programs = new List<List<string>> { paths };
        var (output, platform, subsystem, fix, json) = ("out", "", "", args is ["format", ..], false);
        var identity = new Dictionary<string, string>(StringComparer.Ordinal);
        ulong ticks = 0;
        uint cores = 0;
        bool deeper = false;
        string? against = null;
        string? recording = null, worldName = null;
        string? only = null;
        var runs = Times.Runs;
        var each = false;
        var say = false;
        var most = 24;
        var madeNumbers = false;
        var (fresh, frames, headless, dice, listing, upper, weave, low) = (false, false, false, (string?)null, false, false, false, false);
        for (var i = 1; i < args.Length; i++) {
            switch (args[i]) {
                case "--fresh" when args[0] == "run": fresh = true; break;
                case "--frames" when args[0] == "run": frames = true; break;
                case "--headless" when args[0] == "run": headless = true; break;
                case "--deeper" when args[0] == "why": deeper = true; break;
                case "--against" when args[0] == "why" && i + 1 < args.Length: against = args[++i]; break;
                case "--recording" when args[0] == "why" && i + 1 < args.Length: recording = args[++i]; break;
                case "--world" when args[0] == "why" && i + 1 < args.Length: worldName = args[++i]; break;
                case "--tick" when args[0] == "why":
                    if (++i >= args.Length || !ulong.TryParse(args[i], out ticks) || ticks == 0) {
                        Console.Error.WriteLine("puckc: --tick requires a positive integer");
                        return 2;
                    }
                    break;
                case "--end" when args[0] == "run":
                    if (++i >= args.Length || args[i] != "low") {
                        Console.Error.WriteLine("puckc: --end takes `low`. Without it, the launcher takes the code made for this processor.");
                        return 2;
                    }
                    low = true;
                    break;
                case "--dice" when args[0] is "run" or "why":
                    if (++i >= args.Length || args[i].Length is 0 or > 32 || !args[i].All(char.IsAsciiHexDigit)) {
                        Console.Error.WriteLine("puckc: --dice requires 1 to 32 hexadecimal digits (0-9, a-f)");
                        return 2;
                    }
                    dice = args[i].ToLowerInvariant();
                    break;
                case "--cores" when args[0] == "run":
                    if (++i >= args.Length || !uint.TryParse(args[i], out cores) || cores is 0 or > 64) {
                        Console.Error.WriteLine("puckc: --cores requires a number from 1 to 64");
                        return 2;
                    }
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
                case "--code" when args[0] == "ask": listing = true; break;
                case "--upper" when args[0] is "ask" or "prices" or "numbers": upper = true; break;
                case "--made" when args[0] == "numbers": madeNumbers = true; break;
                case "--and" when args[0] is "reference" or "ask" or "rename" or "change" or "move": programs.Add(paths = []); break;
                case "--check" when args[0] == "format": fix = false; break;
                case "--keep" when args[0] is "prices" or "times": fix = true; break;
                case "--weave" when args[0] == "prices": weave = true; break;
                case "--runs" when args[0] == "times" && i + 1 < args.Length: runs = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
                case "--most" when args[0] == "numbers" && i + 1 < args.Length && int.TryParse(args[i + 1], out var rows) && rows > 0: most = rows; i++; break;
                case "--json" when args[0] == "check": json = true; break;
                case "--each" when args[0] == "check": each = true; break;
                case "--say" when args[0] == "check": say = true; break;
                case "--only" when args[0] == "plant" && i + 1 < args.Length: only = args[++i]; break;
                case "--all" when args[0] == "plant": weave = true; break;
                case var option when option.StartsWith("--", StringComparison.Ordinal):
                    Console.Error.WriteLine($"puckc: unknown or incomplete option `{option}` for `{args[0]}`\n{Usage}");
                    return 2;
                default: paths.Add(args[i]); break;
            }
        }
        if (args is ["seed", ..]) {
            if (Programs.Home() is not { } tree) {
                Console.Error.WriteLine("puckc: seed runs inside the checkout, where src/compiler is.");
                return 2;
            }
            var folder = Path.Combine(tree, "src", "compiler", "seed");
            var grown = Front.Grown(tree);
            // The seed, and what the search for cycles of calls answers while its code is made.
            var files = new[] { (Path: Path.Combine(folder, "front.pir"), Text: grown), (Path: Path.Combine(folder, "front.cycles"), Text: Front.Asked(grown)) };
            var same = files.All(f => File.Exists(f.Path) && File.ReadAllText(f.Path) == f.Text);
            if (!same) {
                Directory.CreateDirectory(folder);
                foreach (var f in files) File.WriteAllText(f.Path, f.Text, new UTF8Encoding(false));
            }
            Console.WriteLine(same ? "The seed is what this compiler makes of src/compiler." : $"wrote {files[0].Path} and {files[1].Path}; build puckc again to use them");
            return 0;
        }
        if (args is ["ahead"]) {
            try {
                Players.Ahead();
                return 0;
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException or Formats.Refusal) {
                Console.Error.WriteLine($"puckc: {e.Message}");
                return 1;
            }
        }
        if (args is ["why", ..]) {
            var stop = paths.Count == 1 && ticks == 0 && dice is null && against is null && !deeper;
            if (!stop && (paths.Count != 2 || ticks == 0)) {
                Console.Error.WriteLine("puckc: give a world, a field and a tick, for example `puckc why worlds/nightshift Keeper.heat --tick 1 --dice 1234`. To ask why a world stopped, give only its path.");
                return 2;
            }
            try {
                if (stop) Why.SayStop(paths[0], Console.WriteLine, recording, worldName, output);
                else Why.Say(paths[0], paths[1], ticks, dice, deeper, against, Console.WriteLine, recording, worldName, output);
                return 0;
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException or Formats.Refusal) {
                Console.Error.WriteLine($"puckc: {e.Message}");
                return 1;
            }
        }
        var asked = args is ["ask", ..] && programs[0].Count > 0 || args is ["rename" or "change" or "move", ..] && programs[0].Count > 1 ? programs[0][..(args[0] switch { "ask" => 1, "move" => programs[0].TakeWhile(p => !Directory.Exists(p) && !File.Exists(p)).Count(), _ => 2 })] : [];
        programs[0].RemoveRange(0, asked.Count);
        // A listing of machine code takes the program whose function is asked for, and the standard library where none is given.
        var listed = programs[0].Count > 0 ? programs[0].ToList() : null;
        if ((asked.Count > 0 || args is ["reference", ..]) && programs[0].Count == 0 && Programs.Home() is { } home) {
            programs = [.. Programs.All(home).Select(p => p.ToList())];
            paths = [.. programs[0]];
        }
        if (args is ["prices", ..] && upper && !weave) {
            Console.Error.WriteLine("puckc: --upper requires --weave or ask --code (puckc prices targets Zen 2).");
            return 2;
        }
        if (args is ["prices", ..] && weave) {
            return Programs.Home() is { } at ? Report(Prices.Weave(at, paths, upper, Console.WriteLine), false) : throw new IOException("puckc prices must be run inside a Puck vNext checkout");
        }
        if (args is ["numbers", ..] && upper && !madeNumbers) {
            Console.Error.WriteLine("puckc: --upper goes with numbers --made (what is written is the same for both targets).");
            return 2;
        }
        if (args is ["numbers", ..] && madeNumbers) {
            if (paths.Count == 0 && Programs.Standard is null) {
                Console.Error.WriteLine("puckc: numbers --made needs a path outside the checkout.");
                return 2;
            }
            return Report(MadeNumbers.Say(paths, upper, most, Console.WriteLine), false);
        }
        if (args is ["numbers", ..]) {
            var given = paths.Count > 0 ? paths : Programs.Home() is { } tree ? [Path.Combine(tree, "src"), Path.Combine(tree, "worlds")] : [];
            if (given.Count == 0) {
                Console.Error.WriteLine("puckc: numbers needs a path outside the checkout.");
                return 2;
            }
            var files = Files.Given(given);
            var counted = Front.Count([.. files.Select(f => Files.Read(Files.Root(files), f))], out var unread);
            static string Worth(ulong v) => v < 1_000_000_000_000 ? v.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) : $"0x{v:X}";
            static string Ways(Front.Number n) => string.Join(", ", n.Ways.Take(4).Select(w => $"{w.Spelling} ({w.Count:N0})")) + (n.Ways.Count > 4 ? $", and {n.Ways.Count - 4} more" : "");
            Console.WriteLine($"{counted.Written:N0} whole numbers in {files.Count - unread:N0} files are {counted.Rows.Count:N0} values; {counted.Rows.Count(r => r.Count == 1):N0} of them are written once.");
            Console.WriteLine($"Not counted: {counted.Fractions:N0} numbers with a fraction, {counted.Wide:N0} past 64 bits{(unread > 0 ? $", and {unread} files with a mistake" : "")}.");
            string Share(int k) => $"{100.0 * counted.Shapes[k] / Math.Max(1, counted.Written):F1} %";
            Console.WriteLine($"By shape: {Share(0)} are 0, {Share(1)} are 1, {Share(2)} another single bit, {Share(3)} every bit below one, {Share(4)} none of these.");
            void Table(string title, IEnumerable<Front.Number> rows) {
                Console.WriteLine();
                Console.WriteLine(title);
                Console.WriteLine($"{"value",18} {"written",9} {"share",7}  spellings");
                foreach (var n in rows.Take(most)) {
                    Console.WriteLine($"{Worth(n.Value),18} {n.Count,9:N0} {100.0 * n.Count / Math.Max(1, counted.Written),6:F1}%  {Ways(n)}");
                }
            }
            Table("The values that are written most:", counted.Rows);
            Table("The values with more than one spelling:", counted.Rows.Where(r => r.Ways.Count > 1));
            // A number that several constants name is either one thing defined more than once, which wants one definition and
            // other names made of it, or several things that happen to be equal. Only the author knows which; the list shows where to look.
            var named = ReferencePages.Worths(paths.Count > 0 ? [paths] : Programs.All(Programs.Home()!)).GroupBy(w => w.Worth).Where(g => g.Count() > 1)
                .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
            if (named.Count > 0) {
                Console.WriteLine();
                Console.WriteLine($"The numbers that more than one constant names ({named.Count:N0}):");
                Console.WriteLine($"{"value",18} {"names",9}  constants");
                foreach (var g in named.Take(most)) {
                    Console.WriteLine($"{g.Key,18} {g.Count(),9:N0}  {string.Join(", ", g.Take(6).Select(w => w.Name))}{(g.Count() > 6 ? $", and {g.Count() - 6} more" : "")}");
                }
            }
            return 0;
        }
        if (args is ["times", ..] && paths.Count == 0) {
            return Programs.Home() is { } at ? Times.Say(at, fix, runs, Console.WriteLine) == 0 ? 0 : 1 : throw new IOException("puckc times must be run inside a Puck vNext checkout");
        }
        if (args is ["prices", ..] && paths.Count == 0) {
            return Programs.Home() is { } at ? Report(Prices.Say(at, fix, Console.WriteLine), false) : throw new IOException("puckc prices must be run inside a Puck vNext checkout");
        }
        if (args.Length == 0 || args[0] is not ("run" or "plant" or "ask" or "rename" or "change" or "move" or "check" or "format" or "reference" or "build" or "compose" or "serve" or "link") || paths.Count == 0 || (args[0] == "link" && platform is not ("windows" or "linux"))) {
            Console.Error.WriteLine(Usage);
            return 2;
        }
        if (subsystem != "" && (platform != "windows" || subsystem is not ("gui" or "console"))) {
            Console.Error.WriteLine(platform != "windows" ? $"puckc: --subsystem applies only to `--platform windows` (not `{platform}`)" : $"puckc: --subsystem must be `gui` or `console`, not `{subsystem}`");
            return 2;
        }
        if (identity.Count > 0 && (platform != "windows" || !(identity.ContainsKey("--product") && identity.ContainsKey("--company") && identity.ContainsKey("--version")))) {
            Console.Error.WriteLine(platform != "windows" ? $"puckc: {identity.Keys.First()} applies only to `--platform windows` (not `{platform}`)" : "puckc: --product, --company, and --version must be specified together");
            return 2;
        }
        if (programs.SelectMany(p => p).FirstOrDefault(p => !File.Exists(p) && !Directory.Exists(p)) is { } missing) {
            Console.Error.WriteLine($"puckc: path not found: `{missing}`");
            return 2;
        }
        var shelf = Shelf.Of(output);
        try {
            if (args[0] == "plant") return Plant(paths, only, weave);
            if (args[0] == "check" && say) {
                foreach (var file in Cases.SayEach(paths)) Console.WriteLine($"wrote what the check says into {file}");
                return 0;
            }
            if (args[0] == "check" && each) return Each(paths);
            if (args[0] == "run") return LocalPlayer.Run(paths, output, fresh, dice, ticks, cores, headless || ticks != 0, frames, low, shelf);
            if (args[0] == "ask" && listing) {
                return Programs.Home() is { } at ? Report(CodeListing.Say(at, asked[0], upper, Console.WriteLine, listed), false) : throw new IOException("puckc ask --code must be run inside a Puck vNext checkout");
            }
            if (args[0] == "ask") {
                return Report(ReferencePages.Ask(programs, asked[0], Console.WriteLine), false);
            }
            if (args[0] is "rename" or "change" or "move") {
                return (args[0] == "rename" ? ReferencePages.Rename : args[0] == "change" ? ReferencePages.Change : (Func<IReadOnlyList<IReadOnlyList<string>>, string, string, Action<string>, int>)ReferencePages.Move)(programs, string.Join(' ', asked[..^1]), asked[^1], Console.WriteLine);
            }
            if (args[0] == "reference") {
                return Report(ReferencePages.Write(programs, output, p => Console.WriteLine($"wrote {p}")), false);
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
            return Compile(args[0], paths, output, platform, subsystem == "gui" ? PeSubsystem.WindowsGui : PeSubsystem.WindowsConsole, identity, fix, json, shelf, pieces);
        } catch (Exception r) when (r is Formats.Refusal or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {
            Console.Error.WriteLine($"puckc: {r.Message}");
            return 1;
        } finally {
            shelf.Write();
        }
    }

    static int Compile(string verb, List<string> paths, string output, string platform, PeSubsystem subsystem, Dictionary<string, string> identity, bool fix, bool json, Shelf shelf, Pieces? pieces) {
        var files = verb == "format" ? Files.Given(paths) : Files.Find(paths);
        var root = Files.Root(files);
        var sources = files.Select(f => Files.Read(root, f)).ToList();
        if (verb == "check") {
            return Check(sources, root, fix, json, shelf, pieces);
        }
        if (verb == "format") {
            var (wrong, other) = (new List<Diagnostic>(), false);
            foreach (var s in sources) {
                var d = new Diagnostics();
                var now = Front.Format(s, d);
                wrong.AddRange(d.All);
                if (now is not null && now != s.Text) {
                    other = true;
                    Console.WriteLine($"{(fix ? "formatting" : "needs formatting:")} {Path.Combine(root, s.Path)}");
                    if (fix) {
                        File.WriteAllText(Path.Combine(root, s.Path), now, new UTF8Encoding(false));
                    }
                }
            }
            return wrong.Count > 0 ? Report(wrong, false) : other && !fix ? 1 : 0;
        }
        if (verb == "link") {
            return Link(sources, platform == "windows" ? ExecutablePlatform.Windows : ExecutablePlatform.Linux, subsystem, identity, output == "out" ? null : output);
        }
        var session = Files.Resume(output, shelf, pieces);
        var result = session.Compile(sources, verb == "compose");
        Report(result.Said, json);
        if (result.All.Count > 0) {
            return 1;
        }
        Files.Write(output, result);
        foreach (var m in result.Modules.Values) {
            Console.WriteLine($"module {m.Name} {(m.Code is null ? "no image (non-Puck imports require executable linking)" : $"image {m.Image}{(m.UpperImage == m.Image ? "" : $" upper image {m.UpperImage}")}")} interface {m.Interface.Hash} build {m.BuildKey}");
        }
        foreach (var w in result.Worlds) {
            Console.WriteLine(w.Plan.Kind == Formats.PlanKind.Node ? $"node {w.World} plan {w.Plan.Hash} (digest in {Path.Combine(output, "w", w.World)}) os {w.Plan.Os.ToString().ToLowerInvariant()}, stack {w.Plan.Budget.StackBytes} bytes, pools (bytes) {string.Join(", ", w.Plan.Budget.Pools.Select(p => $"{p.Name} {p.Bytes}"))}"
                : $"world {w.World} plan {w.Plan.Hash} (digest in {Path.Combine(output, "w", w.World)}) sim {w.Plan.SimPlan} cpu {w.Plan.Budget.CpuNeed} of {w.Plan.Budget.CpuDeclared} bytes, longest estimated tick {w.Longest(X64.Zen2.Core, 1) / 1000} ns, stack {w.Plan.Budget.StackBytes} bytes");
            foreach (var (key, module, time) in w.Ticks()) {
                Console.WriteLine($"  {module}{(key == module ? "" : $" of {key}")}: longest estimated tick {time / 1000.0:0.0} ns");
            }
            foreach (var d in w.Dropped) {
                Console.WriteLine($"  switching to this plan may drop {d}");
            }
        }
        Console.WriteLine($"object directory {Path.Combine(output, "o")}\n{result.Stages} ms");
        return 0;
    }

    internal static int Link(List<Source> sources, ExecutablePlatform platform, PeSubsystem subsystem, Dictionary<string, string> identity, string? output) {
        if (Linked(new Session(), sources, platform, subsystem, identity, output) is not var (name, path, bytes)) return 1;
        try {
            Files.Program(path, bytes, platform != ExecutablePlatform.Windows);
            Console.WriteLine($"program {name} {Formats.Digest.Of(bytes)} {bytes.Length} bytes, {path}");
            return 0;
        } catch (Formats.Refusal r) {
            Console.Error.WriteLine($"puckc: {r.Message}");
            return 1;
        }
    }

    /// <summary>Links the one program of <paramref name="sources"/> for <paramref name="output"/>, or for a file with the name of its module. Writes no file. Says what is wrong and returns null if there is no program.</summary>
    internal static (string Name, string Path, byte[] Bytes)? Linked(Session session, IReadOnlyList<Source> sources, ExecutablePlatform platform, PeSubsystem subsystem, Dictionary<string, string> identity, string? output) {
        var result = session.Compile(sources, false);
        if (result.All.Count > 0) {
            Report(result.All, false);
            return null;
        }
        var programs = result.Modules.Values.Where(m => m.Symbol!.Entry is not null).ToList();
        if (programs.Count != 1) {
            Console.Error.WriteLine($"puckc: expected 1 program entry point, found {programs.Count}{(programs.Count == 0 ? "" : $" ({string.Join(", ", programs.Select(p => p.Name))})")}");
            return null;
        }
        try {
            var windows = platform == ExecutablePlatform.Windows;
            var path = output ?? (windows ? programs[0].Name + ".exe" : programs[0].Name);
            var image = Builder.Executable(programs[0], result.Modules, platform) with {
                Subsystem = subsystem,
                Identity = identity.Count == 0 ? null : new ProgramIdentity(identity["--product"], identity["--company"], identity["--version"], identity.GetValueOrDefault("--description", identity["--product"]), Path.GetFileName(path), identity.GetValueOrDefault("--version-text")),
            };
            return (programs[0].Name, path, windows ? PeWriter.Write(image) : ElfWriter.Write(image));
        } catch (Formats.Refusal r) {
            Console.Error.WriteLine($"puckc: {r.Message}");
            return null;
        }
    }

    /// <summary>Checks each `.puck` file under <paramref name="paths"/> as a program of its own, with the standard modules that it imports, and
    /// says which do not say or do what they should: a case (<see cref="Cases"/>) what it says, another program that it checks and that
    /// its examples and properties hold.</summary>
    static int Each(List<string> paths) {
        var (files, told) = Cases.Each(paths);
        var wrong = 0;
        for (var i = 0; i < files.Count; i++) {
            if (told[i].Count == 0) continue;
            wrong++;
            Console.WriteLine($"{Path.GetRelativePath(Directory.GetCurrentDirectory(), files[i])}:");
            foreach (var t in told[i]) Console.WriteLine("  " + t.ReplaceLineEndings("\n  "));
        }
        Console.WriteLine(wrong == 0 ? $"All {files.Count} programs say and do what they should." : $"{wrong} of {files.Count} programs say or do otherwise.");
        return wrong == 0 ? 0 : 1;
    }

    static int Plant(List<string> paths, string? only, bool all) {
        var files = Files.Find(paths);
        var root = Files.Root(files);
        var sources = files.Select(f => Files.Read(root, f)).ToList();
        var given = Files.Given(paths).Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var (asked, found, silent) = (sources.Where((_, i) => given.Contains(Path.GetFullPath(files[i]))).ToList(), 0, new List<string>());
        foreach (var s in asked) {
            if (Planting.Say(sources, s, only, all, Console.WriteLine) is { } places) found += places;
            else silent.Add(s.Path);
        }
        if (silent.Count == asked.Count) throw new IOException(asked.Count == 1 ? $"{silent[0]} has no `property` and no `example`" : "none of these has a `property` or an `example`");
        if (silent.Count > 0) Console.WriteLine($"{silent.Count} {(silent.Count == 1 ? "file has" : "files have")} no `property` and no `example`: {string.Join(", ", silent)}");
        return found == 0 ? 0 : 1;
    }

    static int Check(List<Source> sources, string root, bool fix, bool json, Shelf shelf, Pieces? pieces) {
        var all = Shelf.Of(sources);
        if (shelf.Take("clean", all) is { } before) {
            if (!json) Console.WriteLine("All checks passed. Reused cached results." + Encoding.UTF8.GetString(before));
            return 0;
        }
        // A case passes when the check says what it says, and is never edited by --fix.
        if (sources.Any(Cases.Speaks)) {
            var told = Cases.Check(sources, new Session(shelf, pieces));
            foreach (var t in told) Console.WriteLine(t);
            if (told.Count > 0) return 1;
            shelf.Keep("clean", all, () => []);
            if (!json) Console.WriteLine("All checks passed. The case says what the check says of it.");
            return 0;
        }
        // What trials need once is made while the sources are checked.
        if (sources.Any(s => s.Text.Contains("example", StringComparison.Ordinal) || s.Text.Contains("property", StringComparison.Ordinal))) MachineTrials.Expect();
        var session = new Session(shelf, pieces);
        var result = session.Check(sources);
        // Run examples and property tests once the sources type-check.
        var trials = new Trials();
        var note = "";
        Diagnostic[] Wrong() => [.. result.All.Count > 0 ? result.All : trials.Try(result), .. result.Remarks];
        int Told(Diagnostic[] wrong) {
            var exit = Report(wrong, json);
            // The code of every module is made before the program is called good, not only what the tests run.
            if (exit == 0 && result.All.Count == 0 && Cases.Unmade(result) is { Count: > 0 } unmade) {
                foreach (var line in unmade) Console.Error.WriteLine(line);
                return 1;
            }
            if (exit == 0) note = Untested(sources, root) + Reach.Told(result, s => !Standard(s, root));
            if (!json && exit == 0) Console.WriteLine(trials.Passed(result) + note);
            else if (!json && trials.Said() is { } said) Console.WriteLine(said);
            return exit;
        }
        if (!fix) {
            var wrong = Wrong();
            var told = Told(wrong);
            if (wrong.Length == 0 && told == 0) {
                shelf.Keep("clean", all, () => Encoding.UTF8.GetBytes(note));
            }
            return told;
        }
        // Re-check until fixed point or round limit because one fix can expose another.
        for (var round = 0; round < 20 && result.Said.Count > 0; round++) {
            var next = sources.Select(s => s.WithText(Diagnostics.Apply(s, result.Said, false))).ToList();
            if (next.Zip(sources).All(p => p.First.Text == p.Second.Text)) {
                break;
            }
            foreach (var (now, _) in next.Zip(sources).Where(p => p.First.Text != p.Second.Text)) {
                File.WriteAllText(Path.Combine(root, now.Path), now.Text, new UTF8Encoding(false));
                if (!json) {
                    Console.WriteLine($"applied fixes to {Path.Combine(root, now.Path)}");
                }
            }
            sources = next;
            result = session.Check(sources);
        }
        return Told(Wrong());
    }

    static bool Standard(Source s, string root) => Programs.Standard is { } standard
        && Path.GetFullPath(Path.Combine(root, s.Path)).StartsWith(Path.GetFullPath(standard) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Names the files given, outside the standard modules, that hold no `property` and no `example`: "All checks passed" says
    /// nothing of what they do.</summary>
    static string Untested(List<Source> sources, string root) {
        var bare = sources.Where(s => !Standard(s, root)
            && !System.Text.RegularExpressions.Regex.IsMatch(s.Text, @"^\s*(example|property)\b", System.Text.RegularExpressions.RegexOptions.Multiline)).Select(s => $"`{s.Path.Replace('\\', '/')}`").ToList();
        return bare.Count == 0 ? "" : $" {string.Join(", ", bare)} {(bare.Count == 1 ? "has" : "have")} no `property` and no `example`.";
    }

    /// <summary>Prints diagnostics as text or JSON Lines (<paramref name="json"/>), returning 1 if any diagnostic is an error and 0 otherwise.</summary>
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
                w.WriteString("trust", d.Trust switch { Trust.Fix => "fix", Trust.Suggestion => "suggestion", Trust.Placeholder => "placeholder" });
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
