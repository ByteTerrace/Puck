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
    public static McpParameter Flag(string name, string description, bool @default = false) {
        var schema = new JsonObject { ["type"] = "boolean" };

        // An omitted flag reads as off, so only a flag that is on by default advertises it.
        if (@default) { schema["default"] = true; }
        schema["description"] = description;
        return new(Admits: static value => (value.ValueKind is JsonValueKind.True or JsonValueKind.False), Name: name, Schema: schema);
    }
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

    /// <summary>Returns these arguments with more declared after them.</summary>
    /// <param name="parameters">The added declarations.</param>
    /// <returns>The extended arguments.</returns>
    public McpInput With(params McpParameter[] parameters) => new(parameters: [.. m_parameters, .. parameters]);
    /// <summary>Explains a refusal <see cref="TryRead"/> named, so the next call can succeed: for a name no declaration
    /// has, the declared names nearest it with their shapes and then every declared name; for a value its rule refused,
    /// the shape the declaration takes and the value given; for a missing required one, what it is. Every word comes
    /// from the declarations, so the explanation and the schema the client was shown cannot disagree.</summary>
    /// <param name="tool">The tool the arguments are for, as the explanation names it.</param>
    /// <param name="invalid">The name <see cref="TryRead"/> refused.</param>
    /// <param name="arguments">The call's arguments.</param>
    /// <returns><c>&lt;name&gt;. &lt;explanation&gt;</c>, the text after <c>Invalid argument: </c>.</returns>
    public string Explain(string tool, string invalid, IDictionary<string, JsonElement>? arguments = null) {
        var declared = Array.Find(array: m_parameters, match: parameter => (parameter.Name == invalid));

        if (declared is null) {
            var near = Nearest(name: invalid);
            var every = string.Join(separator: ", ", values: m_parameters.Select(selector: static parameter => (parameter.Required ? $"{parameter.Name} (required)" : parameter.Name)));

            return (m_parameters.Length == 0)
                ? $"{invalid}. {tool} takes no arguments."
                : $"{invalid}. {tool} takes no argument named '{invalid}'.{((near.Length == 0) ? string.Empty : $" Nearest: {string.Join(separator: "; ", values: near.Select(selector: static parameter => $"{parameter.Name} ({Shape(schema: parameter.Schema)})"))}.")} It takes: {every}.";
        }
        if ((arguments is not null) && arguments.TryGetValue(key: invalid, value: out var given)) {
            var text = given.GetRawText();

            return $"{invalid}. It takes {Shape(schema: declared.Schema)}; got {((text.Length > 80) ? (text[..80] + "…") : text)}.";
        }
        return $"{invalid}. It is required: {Described(schema: declared.Schema)}";
    }

    // The declarations whose names are nearest a written one, closest first: the same name in another case, then names
    // sharing more of its words (timeoutSeconds and timeoutMs share "timeout"), then within a third of its length in edits;
    // when no name is near, fall back to parameters whose own declared description names the guessed word.
    private McpParameter[] Nearest(string name) {
        var words = Words(name: name);
        var limit = Math.Max(val1: 2, val2: (name.Length / 3));
        var byName = m_parameters
            .Select(selector: parameter => (Parameter: parameter, Same: string.Equals(a: parameter.Name, b: name, comparisonType: StringComparison.OrdinalIgnoreCase), Shared: Words(name: parameter.Name).Intersect(second: words).Count(), Distance: EditDistance(a: name.ToLowerInvariant(), b: parameter.Name.ToLowerInvariant())))
            .Where(predicate: entry => (entry.Same || (entry.Shared > 0) || (entry.Distance <= limit)))
            .OrderByDescending(keySelector: static entry => entry.Same)
            .ThenByDescending(keySelector: static entry => entry.Shared)
            .ThenBy(keySelector: static entry => entry.Distance)
            .Take(count: 3)
            .Select(selector: static entry => entry.Parameter)
            .ToArray();

        if (byName.Length > 0) { return byName; }
        return [.. m_parameters
            .Select(selector: (parameter, position) => (Parameter: parameter, Position: position, Match: DescriptionMatchIndex(description: (parameter.Schema["description"] as JsonValue)?.GetValue<string>(), name: name)))
            .Where(predicate: static entry => entry.Match is not null)
            .OrderBy(keySelector: static entry => entry.Match!.Value)
            .ThenBy(keySelector: static entry => entry.Position)
            .Take(count: 3)
            .Select(selector: static entry => entry.Parameter)];

        static int? DescriptionMatchIndex(string? description, string name) {
            if (string.IsNullOrEmpty(value: description) || string.IsNullOrEmpty(value: name)) { return null; }
            var searchFrom = 0;

            while (searchFrom <= (description.Length - name.Length)) {
                var index = description.IndexOf(value: name, startIndex: searchFrom, comparisonType: StringComparison.OrdinalIgnoreCase);

                if (index < 0) { return null; }
                var beforeOk = ((index == 0) || !char.IsAsciiLetterOrDigit(c: description[index - 1]));
                var afterIndex = (index + name.Length);
                var afterOk = ((afterIndex == description.Length) || !char.IsAsciiLetterOrDigit(c: description[afterIndex]));

                if (beforeOk && afterOk) { return index; }
                searchFrom = (index + 1);
            }
            return null;
        }

        static string[] Words(string name) {
            List<string> words = [];
            var start = 0;

            for (var index = 1; (index <= name.Length); index++) {
                if ((index == name.Length) || char.IsUpper(c: name[index]) || !char.IsLetterOrDigit(c: name[index])) {
                    if (index > start) { words.Add(item: name[start..index].Trim(trimChars: ['_', '-', '.']).ToLowerInvariant()); }
                    start = index;
                }
            }
            return [.. words.Where(predicate: static word => (word.Length > 1))];
        }
    }
    // The Levenshtein distance between two names.
    private static int EditDistance(string a, string b) {
        var previous = new int[(b.Length + 1)];
        var current = new int[(b.Length + 1)];

        for (var j = 0; (j <= b.Length); j++) { previous[j] = j; }
        for (var i = 1; (i <= a.Length); i++) {
            current[0] = i;
            for (var j = 1; (j <= b.Length); j++) {
                current[j] = Math.Min(val1: Math.Min(val1: (previous[j] + 1), val2: (current[(j - 1)] + 1)), val2: (previous[(j - 1)] + ((a[(i - 1)] == b[(j - 1)]) ? 0 : 1)));
            }
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }
    // A declaration's shape and meaning, as one phrase: "an integer in 1..120000, default 30000: Deadline …".
    private static string Described(JsonObject schema) => $"{Shape(schema: schema)}{((schema["description"] is JsonValue description) ? $": {description.GetValue<string>()}" : ".")}";
    // A declaration's shape alone, read from its schema.
    private static string Shape(JsonObject schema) {
        var type = (schema["type"] as JsonValue)?.GetValue<string>();
        var shape = type switch {
            _ when (schema["enum"] is JsonArray values) => $"one of {string.Join(separator: ", ", values: values.Select(selector: static value => $"'{value}'"))}",
            "integer" => $"an integer{((schema["minimum"], schema["maximum"]) is ({ } minimum, { } maximum) ? $" in {minimum}..{maximum}" : string.Empty)}",
            "boolean" => "true or false",
            "string" => $"a nonempty string{((schema["pattern"] is JsonValue pattern) ? $" matching {pattern}" : string.Empty)}",
            "array" => $"a nonempty array{((schema["items"]?["enum"] is JsonArray items) ? $" of {string.Join(separator: ", ", values: items.Select(selector: static value => $"'{value}'"))}" : ((schema["items"]?["type"] is JsonValue item) ? $" of {item}s" : string.Empty))}",
            "object" => $"an object{((schema["required"] is JsonArray required) ? $" with {string.Join(separator: ", ", values: required)}" : string.Empty)}",
            _ => "a value",
        };

        return ((schema["default"] is { } @default) ? $"{shape}, default {@default.ToJsonString()}" : shape);
    }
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

/// <summary>Builds a tool's output schema: the members an answer carries, one level deep. No client needs more to call a
/// tool or read its answer, and every definition is in an agent's context whether it calls the tool or not; what nested
/// members hold is documented in <c>src/Puck.Mcp/README.md</c> and read off the answer. Every object stays open to members
/// it does not name, requires none, and holds values it does not list: a client keeps the tool list it read when it
/// connected while the local adapter activates newer builds under it, and a closed schema would make that client refuse
/// every answer of a build that adds a member or a value, or leaves one out. The listed values stay readable in the
/// description. Inputs stay closed (<see cref="McpInput"/>), since the server reads them.</summary>
internal static class McpOutput {
    /// <summary>Returns the outline of <paramref name="schema"/>.</summary>
    /// <param name="schema">The output schema as written.</param>
    /// <returns>The schema clients are shown.</returns>
    public static JsonElement Schema(string schema) => Schema(schema: JsonElement.Parse(json: schema));
    /// <summary>Returns the outline of <paramref name="schema"/>: each member with its type, unless it may be null, and, for
    /// a closed set of values, those it knows.</summary>
    /// <param name="schema">The output schema as written or exported, naming every member a build answers with.</param>
    /// <returns>The schema clients are shown.</returns>
    public static JsonElement Schema(JsonElement schema) {
        var properties = new JsonObject();

        foreach (var member in schema.GetProperty(propertyName: "properties").EnumerateObject()) {
            var outline = new JsonObject();

            // A member of any shape (a CLI's own usage report) is exported as the schema true.
            if (member.Value.ValueKind != JsonValueKind.Object) {
                properties[member.Name] = outline;
                continue;
            }
            if (member.Value.TryGetProperty(propertyName: "type", value: out var type) && (type.ValueKind == JsonValueKind.String)) { outline["type"] = type.GetString(); }
            if (member.Value.TryGetProperty(propertyName: "enum", value: out var values)) {
                outline["description"] = $"One of: {string.Join(separator: ", ", values: values.EnumerateArray().Where(predicate: static value => (value.ValueKind != JsonValueKind.Null)).Select(selector: static value => value.ToString()))}.";
            }
            properties[member.Name] = outline;
        }
        return JsonElement.Parse(json: new JsonObject { ["type"] = "object", ["properties"] = properties }.ToJsonString());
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
