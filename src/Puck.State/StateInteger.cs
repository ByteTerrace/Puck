using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;

namespace Puck.State;

/// <summary>A transform's whole-number argument: a literal the transform keeps, or a value its rule computes while it
/// runs (a local, a cell, an expression), read as a whole number on every firing.</summary>
/// <remarks>Its wire form is a number for a literal and the expression's program for a computed value, so a document
/// whose argument is a literal spells it as before.</remarks>
/// <param name="Literal">The literal, when <paramref name="Computed"/> is <see langword="null"/>.</param>
/// <param name="Computed">The expression the rule evaluates every firing, or <see langword="null"/> for a literal.</param>
[JsonConverter(typeof(StateIntegerJsonConverter))]
public readonly record struct StateInteger(long Literal, ExpressionProgram? Computed = null) {
    /// <summary>Gets a value indicating whether the value is computed while the rule runs.</summary>
    public bool IsComputed => (Computed is not null);

    /// <summary>Creates a literal argument.</summary>
    /// <param name="literal">The literal.</param>
    /// <returns>The argument.</returns>
    public static implicit operator StateInteger(long literal) => new(Literal: literal);
    /// <summary>Creates a literal argument.</summary>
    /// <param name="literal">The literal.</param>
    /// <returns>The argument.</returns>
    public static StateInteger FromInt64(long literal) => new(Literal: literal);
    /// <summary>Returns the argument a program spells: the literal a lone whole constant is, else the program computed.</summary>
    /// <param name="program">The program.</param>
    /// <returns>The argument.</returns>
    public static StateInteger Of(ExpressionProgram program) {
        ArgumentNullException.ThrowIfNull(argument: program);

        return ((program is { Instructions: [{ Payload: InstructionPayload.Constant constant }], Subprograms.Count: 0 } &&
            (decimal.Truncate(d: constant.Value) == constant.Value) && (constant.Value >= long.MinValue) && (constant.Value <= long.MaxValue))
            ? new StateInteger(Literal: ((long)constant.Value))
            : new StateInteger(Computed: program, Literal: 0L));
    }
    /// <inheritdoc/>
    public override string ToString() => ((Computed is { } computed)
        ? ExpressionSpelling.Print(program: computed)
        : Literal.ToString(provider: CultureInfo.InvariantCulture));
}
/// <summary>Reads and writes a <see cref="StateInteger"/>: a JSON number for a literal, the expression's program (the
/// form every world document carries a program in) for a computed value; infix text reads as the program it parses
/// to. A program that is one whole constant reads as that literal.</summary>
public sealed class StateIntegerJsonConverter : JsonConverter<StateInteger>, IJsonSchemaNodeConverter {
    /// <inheritdoc/>
    public JsonObject BuildSchema(Func<Type, JsonNode> exportType) {
        ArgumentNullException.ThrowIfNull(argument: exportType);

        return new() {
            ["anyOf"] = new JsonArray(
                new JsonObject { ["type"] = "integer" },
                new JsonObject { ["type"] = "string" },
                exportType(arg: typeof(ExpressionProgram))
            ),
        };
    }
    /// <inheritdoc/>
    public override StateInteger Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) {
        if (reader.TokenType == JsonTokenType.Number) {
            // A whole number may be spelled with a decimal point (2.0).
            if (reader.TryGetInt64(value: out var literal)) {
                return new StateInteger(Literal: literal);
            }

            return ((reader.TryGetDecimal(value: out var number) && (decimal.Truncate(d: number) == number) && (number >= long.MinValue) && (number <= long.MaxValue))
                ? new StateInteger(Literal: ((long)number))
                : throw new JsonException(message: "a whole-number argument is a whole number or an expression"));
        }
        // An expression arrives as its program, or as infix text (a `deal`'s count) that parses to the same program.
        if (reader.TokenType == JsonTokenType.String) {
            var text = reader.GetString()!;

            if (long.TryParse(s: text, style: NumberStyles.AllowLeadingSign, provider: CultureInfo.InvariantCulture, result: out var spelled)) {
                return new StateInteger(Literal: spelled);
            }

            return (ExpressionSpelling.TryParse(error: out var error, program: out var program, text: text)
                ? StateInteger.Of(program: program)
                : throw new JsonException(message: $"expression \"{text}\" {error}"));
        }
        if (reader.TokenType != JsonTokenType.StartObject) {
            throw new JsonException(message: "a whole-number argument is a whole number or an expression");
        }

        return StateInteger.Of(program: ExpressionProgramJsonConverter.FromNode(node: JsonNode.Parse(reader: ref reader)));
    }
    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, StateInteger value, JsonSerializerOptions options) {
        ArgumentNullException.ThrowIfNull(argument: writer);

        if (value.Computed is { } computed) {
            ExpressionProgramJsonConverter.ToNode(program: computed).WriteTo(writer: writer);
        } else {
            writer.WriteNumberValue(value: value.Literal);
        }
    }
}
