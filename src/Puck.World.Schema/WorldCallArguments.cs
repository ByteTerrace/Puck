using Puck.Abstractions.Documents;
using System.Collections.Frozen;
using System.Text.Json.Serialization.Metadata;

namespace Puck.World;

/// <summary>How a member of a <c>$type</c> arm is written when a source spells the arm as a call.</summary>
public enum WorldArgumentForm : byte {
    /// <summary>The model holds no opinion: a number, a flag, a nested arm, or a member two arms disagree on.</summary>
    Unclassified,
    /// <summary>A reference to a declared name.</summary>
    Name,
    /// <summary>A cell key in the dynamic-key grammar.</summary>
    Key,
    /// <summary>A value expression.</summary>
    Expression,
    /// <summary>One value of an enumeration.</summary>
    Choice,
    /// <summary>Free text.</summary>
    Text,
    /// <summary>A file path the document authors, relative to the source that writes it
    /// (<see cref="WorldDocumentPaths.IsFileField"/>).</summary>
    Path,
    /// <summary>A content pin (<c>auto</c> or <c>"sha256/&lt;hex64&gt;"</c>).</summary>
    Hash,
}
/// <summary>The form of every member of every <c>$type</c> arm the document model declares, read from the model's
/// shape (<see cref="WorldModelShape"/>): a member's <see cref="WorldNameRegistry"/> role where it carries one, and
/// its C# type otherwise.</summary>
/// <remarks>A source spells an arm as <c>discriminator(member: value, …)</c>, and the discriminator alone names the
/// arm there, so arms that share a discriminator and a member name must agree on its form;
/// <see cref="Conflicts"/> lists the ones that do not.</remarks>
public static class WorldCallArguments {
    private sealed record CallTable(
        FrozenDictionary<(string Discriminator, string Member), WorldArgumentForm> Forms,
        FrozenDictionary<(string Discriminator, string Member), FrozenSet<string>> Words,
        FrozenDictionary<string, Type> Arms,
        FrozenDictionary<(Type Context, string Discriminator), Type> PositionedArms,
        IReadOnlyList<string> Conflicts
    );

    private static readonly Lazy<CallTable> Table = new(valueFactory: Build);

    // The table reads what the model declares — each type's members, its polymorphic arms and the arms the document
    // adds at runtime — from the model's generated shape, so building it describes no type.
    private static CallTable Build() {
        var forms = new Dictionary<(string Discriminator, string Member), WorldArgumentForm>();
        var words = new Dictionary<(string Discriminator, string Member), HashSet<string>>();
        var arms = new Dictionary<string, Type>(comparer: StringComparer.Ordinal);
        var positionedArms = new Dictionary<(Type Context, string Discriminator), Type>();
        var conflicts = new SortedSet<string>(comparer: StringComparer.Ordinal);
        var visited = new HashSet<Type>();
        var pending = new Stack<Type>();

        pending.Push(item: typeof(WorldDefinition));
        while (pending.TryPop(result: out var type)) {
            type = WorldNameRegistry.Unwrap(type: type);
            if (type.IsArray) {
                type = type.GetElementType()!;
            }
            if (!visited.Add(item: type) || type.IsPrimitive || type.IsEnum || (type == typeof(string)) || ((type.Namespace?.StartsWith(comparisonType: StringComparison.Ordinal, value: "System") == true) && !type.IsGenericType)) {
                continue;
            }
            if (type.IsGenericType) {
                foreach (var argument in type.GetGenericArguments()) {
                    pending.Push(item: argument);
                }

                continue;
            }

            var shape = WorldModelShape.Of(type: type);

            if (shape is { Described: true }) {
                foreach (var derived in shape.Arms) {
                    if (derived.Discriminator is string discriminator) {
                        _ = arms.TryAdd(key: discriminator, value: derived.Type);
                        positionedArms[(type, discriminator)] = derived.Type;
                        positionedArms[(derived.Type, discriminator)] = derived.Type;
                        Record(arm: derived.Type, discriminator: discriminator);
                    }
                    pending.Push(item: derived.Type);
                }
            }
            foreach (var member in ((shape is { Described: true, Kind: JsonTypeInfoKind.Object })
                ? shape.Members
                : (shape?.Properties ?? []))) {
                pending.Push(item: member.Type);
            }
        }

        return new CallTable(
            Forms: forms.ToFrozenDictionary(),
            Words: words.ToFrozenDictionary(elementSelector: static pair => pair.Value.ToFrozenSet(comparer: StringComparer.Ordinal), keySelector: static pair => pair.Key),
            Arms: arms.ToFrozenDictionary(comparer: StringComparer.Ordinal),
            PositionedArms: positionedArms.ToFrozenDictionary(),
            Conflicts: [.. conflicts]
        );

        void Record(Type arm, string discriminator) {
            if (WorldModelShape.Of(type: arm) is not { Described: true } shape) {
                return;
            }

            foreach (var property in shape.Members) {
                if (((property.Access & WorldModelAccess.ExtensionData) != 0) || ((property.Access & WorldModelAccess.Read) == 0)) {
                    continue;
                }

                var key = (discriminator, property.Name);
                var form = FormOf(member: property);

                if (form == WorldArgumentForm.Choice) {
                    if (!words.TryGetValue(key: key, value: out var admitted)) {
                        words[key] = admitted = new(comparer: StringComparer.Ordinal);
                    }

                    admitted.UnionWith(other: Enum.GetNames(enumType: WorldNameRegistry.Unwrap(type: property.Type)));
                }

                if (forms.TryGetValue(key: key, value: out var recorded) && (recorded != form)) {
                    _ = conflicts.Add(item: $"{discriminator}.{property.Name}");
                    forms[key] = WorldArgumentForm.Unclassified;
                } else if (!conflicts.Contains(item: $"{discriminator}.{property.Name}")) {
                    forms[key] = form;
                }
            }
        }
    }
    private static WorldArgumentForm FormOf(WorldModelMember member) {
        if (member.NameField is { } field) {
            return (field.Role switch {
                // A clock's or a state row's own name is written bare, as every reference to it is (a clock's
                // `state: fiber`, a rule's `fiber`), so a declaration and its readers spell the name one way. A
                // `state.world` row lowers through the state section, which does not reach this classification yet.
                WorldNameRole.Declares when (field.Kind is WorldNameKind.State or WorldNameKind.Clock) => WorldArgumentForm.Name,
                WorldNameRole.Names => WorldArgumentForm.Name,
                WorldNameRole.Key => WorldArgumentForm.Key,
                WorldNameRole.BodyReference => WorldArgumentForm.Text,
                WorldNameRole.Expression => WorldArgumentForm.Expression,
                _ => WorldArgumentForm.Unclassified,
            });
        }

        if (WorldDocumentPaths.IsFileField(declaringType: member.DeclaringType, member: member.Member)) {
            return WorldArgumentForm.Path;
        }

        if (member.TextPurpose is "a content digest" or "a content hash") {
            return WorldArgumentForm.Hash;
        }

        var leaf = WorldNameRegistry.Unwrap(type: member.Type);

        // A holder's own `name` declares it; a declaration is no reference, and a declared name need not be one
        // bare word.
        if (string.Equals(a: member.Name, b: "name", comparisonType: StringComparison.Ordinal)) {
            return WorldArgumentForm.Unclassified;
        }
        if ((leaf == typeof(StateChannelRef)) || (leaf == typeof(CellName))) {
            return WorldArgumentForm.Name;
        }
        // A whole-number argument a rule may compute is an expression, whose literal spells the number it is.
        if ((leaf == typeof(ExpressionProgram)) || (leaf == typeof(StateInteger))) {
            return WorldArgumentForm.Expression;
        }
        if (leaf.IsEnum) {
            return WorldArgumentForm.Choice;
        }

        return ((leaf == typeof(string))
            ? WorldArgumentForm.Text
            : WorldArgumentForm.Unclassified
        );
    }

    /// <summary>Gets every <c>discriminator.member</c> whose arms disagree on its form, in ordinal order. Such a
    /// member reads as <see cref="WorldArgumentForm.Unclassified"/>.</summary>
    public static IReadOnlyList<string> Conflicts => Table.Value.Conflicts;

    // Cache the finite schema, never authored lookup keys. An editor can ask about arbitrarily many unknown
    // members over its lifetime; a negative entry for each would retain their source text indefinitely.
    private sealed record MemberMetadata(Type Type, WorldArgumentForm Form, FrozenSet<string>? Choices, string? Unit);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, FrozenDictionary<string, MemberMetadata>> Members = new();
    // The position a keyed value's keys fill (WorldKeyTrackJson's key object).
    private static readonly Type KeyPosition = typeof(WorldKey<>);
    // The position a scalar's keys fill, whose value is a scalar of its own.
    private static readonly Type ScalarKeyPosition = typeof(WorldKey<BindableScalar>);

    private static MemberMetadata? FindMember(Type owner, string member) => Members.GetOrAdd(
        key: WorldNameRegistry.Unwrap(type: owner),
        valueFactory: static type => BuildMembers(owner: type)
    ).GetValueOrDefault(key: member);
    private static FrozenDictionary<string, MemberMetadata> BuildMembers(Type owner) {
        // A value keyed on a clock names its clock, a timeline name written bare, and its keys' position says a key's
        // ease is one word of WorldEase; a converter-backed bindable carries no members the serializer describes.
        // A scalar's key holds a scalar, which may be keys of its own on another clock, so its keys' position names
        // the scalar as its value's type.
        if (WorldKeyedValues.IsKeyable(type: owner)) {
            var nests = ((owner == typeof(BindableScalar)) || (owner == typeof(BindableAngle)));

            return new Dictionary<string, MemberMetadata>(comparer: StringComparer.Ordinal) {
                ["clock"] = new MemberMetadata(Choices: null, Form: WorldArgumentForm.Name, Type: typeof(string), Unit: null),
                ["keys"] = new MemberMetadata(Choices: null, Form: WorldArgumentForm.Unclassified, Type: (nests ? ScalarKeyPosition : KeyPosition), Unit: null),
            }.ToFrozenDictionary(comparer: StringComparer.Ordinal);
        }

        if ((owner == KeyPosition) || (owner == ScalarKeyPosition)) {
            var key = new Dictionary<string, MemberMetadata>(comparer: StringComparer.Ordinal) {
                ["ease"] = new MemberMetadata(Choices: Enum.GetNames<WorldEase>().ToFrozenSet(comparer: StringComparer.OrdinalIgnoreCase), Form: WorldArgumentForm.Choice, Type: typeof(WorldEase), Unit: null),
            };

            if (owner == ScalarKeyPosition) {
                key["value"] = new MemberMetadata(Choices: null, Form: WorldArgumentForm.Unclassified, Type: typeof(BindableScalar), Unit: null);
            }

            return key.ToFrozenDictionary(comparer: StringComparer.Ordinal);
        }

        if (WorldModelShape.Of(type: owner) is not { Described: true } shape) {
            return FrozenDictionary<string, MemberMetadata>.Empty;
        }

        var sourceMembers = ((shape.Kind == JsonTypeInfoKind.Object)
            ? shape.Members
            : ((owner == typeof(Puck.World.Authoring.CreationDocument)) ? shape.Properties : []));
        var members = new Dictionary<string, MemberMetadata>(comparer: StringComparer.Ordinal);

        foreach (var property in sourceMembers) {
            if (((property.Access & WorldModelAccess.ExtensionData) == 0) && ((property.Access & WorldModelAccess.Ignored) == 0)) {
                var type = WorldNameRegistry.Unwrap(type: property.Type);

                members[property.Name] = new MemberMetadata(
                    Type: type,
                    Form: FormOf(member: property),
                    Choices: (type.IsEnum ? Enum.GetNames(enumType: type).ToFrozenSet(comparer: StringComparer.OrdinalIgnoreCase) : null),
                    Unit: property.Unit
                );
            }
        }

        return members.ToFrozenDictionary(comparer: StringComparer.Ordinal);
    }

    /// <summary>Returns the arm a <c>$type</c> value names.</summary>
    /// <param name="baseType">The polymorphic type the arm fills, or <see langword="null"/> when the position is not
    /// known; the first arm any base declares under the discriminator then answers.</param>
    /// <param name="discriminator">The arm's <c>$type</c> value.</param>
    /// <returns>The arm's type, or <see langword="null"/> when the model declares no such arm at the requested position.</returns>
    public static Type? ArmType(Type? baseType, string discriminator) {
        ArgumentNullException.ThrowIfNull(argument: discriminator);

        var table = Table.Value;

        return ((baseType is null)
            ? table.Arms.GetValueOrDefault(key: discriminator)
            : table.PositionedArms.GetValueOrDefault(key: (WorldNameRegistry.Unwrap(type: baseType), discriminator)));
    }
    /// <summary>Returns the form of one member of a model type.</summary>
    /// <param name="owner">The type declaring the member.</param>
    /// <param name="member">The member's JSON name.</param>
    /// <returns>The member's form, or <see cref="WorldArgumentForm.Unclassified"/> when the type declares no such
    /// member.</returns>
    public static WorldArgumentForm Classify(Type owner, string member) {
        ArgumentNullException.ThrowIfNull(argument: owner);
        ArgumentNullException.ThrowIfNull(argument: member);

        return (FindMember(member: member, owner: owner)?.Form ?? WorldArgumentForm.Unclassified);
    }
    /// <summary>Returns a value indicating whether <paramref name="word"/> is one value of the enumeration a
    /// member of a model type holds.</summary>
    /// <param name="owner">The type declaring the member.</param>
    /// <param name="member">The member's JSON name.</param>
    /// <param name="word">The word to test; a document reads an enumeration word in any case.</param>
    /// <returns><see langword="true"/> when the member is an enumeration and declares the word.</returns>
    public static bool IsChoiceWord(Type owner, string member, string word) {
        ArgumentNullException.ThrowIfNull(argument: owner);

        return (FindMember(member: member, owner: owner)?.Choices?.Contains(item: word) == true);
    }
    /// <summary>Returns the type a member of a model type holds, with a list reduced to its element.</summary>
    /// <param name="owner">The type declaring the member.</param>
    /// <param name="member">The member's JSON name.</param>
    /// <returns>The member's type, or <see langword="null"/> when the type declares no such member.</returns>
    public static Type? MemberType(Type owner, string member) {
        ArgumentNullException.ThrowIfNull(argument: owner);
        ArgumentNullException.ThrowIfNull(argument: member);

        return FindMember(member: member, owner: owner)?.Type;
    }
    /// <summary>Returns the physical unit spelling declared for a member of a model type, or <see langword="null"/>
    /// when the member admits no unit or is absent.</summary>
    /// <param name="owner">The type declaring the member.</param>
    /// <param name="member">The member's JSON name.</param>
    /// <returns>The unit spelling (such as <c>m</c>, <c>s</c>, <c>deg</c>, <c>m/s</c>, <c>%</c>), or
    /// <see langword="null"/>.</returns>
    public static string? MemberUnit(Type owner, string member) {
        ArgumentNullException.ThrowIfNull(argument: owner);
        ArgumentNullException.ThrowIfNull(argument: member);

        return FindMember(member: member, owner: owner)?.Unit;
    }
    /// <summary>Returns whether a model type declares a serialized member with the given JSON name.</summary>
    /// <param name="owner">The type declaring the member.</param>
    /// <param name="member">The member's JSON name.</param>
    /// <returns><see langword="true"/> when the member exists on <paramref name="owner"/>.</returns>
    public static bool HasMember(Type owner, string member) {
        ArgumentNullException.ThrowIfNull(argument: owner);
        ArgumentNullException.ThrowIfNull(argument: member);

        return (FindMember(member: member, owner: owner) is not null);
    }
    /// <summary>Returns whether a model type declares serialized members or polymorphic arms.</summary>
    /// <param name="owner">The model type.</param>
    /// <returns><see langword="true"/> when lowering values of <paramref name="owner"/> needs structural member context.</returns>
    public static bool HasStructure(Type owner) {
        ArgumentNullException.ThrowIfNull(argument: owner);

        var unwrapped = WorldNameRegistry.Unwrap(type: owner);

        return (
            (Members.GetOrAdd(key: unwrapped, valueFactory: static type => BuildMembers(owner: type)).Count > 0) ||
            (WorldModelShape.Of(type: unwrapped) is { Described: true, Arms.Count: > 0 })
        );
    }
    /// <summary>Returns the serialized JSON member names declared on a model type.</summary>
    /// <param name="owner">The model type.</param>
    /// <returns>The member names.</returns>
    public static IEnumerable<string> MemberNames(Type owner) {
        ArgumentNullException.ThrowIfNull(argument: owner);

        return Members.GetOrAdd(
            key: WorldNameRegistry.Unwrap(type: owner),
            valueFactory: static type => BuildMembers(owner: type)
        ).Keys;
    }
}
