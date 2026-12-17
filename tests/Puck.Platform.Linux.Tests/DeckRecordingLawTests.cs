using System.Numerics;
using System.Text.Json;
using Puck.Input.Devices;
using Puck.Input.Hid;
using Puck.Platform.Linux.Gamepad;
using Puck.Platform.Linux.Interop;

namespace Puck.Platform.Linux.Tests;

/// <summary>
/// Replays every recording in <c>Recordings</c> that <c>hardware/deck_session.py</c> made, each carrying what the player was
/// asked to do. A recording's <c>source</c> says whether a Deck made it (<c>hardware</c>) or a rehearsal did
/// (<c>rehearsal</c>: a real kernel, with the controllers played from SDL's and Linux's descriptions).
/// </summary>
public sealed class DeckRecordingLawTests {
    private sealed record Line(long Time, string Kind, JsonElement Body);
    private sealed record Step(string Name, bool IsMenu, IReadOnlyList<Line> Lines, GamepadButtons Raw, GamepadButtons Pad);

    public static TheoryData<string> Recordings() {
        var data = new TheoryData<string>();

        foreach (var path in Directory.EnumerateFiles(path: Path.Combine(path1: AppContext.BaseDirectory, path2: "Recordings"), searchPattern: "*.jsonl").Order(comparer: StringComparer.Ordinal)) {
            data.Add(Path.GetFileName(path: path));
        }

        return data;
    }
    private static List<Line> Read(string name) => [.. File.ReadLines(path: Path.Combine(path1: AppContext.BaseDirectory, path2: "Recordings", path3: name)).Select(selector: static text => {
        var body = JsonDocument.Parse(json: text).RootElement;

        return new Line(Body: body, Kind: body.GetProperty(propertyName: "kind").GetString()!, Time: body.GetProperty(propertyName: "t").GetInt64());
    })];
    private static List<Step> Steps(List<Line> lines) {
        var steps = new List<Step>();

        for (var index = 0; (index < lines.Count); ++index) {
            if (lines[index].Kind != "step") {
                continue;
            }

            var body = lines[index].Body;

            steps.Add(item: new Step(
                IsMenu: body.GetProperty(propertyName: "menu").GetBoolean(),
                Lines: [.. lines.Skip(count: (index + 1)).TakeWhile(predicate: static line => (line.Kind != "step"))],
                Name: body.GetProperty(propertyName: "name").GetString()!,
                Pad: Buttons(body: body, property: "pad"),
                Raw: Buttons(body: body, property: "raw")
            ));
        }

        return steps;
    }
    private static GamepadButtons Buttons(JsonElement body, string property) => body.GetProperty(propertyName: property).EnumerateArray().Aggregate(
        func: static (buttons, name) => (buttons | Enum.Parse<GamepadButtons>(value: name.GetString()!)),
        seed: GamepadButtons.None
    );
    private static string Text(Line line, string property) => line.Body.GetProperty(propertyName: property).GetString()!;
    private static bool Flag(Line line, string property) => line.Body.GetProperty(propertyName: property).GetBoolean();
    private static byte[] Report(Line line) => [0, .. Convert.FromHexString(s: Text(line: line, property: "data"))];
    private static NodeAccess Access(Line line) => ((Flag(line: line, property: "read") ? NodeAccess.Read : NodeAccess.None) | (Flag(line: line, property: "write") ? NodeAccess.Write : NodeAccess.None));
    private static ushort Hexadecimal(string text) => Convert.ToUInt16(fromBase: 16, value: text);

    private static LinuxEventNode EventNode(Line line) => new(
        Access: Access(line: line),
        Axes: EvdevCodeSet.Parse(text: Text(line: line, property: "abs")),
        Device: LinuxDeviceKey.FromSysfsPath(sysfsPath: Text(line: line, property: "sysfs")),
        Keys: EvdevCodeSet.Parse(text: Text(line: line, property: "key")),
        Name: Text(line: line, property: "name"),
        OffersRumble: EvdevCodeSet.Parse(text: Text(line: line, property: "ff")).Contains(code: Evdev.Rumble),
        Path: Text(line: line, property: "path"),
        Physical: Text(line: line, property: "phys"),
        ProductId: Hexadecimal(text: Text(line: line, property: "product")),
        Transport: HidTransport.Usb,
        Unique: Text(line: line, property: "unique"),
        VendorId: Hexadecimal(text: Text(line: line, property: "vendor"))
    );
    private static LinuxHidNode HidNode(Line line) {
        var id = Text(line: line, property: "id").Split(separator: ':');
        var collections = HidReportDescriptor.ParseTopLevelCollections(descriptor: Convert.FromHexString(s: Text(line: line, property: "descriptor")), numberedReports: out var numbered);

        return new LinuxHidNode(
            Access: Access(line: line),
            Collections: collections,
            Device: LinuxDeviceKey.FromSysfsPath(sysfsPath: Text(line: line, property: "sysfs")),
            Name: Text(line: line, property: "name"),
            NumberedReports: numbered,
            Path: Text(line: line, property: "path"),
            Physical: Text(line: line, property: "phys"),
            ProductId: Hexadecimal(text: id[2][4..]),
            Transport: HidTransport.Usb,
            Unique: Text(line: line, property: "unique"),
            VendorId: Hexadecimal(text: id[1][4..])
        );
    }
    private static LinuxGamepadPlan Plan(List<Line> lines) {
        // What was there before the first step; the suspend step describes the nodes again.
        var before = lines.TakeWhile(predicate: static line => (line.Kind != "step")).ToList();
        var session = before[0].Body;
        var variables = session.GetProperty(propertyName: "variables").EnumerateObject().ToDictionary(elementSelector: static variable => variable.Value.GetString(), keySelector: static variable => variable.Name);
        var steam = Nodes.Environment(variables: variables);
        var id = (session.TryGetProperty(propertyName: "setting_id", value: out var key) ? key.GetString() : steam.AppId);

        return LinuxGamepadRule.Decide(
            listing: SteamPadListing.Parse(text: Text(line: before.First(predicate: static line => (line.Kind == "listing")), property: "text")),
            scan: new LinuxGamepadScan(
                Events: [.. before.Where(predicate: static line => (line.Kind == "event")).Select(selector: EventNode)],
                Hid: [.. before.Where(predicate: static line => (line.Kind == "hidraw")).Select(selector: HidNode)]
            ),
            steam: steam.TurnedOffBy(settings: ((session.GetProperty(propertyName: "steam_input_setting").GetString() is { } setting)
                ? $"\"UserLocalConfigStore\" {{ \"apps\" {{ \"{id}\" {{ \"UseSteamControllerConfig\" \"{setting}\" }} }} }}"
                : null
            ))
        );
    }
    private static EventGamepad? DeckPad(List<Line> lines) => Plan(lines: lines).Events.SingleOrDefault(
        predicate: static pad => (pad.Node.IsSteamVirtualPad && (pad.Family == GamepadType.SteamDeck))
    );
    // The recorder follows the listed Deck even if resume changes its event number. Older recordings captured every pad.
    private static bool FromPad(Line line, EventGamepad pad) => ((line.Kind == "pad") && (
        line.Body.TryGetProperty(propertyName: "deck", value: out var deck) ? deck.GetBoolean() : (Text(line: line, property: "path") == pad.Node.Path)
    ));
    // The virtual pad's map over the ranges the device reported, kept across the steps it spans.
    private static EvdevGamepadMap Map(List<Line> lines, LinuxEventNode node) {
        var axes = lines.First(predicate: line => ((line.Kind == "event") && (Text(line: line, property: "path") == node.Path))).Body.GetProperty(propertyName: "axes");

        return new EvdevGamepadMap(
            axis: code => (axes.TryGetProperty(propertyName: $"{code}", value: out var range)
                ? new EvdevAxis(Flat: range[4].GetInt32(), Fuzz: range[3].GetInt32(), Maximum: range[2].GetInt32(), Minimum: range[1].GetInt32(), Resolution: range[5].GetInt32(), Value: range[0].GetInt32())
                : default
            ),
            node: node,
            sendsFaceButtonsByLabel: false
        );
    }
    private static EvdevEvent Event(Line line) => new(
        code: line.Body.GetProperty(propertyName: "code").GetUInt16(),
        type: line.Body.GetProperty(propertyName: "type").GetUInt16(),
        value: line.Body.GetProperty(propertyName: "value").GetInt32()
    );

    [Fact]
    public void There_is_a_recording_to_replay() => Assert.NotEmpty(collection: Recordings());
    [MemberData(memberName: nameof(Recordings))]
    [Theory]
    public void The_recorded_machine_gives_the_Deck_one_path(string recording) {
        var lines = Read(name: recording);
        var plan = Plan(lines: lines);

        var native = plan.Native.Where(predicate: static pad => (pad.Node.Family == GamepadType.SteamDeck)).ToArray();
        var pad = DeckPad(lines: lines);
        var off = Flag(line: lines[0], property: "steam_input_off");

        var variables = lines[0].Body.GetProperty(propertyName: "variables").EnumerateObject().ToDictionary(elementSelector: static variable => variable.Value.GetString(), keySelector: static variable => variable.Name);

        if (!off && Nodes.Environment(variables: variables).AllowsVirtualPads) {
            Assert.NotNull(@object: pad);
            Assert.NotNull(@object: pad.Motion);
            Assert.Empty(collection: native);
        } else {
            Assert.True(condition: (native.Length == 1), userMessage: "Expected one native Deck. Check access and whether Steam's settings file reported Steam Input off in time.");
            Assert.Null(@object: pad);
            if (off) {
                Assert.Equal(expected: HidWriteScope.All, actual: native[0].Scope);
            }
        }
    }
    [MemberData(memberName: nameof(Recordings))]
    [Theory]
    public void Every_control_the_player_was_asked_for_is_in_the_raw_stream(string recording) {
        using var hid = new TestHidDevice { WriteScope = HidWriteScope.SteamShared };
        using var parser = new SteamDeckController(device: hid);

        foreach (var step in Steps(lines: Read(name: recording))) {
            var seen = GamepadButtons.None;

            foreach (var line in step.Lines.Where(predicate: static line => (line.Kind == "hid"))) {
                Assert.True(condition: parser.TryParse(report: Report(line: line), state: out var state), userMessage: $"{step.Name} at {line.Time} ms: {Text(line: line, property: "data")}");
                seen |= state.Buttons;
            }

            Assert.Equal(expected: step.Raw, actual: (seen & step.Raw));
        }
    }
    [MemberData(memberName: nameof(Recordings))]
    [Theory]
    public void The_hardware_sweeps_both_sticks_and_triggers_and_touches_both_pads(string recording) {
        var lines = Read(name: recording);

        // The kernel rehearsal sends switch bits only for these steps.
        if (Text(line: lines[0], property: "source") != "hardware") {
            return;
        }

        using var hid = new TestHidDevice { WriteScope = HidWriteScope.None };
        using var parser = new SteamDeckController(device: hid);
        var steps = Steps(lines: lines);
        var touches = Assert.Single(collection: steps, predicate: static step => (step.Name == "deck"));
        var raw = touches.Lines.Where(predicate: static line => (line.Kind == "hid")).Select(selector: Parse).ToArray();

        Assert.Contains(collection: raw, filter: static state => state.Touch0.IsActive);
        Assert.Contains(collection: raw, filter: static state => state.Touch1.IsActive);

        if (Flag(line: lines[0], property: "short")) {
            return;
        }

        var sticks = Assert.Single(collection: steps, predicate: static step => (step.Name == "sticks"));

        Sweep(states: [.. sticks.Lines.Where(predicate: static line => (line.Kind == "hid")).Select(selector: Parse)], stream: "raw");

        if (DeckPad(lines: lines) is { } pad) {
            var map = Map(lines: lines, node: pad.Node);
            var states = new List<GamepadState>();

            foreach (var line in sticks.Lines) {
                if (FromPad(line: line, pad: pad) && (map.Apply(input: Event(line: line)) == EvdevOutcome.Report)) {
                    states.Add(item: map.Read());
                }
            }

            Sweep(states: states, stream: "virtual");
        }

        GamepadState Parse(Line line) {
            Assert.True(condition: parser.TryParse(report: Report(line: line), state: out var state));

            return state;
        }
    }
    private static void Sweep(IReadOnlyList<GamepadState> states, string stream) {
        (string, Func<GamepadState, float>)[] axes = [
            ("left X", static s => s.LeftStick.X), ("left Y", static s => s.LeftStick.Y),
            ("right X", static s => s.RightStick.X), ("right Y", static s => s.RightStick.Y),
        ];

        foreach (var (name, axis) in axes) {
            Assert.True(condition: (states.Any(predicate: s => (axis(s) < -0.8f)) && states.Any(predicate: s => (axis(s) > 0.8f))), userMessage: $"{stream}: {name} did not reach both ends");
        }

        Assert.True(condition: states.Any(predicate: static s => (s.LeftTrigger > 0.9f)), userMessage: $"{stream}: L2 did not reach full travel");
        Assert.True(condition: states.Any(predicate: static s => (s.RightTrigger > 0.9f)), userMessage: $"{stream}: R2 did not reach full travel");
    }
    [MemberData(memberName: nameof(Recordings))]
    [Theory]
    public void Steams_pad_carries_the_same_controls_and_nothing_while_a_menu_is_open(string recording) {
        var lines = Read(name: recording);

        if (DeckPad(lines: lines) is not { } pad) {
            return;
        }

        var map = Map(lines: lines, node: pad.Node);

        foreach (var step in Steps(lines: lines)) {
            var seen = GamepadButtons.None;
            long? opened = null;

            foreach (var line in step.Lines) {
                if ((line.Kind == "hid") && HoldsMenuButton(line: line)) {
                    opened ??= line.Time;
                } else if (FromPad(line: line, pad: pad) && (map.Apply(input: Event(line: line)) == EvdevOutcome.Report)) {
                    var state = map.Read();

                    seen |= state.Buttons;
                    // Steam lets go of everything as its menu opens, which takes it a moment.
                    if (step.IsMenu && (opened is { } since) && ((line.Time - since) > 1000)) {
                        Assert.Equal(expected: GamepadButtons.None, actual: state.Buttons);
                        Assert.True(condition: ((state.LeftStick.Length() < 0.25f) && (state.RightStick.Length() < 0.25f) && (state.LeftTrigger == 0f) && (state.RightTrigger == 0f)), userMessage: $"{step.Name}: an axis reached the game at {line.Time} ms");
                    }
                }
            }

            Assert.Equal(expected: step.Pad, actual: (seen & step.Pad));
        }
    }
    [MemberData(memberName: nameof(Recordings))]
    [Theory]
    public async Task Motion_turns_the_way_the_Deck_did_and_rests_in_a_menu_a_button_opened(string recording) {
        var lines = Read(name: recording);
        using var hid = new TestHidDevice { WriteScope = HidWriteScope.SteamShared };
        using var parser = new SteamDeckController(device: hid);
        var previous = 0u;

        foreach (var step in Steps(lines: lines)) {
            var turned = Vector3.Zero;

            foreach (var line in step.Lines.Where(predicate: static line => (line.Kind == "hid"))) {
                _ = parser.TryParse(report: Report(line: line), state: out var state);

                if (previous != 0u) {
                    turned += (state.Gyro * (Math.Min(val1: unchecked(state.SensorTimestamp - previous), val2: 50u) * 0.004f));
                }

                previous = state.SensorTimestamp;
            }

            var degrees = (turned * (180f / MathF.PI));

            if (step.Name == "turn") {
                Assert.InRange(actual: degrees.Y, high: 120f, low: 60f);
            } else if (step.Name == "lift") {
                Assert.InRange(actual: degrees.X, high: 130f, low: 30f);
            }
        }

        if (DeckPad(lines: lines) is not { } pad) {
            return;
        }

        var map = Map(lines: lines, node: pad.Node);

        foreach (var step in Steps(lines: lines).Where(predicate: static step => (step.Name is "steam-menu" or "quick-menu"))) {
            var menuLines = step.Lines.SkipWhile(predicate: static line => ((line.Kind != "hid") || !HoldsMenuButton(line: line))).ToList();

            Assert.NotEmpty(collection: menuLines);

            using var linkHid = new TestHidDevice { InputReportByteLength = 65, WriteScope = HidWriteScope.SteamShared };
            using var link = new SteamDeckMotionLink(device: linkHid);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token: TestContext.Current.CancellationToken);
            var samples = 0;
            var readTask = Task.Run(
                cancellationToken: TestContext.Current.CancellationToken,
                function: async () => {
                    try {
                        while (true) {
                            if (await link.ReadAsync(cancellationToken: cts.Token) is not null) {
                                Interlocked.Increment(location: ref samples);
                            }
                        }
                    } catch (OperationCanceledException) {
                    }
                }
            );

            foreach (var line in menuLines) {
                if (line.Kind == "hid") {
                    linkHid.EnqueueReport(report: Report(line: line));
                } else if (FromPad(line: line, pad: pad) && (map.Apply(input: Event(line: line)) == EvdevOutcome.Report)) {
                    await Laws.UntilAsync(condition: () => linkHid.IsDrained, what: $"{step.Name} hid drained before pad");
                    link.ObservePad(state: map.Read());
                }
            }

            await Laws.UntilAsync(condition: () => linkHid.IsDrained, what: $"{step.Name} drained");
            cts.Cancel();
            await readTask;

            Assert.Equal(expected: 0, actual: Volatile.Read(location: ref samples));
            Assert.Empty(collection: linkHid.FeatureWrites);
        }
    }
    [MemberData(memberName: nameof(Recordings))]
    [Theory]
    public void The_Deck_accepted_the_writes_and_the_player_felt_them_on_the_requested_side(string recording) {
        var lines = Read(name: recording);
        var steps = Steps(lines: lines);
        var writes = lines.Where(predicate: static line => (line.Kind == "write")).ToList();
        var pad = DeckPad(lines: lines);

        Assert.Equal(expected: "end", actual: lines[^1].Kind);
        Assert.All(action: static line => Assert.True(condition: Flag(line: line, property: "ok"), userMessage: line.Body.GetRawText()), collection: writes);
        if (!Flag(line: lines[0], property: "short")) {
            var resumed = Assert.Single(collection: lines, predicate: static line => (line.Kind == "motion-after-suspend"));

            Assert.True(condition: (resumed.Body.GetProperty(propertyName: "on").ValueKind is JsonValueKind.True or JsonValueKind.False), userMessage: "No Deck state reports after suspend");
        }

        foreach (var result in lines.Where(predicate: static line => (line.Kind == "motion-enabled"))) {
            Assert.True(condition: (result.Body.GetProperty(propertyName: "works").ValueKind == JsonValueKind.True), userMessage: result.Body.GetRawText());
        }

        using var hid = new TestHidDevice { WriteScope = HidWriteScope.None };
        using var parser = new SteamDeckController(device: hid);
        string[] effects = ((pad is null) ? ["pulse-left", "pulse-right"] : ["pulse-left", "pulse-right", "rumble"]);

        foreach (var effect in effects) {
            var step = Assert.Single(collection: steps, predicate: step => (step.Name == effect));
            var write = Assert.Single(collection: step.Lines, predicate: line => ((line.Kind == "write") && (Text(line: line, property: "what") == effect)));
            if (effect == "rumble") {
                Assert.Equal(expected: pad!.Node.Path, actual: Text(line: write, property: "path"));
            }

            var answer = GamepadButtons.None;
            foreach (var line in step.Lines.Where(predicate: line => ((line.Kind == "hid") && (line.Time >= write.Time)))) {
                if (parser.TryParse(report: Report(line: line), state: out var state)) {
                    answer |= (state.Buttons & (GamepadButtons.ButtonSouth | GamepadButtons.ButtonEast));
                }
            }

            Assert.True(condition: (answer == GamepadButtons.ButtonSouth), userMessage: $"{effect}: expected A for yes, saw {answer} (B means no)");
        }
    }

    private static bool HoldsMenuButton(Line line) {
        using var hid = new TestHidDevice { WriteScope = HidWriteScope.None };
        using var parser = new SteamDeckController(device: hid);

        return (parser.TryParse(report: Report(line: line), state: out var state) && ((state.Buttons & (GamepadButtons.Guide | GamepadButtons.QuickAccess)) != GamepadButtons.None));
    }
}
