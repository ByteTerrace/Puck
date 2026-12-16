using System.Collections.Frozen;
using System.Text.Json;
using Puck.Commands;

namespace Puck.World;

/// <summary>The engine's console verbs as every boot shape registers them (headless and rendered), read from the
/// generated catalog this assembly embeds (<c>Assets/puck.console.verbs.json</c>, written by <c>puck generate verbs</c>). It
/// answers for the registry where none exists, so <c>puck compile --validate</c> refuses an authored command that
/// takes an engine verb's name, calls an operator or unbindable verb, or calls a verb no shape registers, before any
/// World boots; and a live registry reads it (<see cref="CommandRegistry.UseVerbCatalog"/>) so an authored line
/// naming a verb only another shape registers is admitted and refused at dispatch instead.</summary>
public static class WorldConsoleVerbCatalog {
    /// <summary>The catalog's schema id.</summary>
    public const string SchemaId = "puck.console.verbs.v1";
    /// <summary>The embedded catalog's manifest resource name.</summary>
    public const string ResourceName = "Puck.World.Vocabulary.ConsoleVerbs";

    private static readonly Lazy<FrozenDictionary<string, CommandMetadata>> Verbs = new(valueFactory: static () => {
        using var stream = typeof(WorldConsoleVerbCatalog).Assembly.GetManifestResourceStream(name: ResourceName)!;

        return Parse(json: JsonDocument.Parse(utf8Json: stream));
    });

    /// <summary>Gets the number of verbs the catalog holds.</summary>
    public static int Count => Verbs.Value.Count;

    /// <summary>Returns a catalogued verb's facts by name, ignoring case.</summary>
    /// <param name="name">The verb name.</param>
    /// <returns>The verb's facts, or <see langword="null"/> when the catalog does not hold it.</returns>
    public static CommandMetadata? Lookup(string name) => (Verbs.Value.TryGetValue(key: name, value: out var metadata)
        ? metadata
        : null);

    /// <summary>Checks the catalogued grammar of a console line before a World starts. Authored commands and
    /// argument slots whose meaning depends on the running World are resolved there.</summary>
    /// <param name="line">One console command.</param>
    /// <exception cref="ArgumentException">The line fails a declared form.</exception>
    public static void ValidateLine(string line) {
        var words = System.CommandLine.Parsing.CommandLineParser.SplitCommandLine(commandLine: line).ToArray();
        if (words.Length == 0) { throw new ArgumentException(message: "A console command is required."); }
        if (Lookup(name: words[0])?.Forms is not { Count: > 0 } forms) { return; }
        var arguments = words[1..];
        if (!forms.Any(form => CommandUsage.ParseForm(form: form).Matches(words: arguments))) {
            throw new ArgumentException(message: $"Console setting '{line}' does not match the grammar. Expected {words[0]} {string.Join(separator: " | ", values: forms)}.");
        }
    }

    /// <summary>Renders a catalog document: one row per verb, ordinal-ordered by name, carrying the facts an authored
    /// command's check reads, and <c>"rendered": true</c> on a verb only a rendered World registers, so a refresh that
    /// boots headless alone can tell such a verb from one the engine no longer has.</summary>
    /// <param name="verbs">The registered verbs' facts.</param>
    /// <param name="renderedOnly">The names of the verbs no headless boot registers; none when absent.</param>
    /// <returns>The <c>puck.console.verbs.v1</c> text, LF line endings and one trailing newline.</returns>
    public static string Render(IEnumerable<CommandMetadata> verbs, IReadOnlySet<string>? renderedOnly = null) {
        ArgumentNullException.ThrowIfNull(argument: verbs);

        var rows = verbs
            .OrderBy(keySelector: static verb => verb.Name, comparer: StringComparer.Ordinal)
            .Select(selector: verb => $"    {{ \"name\": \"{JsonEncodedText.Encode(value: verb.Name)}\", \"bindable\": {((verb.Bindability == CommandBindability.Bindable) ? "true" : "false")}, \"audience\": \"{verb.Audience.ToString().ToLowerInvariant()}\", \"valueKind\": \"{verb.ValueKind.ToString().ToLowerInvariant()}\", \"wireArgs\": {(verb.AcceptsWireArgs ? "true" : "false")}{RenderForms(forms: verb.Forms)}{((renderedOnly?.Contains(item: verb.Name) ?? false) ? ", \"rendered\": true" : string.Empty)} }}");

        return $"{{\n  \"schema\": \"{SchemaId}\",\n  \"verbs\": [\n{string.Join(separator: ",\n", values: rows)}\n  ]\n}}\n";
    }
    private static string RenderForms(IReadOnlyList<string>? forms) => (forms is { Count: > 0 }
        ? $", \"forms\": [{string.Join(separator: ", ", values: forms.Select(selector: static form => $"\"{JsonEncodedText.Encode(value: form)}\""))}]"
        : string.Empty);
    /// <summary>Reads one verb row: a catalog row, or a command row of the <c>world.affordances</c> manifest, which
    /// spell a verb's facts alike.</summary>
    /// <param name="verb">The row, carrying <c>name</c>, <c>bindable</c>, <c>audience</c>, <c>valueKind</c> and
    /// <c>wireArgs</c>.</param>
    /// <returns>The verb's facts.</returns>
    /// <exception cref="KeyNotFoundException">The row lacks one of those members.</exception>
    /// <exception cref="ArgumentException">The row's <c>audience</c> or <c>valueKind</c> names no member of its enum.</exception>
    public static CommandMetadata ReadVerb(JsonElement verb) => new(
        AcceptsWireArgs: verb.GetProperty(propertyName: "wireArgs").GetBoolean(),
        Audience: Enum.Parse<CommandAudience>(ignoreCase: true, value: verb.GetProperty(propertyName: "audience").GetString()!),
        Bindability: (verb.GetProperty(propertyName: "bindable").GetBoolean() ? CommandBindability.Bindable : CommandBindability.Unbindable),
        Name: verb.GetProperty(propertyName: "name").GetString()!,
        Routing: CommandRouting.Immediate,
        ValueKind: Enum.Parse<CommandValueKind>(ignoreCase: true, value: verb.GetProperty(propertyName: "valueKind").GetString()!),
        Forms: (verb.TryGetProperty(propertyName: "forms", value: out var forms)
            ? forms.EnumerateArray().Select(selector: static form => form.GetString()!).ToArray()
            : null)
    );
    /// <summary>Reads the names of the verbs a catalog marks as registered only by a rendered World.</summary>
    /// <param name="json">The parsed <c>puck.console.verbs.v1</c> document.</param>
    /// <returns>The names, as the catalog spells them.</returns>
    /// <exception cref="InvalidDataException">The document is not a <c>puck.console.verbs.v1</c> catalog.</exception>
    public static FrozenSet<string> RenderedOnly(JsonDocument json) {
        ArgumentNullException.ThrowIfNull(argument: json);

        return [.. Rows(json: json)
            .Where(predicate: static verb => (verb.TryGetProperty(propertyName: "rendered", value: out var rendered) && rendered.GetBoolean()))
            .Select(selector: static verb => verb.GetProperty(propertyName: "name").GetString()!)];
    }
    private static JsonElement.ArrayEnumerator Rows(JsonDocument json) {
        var root = json.RootElement;

        if (!root.TryGetProperty(propertyName: "schema", value: out var schema) || (schema.GetString() != SchemaId) || !root.TryGetProperty(propertyName: "verbs", value: out var verbs)) {
            throw new InvalidDataException(message: $"The console verb catalog is not a {SchemaId} document.");
        }

        return verbs.EnumerateArray();
    }
    /// <summary>Reads a catalog document.</summary>
    /// <param name="json">The parsed <c>puck.console.verbs.v1</c> document.</param>
    /// <returns>Each verb's facts keyed by name, ignoring case.</returns>
    /// <exception cref="InvalidDataException">The document is not a <c>puck.console.verbs.v1</c> catalog.</exception>
    public static FrozenDictionary<string, CommandMetadata> Parse(JsonDocument json) {
        ArgumentNullException.ThrowIfNull(argument: json);

        return Rows(json: json).ToFrozenDictionary(
            comparer: StringComparer.OrdinalIgnoreCase,
            elementSelector: ReadVerb,
            keySelector: static verb => verb.GetProperty(propertyName: "name").GetString()!
        );
    }
}
