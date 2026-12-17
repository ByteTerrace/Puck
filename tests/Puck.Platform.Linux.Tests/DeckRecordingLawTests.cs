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

        return LinuxGamepadRule.Decide(
            listing: SteamPadListing.Parse(text: Text(line: before.First(predicate: static line => (line.Kind == "listing")), property: "text")),
            scan: new LinuxGamepadScan(
                Events: [.. before.Where(predicate: static line => (line.Kind == "event")).Select(selector: EventNode)],
                Hid: [.. before.Where(predicate: static line => (line.Kind == "hidraw")).Select(selector: HidNode)]
            ),
            steam: Nodes.Environment(variables: variables).TurnedOffBy(settings: ((session.GetProperty(propertyName: "steam_input_setting").GetString() is { } setting)
                ? $"\"UserLocalConfigStore\" {{ \"apps\" {{ \"{variables["SteamAppId"]}\" {{ \"UseSteamControllerConfig\" \"{setting}\" }} }} }}"
                : null
            ))
        );
    }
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

        if (Flag(line: lines[0], property: "steam_input_off")) {
            Assert.True(condition: (plan.Native.Count > 0), userMessage: "Steam Input was off and Steam's settings file did not say so yet, so the game would wait for a pad Steam no longer feeds");
        } else if (lines[0].Body.GetProperty(propertyName: "variables").TryGetProperty(propertyName: "SDL_GAMECONTROLLER_ALLOW_STEAM_VIRTUAL_GAMEPAD", value: out _)) {
            var pad = Assert.Single(collection: plan.Events, predicate: static pad => (pad.Family == GamepadType.SteamDeck));

            Assert.NotNull(@object: pad.Motion);
            Assert.Empty(collection: plan.Native);
        } else {
            Assert.Equal(expected: GamepadType.SteamDeck, actual: Assert.Single(collection: plan.Native).Node.Family);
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
    public void Steams_pad_carries_the_same_controls_and_nothing_while_a_menu_is_open(string recording) {
        var lines = Read(name: recording);

        if (Plan(lines: lines).Events.FirstOrDefault(predicate: static pad => pad.Node.IsSteamVirtualPad) is not { } pad) {
            return;
        }

        var map = Map(lines: lines, node: pad.Node);

        foreach (var step in Steps(lines: lines)) {
            var seen = GamepadButtons.None;
            long? opened = null;

            foreach (var line in step.Lines) {
                if ((line.Kind == "hid") && HoldsMenuButton(line: line)) {
                    opened ??= line.Time;
                } else if ((line.Kind == "pad") && (map.Apply(input: Event(line: line)) == EvdevOutcome.Report)) {
                    var state = map.Read();

                    seen |= state.Buttons;
                    // Steam lets go of everything as its menu opens, which takes it a moment.
                    Assert.False(condition: (step.IsMenu && (opened is { } since) && ((line.Time - since) > 1000) && (state.Buttons != GamepadButtons.None)), userMessage: $"{step.Name}: {state.Buttons} reached the game at {line.Time} ms");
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
            var turned = System.Numerics.Vector3.Zero;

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

        if (Plan(lines: lines).Events.FirstOrDefault(predicate: static pad => pad.Node.IsSteamVirtualPad) is not { } pad) {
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
                } else if ((line.Kind == "pad") && (map.Apply(input: Event(line: line)) == EvdevOutcome.Report)) {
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
    public void Every_write_the_session_tried_was_taken(string recording) {
        var writes = Read(name: recording).Where(predicate: static line => (line.Kind == "write")).ToList();

        Assert.All(action: static line => Assert.True(condition: Flag(line: line, property: "ok"), userMessage: line.Body.GetRawText()), collection: writes);
    }

    private static bool HoldsMenuButton(Line line) {
        using var hid = new TestHidDevice { WriteScope = HidWriteScope.None };
        using var parser = new SteamDeckController(device: hid);

        return (parser.TryParse(report: Report(line: line), state: out var state) && ((state.Buttons & (GamepadButtons.Guide | GamepadButtons.QuickAccess)) != GamepadButtons.None));
    }
}
