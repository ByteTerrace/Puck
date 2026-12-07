using System.Text;
using System.Text.Json.Nodes;
using Puck.Abstractions.Documents;
using Puck.Testing;
using Puck.Transpiler.Diagnostics;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>What a <c>test</c> block lowers to, and the one thing the enclosing world must never carry — a trace of
/// its own tests.</summary>
public class TestLoweringLawTests {
    private static string Canonical(JsonNode node) =>
        Encoding.UTF8.GetString(bytes: CanonicalJsonDocument.Serialize(node: node));
    private static WorldCompilation Green(string source, string? sourcePath = null, bool allowMultiple = false) {
        var compilation = WorldCompileSession.Shared.Compile(
            allowMultiple: allowMultiple,
            cancellationToken: TestContext.Current.CancellationToken,
            source: source,
            sourcePath: sourcePath
        );

        Assert.False(
            condition: compilation.Diagnostics.HasErrors,
            userMessage: compilation.Diagnostics.FormatReport(source)
        );

        return compilation;
    }
    private static string[] RowNames(JsonObject world) => [.. world["state"]!["world"]!.AsArray().Select(selector: static row => row!["name"]!.GetValue<string>())];
    private static JsonObject OneWorld(string source) => Assert.Single(collection: Green(source: source).TestWorlds).Json;

    [Fact]
    public void ManyExpectationsCanRecordEveryFiringWhenTheTickHasNoArenaGrowthAllowance() {
        var claims = string.Join(separator: "\n", values: Enumerable.Repeat(count: 12, element: "hp == 1"));
        var world = OneWorld(source: TestConstructLawTests.Doc(body: $"test \"many verdicts\" {{ expect {{ {claims} }} }}"));
        var definition = System.Text.Json.JsonSerializer.Deserialize(world, WorldJsonContext.Default.WorldDefinition)!;
        var arena = new StateArena(catalog: definition.StateCatalog, section: definition.StateRaw, time: ArenaTime.Origin);

        arena.GrowthAdmission = _ => "the tick has no work left for reservation growth";
        var verdicts = definition.State.Where(predicate: row => (row.Verdict is not null)).ToArray();

        Assert.Equal(12, verdicts.Length);

        foreach (var row in verdicts) {
            Assert.True(condition: definition.StateCatalog.TryResolve(StateLane.Document, row.Name, out var handle));
            Assert.True(condition: arena.TryWriteOrMint(rowOrdinal: handle.Ordinal, key: arena.Keys.Intern(name: WorldVerdict.FiredTickKey),
                value: CellValue.Int(value: 1L), evicted: out _, reason: out var reason), userMessage: reason);
        }
        Assert.Equal(0L, arena.ReservationWorkCharged);
    }
    [Fact]
    public void TextExpectationsKeepTheirLiteralAndTextWitness() {
        var source = """
            schema: "puck.world.definition.v1"
            documentId: "text-test"
            state { world { slot title = "灯" } }
            test "text" {
              when { ticks 3 }
              expect {
                title == "灯"
                "other" != title
              }
            }
            """;
        var world = OneWorld(source: source);
        var witness = TestWorldFixtures.Row(name: "expect$1$text", world: world);

        Assert.Equal("Text", witness["kind"]!.GetValue<string>());
        Assert.Equal("expect$1", witness["witness"]!.GetValue<string>());
    }
    [Fact]
    public void ATextComparisonsNumericKindAnnotationIsRefused() {
        var compilation = WorldCompileSession.Shared.Compile("""
            schema: "puck.world.definition.v1"
            documentId: "text-kind"
            state { world { slot title = "a" } }
            test "refused" { expect { title == "a" : Int } }
            """, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(condition: compilation.Diagnostics.HasErrors);
    }
    public static TheoryData<string, string> InadmissibleLines() => new() {
        { "given {\n        hp = notALiteral\n    }\n    expect {\n        hp == 1\n    }", "from something other than a literal" },
        { "given {\n        missingRow = 1\n    }\n    expect {\n        hp == 1\n    }", "which this world's state section does not declare" },
        { "when {\n        seat1: world.save out.json\n    }\n    expect {\n        hp == 1\n    }", "is not a scheduled step verb" },
    };
    [Fact]
    public void AWorldWithTestsCompilesToTheDocumentItWouldWithoutThem() {
        var tested = Green(source: TestConstructLawTests.Doc(body: """
            test "the first" {
                given {
                    hp = 4
                }
                when {
                    seat1: world.state.cell.set armour $value 2
                    ticks 3
                }
                expect {
                    armour == 2
                }
            }

            test "the second" {
                when {
                    ticks 1
                }
                expect {
                    hp == 1
                }
            }
            """));

        Assert.Equal(
            actual: Canonical(node: tested.RequireJson()),
            expected: Canonical(node: Green(source: TestConstructLawTests.Doc(body: "// no tests here")).RequireJson())
        );
        Assert.Equal(
            actual: tested.TestWorlds.Count,
            expected: 2
        );
    }

    private const string KindsDoc = """
        schema: "puck.world.definition.v1"
        documentId: "kinds"

        state {
          world {
            slot speed = 1.5
            slot open = true
            slot label = "a"
            slot hp = 3
          }
        }

        test "kinds" {
          given {
            speed = 2.25
            open = false
            label = "b"
          }
          expect {
            speed > 2.0 and hp == 3
          }
        }

        """;

    // A given value is spelled the way an authored cell of the row's kind is: a Fixed row's as the decimal string
    // the emitter writes, a Bool row's as a JSON boolean, a Text row's as a string.
    [Fact]
    public void AGivenLineWritesTheValueAnAuthoredCellOfThatKindWould() {
        var world = OneWorld(source: KindsDoc);
        var authored = Green(source: KindsDoc).RequireJson();

        Assert.Equal(
            actual: TestWorldFixtures.Row(
                name: "speed",
                world: world
            )["value"]!.GetValueKind(),
            expected: TestWorldFixtures.Row(
                name: "speed",
                world: authored
            )["value"]!.GetValueKind()
        );
        Assert.Equal(
            actual: TestWorldFixtures.Row(
                name: "speed",
                world: world
            )["value"]!.GetValue<string>(),
            expected: "2.25"
        );
        Assert.False(condition: TestWorldFixtures.Row(
            name: "open",
            world: world
        )["value"]!.GetValue<bool>());
        Assert.Equal(
            actual: TestWorldFixtures.Row(
                name: "label",
                world: world
            )["value"]!.GetValue<string>(),
            expected: "b"
        );
    }
    // A row holds one kind. What the gate read of an Int row is a cell of the verdict row, and what it read of a
    // Fixed row is a cell of a Fixed witness naming that verdict: a fold across kinds is a write the validator
    // refuses, and the world would never boot.
    [Fact]
    public void AnExpectationFoldsAnIntReadIntoItsVerdictAndAFixedReadIntoAWitnessOfThatKind() {
        var world = OneWorld(source: KindsDoc);
        var keys = TestWorldFixtures.Row(
            name: "expect$1",
            world: world
        )["cells"]!.AsArray()
            .Select(selector: static cell => cell!["key"]!.GetValue<string>())
            .ToArray();

        Assert.Equal(
            actual: keys,
            expected: ["$status", "$firedTick", "hp"]
        );

        var witness = TestWorldFixtures.Row(
            name: "expect$1$fixed",
            world: world
        );

        Assert.Equal(
            actual: witness["witness"]!.GetValue<string>(),
            expected: "expect$1"
        );
        Assert.Equal(
            actual: witness["kind"]!.GetValue<string>(),
            expected: "Fixed"
        );
        Assert.Equal(
            actual: witness["cells"]!.AsArray().Single()!["key"]!.GetValue<string>(),
            expected: "speed"
        );

        var fold = world["rules"]!.AsArray()
            .Single()!["effects"]!.AsArray()
            .OfType<JsonObject>()
            .Single(predicate: static effect => (effect["fromState"]?.GetValue<string>() == "speed"));

        Assert.Equal(
            actual: fold["state"]!.GetValue<string>(),
            expected: "expect$1$fixed"
        );
    }
    // A line addressed by name in a test about one world is a claim about a sibling document a crossing starts: the
    // world the run boots carries no row or rule for it, and the claim lowers into the sibling once it is composed,
    // where it passes the verdict on every tick it holds rather than on one export tick.
    [Fact]
    public void ALineAddressedToASiblingDocumentLowersIntoThatDocumentAndNotTheBootedWorld() {
        var compilation = Green(source: """
            schema: "puck.world.definition.v1"
            documentId: "kinds"

            state {
              world {
                slot hp = 3
              }
            }

            test "a sibling claim" {
              expect {
                hp == 3
                garden {
                  hp == 5
                  speed > 1.0
                }
              }
            }
            """);
        var test = Assert.Single(collection: compilation.TestWorlds);

        Assert.Equal(
            actual: RowNames(world: test.Json),
            expected: ["hp", "expect$1"]
        );

        var claims = test.Foreign;

        Assert.Equal(
            actual: claims.Select(selector: static claim => (claim.Document, claim.Row)),
            expected: [("garden", "expect$2"), ("garden", "expect$3")]
        );

        var garden = new JsonObject {
            ["state"] = new JsonObject {
                ["world"] = new JsonArray(new JsonObject { ["kind"] = "Int", ["name"] = "hp" }, new JsonObject { ["kind"] = "Fixed", ["name"] = "speed" }),
            },
        };

        foreach (var claim in claims) {
            Assert.True(
                condition: claim.TryApply(reason: out var reason, world: garden),
                userMessage: reason
            );
        }

        Assert.False(condition: claims[0].TryApply(reason: out var duplicate, world: garden));
        Assert.Contains(
            actualString: duplicate!,
            expectedSubstring: "already declares 'expect$2'"
        );
        Assert.Equal(
            actual: RowNames(world: garden),
            expected: ["hp", "speed", "expect$2", "expect$3", "expect$3$fixed"]
        );

        var rule = garden["rules"]!.AsArray().OfType<JsonObject>().Single(predicate: static candidate => (candidate["name"]!.GetValue<string>() == "expect$3"));

        Assert.Equal(
            actual: rule["gate"]!["$type"]!.GetValue<string>(),
            expected: "compareState"
        );
        Assert.Equal(
            actual: rule["gate"]!["state"]!.GetValue<string>(),
            expected: "speed"
        );
        Assert.Equal(
            actual: rule["effects"]!.AsArray().OfType<JsonObject>().Select(selector: static effect => effect["state"]!.GetValue<string>()),
            expected: ["expect$3", "expect$3$fixed"]
        );
    }
    // A line addressed to a document no reference of the world reaches has nothing to carry its verdict, so the compile
    // every door runs refuses it at the line; a document reached through another document's basis is reached.
    [Fact]
    public void ALineAddressedToADocumentNoReferenceReachesIsRefusedWhereItIsWritten() {
        using var files = new TemporaryDirectory();
        const string Probe = "state {\n  world {\n    table probe { \"0\" = 1 }\n  }\n}\n";

        _ = files.WriteText(name: "away-base.puck", text: $"schema: \"puck.world.definition.v1\"\ndocumentId: \"away-base\"\n\nreferences [\n  {{ document: \"beyond\", name: \"beyond\" }}\n]\n\n{Probe}");
        _ = files.WriteText(name: "away.puck", text: "schema: \"puck.world.definition.v1\"\ndocumentId: \"away\"\nimport \"away-base\" defaults\n");
        _ = files.WriteText(name: "beyond.puck", text: $"schema: \"puck.world.definition.v1\"\ndocumentId: \"beyond\"\n\n{Probe}");
        var home = files.WriteText(name: "home.puck", text: $"schema: \"puck.world.definition.v1\"\ndocumentId: \"home\"\n\nreferences [\n  {{ document: \"away\", name: \"away\" }}\n]\n\n{Probe}\ntest \"t\" {{\n  expect {{\n    beyond {{\n      probe[0] == 1\n    }}\n    nowhere {{\n      probe[0] == 1\n    }}\n  }}\n}}\n");
        var compilation = WorldCompileSession.Shared.CompileFile(cancellationToken: TestContext.Current.CancellationToken, path: home);
        var refusal = Assert.Single(collection: compilation.Diagnostics, predicate: static diagnostic => (diagnostic.Severity == DiagnosticSeverity.Error));

        Assert.Equal(expected: PuckDiagnosticCodes.TestStepInadmissible, actual: refusal.Code);
        Assert.Contains(expectedSubstring: "'nowhere'", actualString: refusal.Message, comparisonType: StringComparison.Ordinal);
        Assert.Equal(expected: 20, actual: refusal.Span.Line);
    }
    [Fact]
    public void ATestLowersToASchedulePlusOneVerdictRowAndRulePerExpectation() {
        var world = OneWorld(source: TestConstructLawTests.Doc(body: """
            test "armour arrives" {
                given {
                    hp = 4
                }
                when {
                    ticks 2
                    seat1: world.state.cell.set armour $value 2
                    ticks 3
                }
                expect {
                    armour == 2 and hp == 4
                }
            }
            """));
        var schedule = world["schedule"]!.AsObject();
        var row = schedule["rows"]!.AsArray()[0]!.AsObject();

        // The cursor opens at tick 1 and `ticks 2` carries it to 3, so the step submits at 3. The trailing
        // `ticks 3` is under the settle floor a submitted command needs, so the export tick — which is also the
        // firing tick — is 3 plus that floor.
        Assert.Equal(
            actual: row["tick"]!.GetValue<ulong>(),
            expected: 3UL
        );
        Assert.Equal(
            actual: row["principal"]!.GetValue<string>(),
            expected: "seat1"
        );
        Assert.Equal(
            actual: schedule["settleTicks"]!.GetValue<ulong>(),
            expected: 6UL
        );

        var verdict = world["state"]!["world"]!.AsArray()
            .OfType<JsonObject>()
            .Single(predicate: static candidate => (candidate["verdict"] is not null));

        Assert.Equal(
            actual: verdict["name"]!.GetValue<string>(),
            expected: "expect$1"
        );
        Assert.Equal(
            actual: verdict["verdict"]!["gate"]!.GetValue<string>(),
            expected: "armour == 2 and hp == 4"
        );
        Assert.Equal(
            actual: string.Join(
                separator: " ",
                values: verdict["cells"]!.AsArray().OfType<JsonObject>().Select(selector: static cell => cell["key"]!.GetValue<string>())
            ),
            expected: "$status $firedTick armour hp"
        );

        // A given line lands on the row's own boot value rather than on a schedule row — through `value` for a
        // slot-shaped row, since a document authoring both `value` and `cells` is refused.
        Assert.Equal(
            actual: world["state"]!["world"]!.AsArray()
                .OfType<JsonObject>()
                .Single(predicate: static candidate => (candidate["name"]!.GetValue<string>() == "hp"))["value"]!
                .GetValue<long>(),
            expected: 4L
        );

        var rule = world["rules"]!.AsArray().OfType<JsonObject>().Single(predicate: static candidate => (candidate["name"]!.GetValue<string>() == "expect$1"));

        // The gate is the firing tick and nothing else: the expectation is the effect's own condition, so the rule
        // fires once and a verdict that would be false before the last tick is never written as a failure.
        Assert.Equal(
            actual: rule["gate"]!.ToJsonString(),
            expected: """{"$type":"compareState","comparison":"Equal","state":{"channel":"tick"},"value":9}"""
        );
        Assert.Equal(
            actual: rule["effects"]!.AsArray()[0]!["$type"]!.GetValue<string>(),
            expected: "if"
        );
    }
    [Fact]
    public void ARefusedStepDeclaresTheRefusalItsRowMustRecord() {
        var source = TestConstructLawTests.Doc(body: """
            test "a read and two refusals" {
                when {
                    seat1: world.state armour
                    seat2 refused "is not disclosed": world.state armour $value
                    seat2 refused: world.state.cell.set armour $value 9
                    ticks 1
                }
                expect {
                    armour == 0
                }
            }
            """);
        var rows = OneWorld(source: source)["schedule"]!["rows"]!.AsArray().OfType<JsonObject>().ToArray();

        // A step that declares nothing lands as an ordinary submission, with no expectation member at all.
        Assert.Null(@object: rows[0]["expect"]);
        Assert.Null(@object: rows[0]["refusal"]);
        Assert.Equal(
            actual: rows[1]["expect"]!.GetValue<string>(),
            expected: "Refused"
        );
        Assert.Equal(
            actual: rows[1]["refusal"]!.GetValue<string>(),
            expected: "is not disclosed"
        );
        Assert.Equal(
            actual: rows[1]["command"]!.GetValue<string>(),
            expected: "world.state armour $value"
        );
        Assert.Equal(
            actual: rows[2]["expect"]!.GetValue<string>(),
            expected: "Refused"
        );
        Assert.Null(@object: rows[2]["refusal"]);

        // The spelling prints back as written, and the printed source reads back to the same schedule.
        var formatted = (Puck.Transpiler.Formatting.PuckPrinter.Format(
            source: source,
            vocabulary: Puck.World.Transpiler.Lowering.WorldDocumentVocabulary.Instance
        ).Value ?? string.Empty);

        Assert.Contains(actualString: formatted, comparisonType: StringComparison.Ordinal, expectedSubstring: "seat2 refused \"is not disclosed\": world.state armour $value\n");
        Assert.Contains(actualString: formatted, comparisonType: StringComparison.Ordinal, expectedSubstring: "seat2 refused: world.state.cell.set armour $value 9\n");
        Assert.Equal(
            actual: Canonical(node: OneWorld(source: formatted)["schedule"]!),
            expected: Canonical(node: OneWorld(source: source)["schedule"]!)
        );
    }
    [Fact]
    public void ATestInsideAnotherConstructIsRefusedByName() => Assert.Contains(
        actualString: TestConstructLawTests.Refusal(
            code: PuckDiagnosticCodes.TestShapeInadmissible,
            source: $"schema: \"puck.world.definition.v1\"\n\n{TestWorldFixtures.Rows}\n\nhost {{\n    test \"nested\" {{\n        expect {{\n            hp == 1\n        }}\n    }}\n}}\n"
        ),
        expectedSubstring: "stands at the root of the document or the module body it is about"
    );
    // A test with a module subject is about the module, so its world is the module standing on its own: the rows
    // the module declares, under the arguments the test gave it, and nothing the enclosing document declares.
    [Fact]
    public void AModuleSubjectGeneratesTheModuleStandingOnItsOwn() {
        var compilation = Green(source: TestWorldFixtures.ModuleSource);
        var world = Assert.Single(collection: compilation.TestWorlds);

        Assert.Equal(
            actual: world.Name,
            expected: "world~the-plating-arrives"
        );
        Assert.Equal(
            actual: world.Json["documentId"]!.GetValue<string>(),
            expected: "world~the-plating-arrives"
        );
        Assert.Equal(
            actual: TestWorldFixtures.Row(
                name: "armour",
                world: world.Json
            )["value"]!.GetValue<long>(),
            expected: 3L
        );
        Assert.Equal(
            actual: world.Json["state"]!["world"]!.AsArray()
                .OfType<JsonObject>()
                .Single(predicate: static candidate => (candidate["verdict"] is not null))["verdict"]!["gate"]!
                .GetValue<string>(),
            expected: "armour == 3"
        );
    }
    // A module brings its tests to every use, under that use's own arguments. The module's test states a boot value
    // of nothing, so what it boots at is what the use asked for.
    [Fact]
    public void AModulesOwnTestRunsAtEveryUseUnderThatUsesArguments() {
        var compilation = Green(source: $"""
            schema: "puck.world.definition.v1"
            documentId: "keep"

            {TestWorldFixtures.InlineArmoury}

            use armoury(plating: 2)
            use armoury(plating: 5)
            """);

        Assert.Equal(
            actual: compilation.TestWorlds.Select(selector: static world => world.Test).ToArray(),
            expected: ["armoury a seat's write reaches the plating", "armoury 2 a seat's write reaches the plating"]
        );
        Assert.Equal(
            actual: compilation.TestWorlds.Select(selector: static world => TestWorldFixtures.Row(
                name: "armour",
                world: world.Json
            )["value"]!.GetValue<long>()).ToArray(),
            expected: [2L, 5L]
        );
    }
    // A module that uses another module carries that one's tests up too, and each stays a test of the module it
    // came from, under the arguments the inner use supplied for this outer instantiation.
    [Fact]
    public void AModuleCarriesTheTestsOfTheModulesItUses() {
        var compilation = Green(source: string.Join(
            separator: "\n",
            values: ((string[])[
                "schema: \"puck.world.definition.v1\"",
                "documentId: \"keep\"",
                "",
                TestWorldFixtures.InlineArmoury,
                "",
                "module keep(thickness) {",
                "    state {",
                "        world {",
                "            slot banner = 1",
                "        }",
                "    }",
                "",
                "    use armoury(plating: thickness)",
                "}",
                "",
                "use keep(thickness: 2)",
                "use keep(thickness: 5)",
            ])
        ));

        Assert.Equal(
            actual: compilation.TestWorlds.Select(selector: static world => world.Test).ToArray(),
            expected: ["keep armoury a seat's write reaches the plating", "keep 2 armoury a seat's write reaches the plating"]
        );
        Assert.Equal(
            actual: compilation.TestWorlds.Select(selector: static world => TestWorldFixtures.Row(
                name: "armour",
                world: world.Json
            )["value"]!.GetValue<long>()).ToArray(),
            expected: [2L, 5L]
        );

        // The subject stays the module the test came from, so the enclosing module's own rows are not in it.
        foreach (var world in compilation.TestWorlds) {
            Assert.DoesNotContain(
                collection: world.Json["state"]!["world"]!.AsArray().OfType<JsonObject>(),
                filter: static row => (row["name"]!.GetValue<string>() == "banner")
            );
        }
    }
    // Two uses that read identically ask for the same thing, so the module's test runs once.
    [Fact]
    public void AModulesOwnTestRunsOncePerDistinctUse() => Assert.Single(collection: Green(source: $"""
        schema: "puck.world.definition.v1"
        documentId: "keep"

        {TestWorldFixtures.InlineArmoury}

        use armoury as left(plating: 2)
        use armoury as right(plating: 2)
        """).TestWorlds);
    // A `world` declaration is a use like any other, so each declared world runs the module's test under its own
    // arguments and names the generated world after itself.
    [Fact]
    public void AWorldDeclarationRunsItsModulesOwnTest() {
        var compilation = WorldCompileSession.Shared.Compile(
            allowMultiple: true,
            cancellationToken: TestContext.Current.CancellationToken,
            source: $"""
                {TestWorldFixtures.InlineArmoury}

                world west = armoury(plating: 2)
                world east = armoury(plating: 5)
                """
        );

        Assert.False(
            condition: compilation.Diagnostics.HasErrors,
            userMessage: string.Join(separator: Environment.NewLine, values: compilation.Diagnostics)
        );
        Assert.Equal(
            actual: compilation.TestWorlds.Select(selector: static world => world.Name).ToArray(),
            expected: ["west~a-seat-s-write-reaches-the-plating", "east~a-seat-s-write-reaches-the-plating"]
        );
    }
    // A source that emits its worlds by name has no default world, so a subjectless test at its root says which one
    // each line is about — even when it declares only one.
    [Fact]
    public void ASubjectlessTestAtACompositionRootNamesTheWorldEachLineIsAbout() {
        var refused = WorldCompileSession.Shared.Compile(
            allowMultiple: true,
            cancellationToken: TestContext.Current.CancellationToken,
            source: $"{TestWorldFixtures.InlineArmoury}\n\nentry world west = armoury(plating: 2)\n\ntest \"a claim naming no world\" {{\n    expect {{\n        armour == 2\n    }}\n}}\n"
        );

        Assert.Contains(
            actualString: refused.Diagnostics.First(predicate: static diagnostic => (diagnostic.Code == PuckDiagnosticCodes.TestStepInadmissible)).Message,
            expectedSubstring: "names no world"
        );

        var addressed = Green(
            allowMultiple: true,
            source: $"{TestWorldFixtures.InlineArmoury}\n\nentry world west = armoury(plating: 2)\n\ntest \"a claim naming its world\" {{\n    expect {{\n        west {{\n            armour == 2\n        }}\n    }}\n}}\n"
        );

        Assert.Contains(
            collection: addressed.TestWorlds,
            filter: static world => (world.Name == "world~a-claim-naming-its-world")
        );
    }
    // A world compiled without its tests is what a world compiled with them is, and a module's tests are no
    // exception: the use that brings them writes nothing into the document.
    [Fact]
    public void AUseThatBringsModuleTestsCompilesToTheDocumentItWouldWithoutThem() {
        const string Head = "schema: \"puck.world.definition.v1\"\ndocumentId: \"keep\"\n\n";
        const string Tail = "\n\nuse armoury(plating: 2)\n";
        const string Untested = "module armoury(plating) {\n    state {\n        world {\n            slot armour = plating\n        }\n    }\n}";
        const string Tested = "module armoury(plating) {\n    state {\n        world {\n            slot armour = plating\n        }\n    }\n\n    test \"the module's own\" {\n        expect {\n            armour == 2\n        }\n    }\n}";
        var tested = Green(source: ((Head + Tested) + Tail));

        Assert.NotEmpty(collection: tested.TestWorlds);
        Assert.Equal(
            actual: Canonical(node: tested.RequireJson()),
            expected: Canonical(node: Green(source: ((Head + Untested) + Tail)).RequireJson())
        );
    }
    [Fact]
    public void TwoTestsGeneratingOneWorldAreRefusedByName() => Assert.Contains(
        actualString: TestConstructLawTests.Refusal(
            code: PuckDiagnosticCodes.TestShapeInadmissible,
            source: TestConstructLawTests.Doc(body: "test \"one claim\" {\n    expect {\n        hp == 1\n    }\n}\n\ntest \"one, claim!\" {\n    expect {\n        hp == 1\n    }\n}")
        ),
        expectedSubstring: "cannot share a generated world"
    );
    [MemberData(nameof(InadmissibleLines))]
    [Theory]
    public void ALineTheGeneratedWorldCannotCarryIsRefusedByName(string body, string expected) => Assert.Contains(
        actualString: TestConstructLawTests.Refusal(
            code: PuckDiagnosticCodes.TestStepInadmissible,
            source: TestConstructLawTests.Doc(body: $"test \"a probe\" {{\n    {body}\n}}")
        ),
        expectedSubstring: expected
    );
    [Fact]
    public void FormattingASourceCarryingATestKeepsItsGeneratedWorlds() => Assert.Equal(
        actual: Canonical(node: OneWorld(source: PuckFormat.Format(source: TestWorldFixtures.Commented))),
        expected: Canonical(node: OneWorld(source: TestWorldFixtures.Commented))
    );
}
