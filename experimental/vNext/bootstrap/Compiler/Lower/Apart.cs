using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Whether the steps of a loop can run in any order.</summary>
public abstract record Apart {
    /// <summary>
    /// Each step touches only memory that no other step writes, once the buffers of each <paramref name="Unless"/> are seen not to overlap. A carried value that is not in
    /// <paramref name="Sums"/> or a counter stays as it was until a step leaves the loop.
    /// </summary>
    /// <param name="Writes">The buffers that the steps write.</param>
    /// <param name="Leaves">Whether a step may leave the loop early.</param>
    public sealed record Free(IReadOnlyList<Gathered> Sums, IReadOnlyList<Meeting> Unless, IReadOnlyList<Value> Writes, bool Leaves) : Apart;
    /// <summary>Two steps can depend on each other, which <paramref name="Because"/> shows and <paramref name="Why"/> says.</summary>
    public sealed record Not(Instr Because, string Why) : Apart;
}

/// <summary>A carried value that each step only adds to, in any order. The claims of <paramref name="Through"/> that nothing overflows do not hold for a part of the sum.</summary>
public sealed record Gathered(int Carry, Arith Op, IReadOnlyList<Instr> Through);

/// <summary>Two accesses whose steps are free of each other if the memory that all steps of one touch does not overlap what all steps of the other touch.</summary>
public sealed record Meeting(Meeting.Side A, Meeting.Side B) {
    /// <summary>What step <c>i</c> touches: <paramref name="Length"/> bytes at <c>Start + i * Step</c>.</summary>
    public readonly record struct Side(Value Start, long Step, long Length);
}
