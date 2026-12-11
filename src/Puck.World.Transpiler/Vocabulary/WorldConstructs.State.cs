namespace Puck.World.Transpiler.Vocabulary;

// The `state { }` section's constructs: the five `state.world` row declarations and the embedding spaces. The
// refusals each of these raises are named in src/Puck.World.Transpiler/README.md.
public static partial class WorldConstructs {
    // Computed rather than stored: static field initializers of a partial class run in an unspecified file order,
    // and `Table`'s own initializer reads these.
    private static IReadOnlyList<string> CellKinds => ["Int", "Fixed", "Bool", "Text", "Vector"];
    // The kinds a range and a per-second accumulation are defined over.
    private static IReadOnlyList<string> NumericKinds => ["Int", "Fixed"];
    private static IReadOnlyList<string> Wraps => ["None", "X", "Y", "Both"];

    // The clause a kind-conditional member's summary carries, written from the facet so the two cannot disagree.
    private static string OnlyWhereKindIs(IReadOnlyList<string> kinds) => $"only where the row's kind is {string.Join(
        separator: " or ",
        values: kinds
    )}";
    private static WorldConstructMember Advance(string? node = null) => new(
        AdmittedKinds: NumericKinds,
        Default: null,
        DocumentKeys: ["advance"],
        DocumentNode: node,
        Kind: WorldMemberKind.Rate,
        Name: "advance",
        Position: WorldMemberPosition.Modifier,
        Summary: $"Per-second continuous accumulation (`perSecond:` or exact `perSecondNumerator:`/`perSecondDenominator:`), its sign carrying the direction; {OnlyWhereKindIs(kinds: NumericKinds)}."
    );
    private static WorldConstructMember Bounds(IReadOnlyList<string>? kinds = null) => new(
        AdmittedKinds: (kinds ?? NumericKinds),
        DocumentKeys: ["min", "max", "overflow"],
        Kind: WorldMemberKind.Value,
        Name: "bounds",
        Position: WorldMemberPosition.Modifier,
        Summary: $"The row's range and what a write past it does; {OnlyWhereKindIs(kinds: (kinds ?? NumericKinds))}."
    );
    private static WorldConstructMember Capacity(string summary) => new(
        DocumentKeys: ["capacity"],
        Kind: WorldMemberKind.Number,
        Name: "capacity",
        Position: WorldMemberPosition.Modifier,
        Summary: summary
    );
    private static WorldConstructMember RowKind(IReadOnlyList<string> choices, bool required = true) => new(
        Choices: choices,
        DocumentKeys: ["kind"],
        Kind: WorldMemberKind.CellKind,
        Name: "kind",
        Position: WorldMemberPosition.Header,
        Required: required,
        Summary: "The domain every cell of the row holds a value in."
    );
    private static WorldConstructMember RowEnum() => new(
        DocumentKeys: ["enum"],
        Kind: WorldMemberKind.Reference,
        Name: "enum",
        Position: WorldMemberPosition.Header,
        Summary: "The declared enum the row's cells are drawn from, written `: Enum` after the name; the row is then Int."
    );
    private static WorldConstructMember RowName(string summary) => new(
        DocumentKeys: ["name"],
        Kind: WorldMemberKind.Name,
        Name: "name",
        Position: WorldMemberPosition.Header,
        Required: true,
        Summary: summary
    );
    private static WorldConstructMember RuleOwned() => new(
        DocumentKeys: ["ruleOwned"],
        Kind: WorldMemberKind.Flag,
        Name: "ruleOwned",
        Position: WorldMemberPosition.Modifier,
        Summary: "Reserves writes to rules rather than external mutations."
    );
    private static WorldConstructMember Paced() => new(
        DocumentKeys: ["paced"],
        Kind: WorldMemberKind.Flag,
        Name: "paced",
        Position: WorldMemberPosition.Modifier,
        Summary: "Holds paced answers: each cell is where an `argmax(…, perTick: n)` write lands, absent while its walk is in flight."
    );
    private static WorldConstructMember GatesDrive() => new(
        DocumentKeys: ["gatesDrive"],
        Kind: WorldMemberKind.Flag,
        Name: "gatesDrive",
        Position: WorldMemberPosition.Modifier,
        Summary: "Refuses a body's drive and action intents while its cell reads nonzero."
    );
    private static WorldConstructMember CellVisibility() => new(
        DocumentKeys: ["cellVisibility"],
        Kind: WorldMemberKind.Flag,
        Name: "cellVisibility",
        Position: WorldMemberPosition.Modifier,
        Summary: "Reserves per-cell audience policies even when no seeded cell declares one."
    );
    private static WorldConstructMember Domain() => new(
        DocumentKeys: ["domain"],
        Kind: WorldMemberKind.Value,
        Name: "domain",
        Position: WorldMemberPosition.Modifier,
        Summary: "The row's declared cell domain (`slot`, `keys`, `keysOf(...)`, `cellsOf(...)`, `ring(...)`, `tally(...)`, `window(...)`)."
    );
    private static WorldConstructMember Dynamics(WorldMemberPosition position = WorldMemberPosition.Modifier) => new(
        DocumentKeys: ["dynamics"],
        Kind: WorldMemberKind.Value,
        Name: "dynamics",
        Position: position,
        Summary: ((position == WorldMemberPosition.Cell)
            ? "This cell's own symbolic dynamics response row, in place of the row's."
            : "The symbolic dynamics response row easing this row's cells.")
    );
    private static WorldConstructMember Cycle(WorldMemberPosition position = WorldMemberPosition.Modifier) => new(
        DocumentKeys: ["cycle"],
        Kind: WorldMemberKind.Value,
        Name: "cycle",
        Position: position,
        Summary: ((position == WorldMemberPosition.Cell)
            ? "This cell's own periodic value program, in place of the row's."
            : "The periodic value program advancing this row's cells.")
    );
    private static WorldConstructMember DrawModifier() => new(
        DocumentKeys: ["draw"],
        Kind: WorldMemberKind.Value,
        Name: "draw",
        Position: WorldMemberPosition.Modifier,
        Summary: "The draw source or inline generator and timing that fills this row."
    );
    private static WorldConstructMember FieldModifier() => new(
        DocumentKeys: ["field"],
        Kind: WorldMemberKind.Value,
        Name: "field",
        Position: WorldMemberPosition.Modifier,
        Summary: "The dense physical-field configuration for a Fixed lattice row."
    );
    private static WorldConstructMember Visibility(WorldMemberPosition position = WorldMemberPosition.Modifier) => new(
        DocumentKeys: ["visibility"],
        Kind: WorldMemberKind.Value,
        Name: "visibility",
        Position: position,
        Summary: ((position == WorldMemberPosition.Cell)
            ? "This cell's own audience policy, intersected with the row's."
            : "The row's opt-in observation audience policy.")
    );
    private static WorldConstructMember Knowledge() => new(
        DocumentKeys: ["knowledge"],
        Kind: WorldMemberKind.Value,
        Name: "knowledge",
        Position: WorldMemberPosition.Modifier,
        Summary: "The source, visibility mask and optional positions row of a remembered knowledge layer."
    );
    private static WorldConstructMember Phase() => new(
        DocumentKeys: ["phase"],
        Kind: WorldMemberKind.Value,
        Name: "phase",
        Position: WorldMemberPosition.Modifier,
        Summary: "Marks the row a guarded submission phase protocol."
    );
    private static WorldConstructMember PhaseOf() => new(
        DocumentKeys: ["phaseOf"],
        Kind: WorldMemberKind.Reference,
        Name: "phaseOf",
        Position: WorldMemberPosition.Modifier,
        Summary: "The phase protocol row required on external transforms that write this row."
    );
    private static WorldConstructMember ValuesFrom() => new(
        DocumentKeys: ["valuesFrom"],
        Kind: WorldMemberKind.Reference,
        Name: "valuesFrom",
        Position: WorldMemberPosition.Modifier,
        Summary: "The topology whose cell ordinals this row's integer values name."
    );
    private static WorldConstructMember Inverse() => new(
        DocumentKeys: ["inverse"],
        Kind: WorldMemberKind.Value,
        Name: "inverse",
        Position: WorldMemberPosition.Modifier,
        Summary: "Derives the board from a tokens row and a codes row instead of from an authored body."
    );
    private static WorldConstructMember Verdict() => new(
        DocumentKeys: ["verdict"],
        Kind: WorldMemberKind.Value,
        Name: "verdict",
        Position: WorldMemberPosition.Modifier,
        Summary: "Marks the row a rule-written verdict carrying its gate description and status cell key."
    );
    private static WorldConstructMember Witness() => new(
        DocumentKeys: ["witness"],
        Kind: WorldMemberKind.Reference,
        Name: "witness",
        Position: WorldMemberPosition.Modifier,
        Summary: "The verdict row this row witnesses."
    );
    private static WorldConstructMember Follows() => new(
        DocumentKeys: ["follows"],
        Kind: WorldMemberKind.Value,
        Name: "follows",
        Position: WorldMemberPosition.Modifier,
        Summary: "Follows another world's state row through a destination."
    );
    private static WorldConstructMember Observation() => new(
        DocumentKeys: ["observation"],
        Kind: WorldMemberKind.Value,
        Name: "observation",
        Position: WorldMemberPosition.Cell,
        Summary: "Records when a remembered token cell was last seen and whether the latest refresh saw it."
    );
    private static IReadOnlyList<WorldConstruct> State() => [
        new(
            DocumentMember: "state",
            Grammar: "state { world { … } [spaces { … }] [lattices [ … ]] [body [ … ]] [identity [ … ]] }",
            Keyword: "state",
            Members: [
                new(
                    DocumentKeys: ["world"],
                    Kind: WorldMemberKind.Statements,
                    Name: "world",
                    Position: WorldMemberPosition.Body,
                    Summary: "The world's own rows, as declarations or as the explicit array."
                ),
            ],
            RootArm: WorldRootArm.State,
            Shape: WorldConstructShape.Section,
            Snippet: "state {\n    world {\n        $0\n    }\n}",
            Sugar: new(Fallback: "the generic value path, which carries every member unchanged", Open: true),
            Summary: "The simulation state: the world's rows, its lattices, its embedding spaces, and the per-participant lanes."
        ),
        new(
            DocumentMember: "state.world",
            Enclosing: "state",
            Grammar: "world { table | slot | pile | grid | row … }",
            Keyword: "world",
            Shape: WorldConstructShape.Section,
            Snippet: "world {\n    $0\n}",
            Sugar: new(Fallback: "the explicit `world [ ]` array", Condition: "every row in it sugars or falls back to `row { }` on its own", Open: true),
            Summary: "The authoritative rows, written as declarations; the second authoring of the section in either form is refused."
        ),
        new(
            DocumentMember: "state.spaces",
            Enclosing: "state",
            Grammar: "spaces { space name { … } }",
            Keyword: "spaces",
            Shape: WorldConstructShape.Section,
            Snippet: "spaces {\n    space ${1:name} {\n        model: \"${2:model}\"\n        revision: \"${3:1}\"\n        dimensions: ${4:256}\n    }\n}",
            Sugar: new(Fallback: "the generic value path", Open: true),
            Summary: "The document's named vector embedding spaces, declared before any row names one."
        ),
        new(
            DocumentMember: "state.spaces[]",
            Enclosing: "spaces",
            Grammar: "space name { model: … revision: … dimensions: … }",
            Keyword: "space",
            Members: [
                RowName(summary: "The space's name, which a Vector row's `space(…)` modifier names."),
                new(
                    DocumentKeys: ["model"],
                    Kind: WorldMemberKind.Text,
                    Name: "model",
                    Position: WorldMemberPosition.Property,
                    Required: true,
                    Summary: "The embedding model the lock file beside the source was produced with."
                ),
                new(
                    DocumentKeys: ["revision"],
                    Kind: WorldMemberKind.Text,
                    Name: "revision",
                    Position: WorldMemberPosition.Property,
                    Required: true,
                    Summary: "The model revision, so a lock produced against another one is refused rather than read."
                ),
                new(
                    DocumentKeys: ["dimensions"],
                    Kind: WorldMemberKind.Number,
                    Name: "dimensions",
                    Position: WorldMemberPosition.Property,
                    Required: true,
                    Summary: "The vector width, inside 8 to 1024."
                ),
            ],
            Shape: WorldConstructShape.Row,
            Snippet: "space ${1:name} {\n    model: \"${2:model}\"\n    revision: \"${3:1}\"\n    dimensions: ${4:256}\n}",
            Sugar: new(Fallback: "the generic value path", Open: true),
            Summary: "One vector embedding space."
        ),
        new(
            DocumentMember: "state.world[]",
            Enclosing: "world",
            Grammar: "table name[family] [: Kind | Enum] [capacity(n | auto)] [bounds([minimum]..[maximum], overflow:)] [advance(perSecond:)] [evicts] [paced] [ruleOwned] [gatesDrive] [cellVisibility] [domain(…)] [dynamics(…)] [cycle(…)] [draw(…)] [field(…)] [visibility(…)] [knowledge(…)] [phase(…)] [phaseOf(row)] [valuesFrom(topology)] [inverse(tokens:, codes:)] [verdict(…)] [witness(row)] [follows(…)] [space(name)] [embeds(row)] { key = value [advance(…)] [behavior(none)] [dynamics(…)] [cycle(…)] [visibility(…)] [observation(…)] }",
            Keyword: "table",
            Members: [
                RowName(summary: "The row's name, which every rule and binding reads it by."),
                RowKind(choices: CellKinds, required: false),
                RowEnum(),
                Capacity(summary: "The row's cell-count ceiling; `auto` lowers to the authored cells' count, and a number smaller than them is refused."),
                Bounds(),
                Advance(),
                new(
                    DocumentKeys: ["evicts"],
                    Kind: WorldMemberKind.Flag,
                    Name: "evicts",
                    Position: WorldMemberPosition.Modifier,
                    Summary: "Drops the oldest cell instead of refusing a write at capacity."
                ),
                Paced(),
                RuleOwned(),
                GatesDrive(),
                CellVisibility(),
                Domain(),
                Dynamics(),
                Cycle(),
                DrawModifier(),
                FieldModifier(),
                Visibility(),
                Knowledge(),
                Phase(),
                PhaseOf(),
                ValuesFrom(),
                Inverse(),
                Verdict(),
                Witness(),
                Follows(),
                new(
                    AdmittedKinds: ["Vector"],
                    DocumentKeys: ["space"],
                    Kind: WorldMemberKind.Reference,
                    Name: "space",
                    Position: WorldMemberPosition.Modifier,
                    Summary: $"The declared embedding space the row's cells live in; {OnlyWhereKindIs(kinds: ["Vector"])}."
                ),
                new(
                    AdmittedKinds: ["Text"],
                    DocumentKeys: [],
                    Kind: WorldMemberKind.Reference,
                    Lowering: "mints a companion `state.world[]` Vector row",
                    Name: "embeds",
                    Position: WorldMemberPosition.Modifier,
                    Summary: $"Mints a companion Vector row over this row's own keys; {OnlyWhereKindIs(kinds: ["Text"])}."
                ),
                new(
                    DocumentKeys: ["cells"],
                    Kind: WorldMemberKind.Cells,
                    Name: "cells",
                    Position: WorldMemberPosition.Body,
                    Summary: "The row's initial cells, omitted from the document when the table has none."
                ),
                new(
                    DocumentKeys: ["key"],
                    Kind: WorldMemberKind.Name,
                    Name: "key",
                    Position: WorldMemberPosition.Cell,
                    Required: true,
                    Summary: "One cell's key; the reserved `$` prefix is refused."
                ),
                new(
                    DocumentKeys: ["value"],
                    Kind: WorldMemberKind.Value,
                    Name: "value",
                    Position: WorldMemberPosition.Cell,
                    Required: true,
                    Summary: "The cell's initial value, converted per the row's kind."
                ),
                new(
                    AdmittedKinds: NumericKinds,
                    DocumentKeys: ["advance"],
                    Kind: WorldMemberKind.Rate,
                    Name: "advance",
                    Position: WorldMemberPosition.Cell,
                    Summary: $"This cell's own accumulation rate, in place of the row's; {OnlyWhereKindIs(kinds: NumericKinds)}."
                ),
                new(
                    Choices: ["none"],
                    DocumentKeys: ["behavior"],
                    Kind: WorldMemberKind.Enumeration,
                    Name: "behavior",
                    Position: WorldMemberPosition.Cell,
                    Summary: "Opts the cell out of the row's accumulation; refused beside the cell's own `advance`."
                ),
                Dynamics(position: WorldMemberPosition.Cell),
                Cycle(position: WorldMemberPosition.Cell),
                Visibility(position: WorldMemberPosition.Cell),
                Observation(),
            ],
            Shape: WorldConstructShape.Declaration,
            Snippet: "table ${1:name} {\n    ${2:key} = $0\n}",
            Sugar: new(
                Condition: "its name is a bare identifier, its kind is a cell kind, every bound and cell value is a literal of the row's kind, and every declared modifier is representable in declaration form",
                Fallback: "`row { }`, the explicit form"
            ),
            Summary: "A keyed row, written as its cells rather than as the explicit `cells` array."
        ),
        new(
            DocumentMember: "state.world[]",
            Enclosing: "world",
            Grammar: "slot name[family] [: Kind | Enum] [= value] [bounds([minimum]..[maximum], overflow:)] [advance(perSecond:)] [ruleOwned] [domain(slot)] [dynamics(…)] [cycle(…)] [draw(…)] [visibility(…)] [phaseOf(row)] [witness(row)] [follows(…)] [space(name)]",
            Keyword: "slot",
            Members: [
                RowName(summary: "The row's name, which every rule and binding reads it by."),
                RowKind(choices: CellKinds, required: false),
                RowEnum(),
                new(
                    DocumentKeys: ["value"],
                    Kind: WorldMemberKind.Value,
                    Name: "value",
                    Position: WorldMemberPosition.Header,
                    Summary: "The slot's initial value; omitted, the row gains its cell from the first write."
                ),
                Bounds(),
                Advance(),
                RuleOwned(),
                Domain(),
                Dynamics(),
                Cycle(),
                DrawModifier(),
                Visibility(),
                PhaseOf(),
                Witness(),
                Follows(),
                new(
                    AdmittedKinds: ["Vector"],
                    DocumentKeys: ["space"],
                    Kind: WorldMemberKind.Reference,
                    Name: "space",
                    Position: WorldMemberPosition.Modifier,
                    Summary: $"The declared embedding space the row's value lives in; {OnlyWhereKindIs(kinds: ["Vector"])}."
                ),
            ],
            Shape: WorldConstructShape.Declaration,
            Snippet: "slot ${1:name} = $0",
            Sugar: new(
                Condition: "its name is a bare identifier, its kind is a cell kind, any `domain` is `slot`, and every bound, value and modifier is representable in declaration form",
                Fallback: "`row { }`, the explicit form"
            ),
            Summary: "A one-cell row, written as its value rather than as the explicit `value` field."
        ),
        new(
            DocumentMember: "state.world[]",
            Enclosing: "world",
            Grammar: "pile name[family] of tokenRow [capacity(n | auto)] [ruleOwned] [cellVisibility] [visibility(…)] [phaseOf(row)] [follows(…)] { token … }",
            Keyword: "pile",
            Members: [
                RowName(summary: "The row's name, which every rule and binding reads it by."),
                new(
                    DocumentKeys: ["domain"],
                    Kind: WorldMemberKind.Reference,
                    Name: "of",
                    Position: WorldMemberPosition.Header,
                    Required: true,
                    Summary: "The plain token-domain row supplying the keys this pile holds membership over."
                ),
                Capacity(summary: "The pile's member ceiling (`auto` lowers to its authored tokens' count), never past its token domain's own."),
                RuleOwned(),
                CellVisibility(),
                Visibility(),
                PhaseOf(),
                Follows(),
                new(
                    DocumentKeys: ["cells"],
                    Kind: WorldMemberKind.Tokens,
                    Name: "tokens",
                    Position: WorldMemberPosition.Body,
                    Summary: "The tokens the pile starts holding, in written order; a repeat is refused."
                ),
            ],
            Shape: WorldConstructShape.Declaration,
            Snippet: "pile ${1:name} of ${2:tokenRow} {\n    $0\n}",
            Sugar: new(
                AdmittedKeys: ["kind"],
                Condition: "its kind is Bool, its domain is the ordered `keysOf` shape with nothing else on it, and every cell is a bare key holding `true`",
                Fallback: "`row { }`, the explicit form"
            ),
            Summary: "An ordered-membership row over another row's keys; a pile is always Bool, so it carries no kind."
        ),
        new(
            DocumentMember: "state.world[]",
            Enclosing: "world",
            Grammar: "grid name[family] [: Kind | Enum] dimensions(width:, depth:) [wrap(…)] [cellSize(n)] [origin(x, y, z)] [band(n)] [empty(v)] [positions(row)] [inverse(tokens:, codes:)] [bounds(…)] [ruleOwned] [cellVisibility] [visibility(…)] [knowledge(…)] [phaseOf(row)] [follows(…)] [{ \"ordinal\" = value … }]",
            Keyword: "grid",
            Members: [
                RowName(summary: "The row's name, which is also the name of the topology the declaration mints."),
                RowKind(choices: ["Int", "Bool"], required: false),
                RowEnum(),
                new(
                    DocumentKeys: ["width", "depth"],
                    DocumentNode: "state.lattices[]",
                    Kind: WorldMemberKind.Value,
                    Name: "dimensions",
                    Position: WorldMemberPosition.Modifier,
                    Required: true,
                    Summary: "The topology's cell counts along +X and +Z."
                ),
                new(
                    Choices: Wraps,
                    Default: "\"None\"",
                    DocumentKeys: ["wrap"],
                    DocumentNode: "state.lattices[]",
                    Kind: WorldMemberKind.Enumeration,
                    Name: "wrap",
                    Position: WorldMemberPosition.Modifier,
                    Summary: "The topology's wrapped axes."
                ),
                new(
                    Default: "1",
                    DocumentKeys: ["cellSize"],
                    DocumentNode: "state.lattices[]",
                    Kind: WorldMemberKind.Length,
                    Name: "cellSize",
                    Position: WorldMemberPosition.Modifier,
                    Summary: "The topology's cubic cell edge, in world units."
                ),
                new(
                    Default: "[0, 0, 0]",
                    DocumentKeys: ["origin"],
                    DocumentNode: "state.lattices[]",
                    Kind: WorldMemberKind.Point,
                    Name: "origin",
                    Position: WorldMemberPosition.Modifier,
                    Summary: "The topology's minimum corner, in world units."
                ),
                new(
                    Default: "0",
                    DocumentKeys: ["band"],
                    DocumentNode: "state.lattices[]",
                    Kind: WorldMemberKind.Length,
                    Name: "band",
                    Position: WorldMemberPosition.Modifier,
                    Summary: "The vertical half-extent a position must lie within to resolve to a cell; 0 admits any height."
                ),
                new(
                    Default: "0",
                    DocumentKeys: ["domain"],
                    Kind: WorldMemberKind.Value,
                    Name: "empty",
                    Position: WorldMemberPosition.Modifier,
                    Summary: "The value an unwritten cell reads, a raw integer on the wire whatever the row's kind."
                ),
                new(
                    DocumentKeys: ["valuesFrom"],
                    DocumentNode: "state.world[]",
                    Kind: WorldMemberKind.Reference,
                    Name: "positions",
                    Position: WorldMemberPosition.Modifier,
                    Summary: "Marks another row's integer values as this topology's cell ordinals, by setting that row's `valuesFrom`."
                ),
                Inverse(),
                Bounds(kinds: ["Int"]),
                RuleOwned(),
                CellVisibility(),
                Visibility(),
                Knowledge(),
                PhaseOf(),
                Follows(),
                new(
                    DocumentKeys: ["cells"],
                    Kind: WorldMemberKind.Cells,
                    Name: "cells",
                    Position: WorldMemberPosition.Body,
                    Summary: "Initial cells keyed by literal topology ordinal; refused beside `inverse`."
                ),
            ],
            Shape: WorldConstructShape.Declaration,
            Snippet: "grid ${1:name} dimensions(width: ${2:8}, depth: ${3:8})",
            Sugar: new(
                Condition: "it is the only row over its topology, and that topology carries nothing outside what the modifiers can spell",
                Fallback: "`row { }` beside an explicit `state.lattices` entry"
            ),
            Summary: "A board and the Grid topology under it, from one statement."
        ),
        new(
            DocumentMember: "state.world[]",
            Enclosing: "world",
            Grammar: "row { <every explicit StateRow field> }",
            Keyword: "row",
            Shape: WorldConstructShape.Section,
            Snippet: "row {\n    $0\n}",
            Sugar: new(Fallback: "nothing — a `row { }` is what the four declarations fall back to", Open: true),
            Summary: "The explicit row form, carrying every field the four declarations cannot spell."
        ),
    ];
}
