using System.Collections.Concurrent;
using System.Numerics;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;
using Linker = Puck.Compiler.X64.Linker;

namespace Puck.Laws;

/// <summary>The PIR that the Puck checker gave, with a call at each claim. No lowering or optimization pass runs.</summary>
sealed class WitnessPrograms {
    sealed record Checked(Module Code, string Stops, ulong[] Words);
    readonly Dictionary<string, Lazy<Checked>> modules;
    readonly ConcurrentDictionary<string, StepWitness.Claim> claims = new(StringComparer.Ordinal);

    public WitnessPrograms(Compiled made) {
        modules = made.Modules.Values.ToDictionary(m => m.Name, m => new Lazy<Checked>(() => Check(made, m)), StringComparer.Ordinal);
    }

    WitnessPrograms(Checked own) {
        modules = new(StringComparer.Ordinal) { [own.Code.Name] = new(own) };
    }

    static Checked Check(Compiled made, ModuleProduct m) {
        using var tree = Both.Only(m.Source!, m.Name);
        ModuleInterface[] others = [.. made.Modules.Values.Where(o => o.Name != m.Name).Select(o => o.Interface)];
        var answer = Front.Checked(tree, others, names => Bodies.Lent(names, other => made.Modules.GetValueOrDefault(other) is { Travels: true } p ? p.Pir : null),
            asked: Front.Asked.Tests | Front.Asked.Witness, interfaces: made.Interfaces.Values);
        return Parse(answer);
    }

    static Checked Parse(Front.CheckResult answer) {
        Module module;
        try {
            module = Parser.Parse(answer.Pir);
        } catch (Refusal e) {
            var lines = answer.Pir.Split('\n');
            var line = System.Text.RegularExpressions.Regex.Match(e.Message, @"Line (\d+)");
            if (!line.Success) throw;
            var n = int.Parse(line.Groups[1].Value);
            throw new LawFailure($"{e.Message}\n{string.Join('\n', lines.Skip(Math.Max(0, n - 13)).Take(17))}");
        }
        if (answer.Evidence.Length == 0 && module.Functions.Any(f => f.Params.Any(p => p.Type.IsNumeric))) {
            throw new LawFailure($"the checker gave no range claims for {module.Name}. {answer.Stops}");
        }
        return new(module, answer.Stops, answer.Evidence);
    }

    const string Marker = "'hold'";
    const string Operand = "'read'";

    /// <summary>A complete module of formulas. Give the verifier the signatures of the calls supplied below.</summary>
    public static Pir.Interpreter Standalone(Front.CheckResult answer) {
        var own = Parse(answer);
        var code = own.Code;
        var supplied = code.Functions.SelectMany(f => Rewrite.All(f.Body)).OfType<Call>()
            .Where(c => c.Callee.Contains(Marker, StringComparison.Ordinal) || c.Callee.Contains(Operand, StringComparison.Ordinal))
            .DistinctBy(c => c.Callee)
            .Select(c => new External(c.Callee, Convention.Puck, "Witness", c.Callee, null, [.. c.Args.Select(a => a.Type)], [], false, Effect.Pure));
        Verifier.Verify(code with { Externals = [.. code.Externals, .. supplied] });
        return new WitnessPrograms(own).Watch(code, new StepWitness(), [], null);
    }

    StepWitness.Claim Read(string callee) {
        var at = callee.LastIndexOf(Marker, StringComparison.Ordinal);
        // Linked functions have the library name in front of the name in their module.
        var home = callee[(callee.LastIndexOf('.', at) + 1)..at];
        return new(modules[home].Value.Words, int.Parse(callee.AsSpan(at + Marker.Length)));
    }

    /// <summary>Closes an open entry on exactly the shapes drawn for it. Calls inside it carry their own shapes.</summary>
    public (Module Code, string Name) Entry(string home, string name, Seq<Pir.Shape> types) {
        _ = Function(home, name);
        var own = modules[home].Value;
        var root = Bodies.Ordered(own.Code, [name]);
        var all = new Dictionary<string, Module>(StringComparer.Ordinal) { [home] = root };
        void Import(Module m) {
            foreach (var e in m.Externals) {
                if (e.Convention != Convention.Puck || all.ContainsKey(e.Library) || !modules.TryGetValue(e.Library, out var found)) continue;
                all.Add(e.Library, found.Value.Code);
                Import(found.Value.Code);
            }
        }
        Import(root);
        if (all.Count > 1) root = Bodies.Ordered(Linker.Merge([.. all.Values]), [name]);
        if (types.Count > 0) {
            root = Closed.Made(root, asked: (name, types));
            name = Closed.Name(name, types);
        }
        return (Bodies.Ordered(Versions.Made(root), [name]), name);
    }

    Pir.Interpreter Watch(Module code, StepWitness w, byte[] memory, Func<ulong, int, int>? map) {
        // A recursive call can take the other arm of the same formula. The interpreter shares a frame
        // between regions, never between calls.
        var reads = new System.Runtime.CompilerServices.ConditionalWeakTable<object, Dictionary<int, BigInteger[]>>();
        BigInteger[][]? Supply(Call call, BigInteger[][] given, object frame) {
            if (call.Callee.Contains(Operand, StringComparison.Ordinal)) {
                reads.GetOrCreateValue(frame)[int.Parse(call.Callee.AsSpan(call.Callee.LastIndexOf('\'') + 1))] = given.Single();
                return [];
            }
            if (call.Callee.Contains(Marker, StringComparison.Ordinal)) {
                reads.TryGetValue(frame, out var saved);
                try {
                    claims.GetOrAdd(call.Callee, Read).Hold(w, given, saved);
                } catch (RangeWitness.Underclaim e) {
                    throw new RangeWitness.Underclaim($"in {call.Callee[..call.Callee.LastIndexOf(Marker, StringComparison.Ordinal)]}, {e.Message}");
                }
                return [];
            }
            if (!code.Functions.Any(f => f.Name == call.Callee)) throw new RangeWitness.Uncovered($"a call outside the program to {call.Callee}");
            return null;
        }
        return new Pir.Interpreter(code, memory) { Mapped = map, Supplied = Supply };
    }

    /// <summary>What <see cref="Entry"/> gave, over a memory whose addresses begin at 0.</summary>
    public Pir.Interpreter Over((Module Code, string Name) entry, StepWitness w, byte[] memory) => Watch(entry.Code, w, memory, null);

    /// <summary>The code of a function as the checker in Puck gave it.</summary>
    public Function Function(string home, string name) => modules[home].Value is var own && own.Code.Functions.FirstOrDefault(f => f.Name == name) is { } found ? found
        : throw new RangeWitness.Uncovered($"the checker in Puck stopped: {own.Stops.Split('\n').FirstOrDefault(l => l.StartsWith(name + "\t", StringComparison.Ordinal)) ?? own.Stops}");

    /// <summary>Runs one call, for as long as <paramref name="most"/> walks of the whole program take. A fault and a limit that is reached end it as <see cref="RangeWitness.Stopped"/>.</summary>
    public void Run((Module Code, string Name) entry, StepWitness w, BigInteger[][] args, (byte[] Memory, Func<ulong, int, int> Map) buffers, int most) {
        var (code, name) = entry;
        var interpreter = Watch(code, w, buffers.Memory, buffers.Map);
        interpreter.Steps = (long)most * code.Functions.Sum(f => Rewrite.All(f.Body).Count());
        try {
            interpreter.Call(name, args);
        } catch (InvalidOperationException) when (interpreter.Steps < 0) {
            throw new RangeWitness.Stopped("steps");
        } catch (Refusal e) when (e.Code == "fault") {
            throw new RangeWitness.Stopped("a fault");
        } catch (ArgumentOutOfRangeException) {
            // The map has every address of a buffer, and none of them is as low as those that reach the memory without it.
            throw new RangeWitness.Uncovered("an address that no buffer gave");
        } catch (NotSupportedException e) {
            throw new RangeWitness.Uncovered(e.Message);
        }
    }
}
