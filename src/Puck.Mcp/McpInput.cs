using System.Text.Json;
using System.Text.Json.Nodes;

namespace Puck.Mcp;

/// <summary>One tool argument, declared once: the JSON Schema a client is shown and the rule a value must meet when a
/// call names it. A tool's advertised schema and its parser read the same declaration, so they cannot disagree.</summary>
/// <param name="Name">The argument's name.</param>
/// <param name="Schema">The argument's JSON Schema, as the tool's <c>properties</c> carry it.</param>
/// <param name="Admits">Whether a value the call supplies is one the tool accepts.</param>
/// <param name="Required">Whether every call must name it.</param>
internal sealed record McpParameter(string Name, JsonObject Schema, Func<JsonElement, bool> Admits, bool Required = false) {
    /// <summary>Declares a nonempty string argument.</summary>
    /// <param name="name">The argument's name.</param>
    /// <param name="description">What it means, for the client.</param>
    /// <param name="admits">A further rule on the string, or <see langword="null"/> for none.</param>
    /// <param name="required">Whether every call must name it.</param>
    /// <param name="maxLength">The longest string the schema advertises, or 0 for no bound; the receiver's own validation
    /// enforces it, with the refusal that names the limit.</param>
    /// <param name="default">The default the schema advertises, or <see langword="null"/> for none.</param>
    /// <param name="pattern">The pattern the schema advertises, or <see langword="null"/> for none; <paramref name="admits"/> enforces it.</param>
    /// <returns>The declaration.</returns>
    public static McpParameter Text(string name, string description, Func<string, bool>? admits = null, bool required = false, int maxLength = 0, string? @default = null, string? pattern = null) {
        var schema = new JsonObject { ["type"] = "string", ["minLength"] = 1 };

        if (maxLength > 0) { schema["maxLength"] = maxLength; }
        if (pattern is not null) { schema["pattern"] = pattern; }
        if (@default is not null) { schema["default"] = @default; }
        schema["description"] = description;
        return new(Admits: value => ((value.ValueKind == JsonValueKind.String) && (value.GetString() is { Length: > 0 } text) && !string.IsNullOrWhiteSpace(value: text) &&
            ((admits is null) || admits(arg: text))), Name: name, Required: required, Schema: schema);
    }
    /// <summary>Declares a string argument drawn from fixed values.</summary>
    /// <param name="name">The argument's name.</param>
    /// <param name="description">What it means, for the client.</param>
    /// <param name="values">The values it admits.</param>
    /// <param name="default">The default the schema advertises, or <see langword="null"/> for none.</param>
    /// <returns>The declaration.</returns>
    public static McpParameter Choice(string name, string description, IReadOnlyList<string> values, string? @default = null) {
        var schema = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. values.Select(selector: static value => (JsonNode?)value)]) };

        if (@default is not null) { schema["default"] = @default; }
        schema["description"] = description;
        return new(Admits: value => ((value.ValueKind == JsonValueKind.String) && values.Contains(value: value.GetString(), comparer: StringComparer.Ordinal)), Name: name, Schema: schema);
    }
    /// <summary>Declares an integer argument within a closed range.</summary>
    /// <param name="name">The argument's name.</param>
    /// <param name="description">What it means, for the client.</param>
    /// <param name="minimum">The least value it admits.</param>
    /// <param name="maximum">The greatest value it admits.</param>
    /// <param name="default">The default the schema advertises, or <see langword="null"/> for none.</param>
    /// <returns>The declaration.</returns>
    public static McpParameter Integer(string name, string description, long minimum, long maximum, long? @default = null) {
        var schema = new JsonObject { ["type"] = "integer", ["minimum"] = minimum, ["maximum"] = maximum };

        if (@default is not null) { schema["default"] = @default.Value; }
        schema["description"] = description;
        return new(Admits: value => ((value.ValueKind == JsonValueKind.Number) && value.TryGetInt64(value: out var number) && (number >= minimum) && (number <= maximum)), Name: name, Schema: schema);
    }
    /// <summary>Declares a boolean argument.</summary>
    /// <param name="name">The argument's name.</param>
    /// <param name="description">What it means, for the client.</param>
    /// <param name="default">The value a call that omits it means; <see cref="McpArguments.Flag"/> reads it with the same
    /// default.</param>
    /// <returns>The declaration.</returns>
    public static McpParameter Flag(string name, string description, bool @default = false) => new(
        Admits: static value => (value.ValueKind is JsonValueKind.True or JsonValueKind.False),
        Name: name,
        Schema: new JsonObject { ["type"] = "boolean", ["default"] = @default, ["description"] = description }
    );
    /// <summary>Declares an argument whose schema and rule are written out, for a shape the other forms do not cover.</summary>
    /// <param name="name">The argument's name.</param>
    /// <param name="schema">The argument's JSON Schema.</param>
    /// <param name="admits">Whether a supplied value is one the tool accepts.</param>
    /// <returns>The declaration.</returns>
    public static McpParameter Shaped(string name, string schema, Func<JsonElement, bool> admits) => new(Admits: admits, Name: name, Schema: JsonNode.Parse(json: schema)!.AsObject());
}

/// <summary>A tool's arguments: the schema it advertises and the parser that reads a call, both built from one list of
/// <see cref="McpParameter"/> declarations. An argument the list does not declare, a value its rule refuses and a
/// missing required argument are each refused by name.</summary>
internal sealed class McpInput {
    private readonly McpParameter[] m_parameters;

    /// <summary>Initializes a new instance of the <see cref="McpInput"/> class over its declarations.</summary>
    /// <param name="parameters">The declarations, in the order the schema lists them.</param>
    public McpInput(params McpParameter[] parameters) {
        m_parameters = parameters;

        var properties = new JsonObject();

        foreach (var parameter in parameters) { properties[parameter.Name] = parameter.Schema.DeepClone(); }

        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties };
        var required = parameters.Where(predicate: static parameter => parameter.Required).Select(selector: static parameter => (JsonNode?)parameter.Name).ToArray();

        if (required.Length > 0) { schema["required"] = new JsonArray(required); }
        schema["additionalProperties"] = false;
        Schema = JsonElement.Parse(json: schema.ToJsonString());
    }

    /// <summary>Gets the JSON Schema a client is shown for these arguments.</summary>
    public JsonElement Schema { get; }

    /// <summary>Returns these arguments with one more declared after them.</summary>
    /// <param name="parameter">The added declaration.</param>
    /// <returns>The extended arguments.</returns>
    public McpInput With(McpParameter parameter) => new(parameters: [.. m_parameters, parameter]);
    /// <summary>Reads a call's arguments against the declarations.</summary>
    /// <param name="arguments">The call's arguments, or <see langword="null"/> for none.</param>
    /// <param name="read">The admitted values by name, when this method returns <see langword="true"/>.</param>
    /// <param name="invalid">The name of the first argument refused (undeclared, refused by its rule, or required and
    /// missing), when this method returns <see langword="false"/>.</param>
    /// <returns>Whether every argument is admitted.</returns>
    public bool TryRead(IDictionary<string, JsonElement>? arguments, out McpArguments read, out string invalid) {
        var values = new Dictionary<string, JsonElement>(comparer: StringComparer.Ordinal);

        foreach (var (key, value) in (arguments ?? new Dictionary<string, JsonElement>())) {
            if ((Array.Find(array: m_parameters, match: parameter => (parameter.Name == key)) is not { } declared) || !declared.Admits(arg: value)) {
                read = default;
                invalid = key;
                return false;
            }
            values[key] = value;
        }
        if (Array.Find(array: m_parameters, match: parameter => (parameter.Required && !values.ContainsKey(key: parameter.Name))) is { } missing) {
            read = default;
            invalid = missing.Name;
            return false;
        }
        read = new McpArguments(values: values);
        invalid = string.Empty;
        return true;
    }
}

/// <summary>Builds a tool's output schema. Every object in it stays open to members it does not name: a client keeps the
/// tool list it read when it connected while the local adapter activates newer builds under it, and a closed schema
/// would make that client refuse every answer of a build that adds a member. Inputs stay closed (<see cref="McpInput"/>),
/// since the server reads them.</summary>
internal static class McpOutput {
    /// <summary>Returns <paramref name="schema"/> with every <c>additionalProperties: false</c> removed.</summary>
    /// <param name="schema">The output schema as written, naming every member a build answers with.</param>
    /// <returns>The schema clients are shown.</returns>
    public static JsonElement Schema(string schema) => Schema(root: JsonNode.Parse(json: schema)!);
    /// <summary>Returns <paramref name="schema"/> with every <c>additionalProperties: false</c> removed.</summary>
    /// <param name="schema">The output schema as exported, naming every member a build answers with.</param>
    /// <returns>The schema clients are shown.</returns>
    public static JsonElement Schema(JsonElement schema) => Schema(root: JsonNode.Parse(json: schema.GetRawText())!);

    private static JsonElement Schema(JsonNode root) {
        Open(node: root);
        return JsonElement.Parse(json: root.ToJsonString());

        static void Open(JsonNode? node) {
            switch (node) {
                case JsonObject value:
                    if (value["additionalProperties"] is JsonValue closed && closed.TryGetValue<bool>(value: out var allowed) && !allowed) { _ = value.Remove(propertyName: "additionalProperties"); }
                    foreach (var (_, child) in value) { Open(node: child); }
                    break;
                case JsonArray items:
                    foreach (var child in items) { Open(node: child); }
                    break;
            }
        }
    }
}

/// <summary>The admitted arguments of one call, read by name.</summary>
/// <param name="values">The admitted values by name.</param>
internal readonly struct McpArguments(IReadOnlyDictionary<string, JsonElement> values) {
    /// <summary>Returns a named string argument.</summary>
    /// <param name="name">The argument's name.</param>
    /// <returns>The string, or <see langword="null"/> when the call did not name it.</returns>
    public string? Text(string name) => (((values is not null) && values.TryGetValue(key: name, value: out var value)) ? value.GetString() : null);
    /// <summary>Returns a named integer argument.</summary>
    /// <param name="name">The argument's name.</param>
    /// <returns>The number, or <see langword="null"/> when the call did not name it.</returns>
    public long? Integer(string name) => (((values is not null) && values.TryGetValue(key: name, value: out var value)) ? value.GetInt64() : null);
    /// <summary>Returns a named boolean argument.</summary>
    /// <param name="name">The argument's name.</param>
    /// <param name="default">The value when the call did not name it, the declaration's default.</param>
    /// <returns>The flag.</returns>
    public bool Flag(string name, bool @default = false) => (((values is not null) && values.TryGetValue(key: name, value: out var value)) ? value.GetBoolean() : @default);
    /// <summary>Returns a named argument's raw value.</summary>
    /// <param name="name">The argument's name.</param>
    /// <returns>The value, or <see langword="null"/> when the call did not name it.</returns>
    public JsonElement? Value(string name) => (((values is not null) && values.TryGetValue(key: name, value: out var value)) ? value : null);
}
