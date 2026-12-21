using System.Globalization;
using Puck.Formats;

namespace Puck.Compiler;

/// <summary>Metadata added by a <c>node</c> declaration (<c>spec/lang.md §7</c>, <c>spec/plan.md §2</c>, <c>spec/budget.md §2</c>).</summary>
public sealed class NodeSymbol {
    public PlanOs Os { get; set; }
    /// <summary>Instance key whose module exports <c>run</c>.</summary>
    public string Entry { get; set; } = "";
    /// <summary>Export ordinal of <c>run</c> in the entry module.</summary>
    public uint RunOrdinal { get; set; }
    public uint Worlds { get; set; }
    public uint Retiring { get; set; }
    public List<NodePool> Pools { get; } = [];
}

/// <summary>Validates <c>node</c> declarations (platform, entry point, limits, and memory pools).</summary>
public sealed partial class WorldChecker {
    /// <summary>Standard pools required by every node (<c>spec/budget.md §5</c>) with placeholder sizes. Nodes may declare additional pools.</summary>
    static readonly (string Name, string Size)[] Pools = [("code", "16 MiB"), ("gpu", "256 MiB"), ("scratch", "4 MiB"), ("staging", "32 MiB"), ("worlds", "64 MiB")];

    void Node() {
        var node = world.Node = new NodeSymbol();
        Platform(node);
        Rate();
        node.Worlds = Limit("worlds", "4", "maximum concurrent worlds");
        node.Retiring = Limit("retiring", "2", "maximum retiring plan generations");
        Entry(node);
        foreach (var i in syntax.All(SyntaxKind.Instance)) {
            Within(i);
        }
        PoolSizes(node);
    }

    /// <summary>Returns the first matching declaration or null, reporting duplicates or absence.</summary>
    Syntax? Once(string code, SyntaxKind kind, string word, string missing, string text) {
        var all = syntax.All(kind).Where(s => kind != SyntaxKind.Limit || Checker.NameOf(s, 0) == word).ToList();
        foreach (var extra in all.Skip(1)) {
            Error("N003", extra.Span, new($"Duplicate `{word}` declaration in node") { Places = [(all[0].Span, $"first `{word}` declared here")], Help = $"Keep only one `{word}` declaration." }, Stand(extra.Span, ""));
        }
        if (all.Count == 0) {
            Error(code, syntax.Token(TokenKind.Name, 1)?.Span ?? syntax.Span, new(missing) { Help = $"Add `{word}` to this node, such as `{text}`." }, Stand(Span.At(syntax.Token(TokenKind.OpenBrace)?.End ?? End), $" {text}"));
            return null;
        }
        return all[0];
    }

    void Platform(NodeSymbol node) {
        const string What = "Missing `os` declaration in node";
        if (Once("W009", SyntaxKind.Platform, "os", What, "os windows") is not { } s || s.Token(TokenKind.Name, 1) is not { } n) {
            return;
        }
        node.Os = s.TextOf(n) switch { "windows" => PlanOs.Windows, "linux" => PlanOs.Linux, _ => PlanOs.Any };
        if (node.Os == PlanOs.Any) {
            Error("W009", n.Span, new($"Unknown platform `{s.TextOf(n)}`") { Help = Nearest.To(s.TextOf(n), ["windows", "linux"]) is { } near ? $"Did you mean `{near}`? Use `os windows` or `os linux`." : "Use `os windows` or `os linux`." }, Nearest.To(s.TextOf(n), ["windows", "linux"]) is { } guess ? Replace(n.Span, guess) : Stand(n.Span, "windows"));
        }
    }

    uint Limit(string word, string some, string what) {
        if (Once("W011", SyntaxKind.Limit, word, $"Missing `{word}` declaration ({what})", $"{word} {some}") is not { } s || s.Token(TokenKind.Number) is not { } n) {
            return 0;
        }
        if (uint.TryParse(s.TextOf(n), NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count is >= 1 and <= 65536) {
            return count;
        }
        Error("W011", n.Span, new($"Invalid `{word}` limit ({what})") { Note = "The limit must be an integer in `1..=65536`.", Help = $"Use an integer in `1..=65536`, such as `{some}`." }, Stand(n.Span, some));
        return 0;
    }

    void Entry(NodeSymbol node) {
        const string Run = "run(host: Host, arena: ptr, boot: ptr) -> u32";
        if (modules.FirstOrDefault(m => Runs(m.Value) >= 0).Key is not { } able) {
            if (modules.Values.All(m => m is not null)) {
                Error("W010", syntax.Token(TokenKind.Name, 1)?.Span ?? syntax.Span, new("Node has no module exporting a valid `run` entry") { Note = $"The launcher invokes `{Run}` at startup (`spec/abi.md §1`).", Help = $"Include a module exporting `{Run}`." }, Stand(syntax.Span, ""));
            }
            return;
        }
        if (Once("W010", SyntaxKind.NodeEntry, "entry", $"Missing `entry` instance exporting `{Run}`", $"entry {able}()") is not { } s || s.Child(SyntaxKind.Instance) is not { } i) {
            return;
        }
        Within(i);
        if (world.Instances.Count == 0 || modules.GetValueOrDefault(world.Instances[0].Module) is not { } face) {
            return;  // Instance failed validation.
        }
        var ordinal = Runs(face);
        if (ordinal < 0) {
            var name = world.Instances[0].Module;
            Error("W010", i.Span, new($"Entry module `{name}` must export `{Run}`") { Note = "The launcher invokes this function at startup (`spec/abi.md §1`).", Help = $"Use an entry module that exports `{Run}`, such as `{able}()`." }, Replace(i.Span, $"{able}()"));
            return;
        }
        (node.Entry, node.RunOrdinal) = (world.Instances[0].Key, (uint)ordinal);
    }

    static readonly string RunSignature = Signature.Puck(Kind.U32, Kind.Ptr, Kind.Ptr, Kind.Ptr).Text;
    static int Runs(ModuleInterface? face) => face is null ? -1 : Enumerable.Range(0, face.Exports.Count).FirstOrDefault(k => face.Exports[k].Name == "run" && face.Exports[k].Signature.Text == RunSignature, -1);

    /// <summary>Checks a node instance. Its state lives in the node arena, but inputs and ticks require a world.</summary>
    void Within(Syntax i) {
        var aliased = i.Token(TokenKind.Colon) is not null;
        if (Checker.NameOf(i, aliased ? 1 : 0) is { } module && modules.GetValueOrDefault(module) is { } face) {
            var needs = face.Inputs.Count > 0 ? $"declares input `{face.Inputs[0].Name}`" : face.Exports.Any(e => e.Name == "tick") ? "defines a `tick` block" : null;
            if (needs is not null) {
                Error("W010", i.Span, new($"Module `{module}` {needs}, which only a world provides") { Help = "Instantiate this module in a `world` instead of a `node`." }, Stand(i.Span, ""));
                return;
            }
        }
        Instance(i);
    }

    void PoolSizes(NodeSymbol node) {
        var all = string.Join(", ", Pools.Select(p => $"{p.Name} {p.Size}"));
        if (Once("W006", SyntaxKind.Budget, "budget", "Missing `budget` declaration for node memory pools", $"budget {{ {all} }}") is not { } budget) {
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
                Error("W007", n.Span, new($"Node budget declares `{name}` but lacks required pool `{near}`") { Help = $"Rename `{name}` if misspelled, or add `{near}` separately." }, Replace(n.Span, near));
                continue;
            }
            if (Bytes(b, amount) is not { } bytes) {
                Error("W007", b.Span, new($"Invalid `{name}` pool size") { Help = "Use `0` or an integer in `B`, `KiB`, `MiB`, or `GiB` that fits in `u64` bytes." }, Stand(b.Span, $"{name} {Pools.FirstOrDefault(p => p.Name == name).Size ?? "1 MiB"}"));
                continue;
            }
            if (node.Pools.Any(p => p.Name == name)) {
                Error("N003", b.Span, new($"Duplicate pool `{name}` in node budget") { Help = $"Keep only one `{name}` pool entry." }, Stand(b.Span, $"{name} 1 MiB"));
                continue;
            }
            node.Pools.Add(new NodePool(name, bytes));
        }
        var missing = Pools.Where(p => node.Pools.All(x => x.Name != p.Name)).ToList();
        if (missing.Count > 0 && !Told(budget.Span)) {
            Error("W006", budget.Span, new($"Missing {(missing.Count == 1 ? "pool" : "pools")} {string.Join(", ", missing.Select(m => $"`{m.Name}`"))} in node budget") { Help = $"Add {string.Join(", ", missing.Select(m => $"`{m.Name} {m.Size}`"))} to the `budget` block." }, Stand(Span.At(budget.Token(TokenKind.OpenBrace)?.End ?? budget.Span.End),
                $" {string.Join(", ", missing.Select(m => $"{m.Name} {m.Size}"))}{(budget.All(SyntaxKind.BudgetItem).Any() ? "," : "")}"));
        }
        node.Pools.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
    }

    /// <summary>Returns the size in bytes or null on invalid input or overflow. Only <c>0</c> may omit the unit.</summary>
    static ulong? Bytes(Syntax b, Token amount) {
        ulong scale = (b.Token(TokenKind.Name, 1) is { } u ? b.TextOf(u) : "") switch {
            "B" => 1, "KiB" => 1 << 10, "MiB" => 1 << 20, "GiB" => 1 << 30, "" when b.TextOf(amount) == "0" => 1, _ => 0,
        };
        return scale != 0 && b.Token(TokenKind.At) is null && ulong.TryParse(b.TextOf(amount), NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count <= ulong.MaxValue / scale ? count * scale : null;
    }
}
