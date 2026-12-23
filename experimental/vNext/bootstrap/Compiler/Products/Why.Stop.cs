using System.Numerics;
using System.Text.RegularExpressions;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

internal static partial class Why {
    /// <summary>What the node logs about a world that stopped: the last completed tick, the plan and the cause of the failed one, and the digest of its input if that was stored.</summary>
    internal sealed partial record Stopped(string World, ulong Tick, string Plan, string Cause, string Input, string Id = "") {
        [GeneratedRegex(@"^world (\S+) ([0-9a-f]{8}): stopped after tick (\d+): tick \d+ of plan ([0-9a-f]{8}) failed: (.*?)(?:; its input is ([0-9a-f]{64}))?$")]
        private static partial Regex Line();

        public static Stopped? Read(string line) => Line().Match(line) is { Success: true, Groups: var g }
            ? new(g[1].Value, ulong.Parse(g[3].Value, System.Globalization.CultureInfo.InvariantCulture), g[4].Value, g[5].Value, g[6].Value, g[2].Value) : null;
    }

    /// <summary>A tick that fails while a history is played.</summary>
    sealed class TickFailed(ulong tick, string cause) : Exception($"Tick {tick} failed: {cause}") {
        public ulong Tick { get; } = tick;
        public string Cause { get; } = cause;
    }

    /// <summary>How long to wait for the save that the node makes when a world stops.</summary>
    static readonly TimeSpan SavePatience = TimeSpan.FromSeconds(3);

    /// <summary>Returns the lines that tell an author which tick failed, at which source line, and with which values.</summary>
    /// <param name="root">Store of the run. It holds the save after the last completed tick and the input of the failed one.</param>
    internal static List<string> Explained(Compiled made, WorldProduct world, string root, Stopped stop) {
        Checkpoint? saved = null;
        for (var until = Environment.TickCount64 + (long)SavePatience.TotalMilliseconds; stop.Tick != 0; Thread.Sleep(20)) {
            saved = LocalPlayer.Last(root, InstallRecord.Of(root), world.World, stop.Id);
            if (saved?.Tick == stop.Tick) break;
            if (Environment.TickCount64 >= until) return Unplayed(made, stop);
        }
        if (stop.Input.Length == 0 || LocalPlayer.RowOf(InstallRecord.Of(root), world.World, stop.Id)?.Of is not { } identity) return Unplayed(made, stop);
        var history = new History(made, world, identity, stop.Tick, null, TickInput.Decode(LocalPlayer.Save(root, Digest.Parse(stop.Input, "INP01", "input"))));
        if (saved != null) {
            try {
                history.Restore(saved, root);
            } catch (NotSupportedException) {
                return Unplayed(made, stop);  // The plan has an authored `migrate`, which only the node runs.
            }
        }
        return Explained(made, stop, history);
    }

    static List<string> Explained(Compiled made, Stopped stop, History history) {
        if (history.FailedAt(stop.Tick + 1) is { } at) return [Headline(stop), $"  {at.Where.ToString().TrimEnd('{', ' ')}{(at.Values == "" ? "" : $"      {at.Values}")}"];
        // An exception that the interpreter does not meet comes from the machine code, or from a proof that let the compiler leave a check out.
        return [.. Unplayed(made, stop), "  puckc completes this tick when it interprets the code, so this is an error of puckc and not of your code. Report it with the sources and the saves."];
    }

    /// <summary>Returns what is known of a failed tick without interpreting it: the cause, and the line without its values.</summary>
    static List<string> Unplayed(Compiled made, Stopped stop) => LineOf(made, stop.Cause) is { } line ? [Headline(stop), $"  {line}"] : [Headline(stop)];

    /// <summary>Returns the lines that tell an author why the <c>migrate</c> of an edit was refused.</summary>
    internal static List<string> Refused(Compiled made, string world, string cause) =>
        [$"World `{world}` keeps the code from before this edit, because its `migrate` did not end: {What(cause)}.", .. LineOf(made, cause) is { } line ? [$"  {line}"] : Array.Empty<string>()];

    static string Headline(Stopped stop) => $"World `{stop.World}` stopped after tick {stop.Tick}. Tick {stop.Tick + 1} did not end: {What(stop.Cause)}.";

    static string What(string cause) => InProgram().Match(cause) is { Success: true, Groups: var g }
        ? g[2].Success ? $"a loop in `{g[1].Value}` needs more iterations than its `bound` allows" : $"`{g[1].Value}` draws from `{g[3].Value}` more often in one tick than a random source allows"
        : InImage().Replace(cause, "");

    /// <summary>Returns the source line at which a fault happened, or null if <paramref name="made"/> does not know the place.</summary>
    static string? LineOf(Compiled made, string cause) {
        static string Said(Source source, int at) => source.Position(at).Line is var line ? $"{Path.GetFileName(source.Path)}:{line}  {source.Line(line).Trim().TrimEnd('{', ' ')}" : "";
        if (InImage().Match(cause) is { Success: true, Groups: var g }) return LineAt(made, g[2].Value, int.Parse(g[1].Value, System.Globalization.CultureInfo.InvariantCulture)) is var (code, statement) ? Said(code, statement) : null;
        if (InProgram().Match(cause) is not { Success: true, Value: var name } || !made.Modules.TryGetValue(name.Split('.')[0], out var m) || m is not { Symbol: { } symbol, Source: { } source }) return null;
        var (pir, _) = ExplainedOf(made, m);
        var text = pir.Tables.FirstOrDefault(t => string.Concat(t.Values.Select(v => (char)(byte)v)) == $"{name.TrimEnd()}\0")?.Name;
        static IEnumerable<Instr> All(Seq<Instr> body) => body.SelectMany(i => i.Regions.SelectMany(r => All(r.Body)).Prepend(i));
        foreach (var f in pir.Functions) {
            var all = All(f.Body.Body).ToList();
            var named = all.OfType<AddressOf>().Where(a => a.Symbol == text).Select(a => a.Result.Name).ToHashSet(StringComparer.Ordinal);
            if (all.OfType<Pir.Fault>().FirstOrDefault(x => named.Contains(x.At.Name)) is { } fault) return Said(source, fault.Mark.At);
        }
        return null;
    }

    /// <summary>The end of what the launcher says about an exception of the processor.</summary>
    [GeneratedRegex(@", at byte (\d+) of image ([0-9a-f]{64})$")]
    private static partial Regex InImage();

    /// <summary>The names that the compiler gives to a loop and to a draw when it makes the text of a fault.</summary>
    [GeneratedRegex(@"^(\S+) (?:loop (\d+)|draws (\S+)) ")]
    private static partial Regex InProgram();

    /// <summary>Returns the statement whose machine code is at <paramref name="offset"/> of an image, or null if no module of <paramref name="made"/> has that image.</summary>
    static (Source Source, int At)? LineAt(Compiled made, string image, int offset) {
        foreach (var m in made.Modules.Values) {
            var low = m.Image.ToString() == image;
            if (!low && m.UpperImage.ToString() != image || m.Machines is not { } machines || m.Source is not { } source) continue;
            var code = low ? machines.Low : machines.Upper;
            return code.Functions.FirstOrDefault(f => offset >= f.Offset && offset < f.Offset + f.Size) is { } function ? (source, function.Lines.LastOrDefault(l => l.At <= offset).Statement) : null;
        }
        return null;
    }

    /// <summary>Tells why a world stopped: in the last run under <paramref name="output"/>, or at the end of the recording at <paramref name="tape"/>.</summary>
    internal static void SayStop(string path, Action<string> say, string? tape, string? family, string output) {
        var made = Compile(path);
        if (tape is not null) {
            var recording = Recording.Decode(File.ReadAllBytes(tape));
            var played = Choose(made, family ?? recording.Of.Family);
            var last = (ulong)recording.Inputs.Count;
            if (last == 0 || !recording.Inputs[^1].Failed) throw new IOException($"No tick failed in this recording of {last} ticks. Give a field and a tick to ask about a value.");
            var replayed = new History(made, played, recording.Of, last, recording);
            replayed.PlayTo(last - 1);
            foreach (var line in Explained(made, new(played.World, last - 1, "", replayed.CauseOf(last), ""), replayed)) say(line);
            return;
        }
        var world = Choose(made, family);
        var root = StoreOf(made, output);
        var log = Path.Combine(root, "log.txt");
        using var text = File.Exists(log) ? new StreamReader(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) : throw new IOException($"There is no run in `{root}`. Give the directory of the run with --out.");
        Stopped? stop = null;
        while (text.ReadLine() is { } line) {
            if (Stopped.Read(line) is { } read && read.World == world.World) stop = read;
        }
        if (stop is null) throw new IOException($"`{world.World}` did not stop in the last run in `{root}`. Give a field and a tick to ask about a value.");
        if (stop.Plan != world.Plan.Hash.ToString()[..8]) throw new IOException($"`{world.World}` stopped with plan {stop.Plan}, and these sources give plan {world.Plan.Hash.ToString()[..8]}. Give the sources as they were.");
        foreach (var line in Explained(made, world, root, stop)) say(line);
    }

    /// <summary>The statement at which a tick stops, and the values of the names in it.</summary>
    readonly record struct Failure(Site Where, string Values);

    sealed partial class History {
        /// <summary>Returns where tick <paramref name="tick"/> fails, or null if it completes here.</summary>
        public Failure? FailedAt(ulong tick) {
            PlayTo(tick - 1);
            points.Add(new(now, Memory[..Last.Length], (ulong[])Last.Clone()));
            slice = new Slice(made, world, Last, tick, startTick, null, origins, scriptWaits);
            try {
                Advance();
                return null;
            } catch (TickFailed) {
                return slice.Failed;
            } finally {
                foreach (var (run, _) in linked.Values) run.Observe = null;
                slice = null;
            }
        }

        /// <summary>Goes back to the last kept point before <paramref name="tick"/>.</summary>
        public void GoBack(ulong tick) => Restart(points.Last(p => p.Tick < tick));

        /// <summary>Returns the text of the fault that ends tick <paramref name="tick"/>, which comes next, and goes back to the tick before it.</summary>
        public string CauseOf(ulong tick) {
            var before = new Point(now, Memory[..Last.Length], (ulong[])Last.Clone());
            try {
                Advance();
                return "it completes here";
            } catch (TickFailed f) {
                return $"{f.Cause} ";
            } finally {
                Restart(before);
            }
        }
    }

    sealed partial class Slice {
        /// <summary>Where the program stopped with a fault.</summary>
        public Failure? Failed { get; private set; }

        /// <summary>The value that each name had in a comparison of its function last.</summary>
        readonly Dictionary<Frame, Dictionary<string, string>> compared = new(ReferenceEqualityComparer.Instance);

        [GeneratedRegex(@"^'\w+'|(?:\.\d+)+$")]
        private static partial Regex Made();
        [GeneratedRegex(@"[A-Za-z_]\w*")]
        private static partial Regex Named();

        void Compared(Value v, BigInteger[] value) {
            if (!compared.TryGetValue(frame, out var names)) compared.Add(frame, names = new(StringComparer.Ordinal));
            names[Made().Replace(v.Name, "")] = Show(v.Type, value);
        }

        void Fail(Pir.Fault fault) {
            var where = At(fault);
            var values = compared.GetValueOrDefault(frame, []);
            Failed = new(where, string.Join(", ", Named().Matches(where.Code).Select(m => m.Value).Distinct().Where(values.ContainsKey).Select(n => $"{n} = {values[n]}")));
        }
    }
}
