using Puck.Assets.Documents;

namespace Puck.Commands;

/// <summary>
/// What answers a line that names no registered verb: the verbs it was probably after, each with the grammar it takes
/// and what it says it does, or that there is none and where to look. The refusal of an unknown verb and of a
/// <c>help</c> prefix that matches nothing both end with it, so the next line can be right without a round of
/// <c>help</c>.
/// </summary>
/// <remarks>
/// <para>Everything is read from what the verbs say about themselves: their names, the forms they declare
/// (<see cref="CommandForms"/>) and their purpose, the opening clause of their description
/// (<see cref="PurposeOf"/>). A guess is a namespace and words (the namespace <c>world</c> and the word <c>step</c>); one whose first segment no verb uses
/// as a namespace is words alone. How near a verb is to it, nearest first, is a <see cref="Nearness"/>.</para>
/// <para>Only the nearest and what stands one step behind it are answered, at most <see cref="MaxSuggestions"/>, so one
/// good answer is not buried under passing matches. Within a step a verb that only reads comes before one that changes
/// something, then one whose purpose speaks the word sooner, then ordinal order, so the same registry answers the same
/// line the same way. Evidence many verbs share (a clause a dozen take, such as <c>[instance:&lt;name&gt;]</c>, or a word
/// dozens of purposes hold) says nothing of any one of them and is not evidence. Each suggestion carries its verb's
/// purpose, so a guess several verbs could answer is left to the caller to settle instead of being settled
/// wrongly.</para>
/// </remarks>
internal static class CommandNearestVerbs {
    /// <summary>The most suggestions one refusal carries (and the most of one prefix named one by one, or of another
    /// namespace or optional clause).</summary>
    internal const int MaxSuggestions = 4;

    // The most verbs whose purposes may hold a word before the word stops telling them apart.
    private const int SpokenByFew = 10;
    // A purpose that speaks the word within this many words is about it; a later mention is not offered.
    private const int LeadingWords = 8;
    // A purpose that says the whole phrase ("the world steps") is stronger than a single word.
    private const int WholePhrase = -1;
    // The longest form text and purpose a suggestion spells.
    private const int FormCharacters = 80;
    private const int PurposeCharacters = 100;

    // How near a verb is to a written name.
    private enum Nearness {
        // The same name in another number (world.rows, world.row), or a spelling correction when nothing
        // explains the written words (world.wiat, world.wait).
        Slip,
        // Named for the words: a verb whose name the written one goes on past (world.row.get), or goes on past the written
        // one (world.state.cell), is the same words in another order (world.state.body, body.state), holds the words in the
        // written namespace (world.instances, world.instance.status), leads a form with the word (world.pause, world.rate
        // pause), or is a whole namespace of that name (world.bodies, body.*).
        Named,
        // In the written namespace and about the words: leads a form with an argument of that name, opens its purpose with
        // them within LeadingWords, or, when nothing else is found, takes them in a clause few others do.
        Related,
        // The same words under another namespace (host.window, world.window), when few share them.
        Elsewhere,
    }

    /// <summary>One verb a suggestion may name.</summary>
    /// <param name="Name">The verb's canonical name.</param>
    /// <param name="Grammar">The text that follows the verb in a line, or <see langword="null"/> when it declares none.</param>
    /// <param name="Forms">Its declared argument forms, or <see langword="null"/> for a verb that declares none.</param>
    /// <param name="Purpose">What it does, in a clause (<see cref="PurposeOf"/>).</param>
    internal readonly record struct Candidate(string Name, string? Grammar, CommandForms? Forms, string Purpose);

    private readonly record struct Suggestion(string Text, string Key, Nearness Nearness, bool Reads, int Spoken);
    // A guess read against the registry: its segments, the namespace it names (null when no verb uses it), and its words.
    private readonly record struct Guess(string[] Segments, string? Space, string[] Words);

    /// <summary>Spells what answers a written name as the clause a refusal ends with.</summary>
    /// <param name="written">The name the line led with.</param>
    /// <param name="candidates">The verbs the caller could have named.</param>
    /// <returns>For example <c>nearest: world.rate pause [instance:&lt;name&gt;] (reads …); `help &lt;verb&gt;` describes
    /// one</c>, or that no verb is named for it or says it does it and where the verbs are listed.</returns>
    internal static string Answer(string written, IEnumerable<Candidate> candidates) {
        var verbs = candidates.DistinctBy(keySelector: static candidate => candidate.Name, comparer: StringComparer.OrdinalIgnoreCase).ToArray();
        var near = Among(candidates: verbs, written: written);

        if (near.Length > 0) { return $"nearest: {string.Join(separator: "; ", values: near)}; `help <verb>` describes one"; }

        var space = written.Split(separator: '.')[0];
        var family = verbs.Count(predicate: verb => IsIn(space: space, verb: verb.Name));

        return ("no verb here is named for it or says it does it; `help --names` lists every verb" +
            ((family > 0) ? $", `help {space}.` describes the {family} under {space}" : string.Empty));
    }
    /// <summary>Finds the verbs nearest a written name, each as the text a suggestion names it by: the verb with its
    /// grammar, or the form that matched, then its purpose; or a prefix with its verb count.</summary>
    /// <param name="written">The name the line led with.</param>
    /// <param name="candidates">The verbs the caller could have named.</param>
    /// <returns>Up to <see cref="MaxSuggestions"/> suggestions, nearest first; empty when none is near.</returns>
    internal static string[] Among(string written, IEnumerable<Candidate> candidates) {
        var verbs = candidates.DistinctBy(keySelector: static candidate => candidate.Name, comparer: StringComparer.OrdinalIgnoreCase).ToArray();
        var segments = written.ToLowerInvariant().Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '.');

        if (segments.Length == 0) { return []; }

        var space = (((segments.Length > 1) && verbs.Any(predicate: verb => IsIn(space: segments[0], verb: verb.Name))) ? segments[0] : null);
        var guess = new Guess(Segments: segments, Space: space, Words: WordsOf(segments: ((segments.Length > 1) ? segments[1..] : segments)));
        var found = Find(guess: guess, verbs: verbs);

        // A first segment no verb uses as a namespace may name what the guess is about (channel.logical, body.channels); a
        // verb that only speaks of it does not answer the rest.
        if ((found.Count == 0) && (segments.Length > 1) && (space is null)) {
            found = [.. Find(guess: new Guess(Segments: segments, Space: null, Words: WordsOf(segments: segments[..1])), verbs: verbs).Where(predicate: static suggestion => (suggestion.Nearness <= Nearness.Named))];
        }
        if (found.Count == 0) { return []; }
        var nearest = found.Min(selector: static suggestion => suggestion.Nearness);

        return [.. found
            .Where(predicate: suggestion => (suggestion.Nearness <= ((nearest == Nearness.Slip) ? nearest : (nearest + 1))))
            .OrderBy(keySelector: static suggestion => suggestion.Nearness)
            .ThenByDescending(keySelector: static suggestion => suggestion.Reads)
            .ThenBy(keySelector: static suggestion => suggestion.Spoken)
            .ThenBy(keySelector: static suggestion => suggestion.Key, comparer: StringComparer.Ordinal)
            .Take(count: MaxSuggestions)
            .Select(selector: static suggestion => suggestion.Text)];
    }
    /// <summary>Returns what a verb says it does: the opening clause of its description, past a leading spelling of its
    /// own usage, cut to a short run of whole words.</summary>
    /// <param name="name">The verb's name.</param>
    /// <param name="description">Its description, as <c>help --full</c> lists it.</param>
    /// <param name="forms">Its declared forms, or <see langword="null"/>.</param>
    /// <returns>The clause, with no closing period; empty for an empty description.</returns>
    internal static string PurposeOf(string name, string description, CommandForms? forms) {
        var text = description.AsSpan().Trim();

        if ((forms is not null) && text.StartsWith(value: forms.Spelling, comparisonType: StringComparison.Ordinal)) {
            text = text[forms.Spelling.Length..];
        } else if (text.StartsWith(comparisonType: StringComparison.Ordinal, value: name) && (text.IndexOf(comparisonType: StringComparison.Ordinal, value: " — ") is >= 0 and var dash)) {
            text = text[dash..];
        }
        text = text.TrimStart(trimChars: " —-:.");
        foreach (var stop in ((ReadOnlySpan<string>)[". ", ": ", " — ", " ("])) {
            if (text.IndexOf(comparisonType: StringComparison.Ordinal, value: stop) is > 0 and var at) { text = text[..at]; }
        }
        text = text.TrimEnd(trimChars: " .;,");
        return Clip(length: PurposeCharacters, text: text.ToString());
    }

    private static List<Suggestion> Find(Guess guess, Candidate[] verbs) {
        var (segments, space, words) = guess;
        var found = new List<Suggestion>();

        // A name of punctuation alone (world.-) asks for nothing.
        if (words.Length == 0) { return found; }
        var spoken = Spoken(guess: guess, verbs: verbs);
        // A word many purposes hold tells none apart, so a purpose that speaks it is no evidence; it still orders verbs found
        // by other evidence.
        var telling = (spoken.Count <= SpokenByFew);
        // The verbs the written name leads into, and those of its namespace whose names hold its words, by the prefix they
        // share through the last of them.
        var holding = new List<(Candidate Verb, string Prefix)>();
        var elsewhere = new List<Candidate>();
        var accepting = new List<Candidate>();
        var typos = new List<Candidate>();
        var parents = 0;
        var named = false;

        void Offer(Candidate verb, Nearness nearness, string? grammar = null) => found.Add(item: new Suggestion(
            Key: verb.Name,
            Nearness: nearness,
            Reads: Reads(purpose: verb.Purpose),
            Spoken: spoken.GetValueOrDefault(defaultValue: int.MaxValue, key: verb.Name),
            Text: Describe(grammar: (grammar ?? verb.Grammar), purpose: verb.Purpose, verb: verb.Name)
        ));

        foreach (var verb in verbs) {
            var parts = verb.Name.ToLowerInvariant().Split(separator: '.');
            var local = ((space is null) || (parts[0] == space));
            var own = WordsOf(segments: ((parts.Length > 1) ? parts[1..] : parts));

            if ((parts.Length == segments.Length) && segments.Zip(second: parts).All(predicate: static pair => IsSameWord(left: pair.First, right: pair.Second))) {
                named = true;
                Offer(nearness: Nearness.Slip, verb: verb);
            } else if ((parts.Length >= 2) && (parts.Length < segments.Length) && segments.AsSpan(start: 0, length: parts.Length).SequenceEqual(other: parts)) {
                parents++;
                Offer(nearness: Nearness.Named, verb: verb);
            } else if ((parts.Length > segments.Length) && (segments.Length > 1) && parts.AsSpan(start: 0, length: segments.Length).SequenceEqual(other: segments)) {
                holding.Add(item: (verb, string.Join(separator: '.', value: segments)));
            } else if ((words.Length > 1) && IsSameWords(left: words, right: WordsOf(segments: parts))) {
                named = true;
                Offer(nearness: Nearness.Named, verb: verb);
            } else if (IsSameWords(left: words, right: own)) {
                named = true;
                if ((space is null) || (words.Length > 1)) { Offer(nearness: Nearness.Named, verb: verb); } else { elsewhere.Add(item: verb); }
            } else if (local && Holds(within: own, words: words)) {
                holding.Add(item: (verb, PrefixThrough(parts: parts, word: words[^1])));
            } else if (local && (words.Length == 1) && (LedForms(slots: false, verb: verb, word: words[0]) is { } keyword)) {
                Offer(grammar: keyword, nearness: Nearness.Named, verb: verb);
            } else if ((space is not null) && local && (words.Length == 1) && (LedForms(slots: true, verb: verb, word: words[0]) is { } argument)) {
                Offer(grammar: argument, nearness: Nearness.Related, verb: verb);
            } else if (telling && spoken.TryGetValue(key: verb.Name, value: out var at) && (at < LeadingWords)) {
                Offer(nearness: ((at == WholePhrase) ? Nearness.Named : Nearness.Related), verb: verb);
            } else if (IsSlip(parts: parts, segments: segments)) {
                typos.Add(item: verb);
            } else if ((space is not null) && local && (verb.Forms is { } forms) && words.All(predicate: word => forms.Forms.Any(predicate: form => CommandUsage.LiteralWords(form: form).Any(predicate: literal => IsSameWord(left: word, right: literal))))) {
                accepting.Add(item: verb);
            }
        }
        foreach (var group in holding.GroupBy(comparer: StringComparer.Ordinal, keySelector: static entry => entry.Prefix)) {
            var members = group.ToArray();

            if (members.Length > MaxSuggestions) {
                found.Add(item: Family(count: members.Length, nearness: Nearness.Named, prefix: group.Key));
            } else {
                foreach (var (verb, _) in members) { Offer(nearness: Nearness.Named, verb: verb); }
            }
        }
        if (elsewhere.Count <= MaxSuggestions) { foreach (var verb in elsewhere) { Offer(nearness: Nearness.Elsewhere, verb: verb); } }
        if ((accepting.Count <= MaxSuggestions) && !found.Any(predicate: static suggestion => (suggestion.Nearness < Nearness.Elsewhere))) { foreach (var verb in accepting) { Offer(nearness: Nearness.Related, verb: verb); } }
        // A word that is a namespace names its verbs, unless a verb itself has that name: world.go is after the verb that
        // goes somewhere, not the game of Go.
        if (!named && (words.Length == 1)) {
            foreach (var family in verbs.Where(predicate: static verb => verb.Name.Contains(value: '.')).GroupBy(comparer: StringComparer.OrdinalIgnoreCase, keySelector: static verb => verb.Name.Split(separator: '.')[0])) {
                if (!string.Equals(a: family.Key, b: space, comparisonType: StringComparison.OrdinalIgnoreCase) && IsSameWord(left: family.Key.ToLowerInvariant(), right: words[0])) {
                    found.Add(item: Family(count: family.Count(), nearness: Nearness.Named, prefix: family.Key));
                }
            }
        }
        // A real word can be one edit from a different command (clock/flock, level/lever). Correct the
        // spelling only if the registry has no evidence for the words as written. A shorter parent alone
        // says nothing about a misspelled last segment (world.state.hahs).
        if ((elsewhere.Count == 0) && (found.Count == parents)) {
            foreach (var typo in typos) { Offer(nearness: Nearness.Slip, verb: typo); }
        }
        // If no namespace was a match, try the purposes of all verbs (world.teleport, body.pose).
        // Never reopen a discarded crowd of names such as every board game's move for body.move.
        if ((space is not null) && (found.Count == 0) && (elsewhere.Count == 0)) { return Find(guess: (guess with { Space = null }), verbs: verbs); }
        return found;
    }
    // Where each verb's purpose first speaks the words, over the written namespace or every verb when it names none. A word
    // that is a namespace speaks for that namespace's own verbs, so they are left to it.
    private static Dictionary<string, int> Spoken(Guess guess, Candidate[] verbs) {
        var spoken = new Dictionary<string, int>(comparer: StringComparer.Ordinal);

        foreach (var verb in verbs) {
            if ((guess.Space is { } space) ? !IsIn(space: space, verb: verb.Name) : guess.Words.Any(predicate: word => IsIn(space: word, verb: verb.Name))) { continue; }
            var purpose = WordsIn(text: verb.Purpose);

            if (Holds(within: purpose, words: guess.Words)) {
                var at = Array.FindIndex(array: purpose, match: word => IsSameWord(left: guess.Words[0], right: word));
                var phrase = ((guess.Space is { } subject) && (guess.Words.Length == 1) && (at is > 0 and < LeadingWords) &&
                    (purpose[(at - 1)] == subject) && verb.Purpose.Contains(value: $"{subject} {purpose[at]}", comparisonType: StringComparison.OrdinalIgnoreCase));

                spoken[verb.Name] = (phrase ? WholePhrase : at);
            }
        }
        return spoken;
    }
    // The forms of a verb that name a word where their line starts, or null when none does: as a keyword (pause, until
    // <tick>'s until), or as the argument that leads or follows one keyword (<ticks>, until <tick>). A form's optional words
    // are only something it accepts.
    private static string? LedForms(Candidate verb, string word, bool slots) {
        if (verb.Forms is not { } forms) { return null; }
        bool Names(CommandUsageToken token, CommandUsageTokenKind kind) => ((token.Kind == kind) && token.Names.Any(predicate: name => IsSameWord(left: word, right: name.ToLowerInvariant())));
        var led = new List<string>();

        for (var index = 0; (index < forms.Forms.Count); index++) {
            var tokens = forms.Usages[index].Tokens;

            if (tokens.Count == 0) { continue; }
            if (slots
                ? (Names(kind: CommandUsageTokenKind.Slot, token: tokens[0]) || ((tokens.Count == 2) && (tokens[0].Kind == CommandUsageTokenKind.Word) && Names(kind: CommandUsageTokenKind.Slot, token: tokens[1])))
                : Names(kind: CommandUsageTokenKind.Word, token: tokens[0])) { led.Add(item: forms.Forms[index]); }
        }
        return ((led.Count == 0) ? null : string.Join(separator: " | ", values: led));
    }
    private static Suggestion Family(string prefix, int count, Nearness nearness) => new(
        Key: prefix,
        Nearness: nearness,
        Reads: true,
        Spoken: 0,
        Text: $"{prefix}.* ({count} verbs, `help {prefix}.`)"
    );
    // A suggestion's text: the verb, as much of its grammar as fits a short run, and its purpose.
    private static string Describe(string verb, string? grammar, string purpose) =>
        $"{verb}{((grammar is null) ? string.Empty : $" {Clip(length: FormCharacters, text: grammar)}")}{((purpose.Length == 0) ? string.Empty : $" ({char.ToLowerInvariant(c: purpose[0])}{purpose[1..]})")}";
    private static string Clip(string text, int length) {
        if (text.Length <= length) { return text; }
        var cut = text.LastIndexOf(startIndex: (length - 1), value: ' ');

        return $"{text[..((cut > 0) ? cut : length)].TrimEnd(trimChars: [' ', ',', '|'])} …";
    }
    private static bool IsIn(string space, string verb) => ((verb.Length > space.Length) && (verb[space.Length] == '.') && verb.StartsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: space));
    // Whether a purpose opens by saying the verb reads something back.
    private static bool Reads(string purpose) => ((WordsIn(text: purpose) is [var first, ..]) && (first is "reads" or "reports" or "lists" or "echoes" or "shows" or "prints" or "counts" or "measures"));
    // The same segments, each in another number or misspelled where it differs.
    private static bool IsSlip(string[] segments, string[] parts) => ((segments.Length == parts.Length) &&
        segments.Zip(second: parts).All(predicate: static pair => (IsSameWord(left: pair.First, right: pair.Second) || IsMisspelled(meant: pair.Second, written: pair.First))));
    // A misspelling is two neighbouring letters swapped, or one edit: tighter than DocumentNearestNames, since a
    // console's short words lie close together (rays, rate; pipeline, timeline; federation, iteration). Words too short
    // to tell a slip from another word (get, set) are never one.
    private static bool IsMisspelled(string written, string meant) {
        if (written.Length < 4) { return false; }
        if (DocumentNearestNames.Distance(candidate: meant, name: written) is <= 1) { return true; }
        var at = written.AsSpan().CommonPrefixLength(other: meant);

        return ((written.Length == meant.Length) && ((at + 1) < written.Length) && (written[at] == meant[(at + 1)]) && (written[(at + 1)] == meant[at]) &&
            written.AsSpan(start: (at + 2)).SequenceEqual(other: meant.AsSpan(start: (at + 2))));
    }
    private static bool Holds(string[] words, string[] within) => words.All(predicate: word => within.Any(predicate: other => IsSameWord(left: word, right: other)));
    private static bool IsSameWords(string[] left, string[] right) => ((left.Length == right.Length) && Holds(within: right, words: left) && Holds(within: left, words: right));
    // A verb's name through its last segment that holds a word: world.instance for world.instance.status and instances.
    private static string PrefixThrough(string[] parts, string word) =>
        string.Join(separator: '.', value: parts[..(Array.FindLastIndex(array: parts, match: part => Holds(within: WordsOf(segments: [part]), words: [word])) + 1)]);
    private static string[] WordsOf(string[] segments) => [.. segments.SelectMany(selector: static segment => segment.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '-'))];
    // A text's words, lower-cased, a possessive read as its owner (the world's, world).
    private static string[] WordsIn(string text) {
        var words = new List<string>();
        var start = -1;

        for (var index = 0; (index <= text.Length); index++) {
            if ((index < text.Length) && (char.IsLetterOrDigit(c: text[index]) || ((start >= 0) && (text[index] is '\'' or '’')))) {
                if (start < 0) { start = index; }
                continue;
            }
            if (start < 0) { continue; }
            var word = text[start..index].ToLowerInvariant().Replace(newChar: '\'', oldChar: '’').TrimEnd(trimChar: '\'');

            words.Add(item: (word.EndsWith(comparisonType: StringComparison.Ordinal, value: "'s") ? word[..^2] : word));
            start = -1;
        }
        return [.. words];
    }
    // Whether two lower-cased words are one, singular and plural read alike (bodies, body; boxes, box; ticks, tick).
    private static bool IsSameWord(string left, string right) => ((left == right) || Stems(word: left).Intersect(second: Stems(word: right)).Any());
    private static IEnumerable<string> Stems(string word) {
        yield return word;
        if (word.EndsWith(comparisonType: StringComparison.Ordinal, value: "ies") && (word.Length > 4)) { yield return (word[..^3] + "y"); }
        if (word.EndsWith(comparisonType: StringComparison.Ordinal, value: "es") && (word.Length > 3)) { yield return word[..^2]; }
        if (word.EndsWith(value: 's') && (word.Length > 2)) { yield return word[..^1]; }
    }
}
