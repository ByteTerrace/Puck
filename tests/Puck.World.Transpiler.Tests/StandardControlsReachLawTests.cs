using System.Numerics;
using System.Text.Json;
using Puck.Commands;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>Drive the composed pages with only the controls Steam's ordinary virtual pad can send.
/// Check the duties before composition so a shadowed binding cannot disappear from the test.</summary>
public sealed class StandardControlsReachLawTests {
    private static readonly string[] Buttons = [
        "buttonSouth", "buttonEast", "buttonWest", "buttonNorth", "leftShoulder", "rightShoulder",
        "leftStickPress", "rightStickPress", "dpadLeft", "dpadRight", "dpadUp", "dpadDown", "back", "start",
        "leftStick", "rightStick", "leftTrigger", "rightTrigger",
    ];

    private static string RepositoryRoot {
        get {
            var directory = AppContext.BaseDirectory;

            while (!File.Exists(path: Path.Combine(path1: directory, path2: "worlds", path3: "standard", path4: "controls.puck"))) {
                directory = Directory.GetParent(path: directory)!.FullName;
            }

            return directory;
        }
    }

    private static IReadOnlyList<CommandBinding> Signal(PagedInputBindings pad, string control, bool down = true) {
        var value = control switch {
            "leftStick" or "rightStick" => CommandValue.Axis(value: (down ? Vector2.UnitX : Vector2.Zero)),
            "leftTrigger" or "rightTrigger" => CommandValue.Axis(value: (down ? 1f : 0f)),
            _ => CommandValue.Digital(active: down),
        };
        var signal = new InputSignal(
            DeviceId: default,
            Phase: (down ? ((value.Kind == CommandValueKind.Digital) ? CommandPhase.Started : CommandPhase.Active) : CommandPhase.Completed),
            Source: $"gamepad.{control}",
            Value: value
        );

        return pad.Resolve(pressesWithheld: false, signal: in signal, slot: 0) ?? [];
    }

    private static PagedInputBindings Open(CompiledBindingProfile profile, string group, string? modifier) {
        var pad = new PagedInputBindings(profile: profile);

        _ = pad.SetActiveGroup(group: group, slot: 0);
        if (modifier is not null) {
            _ = Signal(control: modifier, pad: pad);
        }

        return pad;
    }

    [Fact]
    public void Every_action_survives_composition_on_a_plain_pad() {
        var json = WorldCompileSession.Shared.CompileFile(
            cancellationToken: TestContext.Current.CancellationToken,
            path: Path.Combine(RepositoryRoot, "worlds", "standard", "standard.puck")
        ).RequireJson();
        var documents = json["bindingOverlays"]!.AsArray().Select(selector: static row =>
            JsonSerializer.Deserialize(json: row!["document"]!.ToJsonString(), jsonTypeInfo: WorldJsonContext.Default.BindingProfileDocument)!
        ).ToArray();
        BindingProfileDocument?[] layers = [null, .. documents];
        layers[0] = WorldBindingEveryGroup.Lift(layers: layers.AsSpan(start: 1));
        var profile = BindingProfile.Compile(document: WorldBindingComposer.Compose(layers));
        var rows = documents.SelectMany(selector: static document => document.Chords).ToArray();
        var missing = new List<string>();

        foreach (var group in new[] { "play", "build", "pilot", "tabletop" }) {
            var reached = new HashSet<CommandBinding>();
            var pages = new HashSet<string>(comparer: StringComparer.Ordinal);

            foreach (var modifier in new string?[] { null, "leftTrigger", "rightTrigger", "leftShoulder" }) {
                foreach (var control in Buttons) {
                    var pad = Open(group: group, modifier: modifier, profile: profile);

                    _ = pages.Add(item: pad.ViewFor(slot: 0).PageId);
                    reached.UnionWith(other: Signal(control: control, pad: pad));
                    reached.UnionWith(other: Signal(control: control, down: false, pad: pad));
                }
            }

            void Require(CommandBinding action) {
                if (reached.Contains(item: action)) {
                    return;
                }
                // A continuous wheel is a pair of single-notch presses. Both directions must work.
                if ((action.Command is "player.camera.boom" or "player.wheel.scroll") && (action.Value is null) &&
                    new[] { -1f, 1f }.All(predicate: y => reached.Contains(item: action with {
                        ActivateOn = CommandPhase.Started,
                        Value = CommandValue.Axis(value: new Vector2(x: 0f, y: y)),
                    }))) {
                    return;
                }
                missing.Add(item: $"{group}: {action}");
            }

            foreach (var row in rows.Where(predicate: row => ((row.Group.Value == group) || (row.Group.Value == "*")))) {
                if (row.Command is { } chord) {
                    Require(action: new CommandBinding(
                        Command: ((chord.Channel is { } channel) ? BindingProfile.ChannelCommandName(channel: channel) : chord.Command!),
                        ChannelScale: chord.Scale, Mode: chord.Mode, Text: chord.Text, Value: chord.Value
                    ));
                    continue;
                }

                if (row.Group.Value != "*") {
                    Assert.Contains(expected: row.Page!.Id, collection: pages);
                }
                foreach (var entry in row.Page!.Entries) {
                    Require(action: new CommandBinding(
                        Command: ((entry.Channel is { } target) ? BindingProfile.ChannelCommandName(channel: target) : entry.Command!),
                        ActivateOn: entry.ActivateOn, ChannelScale: entry.Scale, Mode: entry.Mode, Text: entry.Text, Value: entry.Value,
                        Component: ((entry.Sources?.Contains(value: "gamepad.leftStick.x") == true) ? AxisComponent.X : null)
                    ));
                }
            }
        }

        Assert.Empty(collection: missing);
        foreach (var group in new[] { "play", "build" }) {
            var pad = Open(group: group, modifier: null, profile: profile);
            Assert.Equal(expected: "channel.name.build", actual: Assert.Single(collection: Signal(control: "back", pad: pad)).Command);
            pad = Open(group: group, modifier: "leftTrigger", profile: profile);
            Assert.Equal(expected: "console", actual: Assert.Single(collection: Signal(control: "start", pad: pad)).Command);
        }

        var wheel = Open(group: "play", modifier: "leftShoulder", profile: profile);
        Assert.Equal(expected: "player.wheel.select", actual: Assert.Single(collection: Signal(control: "rightStick", pad: wheel)).Command);
        Assert.Contains(collection: Assert.Single(collection: wheel.WheelFor(slot: 0)!.Rings).Sectors, filter: static sector => (sector.Command == "console"));
        var commit = Assert.Single(collection: Signal(control: "leftShoulder", down: false, pad: wheel));
        Assert.Equal(expected: ("player.wheel.commit", CommandPhase.Completed), actual: (commit.Command, commit.ActivateOn));
        Assert.Equal(expected: "base", actual: wheel.ViewFor(slot: 0).PageId);
    }
}
