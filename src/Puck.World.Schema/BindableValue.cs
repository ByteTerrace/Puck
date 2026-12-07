using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;
using Puck.Assets.Documents;
using Puck.Maths;

namespace Puck.World;

/// <summary>
/// One parsed <c>state.&lt;row&gt;[.&lt;key&gt;][.$target]</c> binding — the state arm of the grammar every bindable
/// document token speaks (<see cref="BindableColor"/>, <see cref="BindableScalar"/>, <see cref="WorldColor"/>, a HUD
/// element's binding). <see cref="TryParse"/> is the one parse of that arm; a bindable stores its parsed binding
/// rather than re-parsing it on every read.
/// </summary>
/// <param name="Row">The bound row's name.</param>
/// <param name="Key">The bound cell key, or <see langword="null"/> for the row's own slot cell.</param>
/// <param name="Target">Whether the token carried the trailing <c>.$target</c> facet: a read of the cell's stored
/// truth rather than its eased value, which differ only while a cell carrying an easing trait is still moving.</param>
public readonly record struct StateBinding(string Row, string? Key, bool Target) {
    /// <summary>The cell-key token a presentation state reference spells a body's own index with:
    /// <c>state.&lt;row&gt;.$body</c> reads the cell keyed by the reading body's 0-based index. The token is the whole
    /// key, never a substring of one.</summary>
    public const string BodyKey = "$body";

    /// <summary>Resolves a reference's cell key against the body reading it: a key that is exactly
    /// <see cref="BodyKey"/> is the token and names the body's decimal index; any other key, including one that merely
    /// contains the token's text, names the cell spelled that way.</summary>
    /// <param name="key">The parsed key, or <see langword="null"/> for the slot cell.</param>
    /// <param name="bodyIndex">The reading body's 0-based index, or negative for no body.</param>
    /// <param name="resolved">The key to read.</param>
    /// <returns><see langword="false"/> when the key is the token but no body is reading.</returns>
    public static bool TryResolveBodyKey(string? key, int bodyIndex, out string? resolved) {
        resolved = key;

        if (!string.Equals(
            a: key,
            b: BodyKey,
            comparisonType: StringComparison.Ordinal
        )) {
            return true;
        }

        if (bodyIndex < 0) {
            return false;
        }

        resolved = ((bodyIndex < BodyKeys.Length) ? BodyKeys[bodyIndex] : bodyIndex.ToString(provider: CultureInfo.InvariantCulture));

        return true;
    }

    // The keys of the bodies a world most often has, spelled once: a presentation binding resolves one every frame.
    private static readonly string[] BodyKeys = [.. Enumerable.Range(start: 0, count: 1024).Select(selector: static index => index.ToString(provider: CultureInfo.InvariantCulture))];
    /// <summary>Parses the state arm of the binding grammar: <c>state.&lt;row&gt;</c> (the row's slot cell) or
    /// <c>state.&lt;row&gt;.&lt;key&gt;</c>, either with an optional trailing <c>.$target</c>. Any other token —
    /// including a literal — is not a state binding. <c>state.bodyState.&lt;slot&gt;</c> reads the reading body's own
    /// action-state slot, as <c>bodyState($body, slot)</c> does in an expression: the slot's
    /// <see cref="WorldBodyStateReads.RowPrefix"/> row keyed <see cref="BodyKey"/>.</summary>
    /// <param name="token">The candidate token.</param>
    /// <param name="binding">The parsed binding, or <see langword="default"/> when the token is not one.</param>
    /// <returns><see langword="true"/> when <paramref name="token"/> is a well-formed state binding.</returns>
    public static bool TryParse(string? token, out StateBinding binding) {
        if (
            string.IsNullOrEmpty(value: token) ||
            !HudBindingVocabulary.TryParse(
            binding: out var parsed,
            token: token
        ) ||
            (parsed.Kind != HudBindingKind.StateNamed)
        ) {
            binding = default;

            return false;
        }

        binding = ((string.Equals(a: parsed.StateName, b: WorldBodyStateReads.ChannelName, comparisonType: StringComparison.Ordinal) && (parsed.StateCellKey is { } slot))
            ? new StateBinding(
                Key: BodyKey,
                Row: WorldBodyStateReads.BindingRow(slot: slot),
                Target: parsed.Target
            )
            : new StateBinding(
                Key: parsed.StateCellKey,
                Row: parsed.StateName!,
                Target: parsed.Target
            ));

        return true;
    }
    /// <summary>Returns the parsed binding a token carries, or <see langword="null"/> when it carries none.</summary>
    /// <param name="token">The candidate token.</param>
    /// <returns>The parsed binding, or <see langword="null"/>.</returns>
    public static StateBinding? Parse(string? token) => (TryParse(
        binding: out var binding,
        token: token
    )
        ? binding
        : null
    );
}
/// <summary>
/// A color authored as a <c>#RRGGBB</c>/<c>#RRGGBBAA</c> hex literal, a <c>state.&lt;row&gt;[.&lt;key&gt;][.$target]</c>
/// binding naming a Text cell that holds one, or keys on a clock (<see cref="Keys"/>) — the theme/marker/render
/// vocabulary's shared color grammar. A literal or binding parses and serializes as a plain JSON string, keys as
/// <see cref="WorldKeyTrackJson"/>'s object. The token is parsed once, into <see cref="Literal"/> or
/// <see cref="State"/>; a presentation reads the binding and the keys through the client's state mirror, the one
/// binding path, which reads a binding eased by default and as stored truth with <c>.$target</c>, and blends keys in
/// linear light (<see cref="WorldKeyResolver.Color"/>). This carries alpha — a translucent theme surface bakes it into
/// the token — while an opaque consumer (the sky and lighting fields) drops it.
/// </summary>
[JsonConverter(typeof(BindableColorJsonConverter))]
public readonly record struct BindableColor {
    /// <summary>The refusal every bindable color field shares.</summary>
    public const string Grammar = "must be #RRGGBB, #RRGGBBAA, state.<row>[.<key>] naming a Text cell that holds one, or keys on a clock whose values are #RRGGBB or #RRGGBBAA";

    /// <summary>Initializes a new instance of the <see cref="BindableColor"/> struct as a literal or a binding.</summary>
    /// <param name="Raw">The authored token, verbatim.</param>
    /// <exception cref="ArgumentNullException"><paramref name="Raw"/> is <see langword="null"/>.</exception>
    public BindableColor(string Raw) {
        ArgumentNullException.ThrowIfNull(argument: Raw);

        this.Raw = Raw;
        Keys = null;
        Literal = (HexColor.TryParseRgba(
            color: out var literal,
            value: Raw
        )
            ? literal.Rgba
            : null
        );
        State = StateBinding.Parse(token: Raw);
    }
    /// <summary>Initializes a new instance of the <see cref="BindableColor"/> struct as keys on a clock.</summary>
    /// <param name="keys">The keys, each a literal.</param>
    /// <exception cref="ArgumentNullException"><paramref name="keys"/> is <see langword="null"/>.</exception>
    public BindableColor(WorldKeyTrack<BindableColor> keys) {
        ArgumentNullException.ThrowIfNull(argument: keys);

        Keys = keys;
        Literal = null;
        Raw = null;
        State = null;
    }

    /// <summary>Gets the authored token, verbatim, or <see langword="null"/> when the color is keyed.</summary>
    public string? Raw { get; }
    /// <summary>Gets the parsed hex literal, or <see langword="null"/> when the token is a binding, keyed or
    /// malformed.</summary>
    public Vector4? Literal { get; }
    /// <summary>Gets the parsed state binding, or <see langword="null"/> when the token is a literal, keyed or
    /// malformed.</summary>
    public StateBinding? State { get; }
    /// <summary>Gets the keys on a clock, or <see langword="null"/> when the color is a literal or a binding.</summary>
    public WorldKeyTrack<BindableColor>? Keys { get; }

    /// <summary>Returns whether this color is admissible against a document: a hex literal, a state binding naming a
    /// declared Text cell whose text is one, or keys whose every value is a hex literal (the keys' clock and times are
    /// judged with every keyed value, <see cref="WorldDefinitionValidator"/>).</summary>
    /// <param name="definition">The document to check the binding half against.</param>
    /// <returns><see langword="true"/> when the color is admissible.</returns>
    public bool IsAuthorable(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        if (Keys is { } keys) {
            foreach (var key in keys.Keys) {
                if (!key.Value.Literal.HasValue) {
                    return false;
                }
            }

            return true;
        }

        if (State is not { } binding) {
            return Literal.HasValue;
        }

        return (
            WorldStateReader.TryRead(
            definition: definition,
            engineTick: 0UL,
            key: binding.Key,
            rawValue: out _,
            row: out var stateRow,
            rowName: binding.Row,
            text: out var text,
            tick: 0UL
        ) &&
            (stateRow.Kind == CellKind.Text) &&
            HexColor.TryParseRgba(
            color: out _,
            value: text
        )
        );
    }
    /// <inheritdoc/>
    public override string ToString() => (Raw ?? (Keys?.ToString() ?? string.Empty));
}
/// <summary>
/// A scalar authored as a finite number literal, a <c>state.&lt;row&gt;[.&lt;key&gt;][.$target]</c> binding naming a
/// Fixed or Int cell whose live value drives it, or keys on a clock (<see cref="Keys"/>) — the numeric twin of
/// <see cref="BindableColor"/>, sharing its binding grammar (<see cref="StateBinding"/>) and its one read path, the
/// client's state mirror. Parses as a JSON number (literal), string (binding) or object (keys), and keys blend
/// linearly. A key's value is itself a literal or keys on another clock, so a value that follows several clocks is a
/// table nested one clock per level, written where the value is used.
/// </summary>
[JsonConverter(typeof(BindableScalarJsonConverter))]
public readonly record struct BindableScalar {
    /// <summary>The refusal every bindable scalar field shares.</summary>
    public const string Grammar = "must be a finite number, state.<row>[.<key>] naming a Fixed or Int cell, or keys on a clock whose values are finite numbers or keys of their own";

    /// <summary>Initializes a new instance of the <see cref="BindableScalar"/> struct as a literal.</summary>
    /// <param name="literal">The authored value.</param>
    public BindableScalar(float literal) {
        Binding = null;
        Keys = null;
        Literal = literal;
        State = null;
    }
    /// <summary>Initializes a new instance of the <see cref="BindableScalar"/> struct as a binding.</summary>
    /// <param name="binding">The authored binding token.</param>
    /// <exception cref="ArgumentNullException"><paramref name="binding"/> is <see langword="null"/>.</exception>
    public BindableScalar(string binding) {
        ArgumentNullException.ThrowIfNull(argument: binding);

        Binding = binding;
        Keys = null;
        Literal = null;
        State = StateBinding.Parse(token: binding);
    }
    /// <summary>Initializes a new instance of the <see cref="BindableScalar"/> struct as keys on a clock.</summary>
    /// <param name="keys">The keys, each value a literal or keys of its own.</param>
    /// <exception cref="ArgumentNullException"><paramref name="keys"/> is <see langword="null"/>.</exception>
    public BindableScalar(WorldKeyTrack<BindableScalar> keys) {
        ArgumentNullException.ThrowIfNull(argument: keys);

        Binding = null;
        Keys = keys;
        Literal = null;
        State = null;
    }

    /// <summary>Gets the authored binding token, or <see langword="null"/> when this is a literal or keyed.</summary>
    public string? Binding { get; }
    /// <summary>Gets the authored literal value, or <see langword="null"/> when this is a binding or keyed.</summary>
    public float? Literal { get; }
    /// <summary>Gets the parsed state binding, or <see langword="null"/> when this is a literal, keyed, or the token is
    /// malformed.</summary>
    public StateBinding? State { get; }
    /// <summary>Gets the keys on a clock, or <see langword="null"/> when this is a literal or a binding.</summary>
    public WorldKeyTrack<BindableScalar>? Keys { get; }

    /// <summary>Converts a literal into a bindable scalar.</summary>
    /// <param name="literal">The literal.</param>
    public static implicit operator BindableScalar(float literal) => new(literal: literal);

    /// <summary>Returns the values the document authors for this scalar: its literal, or every literal its keys hold at
    /// any depth; none for a binding, whose values the validator cannot know. A blend of two keys lies between them, so
    /// every value the scalar presents lies between the least and greatest of these.</summary>
    /// <returns>The authored values.</returns>
    public IEnumerable<float> AuthoredValues() {
        if (Literal is { } literal) {
            yield return literal;
        }

        if (Keys is not { } keys) {
            yield break;
        }

        foreach (var key in keys.Keys) {
            foreach (var value in key.Value.AuthoredValues()) {
                yield return value;
            }
        }
    }
    /// <summary>Returns whether any authored literal of this scalar, directly or across its keys, is greater than zero.</summary>
    /// <returns><see langword="true"/> when at least one authored literal exceeds zero.</returns>
    public bool AnyAuthoredPositive() {
        if (Literal is { } literal && (literal > 0f)) {
            return true;
        }
        if (Keys is not { } keys) {
            return false;
        }
        var entries = keys.Keys;
        for (var index = 0; (index < entries.Length); index++) {
            if (entries[index].Value.AnyAuthoredPositive()) {
                return true;
            }
        }
        return false;
    }
    /// <summary>Gets whether this scalar's keys hold keys of their own, so it follows more than one clock.</summary>
    public bool IsNested => ((Keys is { } keys) && keys.Keys.Any(predicate: static key => (key.Value.Keys is not null)));

    /// <summary>Returns whether this scalar is a literal or keys whose every value, at any depth, is a literal: what a
    /// keyed value's key may hold.</summary>
    /// <returns><see langword="true"/> when the scalar reads no state.</returns>
    public bool IsStateless() {
        if (Keys is not { } keys) {
            return ((Binding is null) && (Literal is { } literal) && float.IsFinite(f: literal));
        }

        foreach (var key in keys.Keys) {
            if (!key.Value.IsStateless()) {
                return false;
            }
        }

        return true;
    }
    /// <summary>Returns the scalar's exact value as the authority reads it at a tick: its literal, or its bound cell's
    /// live number (a Fixed cell's raw bits, an Int cell's whole number). Keys, an unbound or non-numeric cell and a
    /// non-finite literal read as <paramref name="fallback"/>.</summary>
    /// <param name="definition">The document whose state the binding reads.</param>
    /// <param name="tick">The authority tick.</param>
    /// <param name="engineTick">The engine tick, which an advancing clock row reads.</param>
    /// <param name="fallback">The value an absent or unreadable member reads as.</param>
    /// <param name="arena">The live store, or <see langword="null"/> for the one bound to <paramref name="definition"/>.</param>
    /// <returns>The value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public FixedQ4816 ExactAt(WorldDefinition definition, ulong tick, ulong engineTick, FixedQ4816 fallback, StateArena? arena = null) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        if (Literal is { } literal) { return (float.IsFinite(f: literal) ? FixedQ4816.FromDouble(value: literal) : fallback); }
        if ((State is not { } binding) ||
            !WorldStateReader.TryRead(arena: arena, definition: definition, engineTick: engineTick, key: binding.Key, rawValue: out var raw, row: out var row, rowName: binding.Row, text: out _, tick: tick) ||
            (raw is not { } bits)) {
            return fallback;
        }

        return row.Kind switch {
            CellKind.Fixed => FixedQ4816.FromRawBits(value: bits),
            CellKind.Int => FixedQ4816.FromInteger(value: bits),
            _ => fallback,
        };
    }
    /// <summary>Returns whether this scalar is admissible against a document: a finite literal, a state binding naming
    /// a declared Fixed or Int cell, or keys whose every value is a finite literal or keys of its own.</summary>
    /// <param name="definition">The document to check the binding half against.</param>
    /// <returns><see langword="true"/> when the scalar is admissible.</returns>
    public bool IsAuthorable(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        if (Keys is not null) {
            return IsStateless();
        }

        if (Binding is null) {
            return (
                (Literal is { } literal) &&
                float.IsFinite(f: literal)
            );
        }

        return (
            (State is { } binding) &&
            WorldStateReader.TryRead(
            definition: definition,
            engineTick: 0UL,
            key: binding.Key,
            rawValue: out _,
            row: out var stateRow,
            rowName: binding.Row,
            text: out _,
            tick: 0UL
        ) &&
            (stateRow.Kind is CellKind.Fixed or CellKind.Int)
        );
    }
    /// <inheritdoc/>
    public override string ToString() => (Binding ?? (Keys?.ToString() ?? (Literal?.ToString(provider: CultureInfo.InvariantCulture) ?? string.Empty)));
}
/// <summary>
/// An angle in radians authored as a finite number literal, a <c>state.&lt;row&gt;[.&lt;key&gt;][.$target]</c>
/// binding naming a Fixed or Int cell that holds radians, or keys on a clock, whose values blend
/// along the shorter arc across a whole turn (<see cref="WorldKeyResolver.Blend"/>). A <c>.puck</c> source writes it in
/// degrees (<c>0.53deg</c>), which the transpiler converts. Its wire form is <see cref="BindableScalar"/>'s.
/// </summary>
[JsonConverter(typeof(BindableAngleJsonConverter))]
public readonly record struct BindableAngle {
    /// <summary>The refusal every bindable angle field shares.</summary>
    public const string Grammar = "must be a finite angle in radians, state.<row>[.<key>] naming a Fixed or Int cell, or keys on a clock whose values are finite angles";

    /// <summary>Initializes a new instance of the <see cref="BindableAngle"/> struct over its scalar form.</summary>
    /// <param name="value">The angle's literal, binding or keys, in radians.</param>
    public BindableAngle(BindableScalar value) => Value = value;

    /// <summary>Gets the angle's literal, binding or keys, in radians.</summary>
    public BindableScalar Value { get; }

    /// <summary>Converts a literal angle, in radians, into a bindable angle.</summary>
    /// <param name="radians">The angle, in radians.</param>
    public static implicit operator BindableAngle(float radians) => new(value: new BindableScalar(literal: radians));
    /// <summary>Converts a scalar form, read in radians, into a bindable angle.</summary>
    /// <param name="value">The literal, binding or keys, in radians.</param>
    public static implicit operator BindableAngle(BindableScalar value) => new(value: value);

    /// <inheritdoc/>
    public override string ToString() => Value.ToString();
}
/// <summary>
/// A direction authored as a nonzero <c>[x, y, z]</c> literal of any length, or keys on a clock
/// (<see cref="Keys"/>), whose values blend along the great circle between their unit vectors
/// (<see cref="WorldKeyResolver.Direction"/>). A direction binds no state row.
/// </summary>
[JsonConverter(typeof(BindableDirectionJsonConverter))]
public readonly record struct BindableDirection {
    /// <summary>The refusal every bindable direction field shares.</summary>
    public const string Grammar = "must be a nonzero [x, y, z], or keys on a clock whose values are nonzero [x, y, z]";

    /// <summary>Initializes a new instance of the <see cref="BindableDirection"/> struct as a literal.</summary>
    /// <param name="literal">The direction, any nonzero length.</param>
    public BindableDirection(Vector3 literal) {
        Keys = null;
        Literal = literal;
    }
    /// <summary>Initializes a new instance of the <see cref="BindableDirection"/> struct as keys on a clock.</summary>
    /// <param name="keys">The keys.</param>
    /// <exception cref="ArgumentNullException"><paramref name="keys"/> is <see langword="null"/>.</exception>
    public BindableDirection(WorldKeyTrack<Vector3> keys) {
        ArgumentNullException.ThrowIfNull(argument: keys);

        Keys = keys;
        Literal = null;
    }

    /// <summary>Gets the literal direction, or <see langword="null"/> when it is keyed.</summary>
    public Vector3? Literal { get; }
    /// <summary>Gets the keys on a clock, or <see langword="null"/> when it is a literal.</summary>
    public WorldKeyTrack<Vector3>? Keys { get; }

    /// <summary>Converts a literal direction into a bindable direction.</summary>
    /// <param name="literal">The direction, any nonzero length.</param>
    public static implicit operator BindableDirection(Vector3 literal) => new(literal: literal);

    /// <summary>Returns the directions the document authors: its literal, or every key's value.</summary>
    /// <returns>The authored directions.</returns>
    public IEnumerable<Vector3> AuthoredValues() {
        if (Literal is { } literal) {
            yield return literal;
        }

        if (Keys is { } keys) {
            foreach (var key in keys.Keys) {
                yield return key.Value;
            }
        }
    }
    /// <inheritdoc/>
    public override string ToString() => (Keys?.ToString() ?? ((Literal is { } literal)
        ? $"[{literal.X.ToString(provider: CultureInfo.InvariantCulture)}, {literal.Y.ToString(provider: CultureInfo.InvariantCulture)}, {literal.Z.ToString(provider: CultureInfo.InvariantCulture)}]"
        : string.Empty));
}
/// <summary>
/// A two-component vector authored as an <c>[x, y]</c> literal, or keys on a clock (<see cref="Keys"/>), whose values
/// blend linearly (<see cref="WorldKeyResolver.Vector(WorldKeyTrack{Vector2}, double, double)"/>). It binds no state row.
/// </summary>
[JsonConverter(typeof(BindableVector2JsonConverter))]
public readonly record struct BindableVector2 {
    /// <summary>The refusal every bindable two-component vector field shares.</summary>
    public const string Grammar = "must be a finite [x, y], or keys on a clock whose values are finite [x, y]";

    /// <summary>Initializes a new instance of the <see cref="BindableVector2"/> struct as a literal.</summary>
    /// <param name="literal">The vector.</param>
    public BindableVector2(Vector2 literal) {
        Keys = null;
        Literal = literal;
    }
    /// <summary>Initializes a new instance of the <see cref="BindableVector2"/> struct as keys on a clock.</summary>
    /// <param name="keys">The keys.</param>
    /// <exception cref="ArgumentNullException"><paramref name="keys"/> is <see langword="null"/>.</exception>
    public BindableVector2(WorldKeyTrack<Vector2> keys) {
        ArgumentNullException.ThrowIfNull(argument: keys);

        Keys = keys;
        Literal = null;
    }

    /// <summary>Gets the literal vector, or <see langword="null"/> when it is keyed.</summary>
    public Vector2? Literal { get; }
    /// <summary>Gets the keys on a clock, or <see langword="null"/> when it is a literal.</summary>
    public WorldKeyTrack<Vector2>? Keys { get; }

    /// <summary>Converts a literal vector into a bindable vector.</summary>
    /// <param name="literal">The vector.</param>
    public static implicit operator BindableVector2(Vector2 literal) => new(literal: literal);

    /// <summary>Returns the vectors the document authors: its literal, or every key's value.</summary>
    /// <returns>The authored vectors.</returns>
    public IEnumerable<Vector2> AuthoredValues() {
        if (Literal is { } literal) {
            yield return literal;
        }

        if (Keys is { } keys) {
            foreach (var key in keys.Keys) {
                yield return key.Value;
            }
        }
    }
    /// <inheritdoc/>
    public override string ToString() => (Keys?.ToString() ?? ((Literal is { } literal)
        ? $"[{literal.X.ToString(provider: CultureInfo.InvariantCulture)}, {literal.Y.ToString(provider: CultureInfo.InvariantCulture)}]"
        : string.Empty));
}
/// <summary>
/// A three-component vector authored as an <c>[x, y, z]</c> literal, or keys on a clock (<see cref="Keys"/>), whose
/// values blend linearly, unnormalized (a position, an offset): never along an arc, which is
/// <see cref="BindableDirection"/>'s blend. It binds no state row.
/// </summary>
[JsonConverter(typeof(BindableVector3JsonConverter))]
public readonly record struct BindableVector3 {
    /// <summary>The refusal every bindable three-component vector field shares.</summary>
    public const string Grammar = "must be a finite [x, y, z], or keys on a clock whose values are finite [x, y, z]";

    /// <summary>Initializes a new instance of the <see cref="BindableVector3"/> struct as a literal.</summary>
    /// <param name="literal">The vector.</param>
    public BindableVector3(Vector3 literal) {
        Keys = null;
        Literal = literal;
    }
    /// <summary>Initializes a new instance of the <see cref="BindableVector3"/> struct as keys on a clock.</summary>
    /// <param name="keys">The keys.</param>
    /// <exception cref="ArgumentNullException"><paramref name="keys"/> is <see langword="null"/>.</exception>
    public BindableVector3(WorldKeyTrack<Vector3> keys) {
        ArgumentNullException.ThrowIfNull(argument: keys);

        Keys = keys;
        Literal = null;
    }

    /// <summary>Gets the literal vector, or <see langword="null"/> when it is keyed.</summary>
    public Vector3? Literal { get; }
    /// <summary>Gets the keys on a clock, or <see langword="null"/> when it is a literal.</summary>
    public WorldKeyTrack<Vector3>? Keys { get; }

    /// <summary>Converts a literal vector into a bindable vector.</summary>
    /// <param name="literal">The vector.</param>
    public static implicit operator BindableVector3(Vector3 literal) => new(literal: literal);

    /// <summary>Returns the vectors the document authors: its literal, or every key's value.</summary>
    /// <returns>The authored vectors.</returns>
    public IEnumerable<Vector3> AuthoredValues() {
        if (Literal is { } literal) {
            yield return literal;
        }

        if (Keys is { } keys) {
            foreach (var key in keys.Keys) {
                yield return key.Value;
            }
        }
    }
    /// <inheritdoc/>
    public override string ToString() => (Keys?.ToString() ?? ((Literal is { } literal)
        ? $"[{literal.X.ToString(provider: CultureInfo.InvariantCulture)}, {literal.Y.ToString(provider: CultureInfo.InvariantCulture)}, {literal.Z.ToString(provider: CultureInfo.InvariantCulture)}]"
        : string.Empty));
}
/// <summary>Reads/writes <see cref="BindableColor"/>: a plain string (a literal or a binding, validated against
/// <see cref="BindableColor.Grammar"/> at read/resolve, never a closed token set), or a keyed object whose values are
/// strings.</summary>
public sealed class BindableColorJsonConverter : JsonConverter<BindableColor>, IJsonSchemaNodeConverter {
    /// <inheritdoc/>
    public JsonObject BuildSchema(Func<Type, JsonNode> exportType) => new() {
        ["anyOf"] = new JsonArray(
            new JsonObject { ["type"] = "string" },
            WorldKeyTrackJson.Schema(value: new JsonObject { ["type"] = "string" })
        ),
    };
    /// <inheritdoc/>
    public override BindableColor Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) {
        if (reader.TokenType == JsonTokenType.StartObject) {
            return new BindableColor(keys: WorldKeyTrackJson.Read(
                kind: "color",
                reader: ref reader,
                readValue: static (ref Utf8JsonReader value) => ReadToken(reader: ref value)
            ));
        }

        return ReadToken(reader: ref reader);
    }
    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, BindableColor value, JsonSerializerOptions options) {
        if (value.Keys is { } keys) {
            WorldKeyTrackJson.Write(
                track: keys,
                writer: writer,
                writeValue: static (target, key) => target.WriteStringValue(value: (key.Raw ?? string.Empty))
            );

            return;
        }

        writer.WriteStringValue(value: (value.Raw ?? string.Empty));
    }

    private static BindableColor ReadToken(ref Utf8JsonReader reader) {
        if (reader.TokenType != JsonTokenType.String) {
            throw new JsonException(message: $"Expected {nameof(BindableColor)} to be a string or keys on a clock ({BindableColor.Grammar}).");
        }

        return new BindableColor(Raw: (reader.GetString() ?? throw new JsonException(message: $"{nameof(BindableColor)} must not be null.")));
    }
}
/// <summary>Reads/writes <see cref="BindableScalar"/> as a JSON number (literal), string (binding) or keyed object
/// whose values are numbers.</summary>
public sealed class BindableScalarJsonConverter : JsonConverter<BindableScalar>, IJsonSchemaNodeConverter {
    /// <summary>Builds the schema every scalar-shaped bindable shares: a number, a binding string, or keys whose
    /// values are numbers or keys of their own. A nested key's object is left to the loader, which reads it as this
    /// same form.</summary>
    /// <returns>The schema node.</returns>
    public static JsonObject Schema() => new() {
        ["anyOf"] = new JsonArray(
            new JsonObject { ["type"] = "number" },
            new JsonObject { ["type"] = "string" },
            WorldKeyTrackJson.Schema(value: new JsonObject {
                ["type"] = new JsonArray("number", "object"),
            })
        ),
    };
    /// <summary>Reads a scalar-shaped bindable.</summary>
    /// <param name="reader">The reader.</param>
    /// <param name="kind">The bindable's name, for refusals.</param>
    /// <returns>The scalar.</returns>
    /// <exception cref="JsonException">The token is not a number, a string or keys.</exception>
    public static BindableScalar ReadScalar(ref Utf8JsonReader reader, string kind) {
        if (reader.TokenType == JsonTokenType.Number) {
            return new BindableScalar(literal: reader.GetSingle());
        }

        if (reader.TokenType == JsonTokenType.String) {
            return new BindableScalar(binding: (reader.GetString() ?? throw new JsonException(message: $"{kind} must not be null.")));
        }

        if (reader.TokenType == JsonTokenType.StartObject) {
            return new BindableScalar(keys: WorldKeyTrackJson.Read(
                kind: kind,
                reader: ref reader,
                readValue: static (ref Utf8JsonReader value) => value.TokenType switch {
                    JsonTokenType.Number => new BindableScalar(literal: value.GetSingle()),
                    JsonTokenType.StartObject => ReadScalar(kind: "keyed number's value", reader: ref value),
                    _ => throw new JsonException(message: "A keyed number's value must be a number or keys of its own."),
                }
            ));
        }

        throw new JsonException(message: $"Expected {kind} to be a number, a string or keys on a clock ({BindableScalar.Grammar}).");
    }
    /// <summary>Writes a scalar-shaped bindable.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The scalar.</param>
    public static void WriteScalar(Utf8JsonWriter writer, BindableScalar value) {
        ArgumentNullException.ThrowIfNull(argument: writer);

        if (value.Keys is { } keys) {
            WorldKeyTrackJson.Write(
                track: keys,
                writer: writer,
                writeValue: static (target, key) => WriteScalar(value: key, writer: target)
            );
        } else if (value.Binding is { } binding) {
            writer.WriteStringValue(value: binding);
        } else {
            writer.WriteNumberValue(value: (value.Literal ?? 0f));
        }
    }
    /// <inheritdoc/>
    public JsonObject BuildSchema(Func<Type, JsonNode> exportType) => Schema();
    /// <inheritdoc/>
    public override BindableScalar Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => ReadScalar(
        kind: nameof(BindableScalar),
        reader: ref reader
    );
    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, BindableScalar value, JsonSerializerOptions options) => WriteScalar(
        value: value,
        writer: writer
    );
}
/// <summary>Reads/writes <see cref="BindableAngle"/> in <see cref="BindableScalar"/>'s wire form.</summary>
public sealed class BindableAngleJsonConverter : JsonConverter<BindableAngle>, IJsonSchemaNodeConverter {
    /// <inheritdoc/>
    public JsonObject BuildSchema(Func<Type, JsonNode> exportType) => BindableScalarJsonConverter.Schema();
    /// <inheritdoc/>
    public override BindableAngle Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(value: BindableScalarJsonConverter.ReadScalar(
        kind: nameof(BindableAngle),
        reader: ref reader
    ));
    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, BindableAngle value, JsonSerializerOptions options) => BindableScalarJsonConverter.WriteScalar(
        value: value.Value,
        writer: writer
    );
}
/// <summary>The one reader and writer of a bindable vector's wire form: a literal vector array, or a keyed object
/// whose values are vector arrays. A subclass names its bindable and how it holds a literal or keys.</summary>
/// <typeparam name="TBindable">The bindable struct.</typeparam>
/// <typeparam name="TVector">The vector a literal or key holds.</typeparam>
public abstract class BindableVectorJsonConverter<TBindable, TVector> : JsonConverter<TBindable>, IJsonSchemaNodeConverter
    where TBindable : struct
    where TVector : struct {
    private readonly int m_arity;
    private readonly string m_kind;
    private readonly JsonConverter<TVector> m_vector;

    /// <summary>Initializes a new instance of the <see cref="BindableVectorJsonConverter{TBindable, TVector}"/> class.</summary>
    /// <param name="vector">The converter of the vector a literal or key holds.</param>
    /// <param name="arity">The number of components the vector's array carries.</param>
    /// <param name="kind">The bindable's name, for refusals.</param>
    protected BindableVectorJsonConverter(JsonConverter<TVector> vector, int arity, string kind) {
        m_arity = arity;
        m_kind = kind;
        m_vector = vector;
    }

    /// <inheritdoc/>
    public JsonObject BuildSchema(Func<Type, JsonNode> exportType) => new() {
        ["anyOf"] = new JsonArray(
            FixedArityNumberArraySchema.Build(arity: m_arity),
            WorldKeyTrackJson.Schema(value: FixedArityNumberArraySchema.Build(arity: m_arity))
        ),
    };
    /// <inheritdoc/>
    public override TBindable Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) {
        if (reader.TokenType == JsonTokenType.StartObject) {
            return FromKeys(keys: WorldKeyTrackJson.Read(
                kind: m_kind,
                reader: ref reader,
                readValue: (ref Utf8JsonReader value) => m_vector.Read(
                    options: WorldJsonContext.Default.Options,
                    reader: ref value,
                    typeToConvert: typeof(TVector)
                )
            ));
        }

        return FromLiteral(literal: m_vector.Read(
            options: options,
            reader: ref reader,
            typeToConvert: typeof(TVector)
        ));
    }
    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, TBindable value, JsonSerializerOptions options) {
        if (KeysOf(value: value) is { } keys) {
            WorldKeyTrackJson.Write(
                track: keys,
                writer: writer,
                writeValue: (target, key) => m_vector.Write(
                    options: WorldJsonContext.Default.Options,
                    value: key,
                    writer: target
                )
            );

            return;
        }

        m_vector.Write(
            options: options,
            value: (LiteralOf(value: value) ?? default),
            writer: writer
        );
    }

    /// <summary>Builds the bindable from a literal vector.</summary>
    /// <param name="literal">The vector.</param>
    /// <returns>The bindable.</returns>
    protected abstract TBindable FromLiteral(TVector literal);
    /// <summary>Builds the bindable from keys on a clock.</summary>
    /// <param name="keys">The keys.</param>
    /// <returns>The bindable.</returns>
    protected abstract TBindable FromKeys(WorldKeyTrack<TVector> keys);
    /// <summary>Gets a bindable's keys.</summary>
    /// <param name="value">The bindable.</param>
    /// <returns>The keys, or <see langword="null"/> when it is a literal.</returns>
    protected abstract WorldKeyTrack<TVector>? KeysOf(TBindable value);
    /// <summary>Gets a bindable's literal.</summary>
    /// <param name="value">The bindable.</param>
    /// <returns>The literal, or <see langword="null"/> when it is keyed.</returns>
    protected abstract TVector? LiteralOf(TBindable value);
}
/// <summary>Reads/writes <see cref="BindableDirection"/> as an <c>[x, y, z]</c> array or a keyed object whose values
/// are arrays.</summary>
public sealed class BindableDirectionJsonConverter : BindableVectorJsonConverter<BindableDirection, Vector3> {
    /// <summary>Initializes a new instance of the <see cref="BindableDirectionJsonConverter"/> class.</summary>
    public BindableDirectionJsonConverter() : base(
        arity: 3,
        kind: "direction",
        vector: new Vector3JsonConverter()
    ) { }

    /// <inheritdoc/>
    protected override BindableDirection FromLiteral(Vector3 literal) => new(literal: literal);
    /// <inheritdoc/>
    protected override BindableDirection FromKeys(WorldKeyTrack<Vector3> keys) => new(keys: keys);
    /// <inheritdoc/>
    protected override WorldKeyTrack<Vector3>? KeysOf(BindableDirection value) => value.Keys;
    /// <inheritdoc/>
    protected override Vector3? LiteralOf(BindableDirection value) => value.Literal;
}
/// <summary>Reads/writes <see cref="BindableVector2"/> as an <c>[x, y]</c> array or a keyed object whose values are
/// arrays.</summary>
public sealed class BindableVector2JsonConverter : BindableVectorJsonConverter<BindableVector2, Vector2> {
    /// <summary>Initializes a new instance of the <see cref="BindableVector2JsonConverter"/> class.</summary>
    public BindableVector2JsonConverter() : base(
        arity: 2,
        kind: "vector",
        vector: new Vector2JsonConverter()
    ) { }

    /// <inheritdoc/>
    protected override BindableVector2 FromLiteral(Vector2 literal) => new(literal: literal);
    /// <inheritdoc/>
    protected override BindableVector2 FromKeys(WorldKeyTrack<Vector2> keys) => new(keys: keys);
    /// <inheritdoc/>
    protected override WorldKeyTrack<Vector2>? KeysOf(BindableVector2 value) => value.Keys;
    /// <inheritdoc/>
    protected override Vector2? LiteralOf(BindableVector2 value) => value.Literal;
}
/// <summary>Reads/writes <see cref="BindableVector3"/> as an <c>[x, y, z]</c> array or a keyed object whose values are
/// arrays.</summary>
public sealed class BindableVector3JsonConverter : BindableVectorJsonConverter<BindableVector3, Vector3> {
    /// <summary>Initializes a new instance of the <see cref="BindableVector3JsonConverter"/> class.</summary>
    public BindableVector3JsonConverter() : base(
        arity: 3,
        kind: "vector",
        vector: new Vector3JsonConverter()
    ) { }

    /// <inheritdoc/>
    protected override BindableVector3 FromLiteral(Vector3 literal) => new(literal: literal);
    /// <inheritdoc/>
    protected override BindableVector3 FromKeys(WorldKeyTrack<Vector3> keys) => new(keys: keys);
    /// <inheritdoc/>
    protected override WorldKeyTrack<Vector3>? KeysOf(BindableVector3 value) => value.Keys;
    /// <inheritdoc/>
    protected override Vector3? LiteralOf(BindableVector3 value) => value.Literal;
}
