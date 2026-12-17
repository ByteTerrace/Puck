namespace Puck.Cli.Analysis;

// The one kind vocabulary of the C# analysis verbs: what `--kind` takes and what a record's kind column prints, in
// `puck declarations` (read off syntax) and `puck references` (read off symbols) alike. A kind is a type kind (class,
// delegate, enum, interface, record, struct), a member kind (ctor, event, field, method, property) or `namespace`;
// `type` and `member` name every kind of each. The syntax tier declares no namespace, so only the semantic tier takes
// `namespace`. Nothing here names a compiler type, so building either verb's help loads no compiler; the semantic tier
// maps a symbol onto these words itself (ReferencesCommand.KindOf).
public static class AnalysisKinds {
    public const string Namespace = "namespace";
    public const string TypeGroup = "type";
    public const string MemberGroup = "member";

    public static readonly IReadOnlySet<string> TypeKinds = new HashSet<string>(
        collection: ["class", "delegate", "enum", "interface", "record", "struct"],
        comparer: StringComparer.Ordinal
    );
    public static readonly IReadOnlySet<string> MemberKinds = new HashSet<string>(
        collection: ["ctor", "event", "field", "method", "property"],
        comparer: StringComparer.Ordinal
    );

    /// <summary>Whether a declared simple name is the one a query names: exactly, or holding it; ordinal, or in any
    /// case.</summary>
    public static bool Matches(string candidate, string name, bool contains, bool ignoreCase) {
        var comparison = (ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

        return (contains ? candidate.Contains(comparisonType: comparison, value: name) : candidate.Equals(comparisonType: comparison, value: name));
    }
    // The words --kind takes, for help and for the error naming an unknown one.
    public static string Known(bool namespaces) => string.Join(
        separator: ", ",
        values: new[] { TypeGroup, MemberGroup }.Concat(second: (namespaces ? [Namespace] : [])).Concat(second: TypeKinds.Concat(second: MemberKinds).Order(comparer: StringComparer.Ordinal))
    );
    // The kinds a comma-separated --kind value selects, each group word expanded to its kinds; `absent` when the value
    // is absent. Null, with the error written, for an unknown word or a value naming none.
    public static IReadOnlySet<string>? Parse(string verb, string? raw, IReadOnlySet<string> absent, bool namespaces) {
        if (raw is null) {
            return absent;
        }

        var kinds = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var token in raw.Split(options: (StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), separator: ',').Select(selector: static token => token.ToLowerInvariant())) {
            if (token == TypeGroup) {
                kinds.UnionWith(other: TypeKinds);
            } else if (token == MemberGroup) {
                kinds.UnionWith(other: MemberKinds);
            } else if (TypeKinds.Contains(item: token) || MemberKinds.Contains(item: token) || (namespaces && (token == Namespace))) {
                _ = kinds.Add(item: token);
            } else {
                Console.Error.WriteLine(value: $"{verb}: unknown kind '{token}' (known: {Known(namespaces: namespaces)}).");

                return null;
            }
        }

        // A value whose tokens are all empty (`--kind ,`) names no kind; selecting nothing would answer every query
        // "not found", so it is a usage error like any other bad value.
        if (kinds.Count == 0) {
            Console.Error.WriteLine(value: $"{verb}: --kind named no kind (known: {Known(namespaces: namespaces)}).");

            return null;
        }

        return kinds;
    }
}
