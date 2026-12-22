namespace Puck.Compiler.X64;

/// <summary>Prints an instruction in Intel syntax and says how many bytes of a number it holds, by <c>src/compiler/listing.puck</c>.</summary>
public static class Listing {
    /// <summary>
    /// The bytes of the number that <paramref name="i"/> holds as an operand: those of its operation for a number that is taken as it is,
    /// 1 for a count or a choice of one byte, and 0 for an instruction without one. A jump's target and an address are no numbers.
    /// </summary>
    public static int Immediate(Instruction i) => Front.Listed(i, [], 0, "").Bytes;

    /// <summary>Returns whether <paramref name="i"/> has a name.</summary>
    public static bool Knows(Instruction i) => Front.Listed(i, [], 0, "").Known;

    /// <summary>
    /// Prints <paramref name="i"/>, read from <paramref name="code"/>, where the offset <paramref name="origin"/> is shown as 0. <paramref name="named"/> is the
    /// name of what a field inside the instruction refers to, if it has one. An instruction without a name prints as its bytes.
    /// </summary>
    public static string Text(Instruction i, ReadOnlySpan<byte> code, int origin = 0, string? named = null) => Front.Listed(i, code, origin, named ?? "").Text;
}
