using Puck.Abstractions.Compilation;
using System.Runtime.InteropServices;

namespace Puck.State.Rules;

// An interning table lives for one compile context. Only its graph nodes escape compilation.
internal sealed class ProgramGraph {
    private readonly StructuralInterner<Node> m_nodes = new();
    private readonly Dictionary<object, uint> m_identities = new();
    private readonly Dictionary<CellIdentity, uint> m_cells = new();
    private readonly Dictionary<(int Ordinal, CellKind Kind, CompiledProgram? Source), uint> m_locals = new();
    private uint m_lastIdentity;

    private readonly record struct CellIdentity(int Row, CellKey Key, CompiledCellRef? KeyFrom, LiveRow? RowFrom,
        CellKind Kind, bool UnheldAbsent, bool Positional);
    private readonly ref struct NodeSource(CompiledExpressionToken token, ReadOnlySpan<Node> inputs) {
        private readonly CompiledExpressionToken m_token = token;
        private readonly ReadOnlySpan<Node> m_inputs = inputs;
        internal Node Make(UInt128 key) => new(m_token, m_inputs.ToArray(), key);
    }

    internal CompiledProgram Intern(ReadOnlySpan<CompiledExpressionToken> tokens, CellKind carrier, CellKind? result) {
        var roots = Read(tokens, this, carrier, result);
        return roots.Length == 1 ? roots[0].Program : new CompiledProgram(roots);
    }

    [ThreadStatic] private static List<Node>? NodeStack;

    internal static Node[] Read(ReadOnlySpan<CompiledExpressionToken> tokens, ProgramGraph? graph = null,
        CellKind carrier = default, CellKind? result = null) {
        var stack = NodeStack ?? new List<Node>();
        NodeStack = null;
        try {
            return Read(tokens, graph, carrier, result, stack);
        } finally {
            stack.Clear();
            NodeStack = stack;
        }
    }

    private static Node[] Read(ReadOnlySpan<CompiledExpressionToken> tokens, ProgramGraph? graph,
        CellKind carrier, CellKind? result, List<Node> stack) {
        for (var index = 0; index < tokens.Length; index++) {
            var token = tokens[index];
            var count = token.Step switch {
                ExpressionStep.Constant or ExpressionStep.Argument or ExpressionStep.Member or ExpressionStep.Read or
                    ExpressionStep.Let or ExpressionStep.LetRead or ExpressionStep.NotBody or ExpressionStep.Fold => 0,
                ExpressionStep.And or ExpressionStep.Or or ExpressionStep.Coalesce or ExpressionStep.Select
                    when token.Call is null => 0,
                _ => token.Consumes,
            };
            var start = stack.Count - count;
            if (start < 0) {
                throw new InvalidOperationException("A compiled program consumes more values than precede the token.");
            }
            var inputs = CollectionsMarshal.AsSpan(stack)[start..];
            var node = graph is null
                ? new Node(token, inputs.ToArray())
                : graph.Intern(token, inputs, carrier, index == tokens.Length - 1 ? result : null);
            stack.RemoveRange(start, count);
            stack.Add(node);
        }
        return stack.ToArray();
    }

    private Node Intern(CompiledExpressionToken token, ReadOnlySpan<Node> inputs, CellKind carrier, CellKind? result) {
        Span<UInt128> children = stackalloc UInt128[inputs.Length];
        for (var index = 0; index < inputs.Length; index++) {
            children[index] = inputs[index].Key;
        }

        var call = token.Call;
        var fold = token.Fold;
        Span<uint> words = stackalloc uint[15] {
            (uint)token.Constant, (uint)((ulong)token.Constant >> 32),
            OperandIdentity(token.Operand), Identity(token.Board),
            Identity(call?.Body), Identity(call?.Alternative), Identity(call?.Name),
            (uint)(call?.Steps ?? 0), (uint)((ulong)(call?.Steps ?? 0) >> 32),
            Identity(fold?.Body), (uint)(fold?.RowOrdinal ?? 0), (uint)(fold?.MemberKind ?? default),
            (uint)(fold?.Cells ?? 0), (uint)((ulong)(fold?.Cells ?? 0) >> 32), Identity(fold?.Describe),
        };
        // A let's inventory follows from its scope body, which carries each typed initializer at its reads.
        var type = (uint)carrier | (((uint)token.CarrierKind.GetValueOrDefault() + 1U) << 8);
        if (token.CarrierKind is null) { type &= 0xff; }
        if (result is { } kind) { type |= ((uint)kind + 1U) << 16; }
        var key = StructuralKey.Of((uint)token.Operation, type,
            (uint)token.Consumes | (token.PreservesAbsence ? 0x80000000U : 0U) |
            (call is CompiledLet { Parameters: not null } ? 0x40000000U : 0U) |
            (call is CompiledLet { ConsumesAbsence: true } ? 0x20000000U : 0U), words, children);
        return m_nodes.Intern(key, new NodeSource(token, inputs), static (id, source) => source.Make(id));
    }

    private uint Identity(object? value) {
        return value is null ? 0 : Identity(m_identities, value);
    }
    private uint Identity<T>(Dictionary<T, uint> identities, T value) where T : notnull {
        ref var id = ref CollectionsMarshal.GetValueRefOrAddDefault(identities, value, out var found);
        if (!found) { id = ++m_lastIdentity; }
        return id;
    }

    // Built-in cells have an exact address. Host operands keep their own identity unless their type supplies equality.
    private uint OperandIdentity(IRuleOperand? operand) => operand switch {
        StateCellOperand cell => Identity(m_cells, new CellIdentity(cell.RowOrdinal, cell.Key, cell.KeyFrom, cell.RowFrom,
            cell.ValueKind, cell.UnheldAbsent, cell.ReadsByPosition)),
        LocalOperand local => Identity(m_locals, (local.Ordinal, local.ValueKind, local.Source?.Expression)),
        _ => Identity(operand),
    };

    internal static PostfixWalk Postfix(Node[] roots, Func<Node, bool>? descend = null, bool openLexical = false) =>
        new(roots, descend, openLexical);

    // Walks can nest while a call or lexical body is compiled. Each borrows a
    // separate stack until the foreach exits, including early returns.
    internal readonly struct PostfixWalk(Node[] roots, Func<Node, bool>? descend, bool openLexical) {
        private static readonly Puck.Abstractions.Collections.SharedPool<Stack<(Node Node, bool Exit)>> Pending = new(static () => new());

        public Enumerator GetEnumerator() => new(roots, descend, openLexical);

        internal struct Enumerator : IDisposable {
            private readonly Stack<(Node Node, bool Exit)> m_pending;
            private readonly Func<Node, bool>? m_descend;
            private readonly bool m_openLexical;
            public Node Current { get; private set; }

            internal Enumerator(Node[] roots, Func<Node, bool>? descend, bool openLexical) {
                m_pending = Pending.Rent();
                m_descend = descend;
                m_openLexical = openLexical;
                Current = null!;
                Push(roots);
            }

            private readonly void Push(Node[] inputs) {
                for (var index = inputs.Length - 1; index >= 0; index--) { m_pending.Push((inputs[index], false)); }
            }

            public bool MoveNext() {
                while (m_pending.TryPop(out var item)) {
                    var node = m_openLexical ? item.Node.OpenLexical() : item.Node;
                    if (item.Exit || node.Inputs.Length == 0 || m_descend?.Invoke(node) == false) {
                        Current = node;
                        return true;
                    }
                    m_pending.Push((node, true));
                    Push(node.Inputs);
                }
                return false;
            }

            public readonly void Dispose() {
                m_pending.Clear();
                Pending.Return(m_pending);
            }
        }
    }

    internal sealed class Node(CompiledExpressionToken token, Node[] inputs, UInt128 key = default) {
        private CompiledProgram? m_program;
        internal CompiledExpressionToken Token { get; } = token;
        internal Node[] Inputs { get; } = inputs;
        internal UInt128 Key { get; } = key;
        internal int Length { get; } = 1 + inputs.Sum(static node => node.Length);
        internal bool HasLexicalRead { get; } = token.Step == ExpressionStep.LetRead ||
            inputs.Any(static node => node.HasLexicalRead) ||
            token.Call?.Body.Nodes.Any(static node => node.HasLexicalRead) == true ||
            token.Call?.Alternative?.Nodes.Any(static node => node.HasLexicalRead) == true ||
            token.Fold?.Body.Nodes.Any(static node => node.HasLexicalRead) == true ||
            (token.Operand as IWordFoldOperand)?.WordProgram?.Nodes.Any(static node => node.HasLexicalRead) == true;
        internal bool CanReuse { get; } = (token.Step is ExpressionStep.Read
            ? token.Operand is StateCellOperand or LocalOperand or TickOperand
            : (token.Step is ExpressionStep.Constant or ExpressionStep.Argument or ExpressionStep.Member
                or ExpressionStep.Binary or ExpressionStep.Unary or ExpressionStep.Function or ExpressionStep.Clamp
                or ExpressionStep.BitField or ExpressionStep.BitInsert or ExpressionStep.IsAbsent)
                || (token.Step == ExpressionStep.ReadAddressed && token.Operand is StateCellOperand {
                    KeyFrom: null or { Custom: null }, RowFrom: null or { Index.Custom: null } }))
            && inputs.All(static input => input.CanReuse);
        // A read that looks its cell up through the key table costs more than reading back its stored answer, so a
        // repeated one is reused however short its subtree (ProgramReuse.Plan).
        internal bool ProbesKey { get; } = token.Operand is StateCellOperand { AddressLookups: >= 2 };
        internal CompiledProgram Program {
            get {
                if (Volatile.Read(ref m_program) is { } held) { return held; }
                var built = new CompiledProgram([this]);
                return Interlocked.CompareExchange(ref m_program, built, null) ?? built;
            }
        }

        // Analyses of strict arithmetic read through the declaration and its typed initializer.
        internal Node OpenLexical() {
            var node = this;
            while (node.Token is { Operation: ExpressionOp.Let or ExpressionOp.LetRead, Call: { } lexical } &&
                lexical.Body.Nodes is [var body]) {
                node = body;
            }
            return node;
        }
    }
}
