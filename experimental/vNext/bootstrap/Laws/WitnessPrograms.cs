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

    static Checked Check(Compiled made, ModuleProduct m) {
        using var tree = Both.Only(m.Source!, m.Name);
        ModuleInterface[] others = [.. made.Modules.Values.Where(o => o.Name != m.Name).Select(o => o.Interface)];
        var answer = Front.Checked(tree, others, names => Bodies.Lent(names, other => made.Modules.GetValueOrDefault(other) is { Travels: true } p ? p.Pir : null),
            asked: Front.Asked.Tests | Front.Asked.Witness, interfaces: made.Interfaces.Values);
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
            throw new LawFailure($"the checker gave no range claims for {m.Name}. {answer.Stops}");
        }
        return new(module, answer.Stops, answer.Evidence);
    }

    const string Marker = "'hold'";

    StepWitness.Claim Read(string callee) {
        var at = callee.LastIndexOf(Marker, StringComparison.Ordinal);
        // Linked functions have the library name in front of the name in their module.
        var home = callee[(callee.LastIndexOf('.', at) + 1)..at];
        return new(modules[home].Value.Words, int.Parse(callee.AsSpan(at + Marker.Length)));
    }

    /// <summary>Closes an open entry on exactly the shapes drawn for it. Calls inside it carry their own shapes.</summary>
    public (Module Code, string Name) Entry(string home, string name, Seq<Pir.Shape> types) {
        var own = modules[home].Value;
        if (!own.Code.Functions.Any(f => f.Name == name)) {
            throw new RangeWitness.Uncovered($"the checker in Puck stopped: {own.Stops.Split('\n').FirstOrDefault(l => l.StartsWith(name + "\t", StringComparison.Ordinal)) ?? own.Stops}");
        }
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

    public void Run((Module Code, string Name) entry, StepWitness w, BigInteger[][] args, (byte[] Memory, Func<ulong, int, int> Map) buffers, int? stopped) {
        var (code, name) = entry;
        // A recursive call can take the other arm of the same formula. The interpreter shares a frame
        // between regions, never between calls.
        var reads = new System.Runtime.CompilerServices.ConditionalWeakTable<object, Dictionary<int, BigInteger[]>>();
        BigInteger[][]? Supply(Call call, BigInteger[][] given, object frame) {
            if (call.Callee.Contains("'read'", StringComparison.Ordinal)) {
                reads.GetOrCreateValue(frame)[int.Parse(call.Callee.AsSpan(call.Callee.LastIndexOf('\'') + 1))] = given.Single();
                return [];
            }
            if (call.Callee.Contains(Marker, StringComparison.Ordinal)) {
                reads.TryGetValue(frame, out var saved);
                claims.GetOrAdd(call.Callee, Read).Hold(w, given, saved);
                return [];
            }
            if (!code.Functions.Any(f => f.Name == call.Callee)) throw new RangeWitness.Uncovered($"a call outside the program to {call.Callee}");
            return null;
        }
        var interpreter = new Pir.Interpreter(code, buffers.Memory) {
            Mapped = buffers.Map, Supplied = Supply,
            // Only a draw that the tree could not finish may stop at a budget. Even a single operator of a
            // wide formula can take many steps. Allow a walk of the whole body for each source expression.
            Steps = stopped is { } most ? (long)most * code.Functions.Sum(f => Rewrite.All(f.Body).Count()) : long.MaxValue,
        };
        try {
            interpreter.Call(name, args);
        } catch (InvalidOperationException) when (interpreter.Steps < 0 && stopped is not null) {
        } catch (Refusal e) when (stopped is not null && e.Code == "fault") {
        }
    }
}
