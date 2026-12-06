using Puck.Testing;
using System.Text.Json.Nodes;

using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>Proves the document-composition contract behind <see cref="WorldDefinition.Imports"/>: a file importing
/// <c>defaults</c> is a delta whose load composes its imports (<see cref="WorldDocumentBasis"/>) inside
/// <see cref="WorldDefinitionFileSource"/> and crosses the same strict parse → migrate → validate gate a flat file
/// crosses; the content pin folds every file composed; keyed lists merge by row identity with tombstones refused
/// when stale; imports surviving to validation refuse; and
/// <see cref="WorldDefinitionSerialization.SavePreservingImports"/> writes a proved delta that round-trips.</summary>
public sealed class DocumentBasisLawTests {
    [Theory]
    [InlineData("""{"b":2,"a":1}""")]
    [InlineData("""{"b":3,"new":0,"a":1}""")]
    public void ReloadPreservesObjectKeyOrderInsideAKeyedRow(string configuration) {
        var basis = System.Text.Json.Nodes.JsonNode.Parse(Fixtures.DefaultWorldBytes())!.AsObject();
        basis["_reload"] = JsonNode.Parse("""[{"name":"row","configuration":{"a":1,"b":2}}]""");
        var target = (JsonObject)basis.DeepClone();
        target["_reload"]![0]!["configuration"] = JsonNode.Parse(configuration);
        var current = WorldDefinitionSerialization.Deserialize(System.Text.Encoding.UTF8.GetBytes(basis.ToJsonString()));
        var next = WorldDefinitionSerialization.Deserialize(System.Text.Encoding.UTF8.GetBytes(target.ToJsonString()));
        var delta = Puck.World.Protocol.WorldReloadDelta.Between(current, next);
        // A copy holds no reconstruction this process kept, so the delta's own bytes reproduce the next revision.
        Assert.True(delta.TryReconstruct(current with { }, out var prepared, out var reason), reason);
        Assert.Equal(WorldDefinitionSerialization.SerializeCompact(next), WorldDefinitionSerialization.SerializeCompact(prepared!));
    }

    [Fact]
    public void KeyedPositionsResolveForwardReferencesAndRefuseMissingTargetsAndCycles() {
        var basis = JsonNode.Parse("""{"holds":[{"name":"ground"},{"name":"fall"}]}""")!.AsObject();
        var overlay = JsonNode.Parse("""{"holds":[{"name":"swim","$before":"ground"},{"name":"dive","$before":"swim"}]}""")!.AsObject();
        Assert.True(WorldDocumentBasis.TryMerge(basis, overlay, out var merged, out var reason), reason);
        Assert.Equal(new[] { "dive", "swim", "ground", "fall" }, merged!["holds"]!.AsArray().Select(row => row!["name"]!.GetValue<string>()));
        Assert.DoesNotContain("$before", merged.ToJsonString());
        foreach (var invalid in new[] {
            """{"holds":[{"name":"swim","$before":"missing"}]}""",
            """{"holds":[{"name":"ground","$before":"fall"},{"name":"fall","$before":"ground"}]}"""
        }) {
            Assert.False(WorldDocumentBasis.TryMerge(basis, JsonNode.Parse(invalid)!.AsObject(), out _, out reason));
            Assert.Contains("$before", reason);
        }
    }
    [Fact]
    public void AnImportedFragmentCanLeadABasisList() {
        using var files = new TemporaryDirectory();
        var basis = JsonNode.Parse(Fixtures.DefaultWorldBytes())!.AsObject();
        var first = basis["spawnPoints"]![0]!["id"]!.GetValue<string>();
        files.WriteText("basis.world.json", basis.ToJsonString());
        files.WriteText("fragment.world.json", new JsonObject {
            ["spawnPoints"] = new JsonArray(new JsonObject {
                ["id"] = "extra", ["$before"] = first, ["position"] = new JsonArray(5, 0, 5)
            })
        }.ToJsonString());
        // A document whose layers declare a spawn point names where its seats boot (WorldSeatSpawnComposition).
        var path = files.WriteText("child.world.json", """{"imports":[{"document":"basis","defaults":true},{"document":"fragment"}],"bodies":{"seatSpawns":["seat-1","seat-2","seat-3","seat-4"]}}""");
        Assert.True(Fixtures.TryLoadDrawn(path, out var loaded, out _, out var reason), reason);
        Assert.Equal("extra", loaded!.SpawnPoints[0].Id);
    }
    // Loads the document at a path, asserting it refuses, and returns the one-line reason.
    private static string RefusalOf(string path) {
        Assert.False(condition: Fixtures.TryLoadDrawn(
            path: path,
            definition: out _,
            contentHash: out _,
            reason: out var reason
        ));

        return reason;
    }

    // Two documents naming each other refuse by name, whether the edge is a basis or an import.
    [InlineData(/*lang=json*/ """{ "imports": [{ "document": "second", "defaults": true }] }""", /*lang=json*/ """{ "imports": [{ "document": "first", "defaults": true }] }""")]
    [InlineData(/*lang=json*/ """{ "imports": [{ "document": "second" }] }""", /*lang=json*/ """{ "imports": [{ "document": "first" }] }""")]
    [Theory]
    public void ACompositionCycle_RefusesByName(string first, string second) {
        using var files = new TemporaryDirectory();

        var firstPath = files.WriteText(
            name: "first.world.json",
            text: first
        );

        files.WriteText(
            name: "second.world.json",
            text: second
        );
        Assert.Contains(
            actualString: RefusalOf(path: firstPath),
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "cycle"
        );
    }
    [Fact]
    public void ImportsSurvivingToValidation_Refuse() {
        var stray = (Fixtures.BuildDocument() with { Imports = [new WorldImport(Document: "basis", Defaults: true)] });

        Assert.False(condition: WorldDefinitionValidator.TryValidate(
            definition: stray,
            neighbours: null,
            reason: out var reason
        ));
        Assert.Contains(
            actualString: reason,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "imports"
        );

        // The wire path (a replay embed, a replica) has no directory to resolve an import against; the same refusal
        // arrives through Deserialize.
        var bytes = WorldDefinitionSerialization.Serialize(definition: stray);

        Assert.Throws<InvalidDataException>(testCode: () => WorldDefinitionSerialization.Deserialize(utf8Json: bytes));
    }
    [Fact]
    public void ChainContentPin_MovesWhenTheBasisMoves() {
        using var files = new TemporaryDirectory();

        var basisPath = files.WriteBytes(bytes: Fixtures.DefaultWorldBytes(), name: "basis.world.json");
        var deltaPath = files.WriteText(
            name: "delta.world.json",
            text: /*lang=json*/ """
            { "imports": [{ "document": "basis", "defaults": true }],"motion": { "moveSpeed": 6.5 } }
            """
        );

        Assert.True(
            condition: Fixtures.TryLoadDrawn(
                path: deltaPath,
                definition: out _,
                contentHash: out var before,
                reason: out var reason
            ),
            userMessage: reason
        );

        // A parse-invisible byte (trailing whitespace) still moves the derived document's pin — the pin covers the
        // chain's raw bytes, not its parse.
        File.AppendAllText(
            contents: "\n",
            path: basisPath
        );

        Assert.True(
            condition: Fixtures.TryLoadDrawn(
                path: deltaPath,
                definition: out _,
                contentHash: out var after,
                reason: out var reloadReason
            ),
            userMessage: reloadReason
        );
        Assert.NotEqual(
            actual: after,
            expected: before
        );
    }
    [Fact]
    public void ComposedTree_StillCrossesTheStrictParse() {
        using var files = new TemporaryDirectory();

        files.WriteBytes(bytes: Fixtures.DefaultWorldBytes(), name: "basis.world.json");

        // The typo lives only in the delta's authored override; it must still refuse by member name after
        // composition, proving the composed tree crosses the same strict gate a flat file does.
        var deltaPath = files.WriteText(
            name: "delta.world.json",
            text: /*lang=json*/ """
            { "imports": [{ "document": "basis", "defaults": true }],"motion": { "moveSpede": 6.5 } }
            """
        );

        var reason = RefusalOf(path: deltaPath);

        Assert.Contains(
            actualString: reason,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "moveSpede"
        );
    }
    [Fact]
    public void DeltaOverBasis_InheritsOmittedAndMergesAuthored() {
        using var files = new TemporaryDirectory();

        var basisPath = files.WriteBytes(bytes: Fixtures.DefaultWorldBytes(), name: "basis.world.json");

        Assert.True(
            condition: Fixtures.TryLoadDrawn(
                path: basisPath,
                definition: out var flat,
                contentHash: out var flatHash,
                reason: out var flatReason
            ),
            userMessage: flatReason
        );

        var deltaPath = files.WriteText(
            name: "delta.world.json",
            text: /*lang=json*/ """
            {
              "imports": [{ "document": "basis", "defaults": true }],
              "motion": { "moveSpeed": 6.5 },
              "spawnPoints": [ { "id": "seat-2", "position": [9, 0, 0] } ]
            }
            """
        );

        Assert.True(
            condition: Fixtures.TryLoadDrawn(
                path: deltaPath,
                definition: out var composed,
                contentHash: out var composedHash,
                reason: out var reason
            ),
            userMessage: reason
        );

        // The authored member merges; the sibling member of the same object inherits.
        Assert.Equal(
            expected: 6.5f,
            actual: composed!.Motion.MoveSpeed
        );
        Assert.Equal(
            expected: flat!.Motion.TurnSpeed,
            actual: composed.Motion.TurnSpeed
        );

        // The keyed list merges in place: same row count, basis order, one row's position replaced.
        Assert.Equal(
            expected: flat.SpawnPoints.Count,
            actual: composed.SpawnPoints.Count
        );
        Assert.Equal(
            expected: flat.SpawnPoints.Select(selector: static row => row.Id),
            actual: composed.SpawnPoints.Select(selector: static row => row.Id)
        );
        Assert.Equal(
            expected: 9f,
            actual: composed.SpawnPoints.First(predicate: static row => (row.Id == "seat-2")).Position.X
        );
        Assert.Equal(
            expected: flat.SpawnPoints.First(predicate: static row => (row.Id == "seat-1")).Position,
            actual: composed.SpawnPoints.First(predicate: static row => (row.Id == "seat-1")).Position
        );

        // Wholly omitted sections inherit.
        Assert.Equal(
            expected: flat.Kits.Count,
            actual: composed.Kits.Count
        );
        Assert.Equal(
            expected: flat.DefaultSeatKit,
            actual: composed.DefaultSeatKit
        );

        // The consumed imports member never survives into the live document, and the composed pin is not the flat pin.
        Assert.Null(@object: composed.Imports);
        Assert.NotEqual(
            actual: composedHash,
            expected: flatHash
        );
    }
    [Fact]
    public void Diff_IsTheMergeInverse_EvenWhenRowsReorder() {
        var basis = ((JsonObject)JsonNode.Parse(json: /*lang=json*/ """
            { "rows": [ { "id": "a", "v": 1 }, { "id": "b", "v": 2 }, { "id": "c", "v": 3 } ] }
            """)!);
        var target = ((JsonObject)JsonNode.Parse(json: /*lang=json*/ """
            { "rows": [ { "id": "c", "v": 3 }, { "id": "a", "v": 8 }, { "id": "d", "v": 4 } ] }
            """)!);

        var delta = WorldDocumentBasis.Diff(
            basis: basis,
            target: target
        );

        Assert.True(
            condition: WorldDocumentBasis.TryMerge(
                basis: basis,
                composed: out var composed,
                overlay: delta,
                reason: out var reason
            ),
            userMessage: reason
        );
        Assert.True(
            condition: JsonNode.DeepEquals(
                node1: composed,
                node2: target
            ),
            userMessage: $"delta failed to reproduce the target: {delta.ToJsonString()}"
        );

        // Reordered rows cannot merge by key in place, so the delta must have degraded to the wholesale marker.
        var rows = ((JsonArray)delta[propertyName: "rows"]!);

        Assert.True(condition: ((JsonObject)rows[index: 0]!).ContainsKey(propertyName: WorldDocumentBasis.ReplaceMemberName));
    }
    [Fact]
    public void Diff_PrefersRowGrainDeltas_WhenOrderSurvives() {
        var basis = ((JsonObject)JsonNode.Parse(json: /*lang=json*/ """
            { "rows": [ { "id": "a", "v": 1, "w": 5 }, { "id": "b", "v": 2 } ] }
            """)!);
        var target = ((JsonObject)JsonNode.Parse(json: /*lang=json*/ """
            { "rows": [ { "id": "a", "v": 6, "w": 5 }, { "id": "b", "v": 2 } ] }
            """)!);

        var delta = WorldDocumentBasis.Diff(
            basis: basis,
            target: target
        );
        var rows = ((JsonArray)delta[propertyName: "rows"]!);

        // One changed row, addressed by key, carrying only the changed member beside it.
        Assert.Single(collection: rows);

        var row = ((JsonObject)rows[index: 0]!);

        Assert.Equal(
            expected: "a",
            actual: row[propertyName: "id"]!.GetValue<string>()
        );
        Assert.Equal(
            expected: 6,
            actual: row[propertyName: "v"]!.GetValue<int>()
        );
        Assert.False(condition: row.ContainsKey(propertyName: "w"));

        Assert.True(
            condition: WorldDocumentBasis.TryMerge(
                basis: basis,
                composed: out var composed,
                overlay: delta,
                reason: out var reason
            ),
            userMessage: reason
        );
        Assert.True(condition: JsonNode.DeepEquals(
            node1: composed,
            node2: target
        ));
    }
    [Fact]
    public void Diff_RoundTrips_OverABasisPlusImportsStack_AtTheJsonLevel() {
        var basis = ((JsonObject)JsonNode.Parse(json: /*lang=json*/ """
            { "a": 1, "rows": [ { "id": "x", "v": 1 } ] }
            """)!);
        var importOne = ((JsonObject)JsonNode.Parse(json: /*lang=json*/ """{ "b": 2 }""")!);
        var importTwo = ((JsonObject)JsonNode.Parse(json: /*lang=json*/ """{ "c": 3 }""")!);

        Assert.True(
            condition: WorldDocumentBasis.TryMergeImports(
                composed: out var importsLayer,
                imports: [("importOne", importOne), ("importTwo", importTwo)],
                reason: out var mergeImportsReason,
                restated: new JsonObject()
            ),
            userMessage: mergeImportsReason
        );
        Assert.True(
            condition: WorldDocumentBasis.TryMerge(
                basis: basis,
                composed: out var stack,
                overlay: importsLayer!,
                reason: out var stackReason
            ),
            userMessage: stackReason
        );

        // The target changes `a`, adds a row, and includes both imports' own contributions unchanged — the stack,
        // not the basis alone, is what a save must diff against.
        var target = ((JsonObject)JsonNode.Parse(json: /*lang=json*/ """
            { "a": 9, "b": 2, "c": 3, "rows": [ { "id": "x", "v": 1 }, { "id": "y", "v": 4 } ] }
            """)!);
        var delta = WorldDocumentBasis.Diff(
            basis: stack!,
            target: target
        );

        Assert.True(
            condition: WorldDocumentBasis.TryMerge(
                basis: stack!,
                composed: out var reproduced,
                overlay: delta,
                reason: out var reproduceReason
            ),
            userMessage: reproduceReason
        );
        Assert.True(condition: JsonNode.DeepEquals(
            node1: reproduced,
            node2: target
        ));
    }
    [Fact]
    public void Imports_HeadlessBoot_BothFragmentsOwnRulesFire() {
        using var files = new TemporaryDirectory();

        // The shared basis carries every ordinary section (kits, population, screens, ...); the two fragments each
        // own one disjoint slice — one state row and one rule that sets it — proving a world composed entirely from
        // imported fragments actually boots and both fragments' rules fire.
        var baseNode = ((JsonObject)JsonNode.Parse(json: System.Text.Encoding.UTF8.GetString(bytes: Fixtures.DefaultWorldBytes()))!);

        baseNode.Remove(propertyName: "state");
        files.WriteText(
            name: "basis.world.json",
            text: baseNode.ToJsonString()
        );
        files.WriteText(
            name: "fragmentA.world.json",
            text: /*lang=json*/ """
            {
              "state": { "world": [ { "name": "flagA", "kind": "Int", "value": 0 } ] },
              "rules": [ { "name": "setFlagA", "effects": [ { "$type": "setState", "state": "flagA", "value": 1 } ] } ]
            }
            """
        );
        files.WriteText(
            name: "fragmentB.world.json",
            text: /*lang=json*/ """
            {
              "state": { "world": [ { "name": "flagB", "kind": "Int", "value": 0 } ] },
              "rules": [ { "name": "setFlagB", "effects": [ { "$type": "setState", "state": "flagB", "value": 1 } ] } ]
            }
            """
        );

        var rootPath = files.WriteText(
            name: "root.world.json",
            text: /*lang=json*/ """
            { "imports": [{ "document": "basis", "defaults": true }, {"document": "fragmentA" }, { "document": "fragmentB" }] }
            """
        );

        Assert.True(
            condition: Fixtures.TryLoadDrawn(
                path: rootPath,
                definition: out var loaded,
                contentHash: out _,
                reason: out var loadReason
            ),
            userMessage: loadReason
        );
        Assert.Equal(
            expected: 2,
            actual: (loaded!.Rules?.Count ?? 0)
        );

        using var fixture = Fixtures.FreshServer(definition: loaded);

        fixture.Step();

        Assert.Equal(
            expected: 1L,
            actual: WorldDefinitionRows.FindStateRow(
                rows: fixture.Server.ExportDefinition().State,
                name: "flagA"
            )!.Cells![0].Value.Raw
        );
        Assert.Equal(
            expected: 1L,
            actual: WorldDefinitionRows.FindStateRow(
                rows: fixture.Server.ExportDefinition().State,
                name: "flagB"
            )!.Cells![0].Value.Raw
        );
    }
    [Fact]
    public void Imports_OrderedFanIn_MergesEachImportInListOrder() {
        using var files = new TemporaryDirectory();

        files.WriteBytes(bytes: Fixtures.DefaultWorldBytes(), name: "basis.world.json");
        files.WriteText(
            name: "importA.world.json",
            text: /*lang=json*/ """{ "spawnPoints": [ { "id": "from-a", "position": [1, 0, 0] } ] }"""
        );
        files.WriteText(
            name: "importB.world.json",
            text: /*lang=json*/ """{ "spawnPoints": [ { "id": "from-b", "position": [2, 0, 0] } ] }"""
        );

        var rootPath = files.WriteText(
            name: "root.world.json",
            text: /*lang=json*/ """
            { "imports": [{ "document": "basis", "defaults": true }, {"document": "importA" }, { "document": "importB" }], "bodies": { "seatSpawns": ["seat-1", "seat-2", "seat-3", "seat-4"] } }
            """
        );

        Assert.True(
            condition: Fixtures.TryLoadDrawn(
                path: rootPath,
                definition: out var composed,
                contentHash: out _,
                reason: out var reason
            ),
            userMessage: reason
        );

        Assert.Null(@object: composed!.Imports);
        Assert.Equal(
            expected: ["seat-1", "seat-2", "seat-3", "seat-4", "from-a", "from-b"],
            actual: composed.SpawnPoints.Select(selector: static row => row.Id)
        );
    }
    [Fact]
    public void Imports_GrantRows_MergeByGranteeCapabilityAndSubject() {
        using var files = new TemporaryDirectory();

        files.WriteBytes(bytes: Fixtures.DefaultWorldBytes(), name: "basis.world.json");
        files.WriteText(
            name: "importA.world.json",
            text: /*lang=json*/ """{ "grants": [ { "grantee": "seat1", "capability": "Drive", "subject": "body:1", "exclusive": false }, { "grantee": "seat1", "capability": "Drive", "subject": "body:2", "exclusive": false } ] }"""
        );
        files.WriteText(
            name: "importB.world.json",
            text: /*lang=json*/ """{ "grants": [ { "grantee": "seat1", "capability": "Drive", "subject": "body:2", "exclusive": false }, { "grantee": "seat2", "capability": "Drive", "subject": "body:2", "exclusive": false } ] }"""
        );
        files.WriteText(
            name: "importC.world.json",
            text: /*lang=json*/ """{ "grants": [ { "grantee": "seat1", "capability": "Drive", "subject": "body:2", "exclusive": true } ] }"""
        );
        // An empty list beside either side authors no row to collide with.
        files.WriteText(
            name: "importEmpty.world.json",
            text: /*lang=json*/ """{ "grants": [] }"""
        );
        files.WriteText(
            name: "importEmptyToo.world.json",
            text: /*lang=json*/ """{ "grants": [] }"""
        );

        var mergedPath = files.WriteText(
            name: "merged.world.json",
            text: /*lang=json*/ """
            { "imports": [{ "document": "basis", "defaults": true }, {"document": "importEmpty" }, { "document": "importA" }, { "document": "importEmptyToo" }, { "document": "importB" }] }
            """
        );

        Assert.True(
            condition: Fixtures.TryLoadDrawn(
                path: mergedPath,
                definition: out var merged,
                contentHash: out _,
                reason: out var reason
            ),
            userMessage: reason
        );
        // importB's first row restates importA's second exactly, so it merges into it; its second row is a new grantee.
        Assert.Equal(
            expected: [Protocol.GrantSubject.Body(index: 1), Protocol.GrantSubject.Body(index: 2), Protocol.GrantSubject.Body(index: 2)],
            actual: merged!.Grants!.Select(selector: static grant => grant.Subject)
        );
        Assert.Equal(
            expected: 2,
            actual: merged.Grants!.Select(selector: static grant => grant.Grantee).Distinct().Count()
        );

        // The same triple authored with a different value by two imports is one row whose member both claim.
        var collidingPath = files.WriteText(
            name: "colliding.world.json",
            text: /*lang=json*/ """
            { "imports": [{ "document": "basis", "defaults": true }, {"document": "importA" }, { "document": "importC" }] }
            """
        );

        Assert.Contains(
            actualString: RefusalOf(path: collidingPath),
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "].exclusive: 'importA.world.json' and 'importC.world.json' both author this member"
        );
    }
    [Fact]
    public void Imports_SiblingCollision_RefusedByName_UnlessTheImportingFileRestates() {
        using var files = new TemporaryDirectory();

        files.WriteBytes(bytes: Fixtures.DefaultWorldBytes(), name: "basis.world.json");
        files.WriteText(
            name: "importA.world.json",
            text: /*lang=json*/ """{ "metadata": { "title": "from-a" } }"""
        );
        files.WriteText(
            name: "importB.world.json",
            text: /*lang=json*/ """{ "metadata": { "title": "from-b" } }"""
        );

        var collidingPath = files.WriteText(
            name: "colliding.world.json",
            text: /*lang=json*/ """
            { "imports": [{ "document": "basis", "defaults": true }, {"document": "importA" }, { "document": "importB" }] }
            """
        );

        var reason = RefusalOf(path: collidingPath);

        Assert.Contains(
            actualString: reason,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "importA.world.json"
        );
        Assert.Contains(
            actualString: reason,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "importB.world.json"
        );

        // Control: the importing file restating the same member is the explicit resolution — the collision the
        // two imports leave behind never has to be inspected, since the restated body always wins downstream.
        var restatedPath = files.WriteText(
            name: "restated.world.json",
            text: /*lang=json*/ """
            {
              "imports": [{ "document": "basis", "defaults": true }, { "document": "importA" }, { "document": "importB" }],
              "metadata": { "title": "root" }
            }
            """
        );

        Assert.True(
            condition: Fixtures.TryLoadDrawn(
                path: restatedPath,
                definition: out var resolved,
                contentHash: out _,
                reason: out var restatedReason
            ),
            userMessage: restatedReason
        );
        Assert.Equal(
            expected: "root",
            actual: resolved!.Metadata!.Title
        );
    }
    [Fact]
    public void Imports_StackDiff_RoundTrips_ThroughSavePreservingImports() {
        using var files = new TemporaryDirectory();

        var basisPath = files.WriteBytes(bytes: Fixtures.DefaultWorldBytes(), name: "basis.world.json");

        Assert.True(
            condition: Fixtures.TryLoadDrawn(
                path: basisPath,
                definition: out var flat,
                contentHash: out _,
                reason: out var flatReason
            ),
            userMessage: flatReason
        );

        files.WriteText(
            name: "importA.world.json",
            text: /*lang=json*/ """{ "spawnPoints": [ { "id": "from-a", "position": [1, 0, 0] } ] }"""
        );

        var rootPath = files.WriteText(
            name: "root.world.json",
            text: /*lang=json*/ """{ "imports": [{ "document": "basis", "defaults": true }, {"document": "importA" }], "bodies": { "seatSpawns": ["seat-1", "seat-2", "seat-3", "seat-4"] } }"""
        );

        Assert.True(
            condition: Fixtures.TryLoadDrawn(
                path: rootPath,
                definition: out var loaded,
                contentHash: out _,
                reason: out var loadReason
            ),
            userMessage: loadReason
        );

        var retuned = (loaded! with { MotionRaw = (loaded.Motion with { MoveSpeed = 11.5f }) });

        WorldDefinitionSerialization.SavePreservingImports(
            definition: retuned,
            imports: out var preservedImports,
            note: out var note,
            path: rootPath
        );

        Assert.Equal(expected: 2, actual: preservedImports.Count);
        Assert.Equal(
            actual: note,
            expected: string.Empty
        );

        var written = ((JsonObject)JsonNode.Parse(json: File.ReadAllText(path: rootPath))!);

        Assert.True(condition: written.ContainsKey(propertyName: WorldDocumentBasis.ImportsMemberName));
        Assert.False(condition: written.ContainsKey(propertyName: "kits"));

        Assert.True(
            condition: Fixtures.TryLoadDrawn(
                path: rootPath,
                definition: out var reloaded,
                contentHash: out _,
                reason: out var reloadReason
            ),
            userMessage: reloadReason
        );
        Assert.Equal(
            expected: 11.5f,
            actual: reloaded!.Motion.MoveSpeed
        );
        Assert.Equal(
            expected: (flat!.SpawnPoints.Count + 1),
            actual: reloaded.SpawnPoints.Count
        );
    }
    [Fact]
    public void KeyedCellMerge_RefinesByKey_AndAControlStillReplacesWholesale() {
        using var files = new TemporaryDirectory();

        var baseNode = ((JsonObject)JsonNode.Parse(json: System.Text.Encoding.UTF8.GetString(bytes: Fixtures.DefaultWorldBytes()))!);

        baseNode["state"] = JsonNode.Parse(json: /*lang=json*/ """
            { "world": [ { "name": "keyed-refine", "kind": "Int", "cells": [ { "key": "a", "value": 1 }, { "key": "b", "value": 2 } ] } ] }
            """);
        var basisPath = files.WriteText(
            name: "basis.world.json",
            text: baseNode.ToJsonString()
        );

        // A derived row restates only ONE cell — under the new `key` row-identity vocabulary this refines that cell
        // in place rather than wholesale-replacing the row's whole cell list, so the untouched cell inherits.
        var refinedPath = files.WriteText(
            name: "refined.world.json",
            text: /*lang=json*/ """
            { "imports": [{ "document": "basis", "defaults": true }],"state": { "world": [ { "name": "keyed-refine", "kind": "Int", "cells": [ { "key": "a", "value": 9 } ] } ] } }
            """
        );

        Assert.True(
            condition: Fixtures.TryLoadDrawn(
                path: refinedPath,
                definition: out var refined,
                contentHash: out _,
                reason: out var refinedReason
            ),
            userMessage: refinedReason
        );

        var refinedRow = WorldDefinitionRows.FindStateRow(
            rows: refined!.State,
            name: "keyed-refine"
        )!;

        Assert.Equal(
            expected: 9L,
            actual: StateRows.FindCell(
                cells: refinedRow.Cells,
                key: CellName.Parse(candidate: "a")
            )!.Value.Raw
        );
        Assert.Equal(
            expected: 2L,
            actual: StateRows.FindCell(
                cells: refinedRow.Cells,
                key: CellName.Parse(candidate: "b")
            )!.Value.Raw
        );

        // Control: a leading `$replace` marker still opts into the old wholesale-replace behavior.
        var replacedPath = files.WriteText(
            name: "replaced.world.json",
            text: /*lang=json*/ """
            { "imports": [{ "document": "basis", "defaults": true }],"state": { "world": [ { "name": "keyed-refine", "kind": "Int", "cells": [ { "$replace": true }, { "key": "a", "value": 9 } ] } ] } }
            """
        );

        Assert.True(
            condition: Fixtures.TryLoadDrawn(
                path: replacedPath,
                definition: out var replaced,
                contentHash: out _,
                reason: out var replacedReason
            ),
            userMessage: replacedReason
        );

        var replacedRow = WorldDefinitionRows.FindStateRow(
            rows: replaced!.State,
            name: "keyed-refine"
        )!;

        Assert.Single(collection: replacedRow.Cells!);
        Assert.Equal(
            expected: 9L,
            actual: StateRows.FindCell(
                cells: replacedRow.Cells,
                key: CellName.Parse(candidate: "a")
            )!.Value.Raw
        );
    }
    [Fact]
    public void KeyedList_AppendsNewRows_AndTombstonesThemDownChain() {
        using var files = new TemporaryDirectory();

        files.WriteBytes(bytes: Fixtures.DefaultWorldBytes(), name: "basis.world.json");

        var appendPath = files.WriteText(
            name: "append.world.json",
            text: /*lang=json*/ """
            {
              "imports": [{ "document": "basis", "defaults": true }],
              "bodies": { "seatSpawns": ["seat-1", "seat-2", "seat-3", "seat-4"] },
              "spawnPoints": [ { "id": "extra", "position": [5, 0, 5] } ]
            }
            """
        );

        Assert.True(
            condition: Fixtures.TryLoadDrawn(
                path: appendPath,
                definition: out var appended,
                contentHash: out _,
                reason: out var appendReason
            ),
            userMessage: appendReason
        );
        Assert.Equal(
            expected: 5,
            actual: appended!.SpawnPoints.Count
        );
        Assert.Equal(
            expected: "extra",
            actual: appended.SpawnPoints[index: 4].Id
        );

        // A three-document chain: the tombstone drops the row its own basis appended.
        var dropPath = files.WriteText(
            name: "drop.world.json",
            text: /*lang=json*/ """
            {
              "imports": [{ "document": "append", "defaults": true }],
              "spawnPoints": [ { "id": "extra", "$drop": true } ]
            }
            """
        );

        Assert.True(
            condition: Fixtures.TryLoadDrawn(
                path: dropPath,
                definition: out var dropped,
                contentHash: out _,
                reason: out var dropReason
            ),
            userMessage: dropReason
        );
        Assert.Equal(
            expected: 4,
            actual: dropped!.SpawnPoints.Count
        );
        Assert.DoesNotContain(
            collection: dropped.SpawnPoints,
            filter: static row => (row.Id == "extra")
        );
    }
    // Text containing the literal substring `"imports"` trips the cheap substring gate even when it never parses as a
    // document (malformed JSON) or its root is not an object (an array): composition must decline rather than throw,
    // leaving the strict parse to own the wording.
    [InlineData(/*lang=json*/ """{ "imports": "x", """)]
    [InlineData(/*lang=json*/ """[ "imports" ]""")]
    [Theory]
    public void TextNamingImportsThatIsNoDocument_RefusesFromTheStrictParse(string text) {
        using var files = new TemporaryDirectory();

        var reason = RefusalOf(path: files.WriteText(
            name: "delta.world.json",
            text: text
        ));

        Assert.Contains(
            actualString: reason,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "is not a valid"
        );
        Assert.DoesNotContain(
            actualString: reason,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "composition refused"
        );
    }
    [Fact]
    public void Merge_TypeDiscriminatorChange_ReplacesWholesale_AndNullClears() {
        var basis = ((JsonObject)JsonNode.Parse(json: /*lang=json*/ """
            { "a": { "$type": "orbit", "radius": 4, "height": 2 }, "b": { "x": 1 }, "c": 3 }
            """)!);
        var overlay = ((JsonObject)JsonNode.Parse(json: /*lang=json*/ """
            { "a": { "$type": "follow", "distance": 9 }, "b": null }
            """)!);

        Assert.True(
            condition: WorldDocumentBasis.TryMerge(
                basis: basis,
                composed: out var composed,
                overlay: overlay,
                reason: out var reason
            ),
            userMessage: reason
        );

        // The changed discriminator replaces wholesale — no orbit member survives into the follow arm.
        var arm = ((JsonObject)composed![propertyName: "a"]!);

        Assert.False(condition: arm.ContainsKey(propertyName: "radius"));
        Assert.Equal(
            expected: 9,
            actual: arm[propertyName: "distance"]!.GetValue<int>()
        );

        // An authored null removes the inherited member; an omitted member inherits.
        Assert.False(condition: composed.ContainsKey(propertyName: "b"));
        Assert.Equal(
            expected: 3,
            actual: composed[propertyName: "c"]!.GetValue<int>()
        );
    }
    [Fact]
    public void SavePreservingImports_DegradesToFlatWhenTheDefaultsAreGone() {
        using var files = new TemporaryDirectory();

        var basisPath = files.WriteBytes(bytes: Fixtures.DefaultWorldBytes(), name: "basis.world.json");
        var deltaPath = files.WriteText(
            name: "delta.world.json",
            text: /*lang=json*/ """
            { "imports": [{ "document": "basis", "defaults": true }],"motion": { "moveSpeed": 6.5 } }
            """
        );

        Assert.True(
            condition: Fixtures.TryLoadDrawn(
                path: deltaPath,
                definition: out var loaded,
                contentHash: out _,
                reason: out var loadReason
            ),
            userMessage: loadReason
        );

        File.Delete(path: basisPath);

        WorldDefinitionSerialization.SavePreservingImports(
            definition: loaded!,
            imports: out var preserved,
            note: out var note,
            path: deltaPath
        );

        Assert.Empty(collection: preserved);
        Assert.NotEqual(
            actual: note,
            expected: string.Empty
        );

        // The degraded write is a self-contained flat document that loads on its own.
        Assert.True(
            condition: Fixtures.TryLoadDrawn(
                path: deltaPath,
                definition: out _,
                contentHash: out _,
                reason: out var flatReason
            ),
            userMessage: flatReason
        );
    }
    [Fact]
    public void SavePreservingImports_WritesAProvedDeltaThatRoundTrips() {
        using var files = new TemporaryDirectory();

        files.WriteBytes(bytes: Fixtures.DefaultWorldBytes(), name: "basis.world.json");

        var deltaPath = files.WriteText(
            name: "delta.world.json",
            text: /*lang=json*/ """
            { "imports": [{ "document": "basis", "defaults": true }],"motion": { "moveSpeed": 6.5 } }
            """
        );

        Assert.True(
            condition: Fixtures.TryLoadDrawn(
                path: deltaPath,
                definition: out var loaded,
                contentHash: out _,
                reason: out var loadReason
            ),
            userMessage: loadReason
        );

        var retuned = (loaded! with { MotionRaw = (loaded.Motion with { MoveSpeed = 7.25f }) });

        WorldDefinitionSerialization.SavePreservingImports(
            definition: retuned,
            imports: out var preserved,
            note: out var note,
            path: deltaPath
        );

        Assert.Single(collection: preserved);
        Assert.Equal(
            actual: note,
            expected: string.Empty
        );

        // The written file is still a delta: it imports what it refines and omits what it inherits.
        var written = ((JsonObject)JsonNode.Parse(json: File.ReadAllText(path: deltaPath))!);

        Assert.Equal(
            expected: "basis",
            actual: written[propertyName: WorldDocumentBasis.ImportsMemberName]![0]![WorldImport.DocumentMemberName]!.GetValue<string>()
        );
        Assert.False(condition: written.ContainsKey(propertyName: "kits"));

        Assert.True(
            condition: Fixtures.TryLoadDrawn(
                path: deltaPath,
                definition: out var reloaded,
                contentHash: out _,
                reason: out var reloadReason
            ),
            userMessage: reloadReason
        );
        Assert.Equal(
            expected: 7.25f,
            actual: reloaded!.Motion.MoveSpeed
        );
        Assert.Equal(
            expected: WorldDefinitionSerialization.Serialize(definition: retuned),
            actual: WorldDefinitionSerialization.Serialize(definition: reloaded)
        );
    }
    [Fact]
    public void StaleTombstone_RefusesByName() {
        using var files = new TemporaryDirectory();

        files.WriteBytes(bytes: Fixtures.DefaultWorldBytes(), name: "basis.world.json");

        var deltaPath = files.WriteText(
            name: "delta.world.json",
            text: /*lang=json*/ """
            {
              "imports": [{ "document": "basis", "defaults": true }],
              "spawnPoints": [ { "id": "seat-9", "$drop": true } ]
            }
            """
        );

        var reason = RefusalOf(path: deltaPath);

        Assert.Contains(
            actualString: reason,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "tombstone"
        );
        Assert.Contains(
            actualString: reason,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "seat-9"
        );
    }
    [Fact]
    public void ThreeLinkChain_ComposesInResolutionOrder_AndEditingTheDeepestLinkMovesTheHash() {
        using var files = new TemporaryDirectory();

        files.WriteBytes(bytes: Fixtures.DefaultWorldBytes(), name: "root-basis.world.json");
        files.WriteText(
            name: "mid.world.json",
            text: /*lang=json*/ """
            { "imports": [{ "document": "root-basis", "defaults": true }], "motion": { "moveSpeed": 5.5 } }
            """
        );
        var deltaPath = files.WriteText(
            name: "delta.world.json",
            text: /*lang=json*/ """
            { "imports": [{ "document": "mid", "defaults": true }], "motion": { "turnSpeed": 3.25 } }
            """
        );

        Assert.True(
            condition: Fixtures.TryLoadDrawn(
                path: deltaPath,
                definition: out var composed,
                contentHash: out var before,
                reason: out var reason
            ),
            userMessage: reason
        );
        Assert.Equal(
            expected: 5.5f,
            actual: composed!.Motion.MoveSpeed
        );
        Assert.Equal(
            expected: 3.25f,
            actual: composed.Motion.TurnSpeed
        );

        // Mutation falsifier: a parse-invisible edit to the DEEPEST link (not the tip, not the middle) still moves
        // the pin — proving every chain link's own bytes participate in the fold, not just the two nearest the root.
        File.AppendAllText(
            path: Path.Combine(
                path1: files.RootPath,
                path2: "root-basis.world.json"
            ),
            contents: "\n"
        );

        Assert.True(
            condition: Fixtures.TryLoadDrawn(
                path: deltaPath,
                definition: out _,
                contentHash: out var after,
                reason: out var reloadReason
            ),
            userMessage: reloadReason
        );
        Assert.NotEqual(
            actual: after,
            expected: before
        );
    }
}
