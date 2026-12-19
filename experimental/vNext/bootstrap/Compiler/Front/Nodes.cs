using System.Globalization;
using Puck.Formats;

namespace Puck.Compiler;

/// <summary>What a <c>node</c> declaration adds to its instances (spec/lang.md §7): the node half of spec/plan.md §2 and spec/budget.md §2.</summary>
public sealed class NodeSymbol {
    public PlanOs Os { get; set; }
    /// <summary>The instance whose module exports <c>run</c>, and that export's ordinal.</summary>
    public string Entry { get; set; } = "";
    public uint RunOrdinal { get; set; }
    public uint Worlds { get; set; }
    public uint Retiring { get; set; }
    public List<NodePool> Pools { get; } = [];
}

/// <summary>Checks a node as it checks a world: a node has no seats, ports or frame, and states its platform, entry, limits and pools.</summary>
public sealed partial class WorldChecker {
    /// <summary>The pools every node has (spec/budget.md §5), with a size a fix proposes. A node may declare more: the plan carries them as data.</summary>
    static readonly (string Name, string Size)[] Pools = [("code", "16 MiB"), ("gpu", "256 MiB"), ("scratch", "4 MiB"), ("staging", "32 MiB"), ("worlds", "64 MiB")];

    void Node() {
        var node = world.Node = new NodeSymbol();
        Platform(node);
        Rate();
        node.Worlds = Limit("worlds", "4", "the most worlds it runs at once");
        node.Retiring = Limit("retiring", "2", "the most plan generations it retires at once");
        Entry(node);
        foreach (var i in syntax.All(SyntaxKind.Instance)) {
            Within(i);
        }
        PoolSizes(node);
    }

    /// <summary>The one item of a kind, or null: a missing one is reported with the text that supplies it, a second refused.</summary>
    Syntax? Once(string code, SyntaxKind kind, string word, string missing, string text) {
        var all = syntax.All(kind).Where(s => kind != SyntaxKind.Limit || Checker.NameOf(s, 0) == word).ToList();
        foreach (var extra in all.Skip(1)) {
            Error("N003", extra.Span, $"a node has one '{word}', and this one already has it", Stand(extra.Span, ""));
        }
        if (all.Count == 0) {
            Error(code, syntax.Token(TokenKind.Name, 1)?.Span ?? syntax.Span, missing, Insert(syntax.Token(TokenKind.OpenBrace)?.End ?? End, $" {text}"));
            return null;
        }
        return all[0];
    }

    void Platform(NodeSymbol node) {
        const string What = "a node states its platform, os windows or os linux";
        if (Once("W009", SyntaxKind.Platform, "os", What, "os windows") is not { } s || s.Token(TokenKind.Name, 1) is not { } n) {
            return;
        }
        node.Os = s.TextOf(n) switch { "windows" => PlanOs.Windows, "linux" => PlanOs.Linux, _ => PlanOs.Any };
        if (node.Os == PlanOs.Any) {
            Error("W009", n.Span, $"'{s.TextOf(n)}' is no platform; {What}", Replace(n.Span, Nearest.To(s.TextOf(n), ["windows", "linux"]) ?? "windows"));
        }
    }

    uint Limit(string word, string some, string what) {
        if (Once("W011", SyntaxKind.Limit, word, $"a node states '{word}', {what}", $"{word} {some}") is not { } s || s.Token(TokenKind.Number) is not { } n) {
            return 0;
        }
        if (uint.TryParse(s.TextOf(n), NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count is >= 1 and <= 65536) {
            return count;
        }
        Error("W011", n.Span, $"'{word}' is {what}, a whole number from 1 to 65536", Replace(n.Span, some));
        return 0;
    }

    void Entry(NodeSymbol node) {
        const string Run = "run(host: Host, arena: ptr, boot: ptr) -> u32";
        if (modules.FirstOrDefault(m => Runs(m.Value) >= 0).Key is not { } able) {
            if (modules.Values.All(m => m is not null)) {
                Error("W010", syntax.Token(TokenKind.Name, 1)?.Span ?? syntax.Span, $"no module exports {Run}, which the stub calls (spec/abi.md §1), so this node has no entry", Stand(syntax.Span, ""));
            }
            return;
        }
        if (Once("W010", SyntaxKind.NodeEntry, "entry", $"a node names its entry, the instance whose module exports {Run}", $"entry {able}()") is not { } s || s.Child(SyntaxKind.Instance) is not { } i) {
            return;
        }
        Within(i);
        if (world.Instances.Count == 0 || modules.GetValueOrDefault(world.Instances[0].Module) is not { } face) {
            return;  // the instance was refused
        }
        var ordinal = Runs(face);
        if (ordinal < 0) {
            var name = world.Instances[0].Module;
            Error("W010", i.Span, $"'{name}' does not export {Run}, which the stub calls (spec/abi.md §1)", Replace(i.Span, $"{able}()"));
            return;
        }
        (node.Entry, node.RunOrdinal) = (world.Instances[0].Key, (uint)ordinal);
    }

    static readonly string RunSignature = Signature.Puck(AbiType.U32, AbiType.Ptr, AbiType.Ptr, AbiType.Ptr).Text;
    static int Runs(ModuleInterface? face) => face is null ? -1 : Enumerable.Range(0, face.Exports.Count).FirstOrDefault(k => face.Exports[k].Name == "run" && face.Exports[k].Signature.Text == RunSignature, -1);

    /// <summary>An instance in a node: its module's state in the node's arena. What only a world gives, seats and ticks, it has not.</summary>
    void Within(Syntax i) {
        var aliased = i.Token(TokenKind.Colon) is not null;
        if (Checker.NameOf(i, aliased ? 1 : 0) is { } module && modules.GetValueOrDefault(module) is { } face) {
            var needs = face.Inputs.Count > 0 ? $"takes the input '{face.Inputs[0].Name}'" : face.Exports.Any(e => e.Name == "tick") ? "has a tick" : null;
            if (needs is not null) {
                Error("W010", i.Span, $"'{module}' {needs}, which only a world gives; instance it in a world", Stand(i.Span, ""));
                return;
            }
        }
        Instance(i);
    }

    void PoolSizes(NodeSymbol node) {
        var all = string.Join(", ", Pools.Select(p => $"{p.Name} {p.Size}"));
        if (Once("W006", SyntaxKind.Budget, "budget", "a node declares its pools, which it reserves whole at start", $"budget {{ {all} }}") is not { } budget) {
            return;
        }
        world.BudgetSpan = budget.Span;
        foreach (var b in budget.All(SyntaxKind.BudgetItem)) {
            if (b.Token(TokenKind.Name) is not { } n || b.Token(TokenKind.Number) is not { } amount) {
                continue;
            }
            var name = b.TextOf(n);
            var absent = Pools.Select(p => p.Name).Where(p => budget.All(SyntaxKind.BudgetItem).All(x => Checker.NameOf(x, 0) != p));
            if (Pools.All(p => p.Name != name) && Nearest.To(name, absent) is { } near) {
                Error("W007", n.Span, $"the budget states no {near}, and '{name}' is near it", Replace(n.Span, near));
                continue;
            }
            if (Bytes(b, amount) is not { } bytes) {
                Error("W007", b.Span, $"{name} is a whole number of B, KiB, MiB or GiB", Replace(b.Span, $"{name} {Pools.FirstOrDefault(p => p.Name == name).Size ?? "1 MiB"}"));
                continue;
            }
            if (node.Pools.Any(p => p.Name == name)) {
                Error("N003", b.Span, $"a node has one pool '{name}', and this one already has it", Stand(b.Span, $"{name} 1 MiB"));
                continue;
            }
            node.Pools.Add(new NodePool(name, bytes));
        }
        var missing = Pools.Where(p => node.Pools.All(x => x.Name != p.Name)).ToList();
        if (missing.Count > 0 && !diagnostics.Any) {
            Error("W006", budget.Span, $"the budget states no {string.Join(", ", missing.Select(m => m.Name))}", Insert(budget.Token(TokenKind.OpenBrace)?.End ?? budget.Span.End,
                $" {string.Join(", ", missing.Select(m => $"{m.Name} {m.Size}"))}{(budget.All(SyntaxKind.BudgetItem).Any() ? "," : "")}"));
        }
        node.Pools.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
    }

    /// <summary>A memory amount as its source writes it, or null when it is none.</summary>
    static ulong? Bytes(Syntax b, Token amount) {
        ulong scale = (b.Token(TokenKind.Name, 1) is { } u ? b.TextOf(u) : "") switch {
            "B" => 1, "KiB" => 1 << 10, "MiB" => 1 << 20, "GiB" => 1 << 30, "" when b.TextOf(amount) == "0" => 1, _ => 0,
        };
        return scale != 0 && b.Token(TokenKind.At) is null && ulong.TryParse(b.TextOf(amount), NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count <= ulong.MaxValue / scale ? count * scale : null;
    }
}
