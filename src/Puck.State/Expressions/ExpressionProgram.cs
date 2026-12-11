using System.Text.Json.Serialization;
using Puck.Maths;

namespace Puck.State;

/// <summary>The one expression IR: a postfix program a world rule, decision, cartridge step, or flock
/// affinity evaluates. Each instruction either pushes a value or consumes preceding values; the compiler proves
/// stack shape and numeric kind before simulation begins.</summary>
/// <remarks>
/// <para>The <c>.puck</c> grammar and the infix spelling (<see cref="ExpressionSpelling"/>) are front ends that
/// parse to this shape; <c>puck.world.definition.v1</c> holds it and nothing else.
/// <c>puck.cartridge.v1</c> spells a program as infix text instead, through
/// <see cref="ExpressionSpellingJsonConverter"/>.</para>
/// </remarks>
/// <param name="Instructions">The postfix instructions, in evaluation order.</param>
[JsonConverter(typeof(ExpressionProgramJsonConverter))]
public sealed record ExpressionProgram(IReadOnlyList<Instruction> Instructions) {
    /// <summary>Gets the subprograms referenced by calls, folds, and lexical bindings. The compiler refuses cycles
    /// and caps the number of callable subprograms at <c>RuleCapacity.MaxSubprograms</c>.</summary>
    public IReadOnlyList<Subprogram> Subprograms { get; init; } = [];

    /// <summary>Returns whether this program or one of its bodies contains a lexical declaration or read.</summary>
    public bool HasLexicalInstructions() => Contains(Instructions) || Subprograms.Any(static body => Contains(body.Instructions));

    private static bool Contains(IReadOnlyList<Instruction> instructions) => instructions.Any(static instruction =>
        instruction?.Operation is ExpressionOp.Let or ExpressionOp.LetRead ||
        instruction?.Payload is InstructionPayload.Call { Bindings: not null } ||
        instruction?.Payload is InstructionPayload.State state && (Contains(state.Name) || Contains(state.Key)));

    private static bool Contains(StateChannelRef? reference) => reference?.Call?.Arguments.Any(static argument => argument switch {
        ChannelArgument.Expression expression => expression.Program.HasLexicalInstructions(),
        ChannelArgument.Zone zone => zone.Program.HasLexicalInstructions(),
        _ => false,
    }) == true;

    /// <inheritdoc/>
    public bool Equals(ExpressionProgram? other) => other is not null &&
        Instructions.SequenceEqual(other.Instructions) && Subprograms.SequenceEqual(other.Subprograms);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(SequenceHash.Of(Instructions), SequenceHash.Of(Subprograms));

    /// <summary>Parses an infix spelling.</summary>
    /// <param name="text">The spelling.</param>
    /// <returns>The program.</returns>
    /// <exception cref="FormatException">The spelling does not parse.</exception>
    public static ExpressionProgram Parse(string text) =>
        (ExpressionSpelling.TryParse(
            error: out var error,
            program: out var program,
            text: text
        )
            ? program
            : throw new FormatException(message: $"expression \"{text}\" {error}")
        );
}
/// <summary>One shared subprogram of an <see cref="ExpressionProgram"/>: a fold's per-member body, which the infix
/// parser emits, or a callable body the IR form declares under <c>subprograms</c> and reaches through
/// <see cref="ExpressionOp.Call"/>.</summary>
/// <remarks>An authored function reads its lazy parameters through <see cref="ExpressionOp.LetRead"/>.
/// A stack-operand call reads its operands through <see cref="ExpressionOp.Argument"/>. A fold reads the
/// member in flight through <see cref="ExpressionOp.Member"/>.</remarks>
/// <param name="Name">The authored name, for a refusal that quotes what the author wrote.</param>
/// <param name="Arity">How many operands a call consumes; zero for a fold body.</param>
/// <param name="Instructions">The postfix instructions, in evaluation order.</param>
public sealed record Subprogram(string Name, int Arity, IReadOnlyList<Instruction> Instructions) {
    /// <inheritdoc/>
    public bool Equals(Subprogram? other) => other is not null && Name == other.Name && Arity == other.Arity &&
        Instructions.SequenceEqual(other.Instructions);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Name, Arity, SequenceHash.Of(Instructions));
}
/// <summary>Converts an exact authored decimal literal into the Q48.16 fixed-point carrier a state cell holds — the
/// one conversion every constant, table value, and authored fixed literal crosses, so the rounding is decided in
/// exactly one place.</summary>
public static class NumericLiteral {
    /// <summary>Converts a decimal literal, throwing when it lies outside the Q48.16 range.</summary>
    /// <param name="value">The exact decimal literal.</param>
    /// <returns>The fixed-point value.</returns>
    /// <exception cref="OverflowException">The literal is outside the Q48.16 state range.</exception>
    public static FixedQ4816 ToFixed(decimal value) => (TryToFixed(
        result: out var result,
        value: value
    )
        ? result
        : throw new OverflowException(message: $"The exact decimal literal '{value.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)}' is outside the Q48.16 state range.")
    );
    /// <summary>Converts a decimal literal, refusing rather than throwing when it lies outside the Q48.16 range.</summary>
    /// <param name="value">The exact decimal literal.</param>
    /// <param name="result">The fixed-point value, when this method returns <see langword="true"/>.</param>
    /// <returns>Whether the literal is representable.</returns>
    public static bool TryToFixed(decimal value, out FixedQ4816 result) => FixedQ4816.TryParse(
        s: value.ToString(provider: System.Globalization.CultureInfo.InvariantCulture),
        provider: System.Globalization.CultureInfo.InvariantCulture,
        result: out result
    );
    /// <summary>Returns the literal of fewest decimal places that converts to <paramref name="value"/>: the inverse of
    /// <see cref="ToFixed"/>, so a value folded in Q48.16 is written back as short as an author would write it
    /// (0.0399932861328125 is <c>0.04</c>) and reads as the same bits.</summary>
    /// <param name="value">The fixed-point value.</param>
    /// <returns>The shortest literal; at most the exact expansion, which always converts back.</returns>
    public static decimal Shortest(FixedQ4816 value) {
        var exact = decimal.Parse(s: value.ToString(), provider: System.Globalization.CultureInfo.InvariantCulture);

        // A /2^16 fraction terminates within sixteen places, and rounding to nearest at five already lands within
        // half a step of the value, so the search ends early in practice and at the exact expansion at worst.
        for (var places = 0; (places < 16); places++) {
            var candidate = decimal.Round(d: exact, decimals: places, mode: MidpointRounding.ToEven);

            if (TryToFixed(result: out var read, value: candidate) && (read == value)) { return candidate; }
        }
        return exact;
    }
}
/// <summary>Where one instruction of an <see cref="ExpressionProgram"/> was authored, as
/// <see cref="ExpressionSpelling.TryCompileSyntax(ExpressionSpelling.SyntaxNode, out ExpressionProgram, out IReadOnlyList{InstructionOrigin}, out string)"/>
/// reports it for the instructions whose syntax carried an origin.</summary>
/// <param name="Subprogram">The index of the subprogram holding the instruction, or -1 for the program's own
/// instructions.</param>
/// <param name="Instruction">The instruction's index within its list.</param>
/// <param name="Origin">The origin the authored syntax carried, as the source language that built it describes the
/// place.</param>
public readonly record struct InstructionOrigin(int Subprogram, int Instruction, object Origin);
