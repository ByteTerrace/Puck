using Puck.Compiler.X64;
using Puck.Pir;

namespace Puck.Laws;

// Checks that 4-word `u64` carry chains (`add.carry` and `sub.borrow` with single-use inputs) emit no
// register-to-register moves between the first and last chain instructions (`Allocator.Hint`).
public static class CarryLaws {
    public static void Chains() {
        var said = new List<string>();
        foreach (var (name, op, first, last) in new[] { ("added", "add.carry", (byte)0x01, (byte)0x11), ("subtracted", "sub.borrow", (byte)0x29, (byte)0x19) }) {
            var text = "module chain\n" +
                "fn @f(%a0: u64, %a1: u64, %a2: u64, %a3: u64, %b0: u64, %b1: u64, %b2: u64, %b3: u64) -> (u64) effect node {\n" +
                "  %no = const bool false\n" +
                $"  %s0, %c0 = {op} %a0, %b0, %no\n  %s1, %c1 = {op} %a1, %b1, %c0\n  %s2, %c2 = {op} %a2, %b2, %c1\n  %s3, %c3 = {op} %a3, %b3, %c2\n" +
                "  %t0 = xor %s0, %s1\n  %t1 = xor %s2, %s3\n  %t = xor %t0, %t1\n  return %t\n}\n";
            var code = Linker.Compile(Parser.Parse(text), ["f"], false);
            var at = code.Function("f");
            var all = new List<Instruction>();
            for (var p = at.Offset; p < at.Offset + at.Size; p = all[^1].Next) all.Add(Instruction.Read(code.Text, p));
            // add or sub: 01/03, 29/2B; adc or sbb: 11/13, 19/1B (Intel SDM vol. 2), register forms.
            bool Is(Instruction i, byte opcode) => i.Map == 0 && (i.Opcode == opcode || i.Opcode == opcode + 2);
            var from = all.FindIndex(i => Is(i, first));
            var to = all.FindLastIndex(i => Is(i, last));
            Assert.True(from >= 0 && to > from && all.Count(i => Is(i, last)) == 3, $"4 {name} words did not compile to 1 {(first == 0x01 ? "add" : "sub")} and 3 {(first == 0x01 ? "adc" : "sbb")} instructions");
            var moves = all[from..to].Count(i => i.Map == 0 && i.Opcode is 0x89 or 0x8B && !i.Memory);
            Assert.True(moves == 0, $"4 {name} words emitted {moves} register moves between chain instructions");
            said.Add(name);
        }
        Console.WriteLine($"x86/carries: 4-word `u64` carry chains ({string.Join(" and ", said)}) emit no inter-link moves");
    }
}
