using System.CommandLine;
using System.Globalization;
using System.Text;
using Puck.Abstractions;
using Puck.Shaders;

namespace Puck.Cli.Shaders;

/// <summary>One function's loop-weighted size: what a shader JIT whose work grows with each loop-nested copy of code
/// pays for it (docs/upstream/warp-jit-quadratic.md).</summary>
/// <param name="Function">The function's name, such as <c>CSMain</c>.</param>
/// <param name="Instructions">Its instructions; a <c>switch</c> counts once however many cases it lists.</param>
/// <param name="Blocks">Its basic blocks.</param>
/// <param name="Loops">Its natural loops, one per loop header.</param>
/// <param name="ByDepth">How many instructions sit at each loop depth, from depth 0.</param>
public sealed record LoopWeight(string Function, int Instructions, int Blocks, int Loops, IReadOnlyList<int> ByDepth) {
    /// <summary>Gets the deepest loop nesting any instruction sits at.</summary>
    public int MaximumDepth => (ByDepth.Count - 1);
    /// <summary>Gets the sum, over the instructions, of 2 raised to each one's loop depth.</summary>
    public long Weighted {
        get {
            var sum = 0L;

            for (var depth = 0; (depth < ByDepth.Count); depth++) { sum += ((long)ByDepth[depth] << depth); }

            return sum;
        }
    }
}

/// <summary>Reads each function of a DXIL module's LLVM disassembly as a control-flow graph and measures its loop
/// nesting. A block's loop depth is the number of natural loops holding it: a loop is a header with every back edge
/// into it (an edge whose target dominates its source), and its body is the header and every block that reaches a back
/// edge's source without passing the header. Dominators come from Cooper, Harvey and Kennedy's iterative algorithm over
/// reverse postorder. An edge into a block that does not dominate its source is no back edge, so an irreducible cycle,
/// which DXC's structurizer does not emit, adds no depth.</summary>
public static class DxilLoopWeight {
    /// <summary>Measures every function defined in a module's disassembly, in the order the module defines them.</summary>
    /// <param name="disassembly">The text <c>dxc -dumpbin</c> or <c>dxc -Fc</c> writes.</param>
    /// <returns>Each defined function's measure.</returns>
    /// <exception cref="InvalidDataException">A branch names a block the function does not define.</exception>
    public static IReadOnlyList<LoopWeight> Measure(string disassembly) {
        ArgumentNullException.ThrowIfNull(argument: disassembly);

        var weights = new List<LoopWeight>();
        string? function = null;
        var names = new Dictionary<string, int>(comparer: StringComparer.Ordinal);
        var instructions = new List<int>();
        var successorNames = new List<List<string>>();
        var inSwitch = false;

        foreach (var raw in disassembly.Split(separator: '\n')) {
            var line = raw.TrimEnd('\r');

            if (function is null) {
                if (line.StartsWith(value: "define ", comparisonType: StringComparison.Ordinal) && line.EndsWith(value: '{')) {
                    var at = line.IndexOf(value: '@');
                    var open = line.IndexOf(value: '(', startIndex: Math.Max(0, at));

                    function = (((at >= 0) && (open > at)) ? line[(at + 1)..open].Trim('"') : line);
                    names.Clear();
                    instructions.Clear();
                    successorNames.Clear();
                    // The entry block is unnamed and no branch reaches it.
                    instructions.Add(item: 0);
                    successorNames.Add(item: []);
                }

                continue;
            }
            if (line == "}") {
                weights.Add(item: Weigh(function: function, instructions: instructions, names: names, successorNames: successorNames));
                function = null;

                continue;
            }

            var text = line.Trim();

            if (text.Length == 0) { continue; }
            if (inSwitch) {
                // A switch's case list: one "type value, label %block" per line, closed by "]".
                AddLabels(text: text, into: successorNames[^1]);
                inSwitch = (text != "]");

                continue;
            }
            if (text.StartsWith(value: "; <label>:", comparisonType: StringComparison.Ordinal)) {
                var label = text["; <label>:".Length..];
                var end = label.IndexOfAny(anyOf: [' ', '\t']);

                StartBlock(name: ((end < 0) ? label : label[..end]), names: names, instructions: instructions, successorNames: successorNames);

                continue;
            }
            if (text.StartsWith(value: ';')) { continue; }
            if (!char.IsWhiteSpace(c: line[0]) && text.Contains(value: ':') && !text.Contains(value: '=')) {
                // A named block: "name:" with an optional comment after it.
                StartBlock(name: text[..text.IndexOf(value: ':')], names: names, instructions: instructions, successorNames: successorNames);

                continue;
            }

            instructions[^1]++;

            // Only a terminator names blocks, so the block's last instruction leaves its successors behind.
            successorNames[^1].Clear();
            AddLabels(text: text, into: successorNames[^1]);
            inSwitch = (text.StartsWith(value: "switch ", comparisonType: StringComparison.Ordinal) && text.EndsWith(value: '['));
        }

        return weights;
    }

    private static void StartBlock(string name, Dictionary<string, int> names, List<int> instructions, List<List<string>> successorNames) {
        names[name] = instructions.Count;
        instructions.Add(item: 0);
        successorNames.Add(item: []);
    }
    private static void AddLabels(string text, List<string> into) {
        const string Marker = "label %";

        for (var at = text.IndexOf(value: Marker, comparisonType: StringComparison.Ordinal); (at >= 0); at = text.IndexOf(value: Marker, startIndex: at, comparisonType: StringComparison.Ordinal)) {
            at += Marker.Length;

            var end = at;

            while ((end < text.Length) && (text[end] is not (',' or ' ' or ']'))) { end++; }
            into.Add(item: text[at..end]);
        }
    }
    private static LoopWeight Weigh(string function, List<int> instructions, Dictionary<string, int> names, List<List<string>> successorNames) {
        var count = instructions.Count;
        var successors = new int[count][];

        for (var block = 0; (block < count); block++) {
            successors[block] = successorNames[block].Select(selector: name => (names.TryGetValue(key: name, value: out var target)
                ? target
                : throw new InvalidDataException(message: $"@{function} branches to %{name}, which it does not define."))).Distinct().ToArray();
        }

        // Reverse postorder from the entry, iteratively: a kernel holds thousands of blocks.
        var order = new List<int>(capacity: count);
        var visited = new bool[count];
        var stack = new Stack<(int Block, int Next)>();

        visited[0] = true;
        stack.Push(item: (0, 0));
        while (stack.TryPop(result: out var frame)) {
            if (frame.Next < successors[frame.Block].Length) {
                stack.Push(item: (frame.Block, (frame.Next + 1)));

                var next = successors[frame.Block][frame.Next];

                if (!visited[next]) {
                    visited[next] = true;
                    stack.Push(item: (next, 0));
                }
            } else {
                order.Add(item: frame.Block);
            }
        }
        order.Reverse();

        var rank = new int[count];

        Array.Fill(array: rank, value: -1);
        for (var position = 0; (position < order.Count); position++) { rank[order[position]] = position; }

        var predecessors = new List<int>[count];

        for (var block = 0; (block < count); block++) { predecessors[block] = []; }
        foreach (var block in order) {
            foreach (var next in successors[block]) { predecessors[next].Add(item: block); }
        }

        // Cooper, Harvey and Kennedy: "A Simple, Fast Dominance Algorithm".
        var dominator = new int[count];

        Array.Fill(array: dominator, value: -1);
        dominator[0] = 0;
        for (var changed = true; changed;) {
            changed = false;
            foreach (var block in order.Skip(count: 1)) {
                var chosen = -1;

                foreach (var predecessor in predecessors[block]) {
                    if (dominator[predecessor] < 0) { continue; }
                    chosen = ((chosen < 0) ? predecessor : Intersect(a: predecessor, b: chosen, dominator: dominator, rank: rank));
                }
                if (dominator[block] != chosen) {
                    dominator[block] = chosen;
                    changed = true;
                }
            }
        }

        // Each header's natural loop, every back edge into it merged.
        var depth = new int[count];
        var loops = 0;
        var inLoop = new int[count];

        Array.Fill(array: inLoop, value: -1);
        foreach (var header in order) {
            var body = new Stack<int>();

            foreach (var source in predecessors[header]) {
                if (Dominates(a: header, b: source, dominator: dominator)) { body.Push(item: source); }
            }
            if (body.Count == 0) { continue; }
            loops++;
            inLoop[header] = header;
            depth[header]++;
            while (body.TryPop(result: out var block)) {
                if (inLoop[block] == header) { continue; }
                inLoop[block] = header;
                depth[block]++;
                foreach (var predecessor in predecessors[block]) { body.Push(item: predecessor); }
            }
        }

        var byDepth = new List<int>();

        foreach (var block in order) {
            while (byDepth.Count <= depth[block]) { byDepth.Add(item: 0); }
            byDepth[depth[block]] += instructions[block];
        }

        return new LoopWeight(
            Blocks: order.Count,
            ByDepth: byDepth,
            Function: function,
            Instructions: order.Sum(selector: block => instructions[block]),
            Loops: loops
        );
    }
    private static int Intersect(int a, int b, int[] dominator, int[] rank) {
        while (a != b) {
            while (rank[a] > rank[b]) { a = dominator[a]; }
            while (rank[b] > rank[a]) { b = dominator[b]; }
        }

        return a;
    }
    private static bool Dominates(int a, int b, int[] dominator) {
        for (var block = b; ; block = dominator[block]) {
            if (block == a) { return true; }
            if (block == 0) { return false; }
        }
    }
}

/// <summary><c>puck shaders loop-weight</c>: prints each DXIL container's or disassembly's loop-weighted size, per
/// function: its instruction count, its deepest loop nesting, how many instructions sit at each depth, and the sum over
/// its instructions of 2 raised to each one's depth. WARP's shader JIT does work that grows with that sum, and
/// quadratically past it (docs/upstream/warp-jit-quadratic.md), so a change to a large kernel's loop structure reads
/// here before any GPU runs it. A <c>.dxil</c> container is disassembled with the toolchain's <c>dxc -dumpbin</c>; any
/// other file is read as disassembly. Exit 0 measured, 2 a file that cannot be read or disassembled.</summary>
public static class LoopWeightCommand {
    private const string Verb = "shaders loop-weight";

    /// <summary>Creates the verb.</summary>
    /// <returns>The command.</returns>
    public static Command Create() {
        var files = new Argument<string[]>(name: "files") { Arity = ArgumentArity.OneOrMore, Description = "DXIL containers (.dxil) or their LLVM disassembly." };
        var toolchain = CompileShaderCommand.Toolchain();
        var command = new Command(
            description: """
            Print each DXIL kernel's loop-weighted size.

            For every function a container defines: its instructions, its deepest loop nesting, how
            many instructions sit at each loop depth, and the sum over its instructions of 2 raised to
            each one's depth, the measure WARP's shader JIT grows with. A .dxil file is disassembled
            with dxc -dumpbin; any other file is read as LLVM disassembly (dxc -Fc). Exit 0 measured,
            2 a file that cannot be read or disassembled.
            """,
            name: "loop-weight"
        ) { files, toolchain };

        command.SetAction(action: async (result, cancellationToken) => {
            foreach (var file in result.GetRequiredValue(argument: files)) {
                var path = Path.GetFullPath(path: file);
                string text;

                try {
                    if (path.EndsWith(value: ".dxil", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                        var dxc = new ShaderToolchain(directory: result.GetValue(option: toolchain)).Resolve(name: ShaderCompiler.DxcTool);
                        var run = await ChildProcess.RunAsync(
                            arguments: ["-dumpbin", path],
                            cancellationToken: cancellationToken,
                            fileName: dxc
                        );

                        if (run.ExitCode != 0) {
                            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: path), why: $"dxc -dumpbin exited {run.ExitCode.ToString(provider: CultureInfo.InvariantCulture)}: {run.Stderr.Trim().ReplaceLineEndings(replacementText: " ")}");
                        }
                        text = run.Stdout;
                    } else {
                        text = await File.ReadAllTextAsync(cancellationToken: cancellationToken, path: path);
                    }
                } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or ShaderToolMissingException)) {
                    return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: path), why: exception.Message.ReplaceLineEndings(replacementText: " "));
                }

                IReadOnlyList<LoopWeight> weights;

                try {
                    weights = DxilLoopWeight.Measure(disassembly: text);
                } catch (InvalidDataException exception) {
                    return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: path), why: exception.Message);
                }
                if (weights.Count == 0) {
                    return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: path), why: "defines no function.");
                }
                foreach (var weight in weights) {
                    var line = new StringBuilder();

                    line.Append(provider: CultureInfo.InvariantCulture, handler: $"{CliPaths.ToDisplay(fullPath: path)} @{weight.Function}: instructions={weight.Instructions} blocks={weight.Blocks} loops={weight.Loops} max-depth={weight.MaximumDepth} weighted={weight.Weighted} by-depth=");
                    line.AppendJoin(separator: ',', values: weight.ByDepth);
                    Console.Out.WriteLine(value: line.ToString());
                }
            }

            return CliExit.Success;
        });

        return command;
    }
}
