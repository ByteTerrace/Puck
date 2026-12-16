using Puck.Abstractions.Documents;
using System.Text.Json.Nodes;

using Xunit;

namespace Puck.World.Schema.Tests;

/// <summary>The name registry covers the document model, the checked-in table matches it, and an aliased import
/// rewrites every spelling a name can take.</summary>
public sealed class WorldNameRegistryLawTests {
    [Fact]
    public void VisitReadsFreshValuesAndPolymorphicArmsAfterWarmup() {
        var tree = JsonNode.Parse(json: """
            { "state": { "world": [{ "name": "beforeRow", "kind": "Int" }] },
              "rules": [{ "name": "rule", "effects": [{ "$type": "setState", "state": "beforeTarget" }] }] }
            """)!;

        static List<string> Names(JsonNode document) {
            var names = new List<string>();

            WorldModuleNamespace.Visit(node: document, type: typeof(WorldDefinition), visitor: (_, _, value, _, _) => {
                if ((value is JsonValue leaf) && leaf.TryGetValue<string>(value: out var name)) {
                    names.Add(item: name);
                }
            });
            return names;
        }
        Assert.Contains(expected: "beforeRow", collection: Names(document: tree));
        Assert.Contains(expected: "beforeTarget", collection: Names(document: tree));
        tree["state"]!["world"]![0]!["name"] = "afterRow";
        tree["rules"]![0]!["effects"]![0] = JsonNode.Parse(json: """{ "$type": "forEachPool", "pool": "afterPool", "effects": [] }""");
        var changed = Names(document: tree);

        Assert.Contains(collection: changed, expected: "afterRow");
        Assert.Contains(collection: changed, expected: "afterPool");
        Assert.DoesNotContain(collection: changed, expected: "beforeRow");
        Assert.DoesNotContain(collection: changed, expected: "beforeTarget");
        Assert.Equal(expected: changed, actual: Names(document: tree.DeepClone()));
    }

    private static readonly Dictionary<string, string> Declared = new(comparer: StringComparer.Ordinal) {
        ["board"] = "a_board",
        ["cube"] = "a_cube",
        ["run"] = "a_run",
        ["armor"] = "a_armor",
        ["game"] = "a_game",
        ["pile-one"] = "a_pile-one",
    };

    private static string Rewrite(string text, WorldNameRole role) =>
        WorldModuleNamespace.Rewrite(
            declared: Declared,
            role: role,
            text: text
        );

    [InlineData("a")]
    [InlineData("_x1")]
    [InlineData("Twin2")]
    [Theory]
    public void AliasAdmitsBareIdentifiers(string alias) {
        Assert.True(
            condition: WorldImport.TryValidateAlias(
                alias: alias,
                reason: out var reason
            ),
            userMessage: reason
        );
    }
    [InlineData("")]
    [InlineData("1a")]
    [InlineData("a-b")]
    [InlineData("a.b")]
    [InlineData("$a")]
    [InlineData("a b")]
    [Theory]
    public void AliasRefusesEverythingElse(string alias) {
        Assert.False(condition: WorldImport.TryValidateAlias(
            alias: alias,
            reason: out var reason
        ));
        Assert.NotEmpty(collection: reason);
    }
    [Fact]
    public void ApplyPrefixesEveryDeclarationAndRewritesTheTokenSpelling() {
        var module = JsonNode.Parse(json: /*lang=json*/ """
            {
              "state": {
                "lattices": [ { "$type": "grid", "name": "cube", "origin": [0, 0, 0], "cellSize": 1, "width": 2, "depth": 2 } ],
                "world": [
                  { "name": "board", "kind": "Int", "domain": { "$type": "cellsOf", "topology": "cube" } },
                  { "name": "turn", "kind": "Int", "value": 0 }
                ]
              },
              "rules": [
                {
                  "name": "flip",
                  "forEach": "board",
                  "gate": { "$type": "compareState", "state": "turn", "comparison": "Equal", "comparandState": "$reduce:count:board" },
                  "effects": [
                    { "$type": "setState", "state": "turn", "expression": { "instructions": [ { "op": "Operand", "name": "turn", "key": "$cell:board:$each" }, { "op": "BoardShift", "topology": "cube", "index": "north" } ] } },
                    { "$type": "addState", "state": "board", "key": "$each", "expression": { "instructions": [ { "op": "Operand", "name": "turn" }, { "op": "Constant", "value": 1 }, { "op": "Add" } ] } }
                  ]
                }
              ]
            }
            """)!.AsObject();

        Assert.True(
            condition: WorldModuleNamespace.TryApply(
                alias: "twin",
                module: module,
                reason: out var reason
            ),
            userMessage: reason
        );

        var text = module.ToJsonString();

        Assert.Equal(
            expected: "twin$cube",
            actual: module["state"]!["lattices"]![0]!["name"]!.GetValue<string>()
        );
        Assert.Equal(
            expected: "twin$cube",
            actual: module["state"]!["world"]![0]!["domain"]!["topology"]!.GetValue<string>()
        );
        Assert.Equal(
            expected: "twin$flip",
            actual: module["rules"]![0]!["name"]!.GetValue<string>()
        );
        Assert.Equal(
            expected: "twin$board",
            actual: module["rules"]![0]!["forEach"]!.GetValue<string>()
        );
        Assert.Equal(
            expected: "$reduce:count:twin$board",
            actual: module["rules"]![0]!["gate"]!["comparandState"]!.GetValue<string>()
        );
        Assert.Equal(
            expected: "twin$turn",
            actual: module["rules"]![0]!["effects"]![0]!["expression"]!["instructions"]![0]!["name"]!.GetValue<string>()
        );
        Assert.Equal(
            expected: "$cell:twin$board:$each",
            actual: module["rules"]![0]!["effects"]![0]!["expression"]!["instructions"]![0]!["key"]!.GetValue<string>()
        );
        Assert.Equal(
            expected: "twin$cube",
            actual: module["rules"]![0]!["effects"]![0]!["expression"]!["instructions"]![1]!["topology"]!.GetValue<string>()
        );
        Assert.Equal(
            expected: "north",
            actual: module["rules"]![0]!["effects"]![0]!["expression"]!["instructions"]![1]!["index"]!.GetValue<string>()
        );
        Assert.Equal(
            expected: "twin$turn",
            actual: module["rules"]![0]!["effects"]![1]!["expression"]!["instructions"]![0]!["name"]!.GetValue<string>()
        );
        Assert.DoesNotContain(
            actualString: text,
            expectedSubstring: "\"board\""
        );
    }
    [Fact]
    public void RestoreReferencesTouchesRegisteredReferencesButNotDeclarationsOrPlainText() {
        const string Placeholder = "__puck_arg_0";
        var module = JsonNode.Parse(json: /*lang=json*/ """
            {
              "state": { "world": [ { "name": "__puck_arg_0", "kind": "Int", "value": 0 } ] },
              "rules": [ {
                "name": "plain",
                "forEach": "__puck_arg_0",
                "gate": { "$type": "compareValue", "left": "__puck_arg_0 + 1", "comparison": "Equal", "right": 1 },
                "effects": [ { "$type": "setState", "state": "__puck_arg_0", "key": "$cell:__puck_arg_0:$each", "value": 1 } ]
              } ],
              "hud": { "panels": [ {
                "id": "plain", "layer": "Under", "style": "Strip",
                "rect": { "x": 0, "y": 0, "width": 1, "height": 1 },
                "elements": [ {
                  "id": "plain", "kind": "Text", "style": "Primary",
                  "rect": { "x": 0, "y": 0, "width": 1, "height": 1 },
                  "binding": "state.__puck_arg_0", "template": "value {state.__puck_arg_0} __puck_arg_0"
                } ]
              } ] }
            }
            """)!.AsObject();

        Assert.True(
            condition: WorldModuleNamespace.TryRestoreReferences(
                module,
                new Dictionary<string, string>(comparer: StringComparer.Ordinal) { [Placeholder] = "host" },
                out var reason
            ),
            userMessage: reason
        );

        Assert.Equal(Placeholder, module["state"]!["world"]![0]!["name"]!.GetValue<string>());
        Assert.Equal("plain", module["rules"]![0]!["name"]!.GetValue<string>());
        Assert.Equal("host", module["rules"]![0]!["forEach"]!.GetValue<string>());
        Assert.Equal("host + 1", module["rules"]![0]!["gate"]!["left"]!.GetValue<string>());
        Assert.Equal("host", module["rules"]![0]!["effects"]![0]!["state"]!.GetValue<string>());
        Assert.Equal("$cell:host:$each", module["rules"]![0]!["effects"]![0]!["key"]!.GetValue<string>());
        Assert.Equal("state.host", module["hud"]!["panels"]![0]!["elements"]![0]!["binding"]!.GetValue<string>());
        Assert.Equal("value {state.host} __puck_arg_0", module["hud"]!["panels"]![0]!["elements"]![0]!["template"]!.GetValue<string>());
    }
    [InlineData("state.board", "state.a_board")]
    [InlineData("state.board.from", "state.a_board.from")]
    [InlineData("state.board.$target", "state.a_board.$target")]
    [InlineData("world.tick", "world.tick")]
    [Theory]
    public void BindingRoleRewritesTheRowSegment(string authored, string expected) {
        Assert.Equal(
            expected: expected,
            actual: Rewrite(
                role: WorldNameRole.Binding,
                text: authored
            )
        );
        Assert.Equal(
            expected: $"score {{{expected}}} {{{{literal}}}}",
            actual: Rewrite(
                role: WorldNameRole.Template,
                text: $"score {{{authored}}} {{{{literal}}}}"
            )
        );
    }
    [Fact]
    public void CheckedInTableMatchesTheModel() {
        var path = RepositoryPaths.Resolve(relativePath: "docs/world-name-registry.md");

        Assert.True(
            condition: File.Exists(path: path),
            userMessage: $"{path} is missing; run `puck generate schema`."
        );
        Assert.Equal(
            expected: WorldNameRegistry.Render(),
            actual: File.ReadAllText(path: path).ReplaceLineEndings(replacementText: "\n")
        );
    }

    private sealed record Probe(
        string Arbitrary,
        IReadOnlyList<string> Items,
        IReadOnlyDictionary<string, string> Map,
        IReadOnlyDictionary<string, IReadOnlyList<string>> Nested,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] string Destination,
        [property: DocumentText("display text")] string Caption
    );
    private sealed record Conflicting([property: DocumentName(WorldNameKind.State, WorldNameRole.Names), DocumentText("literal text")] string Value);

    [Fact]
    public void LiteralTextCannotMaskANamePosition() {
        Assert.Throws<InvalidOperationException>(() => WorldNameRegistry.Describe(model: new WorldModelMember(
            "value", typeof(string), typeof(Conflicting), nameof(Conflicting.Value), WorldModelAccess.Read | WorldModelAccess.Write)));
    }
    [Fact]
    public void EveryStringPositionRequiresAnExplicitMeaning() {
        var properties = typeof(Probe).GetProperties().Select(selector: property => WorldNameRegistry.Describe(model: new WorldModelMember(
            property.Name, property.PropertyType, typeof(Probe), property.Name, WorldModelAccess.Read | WorldModelAccess.Write))).ToArray();

        Assert.Equal(["Arbitrary", "Items", "Map", "Nested"], properties.Where(predicate: WorldNameRegistry.IsUncovered).Select(selector: property => property.Member));
        Assert.Equal(WorldNameKind.State, properties.Single(predicate: property => (property.Member == nameof(Probe.Destination))).NameField!.Kind);
    }
    [Fact]
    public void AFoldsFamilyAndItsBodysReadsAreBothVisited() {
        var program = ExpressionProgramJsonConverter.ToNode(program: new ExpressionProgram(Instructions: [Instruction.Fold(
            binder: "c",
            family: "board",
            operation: ExpressionOp.Count,
            subprogram: 0
        )]) {
            Subprograms = [new Subprogram(
                Arity: 0,
                Instructions: [Instruction.Operand(name: "armor")],
                Name: "c"
            )],
        });
        var visited = new List<string>();

        WorldModuleNamespace.Visit(
            node: program,
            type: typeof(ExpressionProgram),
            visitor: (holder, jsonName, value, field, _) => visited.Add(item: $"{jsonName}={value.GetValue<string>()}")
        );
        Assert.Equal(
            actual: visited,
            expected: ["family=board", "name=armor"]
        );
    }
    [InlineData("3 - board", "3 - a_board")]
    [InlineData("board[from] + game[to]", "a_board[from] + a_game[to]")]
    [InlineData("boardShift(board, cube, L0) & 0xFF", "boardShift(a_board, a_cube, L0) & 255")]
    [InlineData("$board:mask:board:1:1 | min(armor)", "$board:mask:a_board:1:1 | $reduce:min:a_armor")]
    [InlineData("`pile-one`[$each] ? 1 : 0", "`a_pile-one`[$each] ? 1 : 0")]
    [InlineData("buffs[board[$each]]", "buffs[a_board[$each]]")]
    [InlineData("$table:armor:power[$local:move]", "$table:a_armor:power[$local:move]")]
    [InlineData("$match:run:$zones[game[from]]:prefix", "$match:a_run:$zones[a_game[from]]:prefix")]
    [Theory]
    public void ExpressionRoleRewritesReadsAndTopologyArguments(string authored, string expected) {
        Assert.Equal(
            expected: expected,
            actual: Rewrite(
                role: WorldNameRole.Expression,
                text: authored
            )
        );
    }
    [InlineData("board", "board")]
    [InlineData("12", "12")]
    [InlineData("$each", "$each")]
    [InlineData("$local:board", "$local:board")]
    [InlineData("$cell:board:$value", "$cell:a_board:$value")]
    [InlineData("$zone:$zones[game[from]]:last", "$zone:$zones[a_game[from]]:last")]
    [InlineData("cell:board:target", "cell:a_board:target")]
    [InlineData("placement:$each", "placement:$each")]
    [InlineData("$expr:board[from] + 1", "$expr:a_board[from] + 1")]
    [Theory]
    public void KeyRoleLeavesLiteralsAndRewritesSpellings(string authored, string expected) {
        Assert.Equal(
            expected: expected,
            actual: Rewrite(
                role: WorldNameRole.Key,
                text: authored
            )
        );
    }
    [InlineData("board", "a_board")]
    [InlineData("other", "other")]
    [InlineData("$zones", "$zones")]
    [InlineData("$zones[game[from]]", "$zones[a_game[from]]")]
    [InlineData("$board:mask:board:1:1", "$board:mask:a_board:1:1")]
    [InlineData("$reduce:count:board", "$reduce:count:a_board")]
    [InlineData("$match:run:board:any", "$match:a_run:a_board:any")]
    [InlineData("$table:armor:$each", "$table:a_armor:$each")]
    [Theory]
    public void NamesRoleRewritesBareNamesAndChannelSegments(string authored, string expected) {
        Assert.Equal(
            expected: expected,
            actual: Rewrite(
                role: WorldNameRole.Names,
                text: authored
            )
        );
    }

    // A module whose declarations are spelled like the engine's own words: functions (max, body, count), channel
    // keywords (where, cellOf, placement, cell, argmax, body), and facets (Airborne, phaseError, quiescent). Beside
    // them, rows the channels below read by name (score, threat, alive, board, music).
    private static readonly Dictionary<string, string> EngineWords = new[] {
        "max", "body", "count", "sum", "where", "cellOf", "placement", "cell", "argmax", "Airborne", "phaseError",
        "quiescent", "any", "last", "score", "threat", "alive", "board", "music",
    }.ToDictionary(elementSelector: static name => $"a_{name}", keySelector: static name => name, comparer: StringComparer.Ordinal);

    [InlineData("max(score) + body(3)", "$reduce:max:a_score + $body:3", WorldNameRole.Expression)]
    [InlineData("count (board)", "$reduce:count:a_board", WorldNameRole.Expression)]
    [InlineData("max + 1", "a_max + 1", WorldNameRole.Expression)]
    [InlineData("$distance:body:0:body:1", "$distance:body:0:body:1", WorldNameRole.Names)]
    [InlineData("$distance:argmax:threat:body:1", "$distance:argmax:a_threat:body:1", WorldNameRole.Names)]
    [InlineData("$reduce:max:score", "$reduce:max:a_score", WorldNameRole.Names)]
    [InlineData("$reduce:sum:score:where:alive", "$reduce:sum:a_score:where:a_alive", WorldNameRole.Names)]
    [InlineData("$argmax:threat:where:alive", "$argmax:a_threat:where:a_alive", WorldNameRole.Names)]
    [InlineData("$fact:body:0:Airborne", "$fact:body:0:Airborne", WorldNameRole.Names)]
    [InlineData("$nearest:body:0:threat", "$nearest:body:0:a_threat", WorldNameRole.Names)]
    [InlineData("$board:cellOf:board:placement:$each", "$board:cellOf:a_board:placement:$each", WorldNameRole.Names)]
    [InlineData("$clock:music:phaseError", "$clock:a_music:phaseError", WorldNameRole.Names)]
    [InlineData("$region:placement", "$region:a_placement", WorldNameRole.Names)]
    [InlineData("$distance:placement:cell:body:0", "$distance:placement:a_cell:body:0", WorldNameRole.Names)]
    [InlineData("$physics:quiescent", "$physics:quiescent", WorldNameRole.Names)]
    [InlineData("$physics:quiescent:board", "$physics:quiescent:a_board", WorldNameRole.Names)]
    [InlineData("physics(quiescent, board)", "$physics:quiescent:a_board", WorldNameRole.Expression)]
    [InlineData("$match:score:board:any", "$match:a_score:a_board:any", WorldNameRole.Names)]
    [InlineData("$zone:board:last", "$zone:a_board:last", WorldNameRole.Key)]
    [InlineData("$pair:body:0:cell:score:max", "$pair:body:0:cell:a_score:max", WorldNameRole.Key)]
    [InlineData("cell:body:target", "cell:a_body:target", WorldNameRole.Key)]
    [InlineData("body:3", "body:3", WorldNameRole.Key)]
    [InlineData("$expr:max(score)", "$expr:$reduce:max:a_score", WorldNameRole.Key)]
    [InlineData("fact(body, 0, Airborne) + 1", "$fact:body:0:Airborne + 1", WorldNameRole.Expression)]
    [InlineData("clock(music, phaseError) > 0", "$clock:a_music:phaseError > 0", WorldNameRole.Expression)]
    [InlineData("count(board, where: alive)", "$reduce:count:a_board:where:a_alive", WorldNameRole.Expression)]
    [InlineData("any(board, last -> last > 1)", "any(a_board, last -> last > 1)", WorldNameRole.Expression)]
    [InlineData("$expr:fact(body, 0, Airborne)", "$expr:$fact:body:0:Airborne", WorldNameRole.Key)]
    [Theory]
    public void AModuleDeclaringAnEngineWordStillReadsTheEngines(string authored, string expected, WorldNameRole role) => Assert.Equal(
        actual: WorldModuleNamespace.Rewrite(
            declared: EngineWords,
            role: role,
            text: authored
        ),
        expected: expected
    );
    // Composed through an alias, a module declaring rows named max and body prefixes those rows and still calls the
    // engine's max and reads the engine's body references. Infix text is read by the expression grammar, so it prints
    // back in the document's colon spelling.
    [Fact]
    public void AnAliasedModuleDeclaringMaxAndBodyStillCallsTheEngines() {
        var module = JsonNode.Parse(json: /*lang=json*/ """
            {
              "state": { "world": [ { "name": "max", "kind": "Int", "value": 0 }, { "name": "body", "kind": "Int", "value": 0 } ] },
              "rules": [ {
                "name": "near",
                "gate": { "$type": "compareState", "state": "$distance:body:0:body:1", "comparison": "LessOrEqual", "comparandState": "body" },
                "effects": [ { "$type": "setState", "state": "max", "expression": "max(max) + body" } ]
              } ]
            }
            """)!.AsObject();

        Assert.True(condition: WorldModuleNamespace.TryApply(alias: "twin", module: module, reason: out var reason), userMessage: reason);
        Assert.Equal(actual: module["state"]!["world"]![0]!["name"]!.GetValue<string>(), expected: "twin$max");
        Assert.Equal(actual: module["rules"]![0]!["gate"]!["state"]!.GetValue<string>(), expected: "$distance:body:0:body:1");
        Assert.Equal(actual: module["rules"]![0]!["gate"]!["comparandState"]!.GetValue<string>(), expected: "twin$body");
        Assert.Equal(actual: module["rules"]![0]!["effects"]![0]!["state"]!.GetValue<string>(), expected: "twin$max");
        Assert.Equal(actual: module["rules"]![0]!["effects"]![0]!["expression"]!.GetValue<string>(), expected: "$reduce:max:twin$max + `twin$body`");
    }
    // Every channel a reserved spelling names is read by its grammar, so none falls to reading every argument as a
    // name — which would rename the engine's words.
    [Fact]
    public void EveryReservedChannelIsReadByItsGrammar() {
        var channels = new[] { typeof(RuleFacts), typeof(WorldRuleFacts) }
            .SelectMany(selector: static type => type.GetFields(bindingAttr: System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
            .Where(predicate: static field => (field.IsLiteral && (field.FieldType == typeof(string))))
            .Select(selector: static field => ((string)field.GetRawConstantValue()!))
            .Where(predicate: static spelling => (spelling.StartsWith(value: '$') && spelling.Contains(value: ':') && !spelling.StartsWith(value: RuleFacts.LocalPrefix)))
            .Select(selector: static spelling => spelling[1..spelling.IndexOf(value: ':')])
            .Concat(second: ["board", "phase"])
            .Distinct(comparer: StringComparer.Ordinal)
            .ToArray();

        Assert.Contains(collection: channels, expected: "distance");
        Assert.All(
            action: static channel => Assert.True(condition: WorldModuleNamespace.DescribesChannel(channel: channel), userMessage: channel),
            collection: channels
        );
    }
    // A spelling the channel table does not hold is no channel, so nothing guesses which of its arguments are names:
    // it is left as written. The mutation proof: read an undescribed channel's every argument as a name, and the
    // engine's words 'body' and 'Airborne' are renamed.
    [Fact]
    public void AnUndescribedChannelIsLeftAsWritten() {
        Assert.False(condition: WorldModuleNamespace.DescribesChannel(channel: "undescribed"));
        Assert.Equal(
            actual: WorldModuleNamespace.Rewrite(declared: EngineWords, role: WorldNameRole.Names, text: "$undescribed:body:0:Airborne"),
            expected: "$undescribed:body:0:Airborne"
        );
    }
    [Fact]
    public void RegistryCoversEveryNameShapedMember() {
        Assert.True(
            condition: (WorldNameRegistry.Uncovered.Count == 0),
            userMessage: string.Join(
                separator: "\n",
                values: WorldNameRegistry.Uncovered
            )
        );
    }
    [Fact]
    public void SitesReachEverySpellingOfARuleEffect() {
        var paths = WorldNameRegistry.Sites.Select(selector: static site => site.Path).ToHashSet(comparer: StringComparer.Ordinal);

        Assert.Contains(
            collection: paths,
            expected: "state.world[].name"
        );
        Assert.Contains(
            collection: paths,
            expected: "state.lattices[].name"
        );
        Assert.Contains(
            collection: paths,
            expected: "rules[].name"
        );
        Assert.Contains(
            collection: paths,
            expected: "rules[].effects[][setState].state"
        );
        Assert.Contains(
            collection: paths,
            expected: "rules[].effects[][setState].expression{instructions}[state].name"
        );
        Assert.Contains(
            collection: paths,
            expected: "rules[].effects[][setState].expression{instructions}[fold].family"
        );
        Assert.Contains(
            collection: paths,
            expected: "rules[].effects[][setState].expression{subprograms}{instructions}[state].name"
        );
        Assert.Contains(
            collection: paths,
            expected: "rules[].gate[compareState].comparandState"
        );
        Assert.Contains(
            collection: paths,
            expected: "rules[].effects[][transformState].transform[transfer].from"
        );
        Assert.Contains(
            collection: paths,
            expected: "patterns[].name"
        );
        Assert.Contains(
            collection: paths,
            expected: "tables[].name"
        );
        Assert.Contains(
            collection: paths,
            expected: "search.jobs[].zones"
        );
        Assert.Contains(
            collection: paths,
            expected: "placements.rows[].board.topology"
        );
        Assert.Contains(
            collection: paths,
            expected: "hud.panels[].elements[].binding"
        );
    }
}
