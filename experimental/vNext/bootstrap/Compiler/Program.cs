using System.Text;
using System.Text.Json;

namespace Puck.Compiler;

/// <summary>Command-line entry point for <c>puckc</c>.</summary>
public static class Program {
    /// <summary>What an author of modules and worlds uses.</summary>
    const string Usage = """
        puckc run <path>... [--out <dir>] [--fresh] [--headless | --ticks n] [--cores k] [--seed s] [--frames [n]]
                                                  [--end low]
                                                  Play the worlds of these paths together and watch edits. --headless
                                                  plays without a window until Ctrl+C. --ticks n advances the fastest
                                                  world by n more ticks as fast as they compute, without a window or
                                                  edits (n > 0). Both save and print the state at the end:
                                                  16 lines of each array, and all of it in state.txt beside the save.
                                                  --cores k lets a tick use at most k cores (1 to 64). They change its
                                                  time and never its result.
                                                  Resume from <dir>/run/<world>[+<world>...].
                                                  --fresh replaces that save. Use --fresh --seed s to repeat a run
                                                  (1 to 32 hex digits). --frames includes healthy 300-frame reports.
                                                  --frames n draws n frames as fast as the card can, in a window that
                                                  stays hidden, tells what each pass took on the card, and ends.
                                                  --end low runs the code that every processor can run,
                                                  also where this one has code of its own.
        puckc why <path> <instance.field> --tick n [--seed s] [--deeper] [--against <seed|path>]
                  [--recording <file>] [--world <name>] [--out <dir>]
        puckc why <path> [--recording <file>] [--world <name>] [--out <dir>]
                                                  Explain the last assignment and the values that led to it.
                                                  Play from a save, from the start with --seed, or with recorded inputs.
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
                                                  Look up a name such as Bytes.copy or copy, its docs, calls, uses and links.
                                                  Use a module name such as Chance to list its exports in source order.
        puckc ask <Module.function> --code [--upper] [<path>...]
                                                  Print a function's machine code as compiled for the baseline target (Zen 2), each
                                                  instruction with its Steam Deck latency and uops under its source line, the constant
                                                  that a number in it is, and recorded world call rates. Without a path the function is
                                                  one of the standard library. --upper compiles for the upper target (Zen 4) and
                                                  estimates timing on Zen 4.
        puckc rename <name> <new> [<path>... [--and <path>...]...]
                                                  Rename a declaration, parameter (Bytes.copy.count) or local
                                                  (File.puck:12:7) in code and in the links of comments. A module
                                                  rename can rename its file.
                                                  Nothing is written if more than names would change: what a
                                                  function does, what a pass shows, or what a save can read.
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
        A path is a .puck file or directory. The default output directory is out. Standard imports load automatically.
        For ask, rename, change, move and reference, separate complete programs with --and. Omitting paths selects
        the checkout's engine programs and worlds. Refactorings can edit those sources, including imported modules.
        A command that compiles leaves a process ready that answers the next ones sooner. It ends after 5 minutes
        without a command. Set PUCK_ALONE=1 to do without it.
        `puckc help compiler` lists the commands for work on the compiler itself and on the speed of its code.
        """;

    /// <summary>What the work on the compiler, on std and on the speed of their code uses.</summary>
    const string UsageOfWork = """
        puckc prices [--keep]                     Print estimated usual and longest Steam Deck times for standard functions
                                                  and world ticks, and compare with spec/prices.txt. --keep updates spec/prices.txt.
        puckc prices --weave [--upper] [<Module>...]
                                                  Estimate each `workload` block with inlining and with every call kept separate,
                                                  for the baseline target (Zen 2) or with --upper the upper target (Zen 4),
                                                  and print the difference.
        puckc both [--upper] [<Module>|"<reason>"|other|kept|same|marks|<path>]...
                                                  Run the checker written in Puck beside the one in C# over the compiler's source, or over the
                                                  modules under the paths (worlds, src/node). `other` lists the functions with other code but
                                                  those that spec/kept.txt names, and `kept` lists these. `marks` lists the steps of the same
                                                  code that stand for another statement of the source. Other files, such as cases/refused, are
                                                  programs of their own: it says what the checker in Puck does with those that C# refuses, and
                                                  fails if it takes one. `misses`, `stops`, `refuses` and `beside` list the programs of each sort.
                                                  `says` lists cases whose messages or repairs differ from their expectations, with both reports.
                                                  A function that is no valid PIR is WRONG, with what is wrong in it, and fails here and with --run.
                                                  --upper runs its code for the upper target (Zen 4) and needs such a processor. What it finds must be the same.
        puckc both --write <folder> [<path>]...   Save the C# checker’s answers for these sources.
        puckc both --against <folder> [<path>]... Compare with saved answers. A changed source stops the comparison.
        puckc both --run [--upper] [--against <folder>] [<Module>|<path>]...
                                                  Run what the checker in Puck makes of these modules, with what the one in C# makes where
                                                  it takes no function: their tests, the worlds under `worlds` against spec/states.txt, those
                                                  of a case against what they hold with the code of C#, and, if nothing is named, the compiler itself. Say of each function that is other what judged it.
        puckc states [--keep]                     Play every world of the checkout for ten minutes of its time, as fast as it computes,
                                                  and name those that end in another state than spec/states.txt says. --keep writes it.
        puckc times [--keep] [--runs n]           Time each compiler stage on std, the node, and each world, cold and warm,
                                                  as the minimum of n builds (default 7), and flag any stage slower than
                                                  spec/times.txt beyond noise. --keep updates spec/times.txt.
        puckc uses [functions|constants|tables] [<path>...] [--most n]
                                                  Rank what the code names by how often all uses of one thing run in a tick, with the places
                                                  that use it. Each world plays 120 ticks for it. A second list ranks them by one job of the
                                                  compiler. Without a path, the checkout's programs and worlds.
        puckc uses numbers [--upper] [<path>...] [--most n]
                                                  Rank the whole numbers as they are written, with each spelling: `64`, `0x40` and `1 << 6` are one
                                                  number written three ways. Beside them stands how often the code holds each, and where a form of
                                                  the machine code is longer than its number needs; --upper counts that code for the upper target (Zen 4).
        puckc uses pieces [<path>...] [--most n]
                                                  Rank small pieces of the intermediate code, two to six operations without names, by the cycles
                                                  that the price model gives all places of one in a tick, on Zen 2; Zen 4 stands beside it.
        puckc find "<expression>" [--upper] [<path>...] [--most n]
                                                  List each place whose code is that expression, such as "max(x, y) - min(x, y)", with how often
                                                  it runs, what it costs on Zen 2 (--upper: Zen 4) and the machine code that it becomes. The
                                                  letters a to k are constants, the others any values.
        puckc facts ["<condition>"] [--by <column>] [--sizes] [--upper] [<path>...] [--most n]
                                                  Tell of functions as machine code: what one costs in a tick, its size, registers, spills, calls,
                                                  the checks that nothing proved and its dear instructions, ranked by the first or by a column. A
                                                  condition such as "leaf and spills > 0" or "Lists and checks" narrows them, and lists the source
                                                  lines of checks and dear instructions that it names. An unknown word lists the columns.
                                                  --sizes leaves out every time and count of runs, and so is the fastest.
                                                  --upper tells of the code for the upper target (Zen 4).
        puckc seed                                Write bootstrap/seed/front.code: the machine code of src/compiler, once
                                                  that has made itself again. puckc reads sources with the seed that it was built with, so build it again after.
                                                  If the seed is already right, and this processor runs the code for the upper target (Zen 4), that code
                                                  makes the seed too, and it has to be the same.
        puckc hashes                              Make the seed and play every world twice, with two numbers that the tables of the compiler
                                                  hash from, and compare: a hash may decide how long something takes and nothing else.
        puckc ahead                               Compile what every first run needs before its world: the launcher, and the
                                                  node with and without a window. Keep it beside puckc, where each command finds it.
                                                  `dotnet build vNext.slnx` runs this.
        """;

    /// <summary>The lines of the usage that tell of one command, or of all for an author after a word on a command that is none.</summary>
    static string UsageOf(string command) {
        var lines = $"{Usage}\n{UsageOfWork}".ReplaceLineEndings("\n").Split('\n');
        var told = new List<string>();
        var its = false;
        foreach (var line in lines) {
            if (line.StartsWith("puckc ", StringComparison.Ordinal)) its = line.Split(' ')[1] == command;
            else if (!line.StartsWith(' ')) its = false;
            if (its) told.Add(line);
        }
        if (told.Count > 0) return string.Join(Environment.NewLine, told);
        var near = Nearest.To(command, lines.Where(l => l.StartsWith("puckc ", StringComparison.Ordinal)).Select(l => l.Split(' ')[1]));
        return $"puckc: there is no command `{command}`{(near is null ? "" : $"; did you mean `{near}`?")}\n{Usage}";
    }

    public static int Main(string[] args) {
        if (args is [MachineTrials.Verb]) {
            return MachineTrials.Serve();
        }
        if (args is [Standby.Verb, var original, var at, .. var checkedThere]) {
            return Standby.Stay(original, at, checkedThere);
        }
        // Of what the system refuses a command says so. An exception that nobody takes would end in an abort, and the system would write a dump of a gigabyte.
        try {
            // Before any thread reads a source, since what `Ahead` begins reads some.
            if (Trial(args) is { } trial) Front.From = trial;
            Session.ByPuck = !(args is [var command, ..] && ByCSharp.Contains(command)) && Environment.GetEnvironmentVariable(InCSharp) is null;
            if (Environment.GetEnvironmentVariable(Both.MixesBy) is { Length: > 0 } mixes) Both.Mix(mixes);
            if (Environment.GetEnvironmentVariable(Both.MarksIn) is { Length: > 0 } marks) Both.Mark(marks);
            var directory = Environment.CurrentDirectory;
            if (Standby.Answer(args, directory, Console.Out, Console.Error) is { } answered) {
                return answered;
            }
            if (args is [not ("format" or "explain" or "times" or "prices" or "states"), _, ..]) Ahead.Start();
            var exit = Run(args);
            if (exit != Misused) Standby.Leave(args, directory);
            return exit;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or Formats.Refusal or System.ComponentModel.Win32Exception) {
            Console.Error.WriteLine(e is FileNotFoundException { FileName: null } ? "puckc: the folder that it works in is gone" : $"puckc: {e.Message}");
            return 1;
        }
    }

    /// <summary>What names the file with the seed on trial to a process that `puckc both` starts, and to those that this one starts.</summary>
    internal const string OnTrial = "PUCK_BOTH";

    /// <summary>The commands with the checker in C#: only the one that compares it with the checker in Puck. All others, also those that make the seed, have the checker in Puck (<see cref="Session.ByPuck"/>).</summary>
    internal static readonly string[] ByCSharp = ["both"];

    /// <summary>Has a command take the checker in C#. `puckc both` sets it for what it plays to compare.</summary>
    internal const string InCSharp = "PUCK_CSHARP";

    /// <summary>The file with the seed on trial that a process is started to work with, by `puckc both` or `puckc seed`, or null in any other.</summary>
    static string? Trial(string[] args) => args switch {
        ["seed", var file] => file,
        ["seed", var code, _] => code,
        ["seed", ..] => null,
        _ => Environment.GetEnvironmentVariable(OnTrial) is { Length: > 0 } file ? file : null,
    };

    /// <summary>The exit code for a command line that means nothing.</summary>
    const int Misused = 2;

    /// <summary>Does what a command line says in this process and returns the exit code.</summary>
    /// <param name="pieces">What is known of single functions from the commands before, and where this one leaves what it learns.</param>
    internal static int Run(string[] args, Pieces? pieces = null) {
        if (args is ["--help" or "-h" or "help"]) {
            Console.WriteLine(Usage);
            return 0;
        }
        if (args is ["help", "compiler"]) {
            Console.WriteLine(UsageOfWork);
            return 0;
        }
        if (args is ["help", var command]) {
            Console.WriteLine(UsageOf(command));
            return 0;
        }
        if (args is ["explain", .. var code] && code.Length <= 1) {
            return Explain.Say(code.FirstOrDefault(), Console.WriteLine);
        }
        var paths = new List<string>();
        var programs = new List<List<string>> { paths };
        var (output, platform, subsystem, fix, json) = ("out", "", "", args is ["format", ..], false);
        var identity = new Dictionary<string, string>(StringComparer.Ordinal);
        ulong ticks = 0, drawn = 0;
        uint cores = 0;
        bool deeper = false;
        string? against = null;
        string? recording = null, worldName = null;
        string? only = null;
        var runs = Times.Runs;
        var each = false;
        var say = false;
        string? write = null;
        var most = 24;
        string? by = null;
        var timed = true;
        var (fresh, frames, headless, seed, listing, upper, weave, low) = (false, false, false, (string?)null, false, false, false, false);
        for (var i = 1; i < args.Length; i++) {
            switch (args[i]) {
                case "--fresh" when args[0] == "run": fresh = true; break;
                case "--frames" when args[0] == "run":
                    frames = true;
                    if (i + 1 < args.Length && ulong.TryParse(args[i + 1], out drawn)) {
                        if (drawn == 0) {
                            Console.Error.WriteLine("puckc: --frames requires a positive integer or none");
                            return 2;
                        }
                        i++;
                    }
                    break;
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
                case "--seed" when args[0] is "run" or "why":
                    if (++i >= args.Length || args[i].Length is 0 or > 32 || !args[i].All(char.IsAsciiHexDigit)) {
                        Console.Error.WriteLine("puckc: --seed requires 1 to 32 hexadecimal digits (0-9, a-f)");
                        return 2;
                    }
                    seed = args[i].ToLowerInvariant();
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
                case "--run" when args[0] == "both": say = true; break;
                case "--write" or "--against" when args[0] == "both":
                    if (write is not null || against is not null || i + 1 == args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                        throw new IOException("Give one comparison folder after --write or --against.");
                    if (args[i] == "--write") write = Path.GetFullPath(args[++i]);
                    else against = Path.GetFullPath(args[++i]);
                    break;
                case "--upper" when args[0] is "both" or "ask" or "prices" or "uses" or "find" or "facts": upper = true; break;
                case "--and" when args[0] is "reference" or "ask" or "rename" or "change" or "move": programs.Add(paths = []); break;
                case "--check" when args[0] == "format": fix = false; break;
                case "--keep" when args[0] is "prices" or "times" or "states": fix = true; break;
                case "--weave" when args[0] == "prices": weave = true; break;
                case "--runs" when args[0] == "times" && i + 1 < args.Length: runs = int.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture); break;
                case "--sizes" when args[0] == "facts": timed = false; break;
                case "--by" when args[0] == "facts" && i + 1 < args.Length: by = args[++i]; break;
                case "--most" when args[0] is "uses" or "find" or "facts" && i + 1 < args.Length && int.TryParse(args[i + 1], out var rows) && rows > 0: most = rows; i++; break;
                case "--json" when args[0] == "check": json = true; break;
                case "--each" when args[0] == "check": each = true; break;
                case "--say" when args[0] == "check": say = true; break;
                case "--only" when args[0] == "plant" && i + 1 < args.Length: only = args[++i]; break;
                case "--all" when args[0] == "plant": weave = true; break;
                case var option when option.StartsWith("--", StringComparison.Ordinal):
                    Console.Error.WriteLine($"puckc: unknown or incomplete option `{option}` for `{args[0]}`\n{UsageOf(args[0])}");
                    return 2;
                default: paths.Add(args[i]); break;
            }
        }
        if (args is ["seed", ..]) {
            if (Programs.Home() is not { } tree) {
                Console.Error.WriteLine("puckc: seed runs inside the checkout, where src/compiler is.");
                return 2;
            }
            try {
                return paths is [_, var made] ? UpperSeed.Make(tree, made) : Seed(tree, paths.Count == 1 ? paths[0] : null);
            } catch (InvalidOperationException e) {
                Console.Error.WriteLine($"puckc: there is no seed to make: {e.Message}");
                return 1;
            }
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
            var stop = paths.Count == 1 && ticks == 0 && seed is null && against is null && !deeper;
            if (!stop && (paths.Count != 2 || ticks == 0)) {
                Console.Error.WriteLine("puckc: give a world, a field and a tick, for example `puckc why worlds/nightshift Keeper.heat --tick 1 --seed 1234`. To ask why a world stopped, give only its path.");
                return 2;
            }
            try {
                if (stop) Why.SayStop(paths[0], Console.WriteLine, recording, worldName, output);
                else Why.Say(paths[0], paths[1], ticks, seed, deeper, against, Console.WriteLine, recording, worldName, output);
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
            return Programs.Home() is { } at ? Report(Prices.Weave(at, paths, upper, Console.WriteLine), false) : throw new IOException("prices must be run inside a Puck vNext checkout");
        }

        if (args is ["uses", ..]) {
            // A word is a kind, unless a file has its name.
            var what = paths.Count > 0 && ReferencePages.Kinds.Contains(paths[0]) && !Directory.Exists(paths[0]) && !File.Exists(paths[0]) ? paths[0] : "";
            if (what.Length > 0) paths.RemoveAt(0);
            if (upper && what != "numbers") {
                Console.Error.WriteLine("puckc: --upper goes with `uses numbers` (a name is used as often on both targets, and `uses pieces` shows both).");
                return 2;
            }
            if (paths.FirstOrDefault(p => !File.Exists(p) && !Directory.Exists(p)) is { } none) {
                Console.Error.WriteLine($"puckc: `{none}` is neither a path nor one of {string.Join(", ", ReferencePages.Kinds.Select(k => $"`{k}`"))}");
                return 2;
            }
            if (paths.Count == 0 && Programs.Home() is null) {
                Console.Error.WriteLine("puckc: uses needs a path outside the checkout.");
                return 2;
            }
            IReadOnlyList<IReadOnlyList<string>> of = paths.Count > 0 ? [paths] : Programs.All(Programs.Home()!);
            return Report(ReferencePages.SayUses(of, paths, what, upper, most, Shelf.Of(output), Console.WriteLine), false);
        }
        if (args is ["find", ..] && paths.Count > 0) {
            var question = paths[0];
            paths.RemoveAt(0);
            if (paths.FirstOrDefault(p => !File.Exists(p) && !Directory.Exists(p)) is { } none) {
                Console.Error.WriteLine($"puckc: path not found: `{none}`");
                return 2;
            }
            if (paths.Count == 0 && Programs.Home() is null) {
                Console.Error.WriteLine("puckc: find needs a path outside the checkout.");
                return 2;
            }
            try {
                return Report(ReferencePages.SayFound(paths.Count > 0 ? [paths] : Programs.All(Programs.Home()!), paths, question, upper, most, Shelf.Of(output), Console.WriteLine), false);
            } catch (FormatException e) {
                Console.Error.WriteLine($"puckc: {e.Message}. Write one expression of operators, `min`, `max`, `abs`, `clamp`, `if` and conversions such as `i64(x)`, for example \"max(x, y) - min(x, y)\".");
                return 2;
            }
        }
        if (args is ["facts", ..]) {
            // The condition is the one argument that is no path. A word that looks like a path is a mistake in one.
            var others = paths.Where(p => !File.Exists(p) && !Directory.Exists(p)).ToList();
            if (others.Count > 1 || others.Any(p => p.Contains('/') || p.Contains('\\') || p.EndsWith(".puck", StringComparison.Ordinal)) || paths.Count == others.Count && Programs.Home() is null) {
                Console.Error.WriteLine(others.Count > 0 ? $"puckc: there is no {string.Join(" and no ", others)} here. facts takes paths and one condition in quotes." : "puckc: facts needs a path outside the checkout.");
                return 2;
            }
            var condition = others is [var said] ? said : "";
            paths.RemoveAll(others.Contains);
            return FactsTable.Say(paths.Count > 0 ? [paths] : Programs.All(Programs.Home()!), paths.Count == 0, condition, by, upper, timed, most, Shelf.Of(output), Console.WriteLine, s => Console.Error.WriteLine($"puckc: {s}"), d => Report(d, false));
        }
        if (args is ["both", ..]) {
            if (Programs.Home() is not { } at) throw new IOException("both must be run inside a Puck vNext checkout");
            if (write is not null) {
                if (say) throw new IOException("Use --run with --against after writing the comparison.");
                return Both.Write(at, write, paths, Shelf.Of(output), Console.WriteLine) ? 0 : 1;
            }
            var reference = Both.From(at, against, Shelf.Of(output));
            if (Front.From is not null) {
                if (upper) Console.WriteLine("this runs the checker's code for the upper target (Zen 4)");
                return (say ? Both.Run(at, paths, reference, Console.WriteLine) : Both.Say(at, paths, reference, Console.WriteLine)) ? 0 : 1;
            }
            if (upper && !X64.Tier.UpperRuns) {
                Console.Error.WriteLine("puckc: this processor does not run the code for the upper target (Zen 4). Leave out --upper to run the checker's code for Zen 2.");
                return 1;
            }
            reference.BeforeGrowth(paths);
            // The checker as its source is now, so that nobody makes a seed to see what a change does.
            var trial = Path.GetTempFileName();
            try {
                var kept = Shelf.Of(output);
                try {
                    var (grown, above) = Front.Grow(at, kept, upper);
                    File.WriteAllBytes(trial, (above ?? grown).Code);
                } catch (InvalidOperationException e) {
                    Console.Error.WriteLine($"puckc: there is no checker to run: {e.Message}");
                    return 1;
                }
                if (against is null && !Both.Ready(at, paths, kept, Console.WriteLine)) return 1;
                var start = MachineTrials.Itself(typeof(Program).Assembly.Location, args);
                start.CreateNoWindow = false;
                start.Environment[OnTrial] = trial;
                // Two checkers over all programs hold more than one build may. The number is hexadecimal.
                start.Environment["DOTNET_GCHeapHardLimit"] = "100000000";
                using var process = System.Diagnostics.Process.Start(start)!;
                process.WaitForExit();
                return process.ExitCode;
            } finally {
                File.Delete(trial);
            }
        }
        if (args is ["hashes"]) {
            return Programs.Home() is { } at ? States.Hashes(at, Console.WriteLine) ? 0 : 1 : throw new IOException("puckc hashes must be run inside a Puck vNext checkout");
        }
        if (args is ["hashes", var to] && Programs.Home() is { } here) {
            File.WriteAllBytes(to, Front.Grown(here));
            return 0;
        }
        if (args is ["states", ..] && paths.Count == 0) {
            return Programs.Home() is { } at ? States.Say(at, fix, Console.WriteLine) ? 0 : 1 : throw new IOException("states must be run inside a Puck vNext checkout");
        }
        if (args is ["times", ..] && paths.Count == 0) {
            return Programs.Home() is { } at ? Times.Say(at, fix, runs, Console.WriteLine) == 0 ? 0 : 1 : throw new IOException("times must be run inside a Puck vNext checkout");
        }
        if (args is ["prices", ..] && paths.Count == 0) {
            return Programs.Home() is { } at ? Report(Prices.Say(at, fix, Console.WriteLine), false) : throw new IOException("prices must be run inside a Puck vNext checkout");
        }
        if (args.Length == 0 || args[0] is not ("run" or "plant" or "ask" or "rename" or "change" or "move" or "check" or "format" or "reference" or "build" or "compose" or "serve" or "link") || paths.Count == 0 || (args[0] == "link" && platform is not ("windows" or "linux"))) {
            Console.Error.WriteLine(args.Length == 0 ? Usage : UsageOf(args[0]));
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
            if (drawn != 0 && (headless || ticks != 0)) {
                Console.Error.WriteLine("puckc: --frames n needs a window, so it goes with neither --headless nor --ticks");
                return 2;
            }
            if (args[0] == "run") return LocalPlayer.Run(paths, output, fresh, seed, ticks, cores, headless || ticks != 0, frames && drawn == 0, drawn, low, shelf);
            if (args[0] == "ask" && listing) {
                return Programs.Home() is { } at ? Report(CodeListing.Say(at, asked[0], upper, Console.WriteLine, listed), false) : throw new IOException("puckc ask --code must be run inside a Puck vNext checkout");
            }
            if (args[0] == "ask") {
                return Report(ReferencePages.Ask(programs, asked[0], shelf, pieces, Standby.Say), false);
            }
            if (args[0] is "rename" or "change" or "move") {
                return (args[0] == "rename" ? ReferencePages.Rename : args[0] == "change" ? ReferencePages.Change : (Func<IReadOnlyList<IReadOnlyList<string>>, string, string, Shelf, Pieces?, Action<string>, int>)ReferencePages.Move)(programs, string.Join(' ', asked[..^1]), asked[^1], shelf, pieces, Console.WriteLine);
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
            return Compile(args[0], paths, output, platform, subsystem == "gui", identity, fix, json, shelf, pieces);
        } catch (Exception r) when (r is Formats.Refusal or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {
            Console.Error.WriteLine($"puckc: {r.Message}");
            return 1;
        } finally {
            shelf.Write();
        }
    }

    /// <summary>
    /// Renews <c>bootstrap/seed/front.code</c>, once the new one has itself made the same bytes from src/compiler: this process makes one, and another process reads the
    /// sources with that one and makes the next, until one makes itself. Where the seed stays as it is, <see cref="UpperSeed"/> has the code for the upper target make it too.
    /// </summary>
    /// <param name="trial">In such a process, the file with the seed that it is to read with. It exits with 0 if it makes the same one, or else puts there what it makes and exits with <see cref="Another"/>.</param>
    static int Seed(string tree, string? trial) {
        const int Another = 3, Rounds = 5;
        if (trial is not null) {
            var (next, above) = Front.Grow(tree, null, X64.Tier.UpperRuns);
            if (next.Code.AsSpan().SequenceEqual(Front.Seed)) {
                // The compiler that is built with this seed begins with it (UpperSeed).
                if (above is not null) UpperSeed.Keep(tree, above);
                return 0;
            }
            File.WriteAllBytes(trial, next.Code);
            return Another;
        }
        var file = Path.Combine(tree, "bootstrap", "seed", "front.code");
        bool Stands(byte[] seed) => File.Exists(file) && seed.AsSpan().SequenceEqual(File.ReadAllBytes(file));
        using var upper = X64.Tier.UpperRuns ? new UpperSeed(tree, Stands(Front.Seed)) : null;
        var (seedling, other) = Front.Grow(tree, null, upper is not null);
        var grown = seedling.Code;
        if (grown.AsSpan().SequenceEqual(Front.Seed) && Stands(grown)) {
            Console.WriteLine("The seed is what this compiler makes of src/compiler.");
            if (upper is not null) return upper.Agrees(seedling, other!, Console.WriteLine, Console.Error.WriteLine) ? 0 : 1;
            Console.WriteLine("This processor does not run the code for the upper target (Zen 4), so whether that makes the same seed was not tried here.");
            return 0;
        }
        upper?.Leave();
        trial = Path.GetTempFileName();
        try {
            File.WriteAllBytes(trial, grown);
            for (var round = 0; round < Rounds; round++) {
                var start = MachineTrials.Itself(typeof(Program).Assembly.Location, ["seed", trial]);
                // What it says of the sources belongs on this console.
                start.CreateNoWindow = false;
                using var process = System.Diagnostics.Process.Start(start)!;
                process.WaitForExit();
                if (process.ExitCode == 0) {
                    File.WriteAllBytes(file, File.ReadAllBytes(trial));
                    Console.WriteLine($"wrote {file}; build puckc again to use it{(X64.Tier.UpperRuns ? ", and then `puckc seed` tries it on the code for the upper target too" : "")}");
                    return 0;
                }
                if (process.ExitCode != Another) break;
            }
            Console.Error.WriteLine("puckc: the new seed does not make itself again from src/compiler, so bootstrap/seed/front.code stays as it is.");
            return 1;
        } finally {
            File.Delete(trial);
        }
    }

    static int Compile(string verb, List<string> paths, string output, string platform, bool window, Dictionary<string, string> identity, bool fix, bool json, Shelf shelf, Pieces? pieces) {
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
                    Console.WriteLine($"{(fix ? "formatting" : "needs formatting:")} {s.Shown}");
                    if (fix) {
                        File.WriteAllText(Path.Combine(root, s.Path), now, new UTF8Encoding(false));
                    }
                }
            }
            return wrong.Count > 0 ? Report(wrong, false) : other && !fix ? 1 : 0;
        }
        if (verb == "link") {
            return Link(sources, platform == "windows" ? ExecutablePlatform.Windows : ExecutablePlatform.Linux, window, identity, output == "out" ? null : output);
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
        static string Tick(ulong longest) => CallTime.Of(longest).Text(n => $"{n:0.0} ns");
        foreach (var w in result.Worlds) {
            Console.WriteLine(w.Plan.Kind == Formats.PlanKind.Node ? $"node {w.World} plan {w.Plan.Hash} (digest in {Path.Combine(output, "w", w.World)}) os {w.Plan.Os.ToString().ToLowerInvariant()}, stack {w.Plan.Budget.StackBytes} bytes, pools (bytes) {string.Join(", ", w.Plan.Budget.Pools.Select(p => $"{p.Name} {p.Bytes}"))}"
                : $"world {w.World} plan {w.Plan.Hash} (digest in {Path.Combine(output, "w", w.World)}) sim {w.Plan.SimPlan} cpu {w.Plan.Budget.CpuNeed} of {w.Plan.Budget.CpuDeclared} bytes, longest estimated tick {Tick(w.Longest(X64.Zen2.Core, 1))}, stack {w.Plan.Budget.StackBytes} bytes");
            foreach (var (key, module, time) in w.Ticks()) {
                Console.WriteLine($"  {module}{(key == module ? "" : $" of {key}")}: longest estimated tick {Tick(time)}");
            }
            foreach (var d in w.Dropped) {
                Console.WriteLine($"  switching to this plan may drop {d}");
            }
        }
        Console.WriteLine($"object directory {Path.Combine(output, "o")}\n{result.Stages} ms");
        return 0;
    }

    internal static int Link(List<Source> sources, ExecutablePlatform platform, bool window, Dictionary<string, string> identity, string? output) {
        if (Linked(new Session(), sources, platform, window, identity, output) is not var (name, path, bytes)) return 1;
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
    internal static (string Name, string Path, byte[] Bytes)? Linked(Session session, IReadOnlyList<Source> sources, ExecutablePlatform platform, bool window, Dictionary<string, string> identity, string? output) {
        var result = session.Compile(sources, false);
        if (result.All.Count > 0) {
            Report(result.All, false);
            return null;
        }
        var programs = result.Modules.Values.Where(m => m.Syntax.Child(SyntaxKind.Entry) is not null).ToList();
        if (programs.Count != 1) {
            Console.Error.WriteLine($"puckc: expected 1 program entry point, found {programs.Count}{(programs.Count == 0 ? "" : $" ({string.Join(", ", programs.Select(p => p.Name))})")}");
            return null;
        }
        try {
            var windows = platform == ExecutablePlatform.Windows;
            var path = output ?? (windows ? programs[0].Name + ".exe" : programs[0].Name);
            var who = identity.Count == 0 ? null : new ProgramIdentity(identity["--product"], identity["--company"], identity["--version"], identity.GetValueOrDefault("--description", identity["--product"]), Path.GetFileName(path), identity.GetValueOrDefault("--version-text"));
            return (programs[0].Name, path, Front.Executable(Builder.Executable(programs[0], result.Modules, platform), platform, window, who));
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
            else silent.Add(s.Shown);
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
                    Console.WriteLine($"applied fixes to {now.Shown}");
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
            && !System.Text.RegularExpressions.Regex.IsMatch(s.Text, @"^\s*(example|property)\b", System.Text.RegularExpressions.RegexOptions.Multiline)).Select(s => $"`{s.Shown}`").ToList();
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
                w.WriteString("path", d.Source.Shown);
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
                        w.WriteString("path", a.Source.Shown);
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
