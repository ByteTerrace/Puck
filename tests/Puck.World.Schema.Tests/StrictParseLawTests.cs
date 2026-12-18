using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Xunit;

namespace Puck.World.Schema.Tests;

/// <summary>
/// An in-process substrate law directly against <see cref="WorldDefinitionSerialization"/>: an unknown JSON
/// member on a nested document row, including <c>memory</c> on a <see cref="WorldScreen"/>, refuses by name, and
/// the identical document minus that member parses clean; a root-level reserved-prefix member survives through
/// <c>WorldDefinition.Extensions</c>'s <c>[JsonExtensionData]</c> carve-out.
/// <see cref="WorldDefinitionSerialization.Deserialize"/> wraps every parse/validation failure in one
/// <see cref="InvalidDataException"/> (its own documented contract), so the probe below unwraps to the
/// originating <see cref="JsonException"/> rather than catching the wrapper by message text. This suite cannot
/// prove the same strictness for a shipped world/scenario document that authors binding overlays against the
/// real engine's default vocabulary — see <c>TestHookInstaller</c>'s remarks; that sweep needs the real
/// composition root and is unproven here.
/// </summary>
public sealed class StrictParseLawTests {
    [Fact]
    public void ScreenMemory_IsAnUnknownMember_RefusesByName_ControlParsesClean() {
        var node = JsonNode.Parse(utf8Json: WorldDefinitionSerialization.Serialize(definition: Fixtures.BuildDocument()))!.AsObject();

        _ = WorldDefinitionSerialization.Deserialize(utf8Json: Encoding.UTF8.GetBytes(s: node.ToJsonString()));
        node["screens"]![0]!["memory"] = new JsonArray();

        var exception = Assert.Throws<InvalidDataException>(testCode: () => WorldDefinitionSerialization.Deserialize(utf8Json: Encoding.UTF8.GetBytes(s: node.ToJsonString())));
        var parseException = Assert.IsType<JsonException>(@object: exception.InnerException);

        Assert.Contains(expectedSubstring: "memory", actualString: parseException.Message, comparisonType: StringComparison.Ordinal);
        Assert.Contains(expectedSubstring: nameof(WorldScreen), actualString: parseException.Message, comparisonType: StringComparison.Ordinal);
    }

    private static bool TryParse(byte[] bytes) {
        try {
            _ = WorldDefinitionSerialization.Deserialize(utf8Json: bytes);

            return true;
        } catch (InvalidDataException) {
            return false;
        }
    }

    [Fact]
    public void AnOptionalMemberMayBeOmitted() {
        // The complement, and the reason the change is a contract rather than a blanket tightening: a member that
        // carries an explicit C# default is genuinely optional and its absence must still parse. Without this leg,
        // "everything is required" would satisfy the law above and break every always-rule in the tree.
        var node = System.Text.Json.Nodes.JsonNode.Parse(json: System.Text.Encoding.UTF8.GetString(bytes: Fixtures.DefaultWorldBytes()))!.AsObject();
        var rules = node["rules"]?.AsArray();

        if (
            (rules is null) ||
            (rules.Count == 0)
        ) {
            return;
        }

        _ = rules[0]!.AsObject().Remove(propertyName: "gate");

        _ = WorldDefinitionSerialization.Deserialize(utf8Json: System.Text.Encoding.UTF8.GetBytes(s: node.ToJsonString()));
    }
    // Each row authors one optional nested record, so the control (the same document, unsabotaged) parses and the
    // injected member is the only difference.
    [InlineData("dynamics")]
    [InlineData("obstruction")]
    [InlineData("upTurn")]
    [Theory]
    public void NestedRow_UnmappedMember_RefusesByName_ControlParsesClean(string row) {
        var document = Fixtures.BuildDocument();
        var kit = document.Kits[0];
        var definition = row switch {
            "dynamics" => document with {
                DynamicsRaw = [new DynamicsRow(
                    Damping: 1f,
                    Frequency: 1f,
                    Name: "chase",
                    Response: 0f
                )],
            },
            "obstruction" => document with { KitRowsRaw = [kit with { Motion = (kit.Motion! with { ObstructionRaw = WorldObstructionLatch.Default }) }, .. document.Kits.Skip(count: 1)] },
            _ => document with { KitRowsRaw = [kit with { Motion = (kit.Motion! with { UpTurnRaw = WorldUpTurnRates.Default }) }, .. document.Kits.Skip(count: 1)] },
        };
        var node = JsonNode.Parse(json: Encoding.UTF8.GetString(bytes: WorldDefinitionSerialization.Serialize(definition: definition)))!.AsObject();

        Assert.True(condition: TryParse(bytes: Encoding.UTF8.GetBytes(s: node.ToJsonString())));

        var target = ((row == "dynamics")
            ? node["dynamics"]!.AsArray()[0]!
            : node["kits"]!["rows"]![0]!["motion"]![row]!);

        target["bogus"] = 1;

        var exception = Assert.Throws<InvalidDataException>(testCode: () => WorldDefinitionSerialization.Deserialize(utf8Json: Encoding.UTF8.GetBytes(s: node.ToJsonString())));

        Assert.IsType<JsonException>(@object: exception.InnerException);
        Assert.Contains(
            expectedSubstring: "bogus",
            actualString: exception.InnerException!.Message,
            comparisonType: StringComparison.Ordinal
        );
    }
    [Fact]
    public void OmittedPresentationUsesTheWindowedHostDefault() {
        var definition = WorldDefinitionSerialization.Deserialize(utf8Json: Fixtures.MissingHostPresentationBytes());

        Assert.Equal(expected: WorldHostPresentation.Windowed, actual: definition.Host.Presentation);
    }
    [Fact]
    public void MissingRequiredConstructorMember_RefusesByName_ControlParsesClean() {
        // An omitted index would silently become zero if the loader stopped enforcing required parameters.
        var control = Fixtures.DefaultWorldBytes();
        var node = JsonNode.Parse(utf8Json: control)!.AsObject();
        Assert.True(condition: node["screens"]![0]!.AsObject().Remove(propertyName: "index"));
        var missing = Encoding.UTF8.GetBytes(s: node.ToJsonString());

        Laws.RefusalWithControl(
            lawId: "strict-parse.screen-missing-index",
            deniedOutcome: () => TryParse(bytes: missing),
            controlOutcome: () => TryParse(bytes: control)
        );
        var exception = Assert.Throws<InvalidDataException>(testCode: () => WorldDefinitionSerialization.Deserialize(utf8Json: missing));

        Assert.IsType<JsonException>(@object: exception.InnerException);
        Assert.Contains(expectedSubstring: "index", actualString: exception.Message, comparisonType: StringComparison.Ordinal);
    }
    [Fact]
    public void MissingSeatLook_ParsesCleanAndResolvesToTheInertDefault() {
        // A seat's control feel is now optional: absence parses clean and resolves to WorldSeatCameraFeel.Default
        // (zero sensitivity, the drag disarmed) rather than refusing.
        var definition = WorldDefinitionSerialization.Deserialize(utf8Json: Fixtures.MissingSeatLookBytes());

        Assert.Equal(
            expected: WorldSeatCameraFeel.Default,
            actual: definition.PlayerDefaults.SeatLook
        );
    }
    [Fact]
    public void RootReservedPrefixExtension_SurvivesTheStrictDefault() {
        // WorldDefinition.Extensions carries [JsonExtensionData], which System.Text.Json always honors over the
        // context-wide UnmappedMemberHandling.Disallow default — the one carve-out RootReservedPrefixExtension
        // covers on top of the plain unmapped-member refusals above.
        var node = JsonNode.Parse(json: Encoding.UTF8.GetString(bytes: Fixtures.DefaultWorldBytes()))!.AsObject();

        node["$probe"] = "root-extension-roundtrip";

        var definition = WorldDefinitionSerialization.Deserialize(utf8Json: Encoding.UTF8.GetBytes(s: node.ToJsonString()));
        var roundTripped = JsonNode.Parse(json: Encoding.UTF8.GetString(bytes: WorldDefinitionSerialization.Serialize(definition: definition)))!.AsObject();

        Assert.Equal(
            expected: "root-extension-roundtrip",
            actual: roundTripped["$probe"]!.GetValue<string>()
        );
    }
    [Fact]
    public void StateDynamicsTrait_RoundTripsDecimalByteIdentical() {
        var y0 = Puck.Maths.FixedQ4816.FromDouble(value: 12.5).Value;
        var v0 = Puck.Maths.FixedQ4816.FromDouble(value: -3.25).Value;
        var definition = Fixtures.BuildDocument() with {
            DynamicsRaw = [.. Fixtures.StandardDynamics, new DynamicsRow(
                Damping: 1f,
                Frequency: 1f,
                Name: "gauge",
                Response: 0f
            )],
            StateRaw = new WorldStateSection(World: [
                new WorldStateRow(
                Name: CellName.Parse(candidate: "hp"),
                Kind: CellKind.Fixed,
                Cells: [new StateCell(
                        Key: WorldStateRow.SlotKey,
                        Value: CellValue.Fixed(rawBits: 0),
                        Clock: new StateCellClock(
                            EpochTick: 42,
                            V0: v0,
                            Y0: y0
                        )
                    )],
                Dynamics: new StateDynamics(Row: "gauge")
            ),
            ]),
        };

        var first = WorldDefinitionSerialization.Serialize(definition: definition);
        var reparsed = WorldDefinitionSerialization.Deserialize(utf8Json: first);
        var second = WorldDefinitionSerialization.Serialize(definition: reparsed);

        Assert.Equal(
            actual: second,
            expected: first
        );
        Assert.Equal(
            expected: y0,
            actual: reparsed.State[0].Cells![0].Clock!.Y0
        );
        Assert.Equal(
            expected: v0,
            actual: reparsed.State[0].Cells![0].Clock!.V0
        );
        Assert.Equal(
            expected: 42,
            actual: reparsed.State[0].Cells![0].Clock!.EpochTick
        );
    }
    [Fact]
    public void UnknownMemberOnNestedRow_RefusesByName_ControlParsesClean() {
        Laws.RefusalWithControl(
            lawId: "strict-parse.addon-row-unmapped-member",
            deniedOutcome: static () => TryParse(bytes: Fixtures.SabotagedAddonBytes()),
            controlOutcome: static () => TryParse(bytes: Fixtures.DefaultWorldBytes())
        );

        var exception = Assert.Throws<InvalidDataException>(testCode: () => WorldDefinitionSerialization.Deserialize(utf8Json: Fixtures.SabotagedAddonBytes()));

        Assert.IsType<JsonException>(@object: exception.InnerException);

        // "Refuses BY NAME" is the law's own claim, not incidental structure: the message is inspected only for the
        // injected member's own name.

        // "Refuses BY NAME" is the law's own claim, not incidental structure — this is the one place this suite
        // inspects an exception message, and only for the injected member's own name.
        Assert.Contains(
            expectedSubstring: "bogusField",
            actualString: exception.InnerException!.Message,
            comparisonType: StringComparison.Ordinal
        );
    }
}
