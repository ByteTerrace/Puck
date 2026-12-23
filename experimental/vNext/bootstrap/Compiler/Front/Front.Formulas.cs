using System.Numerics;
using System.Runtime.InteropServices;

namespace Puck.Compiler;

public static unsafe partial class Front {
    /// <summary><c>Wholes.Whole</c>, <c>Formulas.Range</c> and <c>Formulas.Node</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct WholeNumber { public uint At; public int Size; }
    [StructLayout(LayoutKind.Sequential)]
    struct Ends { public WholeNumber Low, High; public bool NotZero; }
    [StructLayout(LayoutKind.Sequential)]
    struct FormulaNode { public Form Op; public bool Constant, Folded; public uint Name, A, B; public int Lanes; public WholeNumber Over, Under; public Ends Range; }
    /// <summary>The start of <c>Front.Desk</c>, with that of its <c>Formulas.Desk</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct FormulaDesk { public Tree.Arena Arena; public Tree.View Nodes, Words; }

    /// <summary>The step and the bounds of <paramref name="f"/>, which has only its parts, and what is known of these (<see cref="Formula.Known"/>).</summary>
    internal static (Step Unit, StepRange Bounds, int Known) Finished(Formula f) => Desk.For(f).Finish();

    /// <summary>Lays formulas out for <c>src/compiler/checker/formulas.puck</c>. Each thread keeps one, with its memory.</summary>
    sealed class Desk {
        [ThreadStatic] static Desk? own;
        readonly List<object> names = [];
        FormulaDesk* at;
        FormulaNode* nodes;
        ulong* words;
        int count, used, room;

        public static Desk For(Formula f) {
            var desk = own ??= new();
            var need = Nodes(f);
            if (need > desk.room) {
                if (desk.room > 0) Close((nint)desk.at);
                desk.room = Math.Max(1024, (int)BitOperations.RoundUpToPowerOf2((uint)need));
                desk.at = (FormulaDesk*)((delegate* unmanaged<int, nint, nint>)(Entered("desk") != 0 ? Entered("desk") : throw Older("formulas.puck")))(desk.room, made.Value.System);
                if (desk.at == null) throw new InvalidOperationException("the system gave no memory to work formulas out in");
                desk.nodes = (FormulaNode*)desk.at->Nodes.At;
                desk.words = (ulong*)desk.at->Words.At;
            }
            (desk.count, desk.used) = (0, 0);
            desk.names.Clear();
            desk.Add(f);
            return desk;
        }

        static int Nodes(Formula f) => f.Folded is { } written ? Nodes(written) : 1 + f.Parts.Sum(Nodes) + (f.Op == Form.Vector ? f.Parts.Length : 0);

        /// <summary>Puts the nodes of <paramref name="f"/> behind those that are there, the second part before the first, and gives the place of the last.</summary>
        uint Add(Formula f) {
            var made = f.Folded ?? f;
            var node = new FormulaNode {
                Op = made.Op, Constant = f.Constant, Folded = f.Folded is not null, Lanes = f.Lanes, Over = Put(f.Unit.N), Under = Put(f.Unit.D),
                Range = new() { Low = Put(f.Bounds.Low), High = Put(f.Bounds.High), NotZero = f.Bounds.NotZero },
            };
            // What is a value of its own, a call or a choice, has a name that nothing else has.
            object? name = made.Op switch { Form.Number => (made.Unit, made.Bounds.Low), Form.Read => Formula.Reads(made) ?? new object(), Form.If => new object(), _ => null };
            if (name is not null) {
                if (!names.Contains(name)) names.Add(name);
                node.Name = (uint)names.IndexOf(name) + 1;
            }
            if (made.Parts.Length > 0) {
                node.B = node.A = Add(made.Parts[^1]);
                var lanes = made.Parts[^1].Lanes;
                for (var k = made.Parts.Length - 2; k >= 0; k--) {
                    node.A = Add(made.Parts[k]);
                    // More than two lanes are the first and the rest.
                    if (k > 0) node.B = Add(node with { Lanes = lanes += made.Parts[k].Lanes });
                }
            }
            return Add(node);
        }

        uint Add(FormulaNode node) {
            nodes[count] = node;
            return (uint)count++;
        }

        WholeNumber Put(BigInteger n) {
            var size = (int)((BigInteger.Abs(n).GetBitLength() + 63) / 64);
            BigInteger.Abs(n).TryWriteBytes(new Span<byte>(words + used, 8 * size), out var bytes, isUnsigned: true);
            new Span<byte>((byte*)(words + used) + bytes, 8 * size - bytes).Clear();
            used += size;
            return new() { At = (uint)(used - size), Size = n.Sign < 0 ? -size : size };
        }

        BigInteger Get(WholeNumber n) => new BigInteger(new ReadOnlySpan<byte>(words + n.At, 8 * Math.Abs(n.Size)), isUnsigned: true) * Math.Sign(n.Size);

        public (Step, StepRange, int) Finish() {
            var known = ((delegate* unmanaged<FormulaDesk*, int, int, long>)Entered("finish"))(at, count, used);
            if (known < 0) throw new InvalidOperationException($"a formula of {count} parts needs more than {room} have room for");
            ref var last = ref nodes[count - 1];
            var bounds = new StepRange(Get(last.Range.Low), Get(last.Range.High), last.Range.NotZero);
            return (new(Get(last.Over), Get(last.Under)), bounds.IsEmpty ? StepRange.Nothing : bounds, (int)known);
        }
    }
}
