using Puck.Assets.Documents;

namespace Puck.Commands;

/// <summary>
/// Which registered verbs a line that names none probably meant, read from the registry alone: the refusal of an
/// unknown verb and of a <c>help</c> prefix that matches nothing answer with these, each with the grammar it takes, so
/// the next line can be right without a round of <c>help</c>.
/// </summary>
/// <remarks>
/// <para>A verb is near the written name in any of three ways. It <b>holds a word</b> the name used after its namespace
/// (<c>world.go</c> → <c>debug.go</c>; <c>world.instances</c> → <c>world.instance.status</c>; <c>world.bodies</c> → the
/// <c>body.*</c> verbs), singular and plural read as one word; a word that is several verbs' namespace, or that more
/// verbs share under one prefix than <see cref="ListedPerPrefix"/>, is named as the prefix with <c>help</c> on it. Its
/// <b>form spells that word</b> as a literal, including optional clauses, or as an argument in the same namespace
/// (<c>world.tick</c> → <c>world.wait until &lt;tick&gt;</c>), answered as that one form. Or it is
/// the same name <b>misspelled</b>: as many dotted segments, each differing one near by
/// <see cref="DocumentNearestNames.Distance"/>, the rule every document refusal suggests by
/// (<c>world.stat</c> → <c>world.state</c>), measured per segment so a shared namespace never makes two unrelated words
/// near.</para>
/// <para>A verb in the written name's own namespace ranks above one in another, a word met where the name had it (a
/// verb's last segment) above one met deeper in, a verb named for the word or led by it above one that only accepts it
/// in a clause, and a one-edit slip beside the own-namespace matches; each further
/// edit ranks a misspelling lower. Ties go in ordinal order, so the same registry answers the same line the same way. A
/// name nothing is near answers nothing: no suggestion is invented.</para>
/// </remarks>
internal static class CommandNearestVerbs {
    /// <summary>The most suggestions one refusal carries.</summary>
    internal const int MaxSuggestions = 5;
    /// <summary>The most verbs sharing a word under one prefix that are named one by one; more are named as the
    /// prefix.</summary>
    internal const int ListedPerPrefix = 4;
    // The longest one suggestion's text, its forms included, before it is cut.
    private const int SuggestionCharacters = 200;
    // The longest run of a verb's forms a suggestion spells out; the forms past it are named by `help <verb>`.
    private const int FormCharacters = 80;

    /// <summary>One verb a suggestion may name.</summary>
    /// <param name="Name">The verb's canonical name.</param>
    /// <param name="Forms">Its declared argument forms, or <see langword="null"/> for a verb that declares none.</param>
    internal readonly record struct Candidate(string Name, CommandForms? Forms);

    /// <summary>Spells the suggestions for a written name as one clause, or nothing when no verb is near.</summary>
    /// <param name="written">The name the line led with.</param>
    /// <param name="candidates">The verbs the caller could have named.</param>
    /// <returns>For example <c>debug.go; gallery.go</c>; empty when nothing is near.</returns>
    internal static string Spell(string written, IEnumerable<Candidate> candidates) => string.Join(separator: "; ", values: Among(candidates: candidates, written: written));

    /// <summary>Finds the verbs nearest a written name, each as the text a suggestion names it by: the verb with its
    /// declared forms, the one form that spells the written word, or a prefix with its verb count.</summary>
    /// <param name="written">The name the line led with.</param>
    /// <param name="candidates">The verbs the caller could have named.</param>
    /// <returns>Up to <see cref="MaxSuggestions"/> suggestions, nearest first; empty when none is near.</returns>
    internal static string[] Among(string written, IEnumerable<Candidate> candidates) {
        var segments = written.Split(separator: '.', options: StringSplitOptions.RemoveEmptyEntries);

        if (segments.Length == 0) {
            return [];
        }

        // The namespace is the written name's first segment when it has several; its words are the rest, or the whole
        // name when it has one segment.
        var space = ((segments.Length > 1) ? segments[0] : null);
        var words = ((segments.Length > 1) ? segments[1..] : segments);
        var stems = words.SelectMany(selector: Stems).ToHashSet(comparer: StringComparer.Ordinal);
        var verbs = candidates.DistinctBy(keySelector: static candidate => candidate.Name, comparer: StringComparer.OrdinalIgnoreCase).ToArray();
        var found = new Dictionary<string, int>(comparer: StringComparer.Ordinal);

        void Offer(string text, int rank) {
            var clipped = ((text.Length > SuggestionCharacters) ? (text[..(SuggestionCharacters - 1)] + "…") : text);

            if (!found.TryGetValue(key: clipped, value: out var held) || (rank < held)) {
                found[clipped] = rank;
            }
        }
        bool InSpace(string[] parts) => ((space is not null) && string.Equals(a: parts[0], b: space, comparisonType: StringComparison.OrdinalIgnoreCase));
        bool Holds(string word) => Stems(word: word).Any(predicate: stems.Contains);

        // A verb that holds one of the written words, grouped by its prefix through that word.
        var holding = new List<(Candidate Verb, string[] Parts, int At)>();

        foreach (var verb in verbs) {
            var parts = verb.Name.Split(separator: '.');
            var at = Array.FindIndex(array: parts, match: Holds);

            if (at >= 0) {
                holding.Add(item: (verb, parts, at));
            }
        }
        foreach (var group in holding.GroupBy(keySelector: static entry => string.Join(separator: '.', values: entry.Parts[..(entry.At + 1)]), comparer: StringComparer.OrdinalIgnoreCase)) {
            var members = group.ToArray();
            var nested = members.Count(predicate: static entry => (entry.At < (entry.Parts.Length - 1)));

            // A word that is the namespace of several verbs, or that more verbs share than a refusal lists, names its prefix.
            if ((members.Length > ListedPerPrefix) || ((members[0].At == 0) && (nested > 1))) {
                Offer(rank: (InSpace(parts: members[0].Parts) ? 2 : 4), text: $"{group.Key}.* ({members.Length} verbs; help {group.Key})");

                continue;
            }
            foreach (var (verb, parts, at) in members) {
                // Met where the written name had it: the verb's last segment, as the written word was the name's.
                Offer(rank: ((InSpace(parts: parts) ? 1 : 3) + ((at == (parts.Length - 1)) ? 0 : 1)), text: Describe(verb: verb));
            }
        }

        // Look inside optional clauses too. A slot names a subject a command takes, never a literal to type.
        // Only match slots in the guessed namespace, so a common argument like <name> does not match every verb.
        bool NamesSlot(IReadOnlyList<CommandUsageToken> tokens) {
            foreach (var token in tokens) {
                if (((token.Kind == CommandUsageTokenKind.Slot) && token.Names.Any(predicate: Holds)) ||
                    ((token.Kind == CommandUsageTokenKind.Optional) && NamesSlot(tokens: token.Group))) { return true; }
            }
            return false;
        }

        foreach (var verb in verbs) {
            if (verb.Forms is not { } forms) {
                continue;
            }

            var local = InSpace(parts: verb.Name.Split(separator: '.'));
            for (var index = 0; (index < forms.Forms.Count); index++) {
                var tokens = forms.Usages[index].Tokens;

                // A word or an argument the form leads its line with says what the verb does. One inside an optional
                // clause ([instance:<name>]) or a compound one the argument parser cannot read is only something the
                // verb accepts, and many verbs accept the same clause, so it never outranks a verb named for the word.
                if (tokens.Any(predicate: token => ((token.Kind == CommandUsageTokenKind.Word) && token.Names.Any(predicate: Holds)))) {
                    Offer(rank: (local ? 1 : 3), text: $"{verb.Name} {forms.Forms[index]}");
                } else if (!local) {
                    continue;
                } else if (tokens.Any(predicate: token => ((token.Kind == CommandUsageTokenKind.Slot) && token.Names.Any(predicate: Holds)))) {
                    Offer(rank: 2, text: $"{verb.Name} {forms.Forms[index]}");
                } else if (CommandUsage.LiteralWords(form: forms.Forms[index]).Any(predicate: Holds)) {
                    Offer(rank: 3, text: $"{verb.Name} {forms.Forms[index]}");
                } else if (NamesSlot(tokens: tokens)) {
                    Offer(rank: 4, text: $"{verb.Name} {forms.Forms[index]}");
                }
            }
        }

        // The same name misspelled: as many segments, each that differs near by the document rule; a closer spelling
        // ranks higher.
        foreach (var verb in verbs) {
            var parts = verb.Name.Split(separator: '.');

            if (parts.Length != segments.Length) {
                continue;
            }

            var edits = 0;

            for (var index = 0; (index < parts.Length) && (edits >= 0); index++) {
                if (!string.Equals(a: parts[index], b: segments[index], comparisonType: StringComparison.OrdinalIgnoreCase)) {
                    edits = ((DocumentNearestNames.Distance(candidate: parts[index], name: segments[index]) is { } distance) ? (edits + distance) : -1);
                }
            }
            if (edits > 0) {
                Offer(rank: (2 * edits), text: Describe(verb: verb));
            }
        }

        return [.. found
            .OrderBy(keySelector: static entry => entry.Value)
            .ThenBy(keySelector: static entry => entry.Key, comparer: StringComparer.Ordinal)
            .Take(count: MaxSuggestions)
            .Select(selector: static entry => entry.Key)];
    }

    // A verb as a suggestion names it: with the forms it declares, so the line can be written from the refusal, as many
    // whole forms as fit a short run and `| …` for the rest, which `help <verb>` spells.
    private static string Describe(Candidate verb) {
        if (verb.Forms is not { } forms) { return verb.Name; }
        var shown = new List<string>();
        var length = 0;

        foreach (var form in forms.Forms) {
            if ((shown.Count > 0) && ((length + form.Length) > FormCharacters)) { return $"{verb.Name} {string.Join(separator: " | ", values: shown)} | …"; }
            if ((shown.Count == 0) && (form.Length > FormCharacters)) { return $"{verb.Name} …"; }
            shown.Add(item: form);
            length += (form.Length + 3);
        }
        return $"{verb.Name} {string.Join(separator: " | ", values: shown)}";
    }
    // A word and its singular readings, lower-cased (bodies, body; instances, instance; boxes, box), so the plural a
    // line guessed meets the singular a verb is spelled with; one-letter readings are dropped.
    private static IEnumerable<string> Stems(string word) {
        var lower = word.ToLowerInvariant();
        string[] readings = [
            lower,
            .. (lower.EndsWith(value: "ies", comparisonType: StringComparison.Ordinal) ? [lower[..^3] + "y"] : (string[])[]),
            .. (lower.EndsWith(value: "es", comparisonType: StringComparison.Ordinal) ? [lower[..^2]] : (string[])[]),
            .. (lower.EndsWith(value: 's') ? [lower[..^1]] : (string[])[]),
        ];

        return readings.Where(predicate: static reading => (reading.Length >= 2));
    }
}
