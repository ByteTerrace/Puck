using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Puck.Abstractions;
using Puck.Cli.Refusals;

namespace Puck.Cli.Canary;

/// <summary>Reads canary manifests strictly: every member the runner does not read, every file a canary directory holds
/// that no leg names, and every path that leaves the repository is a refusal naming the manifest.</summary>
public static partial class CanaryManifestLoader {
    /// <summary>The manifest file a canary directory holds.</summary>
    public const string ManifestFileName = "canary.json";
    /// <summary>The tree the repository's canaries live in, repository-relative: every directory in it is one canary.</summary>
    public const string Root = "tests/Puck.World.Canaries";

    private const int MaximumHeadlessLegTimeoutSeconds = 90;
    private const int MaximumLegTimeoutSeconds = 60;
    private const string UnknownMemberDetail = "strict manifests refuse fields the runner does not read.";

    private static readonly Func<string, Exception> Refusal = static message => new CanaryManifestRefusal(message: message);

    private static bool ContainsParentSegment(string path) =>
        path.Split(
            options: StringSplitOptions.RemoveEmptyEntries,
            separator: ['/', '\\']
        ).Any(predicate: static segment => (segment == ".."));
    private static bool IsSafeToken(string value, bool allowColon, bool allowDot) {
        if (
            (value.Length == 0) ||
            (value[0] == '-') ||
            (value[^1] == '-') ||
            value.Contains(
            comparisonType: StringComparison.Ordinal,
            value: "--"
        )
        ) {
            return false;
        }

        foreach (var character in value) {
            if (
                ((character >= 'a') && (character <= 'z')) ||
                char.IsAsciiDigit(c: character) ||
                (character == '-') ||
                (allowDot && (character == '.')) ||
                (allowColon && (character == ':'))
            ) {
                continue;
            }

            return false;
        }

        return true;
    }
    private static IReadOnlyList<CanaryAssertion> ReadAssertions(JsonElement element, string context) {
        var array = CliStrictJson.ReadRequiredArray(
            context: context,
            element: element,
            member: "expect",
            refusal: Refusal
        );

        if (array.GetArrayLength() == 0) {
            throw new CanaryManifestRefusal(message: $"{context} expect is empty; a leg with no observation passes vacuously.");
        }

        var assertions = new List<CanaryAssertion>(capacity: array.GetArrayLength());
        var names = new HashSet<string>(comparer: StringComparer.Ordinal);
        var values = new HashSet<string>(comparer: StringComparer.Ordinal);
        var hasPositiveObservation = false;

        for (var index = 0; (index < array.GetArrayLength()); index++) {
            var item = array[index];

            if (item.ValueKind == JsonValueKind.Null) {
                throw new CanaryManifestRefusal(message: $"{context} expect[{index}] is null; a null assertion observes nothing.");
            }

            var row = CliStrictJson.RequireObject(
                context: $"{context} expect[{index}]",
                element: item,
                refusal: Refusal
            );
            var type = CliStrictJson.ReadRequiredString(
                context: $"{context} expect[{index}]",
                element: row,
                member: "type",
                refusal: Refusal
            );
            CanaryAssertion assertion = type switch {
                "line" => ReadLineAssertion(
                context: $"{context} expect[{index}]",
                element: row
            ),
                "lines" => ReadLineOrderAssertion(
                context: $"{context} expect[{index}]",
                element: row
            ),
                "response" => ReadResponseAssertion(
                context: $"{context} expect[{index}]",
                element: row,
                values: values
            ),
                "sequence" => ReadSequenceAssertion(
                context: $"{context} expect[{index}]",
                element: row
            ),
                "relation" => ReadRelationAssertion(
                context: $"{context} expect[{index}]",
                element: row,
                values: values
            ),
                "filesDiffer" => ReadFileDifferenceAssertion(
                context: $"{context} expect[{index}]",
                element: row
            ),
                _ => throw new CanaryManifestRefusal(message: $"{context} expect[{index}] type '{type}' is invalid; use exactly 'line', 'lines', 'response', 'sequence', 'relation', or 'filesDiffer' (casing is significant)."),
            };

            if (!names.Add(item: assertion.Name)) {
                throw new CanaryManifestRefusal(message: $"{context} repeats assertion name '{assertion.Name}'; verdicts must be individually identifiable.");
            }

            hasPositiveObservation |= ((assertion is not CanaryLineAssertion line) || line.Present);
            assertions.Add(item: assertion);
        }

        foreach (var relation in assertions.OfType<CanaryRelationAssertion>()) {
            RequireKnownOperand(
                operand: relation.Left,
                values: values,
                context: $"{context} assertion '{relation.Name}' left"
            );
            if (relation.Right is { } right) {
                RequireKnownOperand(
                    operand: right,
                    values: values,
                    context: $"{context} assertion '{relation.Name}' right"
                );
            }
        }

        if (!hasPositiveObservation) {
            throw new CanaryManifestRefusal(message: $"{context} expect contains only absence checks; a process that never answered would pass.");
        }

        return assertions;
    }
    private static CanaryBootShape ReadBootShape(string value, string id) => value switch {
        "headless" => CanaryBootShape.Headless,
        "windowed" => CanaryBootShape.Windowed,
        "stub" => CanaryBootShape.Stub,
        _ => throw new CanaryManifestRefusal(message: $"canary '{id}' bootShape '{value}' is invalid; use exactly 'headless', 'windowed', or 'stub' (casing is significant)."),
    };
    private static IReadOnlyList<CanaryCommandClaim> ReadCommands(JsonElement element, string context, string scriptPath) {
        var array = CliStrictJson.ReadRequiredArray(
            context: context,
            element: element,
            member: "commands",
            refusal: Refusal
        );
        var claims = new List<CanaryCommandClaim>(capacity: array.GetArrayLength());

        for (var index = 0; (index < array.GetArrayLength()); index++) {
            var item = array[index];

            if (item.ValueKind == JsonValueKind.Null) {
                throw new CanaryManifestRefusal(message: $"{context} commands[{index}] is null; every script command needs an outcome.");
            }

            var row = CliStrictJson.RequireObject(
                context: $"{context} commands[{index}]",
                element: item,
                refusal: Refusal
            );

            CliStrictJson.RequireOnlyMembers(
                element: row,
                context: $"{context} commands[{index}]",
                unknownMemberDetail: UnknownMemberDetail,
                refusal: Refusal,
                "occurrence",
                "outcome",
                "stream",
                "verb"
            );

            var verb = CliStrictJson.ReadRequiredString(
                context: $"{context} commands[{index}]",
                element: row,
                member: "verb",
                refusal: Refusal
            );

            if (!IsSafeToken(
                allowColon: false,
                allowDot: true,
                value: verb
            )) {
                throw new CanaryManifestRefusal(message: $"{context} command verb '{verb}' is not a lower-case dotted token.");
            }

            var occurrence = CliStrictJson.ReadRequiredInt32(
                context: $"{context} commands[{index}]",
                element: row,
                member: "occurrence",
                refusal: Refusal
            );

            if (occurrence <= 0) {
                throw new CanaryManifestRefusal(message: $"{context} command '{verb}' occurrence must be positive.");
            }

            var outcomeText = CliStrictJson.ReadRequiredString(
                context: $"{context} commands[{index}]",
                element: row,
                member: "outcome",
                refusal: Refusal
            );
            var outcome = outcomeText switch {
                "accepted" => CanaryCommandOutcome.Accepted,
                "refused" => CanaryCommandOutcome.Refused,
                _ => throw new CanaryManifestRefusal(message: $"{context} command '{verb}' outcome '{outcomeText}' is invalid; use exactly 'accepted' or 'refused' (casing is significant)."),
            };
            CanaryStream? streamOverride = null;

            // Server narration (a mutation's own echo — [world.grant: …], [world.revoke: …], …) always lands on
            // stderr, accepted or not, unlike an ordinary accepted command's stdout read-back. stream lets a claim
            // declare that exception explicitly instead of forcing the accepted-implies-stdout default.
            if (row.TryGetProperty(
                propertyName: "stream",
                value: out var streamElement
            )) {
                if (outcome != CanaryCommandOutcome.Accepted) {
                    throw new CanaryManifestRefusal(message: $"{context} command '{verb}' stream override applies only to an accepted outcome; a refused command's response is always stderr by protocol.");
                }

                var streamContext = $"{context} commands[{index}]";
                var streamText = (((streamElement.ValueKind == JsonValueKind.String)
                    ? streamElement.GetString()
                    : null)
                    ?? throw new CanaryManifestRefusal(message: $"{streamContext} stream must be a non-blank string."));

                streamOverride = ReadStream(
                    context: streamContext,
                    value: streamText
                );

                if (streamOverride == CanaryStream.Stdout) {
                    throw new CanaryManifestRefusal(message: $"{context} command '{verb}' stream override to stdout is redundant; an accepted outcome already expects stdout by default.");
                }
            }

            claims.Add(item: new CanaryCommandClaim(
                Occurrence: occurrence,
                Outcome: outcome,
                StreamOverride: streamOverride,
                Verb: verb
            ));
        }

        var submitted = ReadScriptCommands(
            context: context,
            scriptPath: scriptPath
        );

        if (submitted.Count == 0) {
            throw new CanaryManifestRefusal(message: $"{context} script contains zero commands; comments cannot prove behavior.");
        }

        if (claims.Count != submitted.Count) {
            throw new CanaryManifestRefusal(message: $"{context} declares {claims.Count} command outcome(s), but its script submits {submitted.Count}; every non-comment command must be accounted for.");
        }

        for (var index = 0; (index < submitted.Count); index++) {
            var expected = submitted[index];
            var claim = claims[index];

            if (
                !string.Equals(
                a: claim.Verb,
                b: expected.Verb,
                comparisonType: StringComparison.Ordinal
            ) ||
                (claim.Occurrence != expected.Occurrence)
            ) {
                throw new CanaryManifestRefusal(message: $"{context} commands[{index}] claims {claim.Verb} occurrence {claim.Occurrence}, but the script's command there is {expected.Verb} occurrence {expected.Occurrence}; outcomes bind to script order, verb, and occurrence.");
            }
        }

        return claims;
    }
    private static CanaryFileDifferenceAssertion ReadFileDifferenceAssertion(JsonElement element, string context) {
        CliStrictJson.RequireOnlyMembers(
            element: element,
            context: context,
            unknownMemberDetail: UnknownMemberDetail,
            refusal: Refusal,
            "after",
            "before",
            "different",
            "name",
            "type"
        );

        var name = CliStrictJson.ReadRequiredString(
            context: context,
            element: element,
            member: "name",
            refusal: Refusal
        );
        var before = ReadRunRelativePath(
            context: context,
            element: element,
            member: "before"
        );
        var after = ReadRunRelativePath(
            context: context,
            element: element,
            member: "after"
        );
        var different = true;

        if (element.TryGetProperty(
            propertyName: "different",
            value: out var differentElement
        )) {
            different = differentElement.ValueKind switch {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw new CanaryManifestRefusal(message: $"{context} different must be true or false."),
            };
        }

        if (string.Equals(
            a: before,
            b: after,
            comparisonType: StringComparison.Ordinal
        )) {
            throw new CanaryManifestRefusal(message: $"{context} before and after must name two distinct files.");
        }

        return new CanaryFileDifferenceAssertion(
            After: after,
            Before: before,
            Different: different,
            Name: name
        );
    }
    private static IReadOnlyList<string> ReadFixtures(JsonElement element, string id, string repositoryRoot, string canaryDirectory) {
        if (!element.TryGetProperty(
            propertyName: "fixtures",
            value: out var fixturesElement
        )) {
            return [];
        }

        if (fixturesElement.ValueKind != JsonValueKind.Array) {
            throw new CanaryManifestRefusal(message: $"canary '{id}' fixtures must be an array.");
        }

        var fixtures = new List<string>(capacity: fixturesElement.GetArrayLength());
        var seen = new HashSet<string>(comparer: PuckPaths.Comparer);

        for (var index = 0; (index < fixturesElement.GetArrayLength()); index++) {
            var item = fixturesElement[index];

            if (
                (item.ValueKind != JsonValueKind.String) ||
                string.IsNullOrWhiteSpace(value: item.GetString())
            ) {
                throw new CanaryManifestRefusal(message: $"canary '{id}' fixtures[{index}] must be a non-blank path.");
            }

            var path = ResolveFile(
                rawPath: item.GetString()!,
                basePath: canaryDirectory,
                containmentRoot: repositoryRoot,
                context: $"canary '{id}' fixtures[{index}]"
            );

            if (!seen.Add(item: path)) {
                throw new CanaryManifestRefusal(message: $"canary '{id}' repeats fixture '{item.GetString()}'.");
            }

            fixtures.Add(item: path);
        }

        return fixtures;
    }
    private static CanaryLineAssertion ReadLineAssertion(JsonElement element, string context) {
        CliStrictJson.RequireOnlyMembers(
            element: element,
            context: context,
            unknownMemberDetail: UnknownMemberDetail,
            refusal: Refusal,
            "match",
            "name",
            "present",
            "stream",
            "text",
            "type"
        );

        var name = CliStrictJson.ReadRequiredString(
            context: context,
            element: element,
            member: "name",
            refusal: Refusal
        );
        var stream = ReadStream(
            value: CliStrictJson.ReadRequiredString(
                context: context,
                element: element,
                member: "stream",
                refusal: Refusal
            ),
            context: context
        );
        var matchText = CliStrictJson.ReadRequiredString(
            context: context,
            element: element,
            member: "match",
            refusal: Refusal
        );
        var match = matchText switch {
            "exact" => CanaryLineMatch.Exact,
            "contains" => CanaryLineMatch.Contains,
            _ => throw new CanaryManifestRefusal(message: $"{context} match '{matchText}' is invalid; use exactly 'exact' or 'contains' (casing is significant)."),
        };
        var text = CliStrictJson.ReadRequiredString(
            context: context,
            element: element,
            member: "text",
            refusal: Refusal
        );
        var present = true;

        if (element.TryGetProperty(
            propertyName: "present",
            value: out var presentElement
        )) {
            present = presentElement.ValueKind switch {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw new CanaryManifestRefusal(message: $"{context} present must be true or false; omission alone defaults mechanically to true."),
            };
        }

        return new CanaryLineAssertion(
            Match: match,
            Name: name,
            Present: present,
            Stream: stream,
            Text: text
        );
    }
    private static CanaryLineOrderAssertion ReadLineOrderAssertion(JsonElement element, string context) {
        CliStrictJson.RequireOnlyMembers(
            element: element,
            context: context,
            unknownMemberDetail: UnknownMemberDetail,
            refusal: Refusal,
            "lines",
            "match",
            "name",
            "stream",
            "type"
        );

        var name = CliStrictJson.ReadRequiredString(
            context: context,
            element: element,
            member: "name",
            refusal: Refusal
        );
        var stream = ReadStream(
            value: CliStrictJson.ReadRequiredString(
                context: context,
                element: element,
                member: "stream",
                refusal: Refusal
            ),
            context: context
        );
        var matchText = CliStrictJson.ReadRequiredString(
            context: context,
            element: element,
            member: "match",
            refusal: Refusal
        );
        var match = matchText switch {
            "exact" => CanaryLineMatch.Exact,
            "contains" => CanaryLineMatch.Contains,
            _ => throw new CanaryManifestRefusal(message: $"{context} match '{matchText}' is invalid; use exactly 'exact' or 'contains' (casing is significant)."),
        };
        var rows = CliStrictJson.ReadRequiredArray(
            context: context,
            element: element,
            member: "lines",
            refusal: Refusal
        );

        if (rows.GetArrayLength() < 2) {
            throw new CanaryManifestRefusal(message: $"{context} lines has {rows.GetArrayLength()} entr(ies); an order needs at least two lines, and one line is a 'line' assertion.");
        }

        var lines = new List<string>(capacity: rows.GetArrayLength());

        for (var index = 0; (index < rows.GetArrayLength()); index++) {
            var item = rows[index];

            if (
                (item.ValueKind != JsonValueKind.String) ||
                string.IsNullOrEmpty(value: item.GetString())
            ) {
                throw new CanaryManifestRefusal(message: $"{context} lines[{index}] must be a non-empty string.");
            }

            lines.Add(item: item.GetString()!);
        }

        return new CanaryLineOrderAssertion(
            Lines: lines,
            Match: match,
            Name: name,
            Stream: stream
        );
    }
    private static CanaryOperand ReadOperand(JsonElement element, string context) {
        CliStrictJson.RequireOnlyMembers(
            element: element,
            context: context,
            unknownMemberDetail: UnknownMemberDetail,
            refusal: Refusal,
            "literal",
            "minus",
            "value"
        );

        var hasValue = element.TryGetProperty(
            propertyName: "value",
            value: out var valueElement
        );
        var hasLiteral = element.TryGetProperty(
            propertyName: "literal",
            value: out var literalElement
        );

        if (hasValue == hasLiteral) {
            throw new CanaryManifestRefusal(message: $"{context} must name exactly one of value or literal.");
        }

        if (hasValue) {
            if (
                (valueElement.ValueKind != JsonValueKind.String) ||
                string.IsNullOrWhiteSpace(value: valueElement.GetString())
            ) {
                throw new CanaryManifestRefusal(message: $"{context} value must be a non-blank extracted name.");
            }

            string? minus = null;

            if (element.TryGetProperty(
                propertyName: "minus",
                value: out var minusElement
            )) {
                if (
                    (minusElement.ValueKind != JsonValueKind.String) ||
                    string.IsNullOrWhiteSpace(value: minusElement.GetString())
                ) {
                    throw new CanaryManifestRefusal(message: $"{context} minus must be a non-blank extracted name.");
                }

                minus = minusElement.GetString();
            }

            return new CanaryOperand(
                Minus: minus,
                NumberLiteral: null,
                StringLiteral: null,
                ValueName: valueElement.GetString()
            );
        }
        if (element.TryGetProperty(
            propertyName: "minus",
            value: out _
        )) {
            throw new CanaryManifestRefusal(message: $"{context} minus subtracts from an extracted value; a literal takes none.");
        }

        return literalElement.ValueKind switch {
            JsonValueKind.String => new CanaryOperand(
            ValueName: null,
            StringLiteral: literalElement.GetString(),
            NumberLiteral: null
        ),
            JsonValueKind.Number when (literalElement.TryGetDouble(value: out var number) && double.IsFinite(d: number)) => new CanaryOperand(
            NumberLiteral: number,
            StringLiteral: null,
            ValueName: null
        ),
            _ => throw new CanaryManifestRefusal(message: $"{context} literal must be a finite number or a string."),
        };
    }
    private static CanaryRelationAssertion ReadRelationAssertion(JsonElement element, string context, HashSet<string> values) {
        CliStrictJson.RequireOnlyMembers(
            element: element,
            context: context,
            unknownMemberDetail: UnknownMemberDetail,
            refusal: Refusal,
            "left",
            "margin",
            "maximum",
            "minimum",
            "name",
            "operator",
            "right",
            "type"
        );

        var name = CliStrictJson.ReadRequiredString(
            context: context,
            element: element,
            member: "name",
            refusal: Refusal
        );
        var left = ReadOperand(
            element: CliStrictJson.ReadRequiredObject(
                context: context,
                element: element,
                member: "left",
                refusal: Refusal
            ),
            context: $"{context} left"
        );
        var operatorText = CliStrictJson.ReadRequiredString(
            context: context,
            element: element,
            member: "operator",
            refusal: Refusal
        );
        var relationOperator = operatorText switch {
            "equal" => CanaryRelationOperator.Equal,
            "notEqual" => CanaryRelationOperator.NotEqual,
            "greater" => CanaryRelationOperator.Greater,
            "betweenInclusive" => CanaryRelationOperator.BetweenInclusive,
            "atLeast" => CanaryRelationOperator.AtLeast,
            "atMost" => CanaryRelationOperator.AtMost,
            "minimumMargin" => CanaryRelationOperator.MinimumMargin,
            _ => throw new CanaryManifestRefusal(message: $"{context} operator '{operatorText}' is invalid; relation tokens are exact and casing is significant."),
        };

        CanaryOperand? right = null;
        double? minimum = null;
        double? maximum = null;
        double? margin = null;

        switch (relationOperator) {
            case CanaryRelationOperator.Equal:
            case CanaryRelationOperator.NotEqual:
            case CanaryRelationOperator.Greater:
                right = ReadOperand(
                    element: CliStrictJson.ReadRequiredObject(
                        context: context,
                        element: element,
                        member: "right",
                        refusal: Refusal
                    ),
                    context: $"{context} right"
                );
                break;
            case CanaryRelationOperator.BetweenInclusive:
                minimum = CliStrictJson.ReadRequiredFiniteNumber(
                    context: context,
                    descriptor: "finite in-range number",
                    element: element,
                    member: "minimum",
                    refusal: Refusal
                );
                maximum = CliStrictJson.ReadRequiredFiniteNumber(
                    context: context,
                    descriptor: "finite in-range number",
                    element: element,
                    member: "maximum",
                    refusal: Refusal
                );
                if (minimum > maximum) {
                    throw new CanaryManifestRefusal(message: $"{context} minimum is greater than maximum.");
                }
                break;
            case CanaryRelationOperator.AtLeast:
                minimum = CliStrictJson.ReadRequiredFiniteNumber(
                    context: context,
                    descriptor: "finite in-range number",
                    element: element,
                    member: "minimum",
                    refusal: Refusal
                );
                break;
            case CanaryRelationOperator.AtMost:
                maximum = CliStrictJson.ReadRequiredFiniteNumber(
                    context: context,
                    descriptor: "finite in-range number",
                    element: element,
                    member: "maximum",
                    refusal: Refusal
                );
                break;
            case CanaryRelationOperator.MinimumMargin:
                right = ReadOperand(
                    element: CliStrictJson.ReadRequiredObject(
                        context: context,
                        element: element,
                        member: "right",
                        refusal: Refusal
                    ),
                    context: $"{context} right"
                );
                margin = CliStrictJson.ReadRequiredFiniteNumber(
                    context: context,
                    descriptor: "finite in-range number",
                    element: element,
                    member: "margin",
                    refusal: Refusal
                );
                if (margin < 0) {
                    throw new CanaryManifestRefusal(message: $"{context} margin must be zero or greater.");
                }
                break;
        }

        _ = values;

        return new CanaryRelationAssertion(
            Left: left,
            Margin: margin,
            Maximum: maximum,
            Minimum: minimum,
            Name: name,
            Operator: relationOperator,
            Right: right
        );
    }
    private static IReadOnlyList<string> ReadRequirements(JsonElement element, string id) {
        var array = CliStrictJson.ReadRequiredArray(
            context: $"canary '{id}'",
            element: element,
            member: "requirements",
            refusal: Refusal
        );
        var requirements = new List<string>(capacity: array.GetArrayLength());
        var seen = new HashSet<string>(comparer: StringComparer.Ordinal);

        for (var index = 0; (index < array.GetArrayLength()); index++) {
            var item = array[index];

            if (
                (item.ValueKind != JsonValueKind.String) ||
                string.IsNullOrWhiteSpace(value: item.GetString())
            ) {
                throw new CanaryManifestRefusal(message: $"canary '{id}' requirements[{index}] must be a non-blank capability token.");
            }

            var value = item.GetString()!;
            var valid = ((value == "gpu") || (value.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: "input:"
            ) && IsSafeToken(
                value: value[6..],
                allowColon: false,
                allowDot: false
            )));

            if (!valid) {
                throw new CanaryManifestRefusal(message: $"canary '{id}' requirement '{value}' is invalid; use 'gpu' or 'input:<lower-case-hardware-name>'.");
            }

            if (!seen.Add(item: value)) {
                throw new CanaryManifestRefusal(message: $"canary '{id}' repeats environmental requirement '{value}'.");
            }

            requirements.Add(item: value);
        }

        return requirements;
    }
    private static CanaryResponseAssertion ReadResponseAssertion(JsonElement element, string context, HashSet<string> values) {
        CliStrictJson.RequireOnlyMembers(
            element: element,
            context: context,
            unknownMemberDetail: UnknownMemberDetail,
            refusal: Refusal,
            "count",
            "extract",
            "name",
            "occurrence",
            "stream",
            "type",
            "verb"
        );

        var name = CliStrictJson.ReadRequiredString(
            context: context,
            element: element,
            member: "name",
            refusal: Refusal
        );
        var stream = ReadStream(
            value: CliStrictJson.ReadRequiredString(
                context: context,
                element: element,
                member: "stream",
                refusal: Refusal
            ),
            context: context
        );
        var selector = ReadSelector(
            context: context,
            element: element
        );
        var extractions = new List<CanaryValueExtraction>();

        if (element.TryGetProperty(
            propertyName: "extract",
            value: out var extractionElement
        )) {
            if (extractionElement.ValueKind != JsonValueKind.Array) {
                throw new CanaryManifestRefusal(message: $"{context} extract must be an array.");
            }

            for (var index = 0; (index < extractionElement.GetArrayLength()); index++) {
                var row = CliStrictJson.RequireObject(
                    element: extractionElement[index],
                    context: $"{context} extract[{index}]",
                    refusal: Refusal
                );

                CliStrictJson.RequireOnlyMembers(
                    element: row,
                    context: $"{context} extract[{index}]",
                    unknownMemberDetail: UnknownMemberDetail,
                    refusal: Refusal,
                    "after",
                    "component",
                    "field",
                    "line",
                    "name"
                );

                var valueName = CliStrictJson.ReadRequiredString(
                    context: $"{context} extract[{index}]",
                    element: row,
                    member: "name",
                    refusal: Refusal
                );
                var field = CliStrictJson.ReadRequiredString(
                    context: $"{context} extract[{index}]",
                    element: row,
                    member: "field",
                    refusal: Refusal
                );
                int? component = null;

                if (row.TryGetProperty(
                    propertyName: "component",
                    value: out _
                )) {
                    component = CliStrictJson.ReadRequiredInt32(
                        context: $"{context} extract[{index}]",
                        element: row,
                        member: "component",
                        refusal: Refusal
                    );
                    if (component < 0) {
                        throw new CanaryManifestRefusal(message: $"{context} extract[{index}] component must be zero or greater.");
                    }
                }

                string? line = null;

                if (row.TryGetProperty(
                    propertyName: "line",
                    value: out _
                )) {
                    line = CliStrictJson.ReadRequiredString(
                        context: $"{context} extract[{index}]",
                        element: row,
                        member: "line",
                        refusal: Refusal
                    );

                    if (string.IsNullOrWhiteSpace(value: line)) {
                        throw new CanaryManifestRefusal(message: $"{context} extract[{index}] line must name the start of a response line.");
                    }
                }

                string? after = null;

                if (row.TryGetProperty(
                    propertyName: "after",
                    value: out _
                )) {
                    after = CliStrictJson.ReadRequiredString(
                        context: $"{context} extract[{index}]",
                        element: row,
                        member: "after",
                        refusal: Refusal
                    );

                    if (string.IsNullOrWhiteSpace(value: after) || (line is null)) {
                        throw new CanaryManifestRefusal(message: $"{context} extract[{index}] after must name the start of a response line, and only beside a line it heads.");
                    }
                }

                if (!values.Add(item: valueName)) {
                    throw new CanaryManifestRefusal(message: $"{context} repeats extracted value name '{valueName}'.");
                }

                extractions.Add(item: new CanaryValueExtraction(
                    After: after,
                    Component: component,
                    Field: field,
                    Line: line,
                    Name: valueName
                ));
            }
        }

        return new CanaryResponseAssertion(
            Count: selector.Count,
            Extractions: extractions,
            Name: name,
            Occurrence: selector.Occurrence,
            Stream: stream,
            Verb: selector.Verb
        );
    }
    private static string ReadRunRelativePath(JsonElement element, string member, string context) {
        var value = CliStrictJson.ReadRequiredString(
            context: context,
            element: element,
            member: member,
            refusal: Refusal
        );

        if (
            Path.IsPathRooted(path: value) ||
            ContainsParentSegment(path: value) ||
            value.Contains(value: '{') ||
            value.Contains(value: '}')
        ) {
            throw new CanaryManifestRefusal(message: $"{context} {member} '{value}' must be a run-directory-relative path without parent segments or tokens.");
        }

        return value;
    }
    private static IReadOnlyList<(string Verb, int Occurrence)> ReadScriptCommands(string scriptPath, string context) {
        var commands = new List<(string Verb, int Occurrence)>();
        var occurrences = new Dictionary<string, int>(comparer: StringComparer.Ordinal);

        foreach (var rawLine in File.ReadLines(path: scriptPath)) {
            var line = rawLine.Trim().TrimStart(trimChar: '\uFEFF');

            if (
                (line.Length == 0) ||
                line.StartsWith(value: '#')
            ) {
                continue;
            }

            var separator = line.IndexOfAny(anyOf: [' ', '\t']);
            var verb = ((separator < 0)
                ? line
                : line[..separator]
            );

            if (!IsSafeToken(
                allowColon: false,
                allowDot: true,
                value: verb
            )) {
                throw new CanaryManifestRefusal(message: $"{context} script command verb '{verb}' is not a lower-case dotted token.");
            }

            occurrences.TryGetValue(
                key: verb,
                value: out var occurrence
            );
            occurrence++;
            occurrences[verb] = occurrence;
            commands.Add(item: (verb, occurrence));
        }

        return commands;
    }
    private static CanaryResponseSelector ReadSelector(JsonElement element, string context) {
        var verb = CliStrictJson.ReadRequiredString(
            context: context,
            element: element,
            member: "verb",
            refusal: Refusal
        );

        if (!IsSafeToken(
            allowColon: false,
            allowDot: true,
            value: verb
        )) {
            throw new CanaryManifestRefusal(message: $"{context} verb '{verb}' is not a lower-case dotted token.");
        }

        var occurrence = CliStrictJson.ReadRequiredInt32(
            context: context,
            element: element,
            member: "occurrence",
            refusal: Refusal
        );
        var count = CliStrictJson.ReadRequiredInt32(
            context: context,
            element: element,
            member: "count",
            refusal: Refusal
        );

        if (
            (occurrence <= 0) ||
            (count <= 0) ||
            (occurrence > count)
        ) {
            throw new CanaryManifestRefusal(message: $"{context} requires 1 <= occurrence <= count; the selected response must exist and cardinality must be exact.");
        }

        return new CanaryResponseSelector(
            Count: count,
            Occurrence: occurrence,
            Verb: verb
        );
    }
    private static CanarySequenceAssertion ReadSequenceAssertion(JsonElement element, string context) {
        CliStrictJson.RequireOnlyMembers(
            element: element,
            context: context,
            unknownMemberDetail: UnknownMemberDetail,
            refusal: Refusal,
            "name",
            "responses",
            "stream",
            "type"
        );

        var name = CliStrictJson.ReadRequiredString(
            context: context,
            element: element,
            member: "name",
            refusal: Refusal
        );
        var stream = ReadStream(
            value: CliStrictJson.ReadRequiredString(
                context: context,
                element: element,
                member: "stream",
                refusal: Refusal
            ),
            context: context
        );
        var rows = CliStrictJson.ReadRequiredArray(
            context: context,
            element: element,
            member: "responses",
            refusal: Refusal
        );

        if (rows.GetArrayLength() == 0) {
            throw new CanaryManifestRefusal(message: $"{context} responses is empty; an empty order assertion is vacuous.");
        }

        var responses = new List<CanaryResponseSelector>(capacity: rows.GetArrayLength());

        for (var index = 0; (index < rows.GetArrayLength()); index++) {
            var row = CliStrictJson.RequireObject(
                element: rows[index],
                context: $"{context} responses[{index}]",
                refusal: Refusal
            );

            CliStrictJson.RequireOnlyMembers(
                element: row,
                context: $"{context} responses[{index}]",
                unknownMemberDetail: UnknownMemberDetail,
                refusal: Refusal,
                "count",
                "occurrence",
                "verb"
            );
            responses.Add(item: ReadSelector(
                context: $"{context} responses[{index}]",
                element: row
            ));
        }

        return new CanarySequenceAssertion(
            Name: name,
            Responses: responses,
            Stream: stream
        );
    }
    private static CanaryStream ReadStream(string value, string context) => value switch {
        "stdout" => CanaryStream.Stdout,
        "stderr" => CanaryStream.Stderr,
        _ => throw new CanaryManifestRefusal(message: $"{context} stream '{value}' is invalid; use exactly 'stdout' or 'stderr' (casing is significant)."),
    };
    private static void RefuseUnexpectedFiles(
        string canaryDirectory,
        string manifestPath,
        CanaryLeg positive,
        CanaryLeg discriminating,
        IReadOnlyList<string> fixtures,
        string repositoryRoot,
        string id
    ) {
        // A canary directory holds its manifest, the worlds and scripts its legs select, and its declared fixtures,
        // which may sit in subdirectories (a fixture tree a script names by directory), and nothing else: every
        // subdirectory holds some of them.
        foreach (var directory in Directory.GetDirectories(
            path: canaryDirectory,
            searchOption: SearchOption.AllDirectories,
            searchPattern: "*"
        ).Order(comparer: StringComparer.Ordinal)) {
            if (!Directory.EnumerateFiles(
                path: directory,
                searchOption: SearchOption.AllDirectories,
                searchPattern: "*"
            ).Any()) {
                throw new CanaryManifestRefusal(message: $"canary '{id}' contains directory '{CliPaths.ToDisplay(
                    fullPath: directory,
                    relativeTo: repositoryRoot
                )}', which holds no file; every directory in a canary directory holds declared fixtures.");
            }
        }

        var expected = new HashSet<string>(comparer: PuckPaths.Comparer) {
            Path.GetFullPath(path: manifestPath),
            positive.ScriptPath,
            discriminating.ScriptPath,
        };

        if (PuckPaths.IsWithin(
            root: canaryDirectory,
            path: positive.WorldPath
        )) {
            expected.Add(item: positive.WorldPath);
        }
        if (PuckPaths.IsWithin(
            root: canaryDirectory,
            path: discriminating.WorldPath
        )) {
            expected.Add(item: discriminating.WorldPath);
        }
        foreach (var relaunch in new[] { positive.Relaunch, discriminating.Relaunch }) {
            if (relaunch is not null) {
                expected.Add(item: relaunch.ScriptPath);
                if ((relaunch.WorldSourcePath is { } sourceWorld) && PuckPaths.IsWithin(path: sourceWorld, root: canaryDirectory)) {
                    expected.Add(item: sourceWorld);
                }
            }
        }
        foreach (var fixture in fixtures) {
            expected.Add(item: fixture);
        }

        foreach (var file in Directory.GetFiles(
            path: canaryDirectory,
            searchOption: SearchOption.AllDirectories,
            searchPattern: "*"
        ).Order(comparer: StringComparer.Ordinal)) {
            var fullPath = Path.GetFullPath(path: file);

            if (!expected.Contains(item: fullPath)) {
                throw new CanaryManifestRefusal(message: $"canary '{id}' contains orphan file '{CliPaths.ToDisplay(fullPath: fullPath, relativeTo: canaryDirectory)}'; every file in a canary directory must be the manifest, a selected world/script, or a declared fixture.");
            }
        }
    }
    private static void RequireKnownOperand(CanaryOperand operand, HashSet<string> values, string context) {
        if (
            (operand.ValueName is { } valueName) &&
            !values.Contains(item: valueName)
        ) {
            throw new CanaryManifestRefusal(message: $"{context} names unknown extracted value '{valueName}'.");
        }
        if (
            (operand.Minus is { } minus) &&
            !values.Contains(item: minus)
        ) {
            throw new CanaryManifestRefusal(message: $"{context} minus names unknown extracted value '{minus}'.");
        }
    }
    private static string ResolveFile(string rawPath, string basePath, string containmentRoot, string context) {
        // A relative path may name a sibling canary's file ('..'); containment is the resolved path's, checked below.
        if (Path.IsPathRooted(path: rawPath)) {
            throw new CanaryManifestRefusal(message: $"{context} path '{rawPath}' is rooted; a manifest names files relative to its canary directory.");
        }

        string fullPath;

        try {
            fullPath = Path.GetFullPath(path: Path.Combine(
                path1: basePath,
                path2: rawPath
            ));
        } catch (Exception exception) when ((exception is ArgumentException or NotSupportedException or PathTooLongException)) {
            throw new CanaryManifestRefusal(message: $"{context} path '{rawPath}' is invalid ({exception.Message.ReplaceLineEndings(replacementText: " ")}).");
        }

        if (!PuckPaths.IsWithin(
            path: fullPath,
            root: containmentRoot
        )) {
            throw new CanaryManifestRefusal(message: $"{context} path '{rawPath}' escapes the repository tree.");
        }
        if (!File.Exists(path: fullPath)) {
            throw new CanaryManifestRefusal(message: $"{context} file '{rawPath}' does not exist.");
        }
        if (CliTreeFiles.LinkedAncestor(
            path: fullPath,
            root: containmentRoot
        ) is not null) {
            throw new CanaryManifestRefusal(message: $"{context} path '{rawPath}' crosses a link or reparse point; lexical containment would not prove where it reads.");
        }

        return fullPath;
    }
    // Spells a line expectation's census token as the header the source census computes, so the running World's
    // reflective scan is held to an independent count rather than to a number written into the manifest.
    private static CanaryLeg WithRefusalCensus(CanaryLeg leg, string repositoryRoot) {
        if (!leg.Assertions.Any(predicate: static assertion => ((assertion is CanaryLineAssertion line) && line.Text.Contains(comparisonType: StringComparison.Ordinal, value: RefusalCensus.Token)))) {
            return leg;
        }

        var header = RefusalCensus.Header(census: RefusalCensus.Count(repositoryRoot: repositoryRoot));

        return leg with {
            Assertions = [.. leg.Assertions.Select(selector: assertion => ((assertion is CanaryLineAssertion line)
                ? (line with { Text = line.Text.Replace(comparisonType: StringComparison.Ordinal, newValue: header, oldValue: RefusalCensus.Token) })
                : assertion))],
        };
    }

    // The id, prose, shape, requirements, ceiling and placement a manifest's root declares, read before its legs.
    private sealed record CanaryHeader(string Id, string Title, string Binding, CanaryBootShape BootShape, IReadOnlyList<string> Requirements, int TimeoutSeconds, bool Exclusive);

    private static CanaryHeader ReadHeader(JsonElement root) {
        CliStrictJson.RequireOnlyMembers(
            element: root,
            context: "manifest root",
            unknownMemberDetail: UnknownMemberDetail,
            refusal: Refusal,
            "binding",
            "bootShape",
            "discriminating",
            "exclusive",
            "fixtures",
            "id",
            "positive",
            "requirements",
            "timeoutSeconds",
            "title"
        );

        var id = CliStrictJson.ReadRequiredString(context: "manifest root", element: root, member: "id", refusal: Refusal);

        if (!IsSafeToken(allowColon: false, allowDot: false, value: id)) {
            throw new CanaryManifestRefusal(message: $"id '{id}' is not a safe lower-case token; use letters, digits, and single interior hyphens only.");
        }

        var context = $"canary '{id}'";
        var bootShape = ReadBootShape(id: id, value: CliStrictJson.ReadRequiredString(context: context, element: root, member: "bootShape", refusal: Refusal));
        var timeoutSeconds = CliStrictJson.ReadRequiredInt32(context: context, element: root, member: "timeoutSeconds", refusal: Refusal);
        // The leg ends when its script does (the runner closes every script with wire.errors and quit); this is only the
        // ceiling a hung leg is killed at.
        var maximum = ((bootShape == CanaryBootShape.Headless) ? MaximumHeadlessLegTimeoutSeconds : MaximumLegTimeoutSeconds);

        if ((timeoutSeconds <= 0) || (timeoutSeconds > maximum)) {
            throw new CanaryManifestRefusal(message: $"{context} timeoutSeconds must be in 1..{maximum}; it must distinguish a hang without making the run unbounded.");
        }

        var exclusive = (root.TryGetProperty(propertyName: "exclusive", value: out var exclusiveElement) && (exclusiveElement.ValueKind switch {
            JsonValueKind.True => true,
            _ => throw new CanaryManifestRefusal(message: $"{context} exclusive must be true when present; a proof that may share the machine leaves it out."),
        }));

        return new CanaryHeader(
            Binding: CliStrictJson.ReadRequiredString(context: context, element: root, member: "binding", refusal: Refusal),
            BootShape: bootShape,
            Exclusive: exclusive,
            Id: id,
            Requirements: ReadRequirements(element: root, id: id),
            TimeoutSeconds: timeoutSeconds,
            Title: CliStrictJson.ReadRequiredString(context: context, element: root, member: "title", refusal: Refusal)
        );
    }
    // The pair is a proof only when the discriminating leg changes what the positive one boots or runs, and a stub leg
    // launches the World through the launcher, which takes no schedule directory.
    private static void RequireDiscriminator(CanaryHeader header, CanaryLeg positive, CanaryLeg discriminating) {
        if (PuckPaths.Comparer.Equals(x: positive.WorldPath, y: discriminating.WorldPath) && PuckPaths.Comparer.Equals(x: positive.ScriptPath, y: discriminating.ScriptPath)) {
            throw new CanaryManifestRefusal(message: $"canary '{header.Id}' discriminating leg changes neither world nor script; prose alone cannot make the positive observation turn red.");
        }
        if ((header.BootShape == CanaryBootShape.Stub) && (positive.RunSchedule || discriminating.RunSchedule)) {
            throw new CanaryManifestRefusal(message: $"canary '{header.Id}' runSchedule requires a direct World boot, not bootShape 'stub'.");
        }
    }
    // A canary's identity comes from one place: its directory's name is its id.
    private static void RequireIdentity(CanaryHeader header, string directory) {
        var name = Path.GetFileName(path: Path.TrimEndingDirectorySeparator(path: directory));

        if (!string.Equals(a: header.Id, b: name, comparisonType: StringComparison.Ordinal)) {
            throw new CanaryManifestRefusal(message: $"id '{header.Id}' does not match its directory name '{name}'; discovery identity must come from one place.");
        }
    }
    private static CanaryManifest ReadManifest(string repositoryRoot, string directory, string manifestPath) {
        using var document = CliStrictJson.ParseStrict(duplicateDetail: "the reviewer and runtime must see one value.", maxDepth: 32, path: manifestPath, refusal: Refusal);
        var root = CliStrictJson.RequireObject(context: "manifest root", element: document.RootElement, refusal: Refusal);
        var header = ReadHeader(root: root);

        RequireIdentity(directory: directory, header: header);

        CanaryLeg Leg(string name) => ReadLeg(
            canaryDirectory: directory,
            element: CliStrictJson.ReadRequiredObject(context: $"canary '{header.Id}'", element: root, member: name, refusal: Refusal),
            id: header.Id,
            name: name,
            repositoryRoot: repositoryRoot
        );
        var positive = Leg(name: "positive");
        var discriminating = Leg(name: "discriminating");
        var fixtures = ReadFixtures(canaryDirectory: directory, element: root, id: header.Id, repositoryRoot: repositoryRoot);

        RequireDiscriminator(discriminating: discriminating, header: header, positive: positive);
        RefuseUnexpectedFiles(canaryDirectory: directory, discriminating: discriminating, fixtures: fixtures, id: header.Id, manifestPath: manifestPath, positive: positive, repositoryRoot: repositoryRoot);

        return new CanaryManifest(
            Binding: header.Binding,
            BootShape: header.BootShape,
            DirectoryPath: directory,
            Discriminating: WithRefusalCensus(leg: discriminating, repositoryRoot: repositoryRoot),
            Exclusive: header.Exclusive,
            Fixtures: fixtures,
            Id: header.Id,
            Positive: WithRefusalCensus(leg: positive, repositoryRoot: repositoryRoot),
            Requirements: header.Requirements,
            TimeoutSeconds: header.TimeoutSeconds,
            Title: header.Title
        );
    }

    /// <summary>Whether <paramref name="directory"/> is a canary: it holds a <see cref="ManifestFileName"/>.</summary>
    /// <param name="directory">The directory.</param>
    /// <returns><see langword="true"/> when the directory holds a manifest.</returns>
    public static bool IsCanaryDirectory(string directory) => File.Exists(path: Path.Combine(path1: directory, path2: ManifestFileName));
    /// <summary>Strictly loads the canary <paramref name="directory"/> holds: its manifest, every world, script and
    /// fixture its legs name, and nothing else in the directory; its id is the directory's name.</summary>
    /// <param name="repositoryRoot">The repository root, which every path the manifest names stays inside.</param>
    /// <param name="directory">The canary's directory.</param>
    /// <param name="manifest">The manifest, when it loaded.</param>
    /// <param name="error">Why it did not, naming the manifest, or empty.</param>
    /// <returns><see langword="true"/> when the manifest loaded.</returns>
    public static bool TryLoad(string repositoryRoot, string directory, [NotNullWhen(returnValue: true)] out CanaryManifest? manifest, out string error) {
        var full = Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(path: directory));
        var manifestPath = Path.Combine(path1: full, path2: ManifestFileName);
        var shown = CliPaths.ToDisplay(fullPath: manifestPath, relativeTo: repositoryRoot);

        manifest = null;
        error = string.Empty;

        try {
            manifest = ReadManifest(directory: full, manifestPath: manifestPath, repositoryRoot: repositoryRoot);

            return true;
        } catch (CanaryManifestRefusal refusal) {
            error = $"manifest '{shown}' refused: {refusal.Message}";
        } catch (JsonException exception) {
            error = $"manifest '{shown}' refused: invalid JSON ({exception.Message.ReplaceLineEndings(replacementText: " ")}).";
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            error = $"manifest '{shown}' could not be read: {exception.Message.ReplaceLineEndings(replacementText: " ")}.";
        }

        return false;
    }
    /// <summary>Strictly loads every canary under <see cref="Root"/>, in ordinal directory order. Every entry there is a
    /// canary directory: a stray file, a directory holding no manifest, a manifest that does not load, or two manifests
    /// sharing an id refuses the whole discovery, naming exactly that one. No canary tree is an empty set.</summary>
    /// <param name="repositoryRoot">The repository root.</param>
    /// <param name="manifests">The manifests, when every one loaded.</param>
    /// <param name="error">The refusal, or empty.</param>
    /// <returns><see langword="true"/> when every manifest loaded.</returns>
    public static bool TryLoadAll(string repositoryRoot, out IReadOnlyList<CanaryManifest> manifests, out string error) {
        var canaryRoot = Path.Combine(path1: repositoryRoot, path2: Root);
        var loaded = new List<CanaryManifest>();

        manifests = loaded;
        error = string.Empty;

        if (!Directory.Exists(path: canaryRoot)) {
            return true;
        }

        if (Directory.GetFiles(path: canaryRoot).Order(comparer: StringComparer.Ordinal).FirstOrDefault() is { } stray) {
            error = $"unexpected file '{CliPaths.ToDisplay(fullPath: stray, relativeTo: repositoryRoot)}' sits outside a canary directory; every proof artifact must be owned by one manifest.";

            return false;
        }

        foreach (var directory in Directory.GetDirectories(path: canaryRoot).Order(comparer: StringComparer.Ordinal)) {
            if (!IsCanaryDirectory(directory: directory)) {
                error = $"canary directory '{CliPaths.ToDisplay(fullPath: directory, relativeTo: repositoryRoot)}' has no {ManifestFileName}; an orphan directory is not a proof.";

                return false;
            }
            if (!TryLoad(directory: directory, error: out error, manifest: out var manifest, repositoryRoot: repositoryRoot)) {
                return false;
            }

            loaded.Add(item: manifest);
        }

        return true;
    }

    private sealed class CanaryManifestRefusal(string message) : Exception(message: message);
}
