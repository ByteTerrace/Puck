using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;
using Puck.Assets;

namespace Puck.World;

/// <summary>One way a world admits a claimed avatar module, tried in the order its admission lists them
/// (<see cref="WorldAvatarAdmission"/>).</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldAvatarPolicy>))]
public enum WorldAvatarPolicy : byte {
    /// <summary>The module's kits, looks, creations and registers are installed under the world's envelopes.</summary>
    Accept,
    /// <summary>The module's kits are installed under the world's envelopes, and its wearers wear the world's own
    /// restyle look in place of the module's.</summary>
    Restyle,
    /// <summary>The module's wearers wear the world's own avatar; nothing of the module is installed.</summary>
    Substitute,
}
/// <summary>One avatar a world exports as a module: the kit and look a body is born in, every kit and look the avatar
/// wears, and the body registers its kits, looks and selectors read. <see cref="WorldAvatarModule.TryExport"/> gathers
/// the rows these name, the creations the looks wear and the motion programs the kits run into the portable module
/// another world installs (<see cref="WorldAvatarInstall"/>).</summary>
/// <param name="Name">The avatar's name, unique among the world's exports.</param>
/// <param name="Kit">The kit a body wearing the avatar is born in.</param>
/// <param name="Look">The look a body wearing the avatar is born in.</param>
/// <param name="Kits">Every kit the avatar wears, or <see langword="null"/> for <paramref name="Kit"/> alone.</param>
/// <param name="Looks">Every look the avatar wears, or <see langword="null"/> for <paramref name="Look"/> alone.</param>
/// <param name="Registers">The <c>state.body</c> registers the avatar's kits, looks and selectors read, or
/// <see langword="null"/> for none.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldAvatarExport(
    [property: DocumentText("an avatar name")] string Name,
    [property: DocumentText("a kit name")] string Kit,
    [property: DocumentText("a look row name")] string Look,
    [property: DocumentText("a kit name")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Kits = null,
    [property: DocumentText("a look row name")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Looks = null,
    [property: DocumentText("a per-body slot name")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Registers = null
) {
    /// <summary>Gets every kit the avatar wears, the born kit first.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> AllKits => [Kit, .. (Kits ?? []).Where(predicate: kit => !string.Equals(a: kit, b: Kit, comparisonType: StringComparison.Ordinal))];
    /// <summary>Gets every look the avatar wears, the born look first.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> AllLooks => [Look, .. (Looks ?? []).Where(predicate: look => !string.Equals(a: look, b: Look, comparisonType: StringComparison.Ordinal))];
}
/// <summary>How a world admits the avatar module a visiting identity claims: its policies in the order they are tried,
/// with <see cref="WorldAvatarPolicy.Substitute"/> always last, so no world refuses a player for the avatar; and the
/// envelopes an installed kit is held to.</summary>
/// <param name="Policies">The policies, tried in order until one installs.</param>
/// <param name="Speed">The bound every installed kit's move speed and speed envelope is clamped into, or
/// <see langword="null"/> for none. A held multiplier (a sprint) multiplies after the clamp, as it does for the world's
/// own kits.</param>
/// <param name="Height">The tallest collider an installed kit may stand, metres, or <see langword="null"/> for no bound.
/// A collider cannot be clamped without parting it from the look drawn about it, so a taller one fails the policy and
/// the next is tried.</param>
/// <param name="Radius">The widest collider radius an installed kit may have, metres, or <see langword="null"/> for no
/// bound, held as <paramref name="Height"/> is.</param>
/// <param name="Restyle">The world's own look a restyled module's wearers wear, which <see cref="WorldAvatarPolicy.Restyle"/>
/// needs.</param>
/// <param name="Substitute">The world's own exported avatar a substituted module's wearers wear, or
/// <see langword="null"/> for the world's default seat kit and its own look assignment.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldAvatarAdmission(
    IReadOnlyList<WorldAvatarPolicy> Policies,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MotionScalarEnvelope? Speed = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? Height = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? Radius = null,
    [property: DocumentText("a look row name")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Restyle = null,
    [property: DocumentText("an avatar name")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Substitute = null
) {
    /// <summary>Gets the admission of a world that authors none: every claimed module's wearers wear the world's own
    /// avatar.</summary>
    public static WorldAvatarAdmission SubstituteOnly { get; } = new(Policies: [WorldAvatarPolicy.Substitute]);
}
/// <summary>An avatar module: the portable rows one exported avatar is made of, carried as a
/// <see cref="WorldDefinition"/> fragment holding only its kits (<see cref="WorldDefinition.DefaultSeatKit"/> the born
/// one) and their kit selectors, its looks (the look assignment's first row the born one) and their look selectors, the
/// creations the looks wear and the colliders read, the motion programs the kits run, and its <c>state.body</c>
/// registers. It is named by its content (<see cref="Key"/>), so a world that installs it twice installs one set, and two
/// worlds that export the same rows export one module.</summary>
public static class WorldAvatarModule {
    private static readonly WorldDocumentDerivedTable<string> Keys = new();
    private static readonly WorldDocumentDerivedTable<IReadOnlyDictionary<string, WorldDefinition>> Exports = new();

    /// <summary>Returns a module's content key: the <see cref="ContentPin"/> of its compact canonical serialization, the
    /// pin a content store holds and fetches the module's bytes by.</summary>
    /// <param name="module">The module.</param>
    /// <returns>The key, <c>sha256/</c> and sixty-four hex digits.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="module"/> is <see langword="null"/>.</exception>
    public static string Key(WorldDefinition module) {
        ArgumentNullException.ThrowIfNull(argument: module);

        return Keys.GetValue(
            definition: module,
            derive: static document => ContentPin.Compute(content: WorldDefinitionSerialization.SerializeCompact(definition: document)).ToString()
        );
    }
    /// <summary>Returns every avatar a world exports, gathered into its module and keyed by the module's content key,
    /// derived once per document: the table a host resolves a claim against. An export that does not gather (which the
    /// validator refuses) is left out.</summary>
    /// <param name="definition">The exporting world.</param>
    /// <returns>The modules by content key.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static IReadOnlyDictionary<string, WorldDefinition> Exported(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        return Exports.GetValue(
            definition: definition,
            derive: static document => {
                var modules = new Dictionary<string, WorldDefinition>(comparer: StringComparer.Ordinal);

                foreach (var export in document.PlayerDefaults.Avatars) {
                    if (TryExport(definition: document, module: out var module, name: export.Name, reason: out _)) {
                        modules[Key(module: module!)] = module!;
                    }
                }

                return modules;
            }
        );
    }
    /// <summary>Gathers one of a world's exported avatars (<see cref="WorldPlayerDefaults.Avatars"/>) into its module.</summary>
    /// <param name="definition">The exporting world.</param>
    /// <param name="name">The export's name.</param>
    /// <param name="module">The module, or <see langword="null"/> when the export cannot be gathered.</param>
    /// <param name="reason">Why it cannot, or empty.</param>
    /// <returns><see langword="true"/> when every row the export names resolves.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> or <paramref name="name"/> is
    /// <see langword="null"/>.</exception>
    public static bool TryExport(WorldDefinition definition, string name, out WorldDefinition? module, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: name);

        module = null;
        if (definition.PlayerDefaults.Avatars.FirstOrDefault(predicate: export => string.Equals(a: export.Name, b: name, comparisonType: StringComparison.Ordinal)) is not { } export) {
            reason = $"the world exports no avatar '{name}'";

            return false;
        }

        var kits = new List<WorldKit>();
        var looks = new List<WorldLook>();
        var creations = new List<WorldPrototype>();
        var programs = new List<BodyMotionProgram>();
        var registers = new List<ActionStateSlot>();

        foreach (var kitName in export.AllKits) {
            if (WorldDefinitionRows.FindKit(kits: definition.Kits, name: kitName) is not { } kit) {
                reason = $"avatar '{name}' names kit '{kitName}', which the world does not declare";

                return false;
            }

            kits.Add(item: kit);
            if ((kit.Collider is WorldCollider.FromCreation collider) && !TryGather(creations: creations, definition: definition, id: collider.PrototypeId, reason: out reason)) {
                return false;
            }
            if (!programs.Any(predicate: program => string.Equals(a: program.Name, b: kit.BodyMotionProgram, comparisonType: StringComparison.Ordinal)) &&
                (definition.BodyMotionPrograms.FirstOrDefault(predicate: program => string.Equals(a: program.Name, b: kit.BodyMotionProgram, comparisonType: StringComparison.Ordinal)) is { } run)) {
                programs.Add(item: run);
            }
        }
        foreach (var lookName in export.AllLooks) {
            if (WorldRowKeys.Looks.Find(definition.Looks, lookName) is not { } look) {
                reason = $"avatar '{name}' names look '{lookName}', which the world does not declare";

                return false;
            }

            looks.Add(item: look);
            if ((look.Source is WorldLookSource.Creation source) && !TryGather(creations: creations, definition: definition, id: source.PrototypeId.Value, reason: out reason)) {
                return false;
            }
            // A look's attachment choices carry each attachment row and the register each choice reads.
            foreach (var choice in (look.Attachments ?? [])) {
                foreach (var attachment in choice.Cases) {
                    if (!TryGather(creations: creations, definition: definition, id: attachment.PrototypeId, reason: out reason)) {
                        return false;
                    }
                }
                if (!registers.Any(predicate: slot => string.Equals(a: slot.Name, b: choice.BodyState, comparisonType: StringComparison.Ordinal)) &&
                    (definition.BodyState.FirstOrDefault(predicate: slot => string.Equals(a: slot.Name, b: choice.BodyState, comparisonType: StringComparison.Ordinal)) is { } chosen)) {
                    registers.Add(item: chosen);
                }
            }
        }
        foreach (var register in (export.Registers ?? [])) {
            if (definition.BodyState.FirstOrDefault(predicate: slot => string.Equals(a: slot.Name, b: register, comparisonType: StringComparison.Ordinal)) is not { } slot) {
                reason = $"avatar '{name}' names register '{register}', which state.body does not declare";

                return false;
            }
            if (!registers.Contains(item: slot)) { registers.Add(item: slot); }
        }

        var kitNames = kits.Select(selector: static kit => kit.Name).ToHashSet(comparer: StringComparer.Ordinal);
        var lookNames = looks.Select(selector: static look => look.Name.Value).ToHashSet(comparer: StringComparer.Ordinal);

        module = new WorldDefinition {
            KitRowsRaw = kits,
            DefaultSeatKitRaw = export.Kit,
            AssignmentRaw = new WorldRowAssignment(Sequence: WorldSequence.IndexDefault, Rows: [], Select: Exported(selectors: definition.Assignment.Selectors, rows: kitNames)),
            LookRowsRaw = looks,
            LookAssignmentRaw = new WorldRowAssignment(Sequence: WorldSequence.IndexDefault, Rows: [export.Look], Select: Exported(selectors: definition.LookAssignment.Selectors, rows: lookNames)),
            CreationsRaw = creations,
            BodyMotionProgramsRaw = programs,
            StateRaw = new WorldStateSection(Body: registers),
        };
        reason = string.Empty;

        return true;
    }
    // The selectors of an assignment an avatar's rows answer: each keeps only the cases and resident looks naming one of
    // the rows, and one whose cases name none of them is not the avatar's.
    private static IReadOnlyList<WorldRowSelector> Exported(IReadOnlyList<WorldRowSelector> selectors, HashSet<string> rows) => [..
        selectors
            .Where(predicate: static selector => (selector.Avatar is null))
            .Select(selector: selector => (selector with {
                Cases = [.. selector.Cases.Where(predicate: choice => rows.Contains(item: choice.Row))],
                Resident = ((selector.Resident is { } resident) ? [.. resident.Where(predicate: rows.Contains)] : null),
            }))
            .Where(predicate: static selector => (selector.Cases.Count > 0))
    ];
    private static bool TryGather(List<WorldPrototype> creations, WorldDefinition definition, string id, out string reason) {
        reason = string.Empty;
        if (creations.Any(predicate: creation => string.Equals(a: creation.Id.Value, b: id, comparisonType: StringComparison.Ordinal))) {
            return true;
        }
        if (WorldDefinitionRows.FindCreation(creations: definition.Creations, id: id) is not { } found) {
            reason = $"the creation '{id}' an avatar wears is not declared";

            return false;
        }

        creations.Add(item: found);

        return true;
    }
}
/// <summary>What installing a claimed avatar module into a world decided (<see cref="WorldAvatarInstall.Install"/>).</summary>
/// <param name="Definition">The world with the module's rows installed, or the world unchanged when the module was
/// installed before.</param>
/// <param name="Key">The module's content key, which its wearers' identities claim.</param>
/// <param name="Policy">The policy that admitted it.</param>
/// <param name="Added">Whether this install added rows; <see langword="false"/> when the world had decided the same
/// module before.</param>
/// <param name="Refusals">Why each policy tried before <paramref name="Policy"/> did not admit the module, in order.</param>
public sealed record WorldAvatarInstallation(WorldDefinition Definition, string Key, WorldAvatarPolicy Policy, bool Added, IReadOnlyList<string> Refusals);
/// <summary>The one door an avatar module's rows enter a world through: a pure function of the world, the module and the
/// world's admission (<see cref="WorldPlayerDefaults.Admit"/>), composed by the authority as the taped
/// <c>InstallAvatar</c> mutation, so a replay reads the installed rows from its tape.
/// <para>Every row it adds is namespaced by the module's content hash (<see cref="Name"/>), so it never meets a row the
/// world authors or another module's. Every decision, a substitution included, installs the module's marker selector
/// (<see cref="Marker"/>), and an install that finds the marker adds nothing: the same claim installed any number of
/// times adds one set. An installed kit's speed is clamped into the world's speed envelope, and a kit whose collider
/// exceeds the world's extent fails the policy. A candidate the world's validator refuses (a look reading a row the
/// world lacks, a kit binding a channel it does not declare) fails the policy too, and the next is tried, ending at
/// substitution, so no world refuses a player for the avatar.</para></summary>
public static class WorldAvatarInstall {
    /// <summary>The part of a marker selector's name after the module's hash.</summary>
    public const string MarkerPart = "avatar";

    // How many of the key's hex digits name its rows: enough that two modules a world installs never share a prefix in
    // practice, short enough to read; a marker also carries the whole key, which IsInstalled compares.
    private const int NameDigits = 16;

    /// <summary>Returns whether a text is an avatar module's content key.</summary>
    /// <param name="key">The text.</param>
    /// <returns><see langword="true"/> for a <see cref="ContentPin"/>'s text, <c>sha256/</c> and sixty-four lowercase
    /// hex digits.</returns>
    public static bool IsKey(string? key) => ContentPin.TryParse(pin: out _, text: key);
    /// <summary>Returns the name a module's row takes in a world that installs it: the row's own name under the first
    /// digits of the module's hash.</summary>
    /// <param name="key">The module's content key.</param>
    /// <param name="row">The row's name in the module.</param>
    /// <returns>The namespaced name.</returns>
    /// <exception cref="ArgumentException"><paramref name="key"/> is not a content key, or <paramref name="row"/> is
    /// empty.</exception>
    public static string Name(string key, string row) {
        if (!IsKey(key: key)) {
            throw new ArgumentException(message: $"'{key}' is not an avatar module's content key", paramName: nameof(key));
        }

        return GeneratedName.Qualify(head: Head(key: key), name: row);
    }
    private static string Head(string key) => key.Substring(startIndex: ContentPin.Prefix.Length, length: NameDigits);
    /// <summary>Returns the name of the selector every decision about a module installs, in the kit assignment and, where
    /// the decision gives a look, in the look assignment.</summary>
    /// <param name="key">The module's content key.</param>
    /// <returns>The marker selector's name.</returns>
    public static string Marker(string key) => Name(key: key, row: MarkerPart);
    /// <summary>Returns whether a world has decided a module: whether its kit assignment holds the module's marker.</summary>
    /// <param name="definition">The world.</param>
    /// <param name="key">The module's content key.</param>
    /// <returns><see langword="true"/> when an install of the module would add nothing.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static bool IsInstalled(WorldDefinition definition, string key) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        var marker = Marker(key: key);

        return definition.Assignment.Selectors.Any(predicate: selector => string.Equals(a: selector.Name, b: marker, comparisonType: StringComparison.Ordinal) &&
            string.Equals(a: selector.Avatar, b: key, comparisonType: StringComparison.Ordinal));
    }
    /// <summary>Installs a claimed module into a world under the world's admission: tries each policy in order and keeps
    /// the first whose candidate the world's validator admits, substituting when none does.</summary>
    /// <param name="current">The world as it stands.</param>
    /// <param name="module">The claimed module (<see cref="WorldAvatarModule"/>).</param>
    /// <returns>What was decided, with the world it leaves.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="current"/> or <paramref name="module"/> is
    /// <see langword="null"/>.</exception>
    public static WorldAvatarInstallation Install(WorldDefinition current, WorldDefinition module) {
        ArgumentNullException.ThrowIfNull(argument: current);
        ArgumentNullException.ThrowIfNull(argument: module);

        var key = WorldAvatarModule.Key(module: module);

        if (IsInstalled(definition: current, key: key)) {
            return new WorldAvatarInstallation(Added: false, Definition: current, Key: key, Policy: Decided(definition: current, key: key), Refusals: []);
        }

        var admission = (current.PlayerDefaults.Admit ?? WorldAvatarAdmission.SubstituteOnly);
        var refusals = new List<string>();

        foreach (var policy in admission.Policies) {
            if (policy == WorldAvatarPolicy.Substitute) {
                break;
            }
            if (TryCompose(admission: admission, candidate: out var candidate, current: current, key: key, module: module, policy: policy, reason: out var reason) &&
                WorldDefinitionValidator.TryValidateLocally(definition: candidate!, reason: out reason)) {
                return new WorldAvatarInstallation(Added: true, Definition: candidate!, Key: key, Policy: policy, Refusals: refusals);
            }

            refusals.Add(item: $"{policy}: {reason}");
        }

        return new WorldAvatarInstallation(Added: true, Definition: Substitute(admission: admission, current: current, key: key), Key: key, Policy: WorldAvatarPolicy.Substitute, Refusals: refusals);
    }
    // The policy a world's markers record: an accepted module's look marker gives its own look, a restyled one's the
    // world's, and a substituted module installs no kit of its own.
    private static WorldAvatarPolicy Decided(WorldDefinition definition, string key) {
        var marker = Marker(key: key);
        var head = string.Concat(str0: Head(key: key), str1: GeneratedName.Joiner.ToString());
        var kit = definition.Assignment.Selectors.First(predicate: selector => (selector.Name == marker)).Otherwise;
        var look = definition.LookAssignment.Selectors.FirstOrDefault(predicate: selector => (selector.Name == marker))?.Otherwise;

        return ((kit?.StartsWith(value: head, comparisonType: StringComparison.Ordinal) != true)
            ? WorldAvatarPolicy.Substitute
            : ((look?.StartsWith(value: head, comparisonType: StringComparison.Ordinal) == true) ? WorldAvatarPolicy.Accept : WorldAvatarPolicy.Restyle));
    }
    // The world with a module's rows composed in under one policy: its kits clamped and its registers and motion programs
    // shared or added, and under Accept its looks and creations, each row named under the module's hash, with the
    // module's selectors guarded by its key ahead of the world's own.
    private static bool TryCompose(WorldDefinition current, WorldDefinition module, string key, WorldAvatarPolicy policy, WorldAvatarAdmission admission, out WorldDefinition? candidate, out string reason) {
        candidate = null;

        var bornKit = module.DefaultSeatKit;
        var bornLook = ((module.LookAssignment.Rows.Count > 0) ? module.LookAssignment.Rows[0].Value : null);

        if (string.IsNullOrEmpty(value: bornKit) || (bornLook is null)) {
            reason = "the module names no kit or look its wearers are born in";

            return false;
        }
        if ((policy == WorldAvatarPolicy.Restyle) && ((admission.Restyle is not { } restyle) || (WorldRowKeys.Looks.Find(current.Looks, restyle) is null))) {
            reason = $"the world's restyle look '{admission.Restyle}' is not one of its looks";

            return false;
        }
        if (!TryShareRegisters(current: current, module: module, registers: out var registers, reason: out reason)) {
            return false;
        }

        var programs = current.BodyMotionPrograms.ToList();
        var kits = current.Kits.ToList();

        foreach (var kit in module.Kits) {
            if (!Fits(admission: admission, kit: kit, reason: out reason)) {
                return false;
            }

            kits.Add(item: (kit with {
                Name = Name(key: key, row: kit.Name),
                BodyMotionProgram = ShareProgram(key: key, module: module, name: kit.BodyMotionProgram, programs: programs),
                Motion = (kit.Motion with { Speed = Clamped(admission: admission, speed: kit.Motion.Speed) }),
                Collider = ((kit.Collider is WorldCollider.FromCreation collider) ? new WorldCollider.FromCreation(PrototypeId: Name(key: key, row: collider.PrototypeId)) : kit.Collider),
            }));
        }

        var accepting = (policy == WorldAvatarPolicy.Accept);
        var worn = module.Kits.Select(selector: static kit => (kit.Collider as WorldCollider.FromCreation)?.PrototypeId).OfType<string>().ToHashSet(comparer: StringComparer.Ordinal);
        var creations = current.Creations.Concat(second: module.Creations
            .Where(predicate: creation => (accepting || worn.Contains(item: creation.Id.Value)))
            .Select(selector: creation => (creation with {
                Id = Name(key: key, row: creation.Id.Value),
                AttachesTo = ((creation.AttachesTo is { } basis) ? Name(key: key, row: basis) : null),
            })));
        var lookNames = module.Looks.Select(selector: static look => look.Name.Value).ToHashSet(comparer: StringComparer.Ordinal);
        var looks = (accepting
            ? current.Looks.Concat(second: module.Looks.Select(selector: look => Renamed(key: key, look: look, looks: lookNames)))
            : current.Looks);
        var kitSelectors = Guarded(key: key, selectors: module.Assignment.Selectors, marker: Name(key: key, row: bornKit));
        var lookSelectors = (accepting
            ? Guarded(key: key, selectors: module.LookAssignment.Selectors, marker: Name(key: key, row: bornLook))
            : [MarkerSelector(key: key, row: admission.Restyle!)]);

        candidate = (current with {
            KitRowsRaw = kits,
            BodyMotionProgramsRaw = programs,
            CreationsRaw = [.. creations],
            LookRowsRaw = [.. looks],
            AssignmentRaw = (current.Assignment with { Select = [.. kitSelectors, .. current.Assignment.Selectors] }),
            LookAssignmentRaw = (current.LookAssignment with { Select = [.. lookSelectors, .. current.LookAssignment.Selectors] }),
            StateRaw = ((current.StateRaw ?? new WorldStateSection()) with { Body = registers }),
        });
        reason = string.Empty;

        return true;
    }
    // The world with only the module's markers installed, giving its wearers the world's own avatar: the export the
    // admission names, else the default seat kit and the world's own look assignment.
    private static WorldDefinition Substitute(WorldDefinition current, WorldAvatarAdmission admission, string key) {
        var export = ((admission.Substitute is { } name)
            ? current.PlayerDefaults.Avatars.FirstOrDefault(predicate: avatar => string.Equals(a: avatar.Name, b: name, comparisonType: StringComparison.Ordinal))
            : null);
        var kit = (export?.Kit ?? current.DefaultSeatKit);

        if (string.IsNullOrEmpty(value: kit)) {
            return current;
        }

        return (current with {
            AssignmentRaw = (current.Assignment with { Select = [MarkerSelector(key: key, row: kit), .. current.Assignment.Selectors] }),
            LookAssignmentRaw = ((export is null)
                ? current.LookAssignmentRaw
                : (current.LookAssignment with { Select = [MarkerSelector(key: key, row: export.Look), .. current.LookAssignment.Selectors] })),
        });
    }
    private static WorldRowSelector MarkerSelector(string key, string row) => new(
        Avatar: key,
        BodyState: string.Empty,
        Cases: [],
        Name: Marker(key: key),
        Otherwise: row
    );
    // A module's selectors, renamed under its hash and guarded by its key, then its marker giving the born row to a
    // wearer whose registers name no case.
    private static IReadOnlyList<WorldRowSelector> Guarded(string key, IReadOnlyList<WorldRowSelector> selectors, string marker) => [
        .. selectors.Select(selector: selector => (selector with {
            Name = Name(key: key, row: selector.Name),
            Avatar = key,
            Cases = [.. selector.Cases.Select(selector: choice => (choice with { Row = Name(key: key, row: choice.Row) }))],
            Resident = ((selector.Resident is { } resident) ? [.. resident.Select(selector: row => Name(key: key, row: row))] : null),
        })),
        MarkerSelector(key: key, row: marker),
    ];
    private static WorldLook Renamed(string key, WorldLook look, HashSet<string> looks) => (look with {
        Name = Name(key: key, row: look.Name.Value),
        Source = ((look.Source is WorldLookSource.Creation source) ? new WorldLookSource.Creation(PrototypeId: Name(key: key, row: source.PrototypeId.Value)) : look.Source),
        Transition = ((look.Transition is { Switches: { } switches } transition)
            ? (transition with { Switches = [.. switches.Select(selector: change => (looks.Contains(item: change.Look) ? (change with { Look = Name(key: key, row: change.Look) }) : change))] })
            : look.Transition),
        Attachments = ((look.Attachments is { } choices)
            ? [.. choices.Select(selector: choice => (choice with { Cases = [.. choice.Cases.Select(selector: attachment => (attachment with { PrototypeId = Name(key: key, row: attachment.PrototypeId) }))] }))]
            : null),
    });
    // The module's registers beside the world's: one the world declares alike is shared, so a register the body carries
    // across a crossing selects alike on both sides; one it declares otherwise fails the policy.
    private static bool TryShareRegisters(WorldDefinition current, WorldDefinition module, out IReadOnlyList<ActionStateSlot> registers, out string reason) {
        var merged = current.BodyState.ToList();

        foreach (var register in module.BodyState) {
            if (merged.FirstOrDefault(predicate: slot => string.Equals(a: slot.Name, b: register.Name, comparisonType: StringComparison.Ordinal)) is { } declared) {
                if (!WorldJsonContext.Default.SameForm(left: declared, right: register)) {
                    registers = [];
                    reason = $"register '{register.Name}' is declared otherwise here";

                    return false;
                }

                continue;
            }
            if (current.IdentityState.Any(predicate: slot => string.Equals(a: slot.Name, b: register.Name, comparisonType: StringComparison.Ordinal))) {
                registers = [];
                reason = $"register '{register.Name}' is an identity slot here";

                return false;
            }

            merged.Add(item: register);
        }

        registers = merged;
        reason = string.Empty;

        return true;
    }
    // The motion program a kit runs in the world: the world's own of the same name when it is the same program, else the
    // module's, added under its own name where the world has none and under the module's hash where it differs.
    private static string ShareProgram(string key, WorldDefinition module, string name, List<BodyMotionProgram> programs) {
        if (module.BodyMotionPrograms.FirstOrDefault(predicate: program => string.Equals(a: program.Name, b: name, comparisonType: StringComparison.Ordinal)) is not { } carried) {
            return name;
        }
        if (programs.FirstOrDefault(predicate: program => string.Equals(a: program.Name, b: name, comparisonType: StringComparison.Ordinal)) is not { } held) {
            programs.Add(item: carried);

            return name;
        }
        if (WorldJsonContext.Default.SameForm(left: held, right: carried)) {
            return name;
        }

        var renamed = Name(key: key, row: name);

        if (!programs.Any(predicate: program => string.Equals(a: program.Name, b: renamed, comparisonType: StringComparison.Ordinal))) {
            programs.Add(item: (carried with { Name = renamed }));
        }

        return renamed;
    }
    // Whether a kit's collider stands within the world's extent. A collider built from a creation is not measured here,
    // so a world bounding the extent refuses it.
    private static bool Fits(WorldAvatarAdmission admission, WorldKit kit, out string reason) {
        reason = string.Empty;
        if ((admission.Height is null) && (admission.Radius is null)) {
            return true;
        }

        (float Height, float Radius)? extent = kit.Collider switch {
            null => (0f, 0f),
            WorldCollider.Sphere sphere => ((2f * sphere.Radius), sphere.Radius),
            WorldCollider.Capsule capsule => ((capsule.Endpoint.Y + (2f * capsule.Radius)), capsule.Radius),
            WorldCollider.Box box => ((2f * box.HalfExtents.Y), MathF.Max(x: box.HalfExtents.X, y: box.HalfExtents.Z)),
            _ => null,
        };

        if (extent is not { } measured) {
            reason = $"kit '{kit.Name}' collides as a creation, whose extent this world does not measure";

            return false;
        }
        if ((admission.Height is { } height) && (measured.Height > height)) {
            reason = $"kit '{kit.Name}' stands {measured.Height} m, over the world's {height} m";

            return false;
        }
        if ((admission.Radius is { } radius) && (measured.Radius > radius)) {
            reason = $"kit '{kit.Name}' is {measured.Radius} m in radius, over the world's {radius} m";

            return false;
        }

        return true;
    }
    // A kit's speed held in the world's envelope: its envelope clamped into the world's, and its rate into that.
    private static WorldSpeed Clamped(WorldAvatarAdmission admission, WorldSpeed speed) {
        if (admission.Speed is not { } world) {
            return speed;
        }

        var own = (speed.Envelope ?? world);
        var envelope = new MotionScalarEnvelope(
            Min: Math.Clamp(value: own.Min, min: world.Min, max: world.Max),
            Max: Math.Clamp(value: own.Max, min: world.Min, max: world.Max)
        );

        return (speed with {
            Envelope = envelope,
            Value = Math.Clamp(value: speed.Value, min: envelope.Min, max: envelope.Max),
        });
    }
}
