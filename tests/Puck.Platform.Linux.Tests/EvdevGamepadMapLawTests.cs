using System.Numerics;
using Puck.Input.Devices;
using Puck.Input.Hid;
using Puck.Platform.Linux.Gamepad;
using Puck.Platform.Linux.Interop;

namespace Puck.Platform.Linux.Tests;

/// <summary>Every control of every evdev pad lands where the engine names it.</summary>
public sealed class EvdevGamepadMapLawTests {
    private static (EvdevGamepadMap Map, FakeEvdevDevice Device) Open(LinuxEventNode node, bool byLabel = false) {
        var device = new FakeEvdevDevice(canRumble: false, node: node);
        var map = new EvdevGamepadMap(axis: device.ReadAxis, node: node, sendsFaceButtonsByLabel: byLabel);

        map.Load(axis: device.ReadAxis, keys: device.ReadKeys());

        return (map, device);
    }
    private static GamepadState After(LinuxEventNode node, params ReadOnlySpan<(ushort Type, ushort Code, int Value)> events) {
        var (map, _) = Open(node: node);

        foreach (var (type, code, value) in events) {
            Assert.Equal(expected: EvdevOutcome.None, actual: map.Apply(input: new EvdevEvent(code: code, type: type, value: value)));
        }

        Assert.Equal(expected: EvdevOutcome.Report, actual: map.Apply(input: default));

        return map.Read();
    }
    private static GamepadButtons Held(LinuxEventNode node, ushort key) => After(node, (EvdevCodes.TypeKey, key, 1)).Buttons;

    public static TheoryData<string, int, GamepadButtons> XboxButtons() {
        var data = new TheoryData<string, int, GamepadButtons>();

        foreach (var pad in (string[])["steam", "wired", "bluetooth"]) {
            data.Add(p1: pad, p2: 0x130, p3: GamepadButtons.ButtonSouth);        // A
            data.Add(p1: pad, p2: 0x131, p3: GamepadButtons.ButtonEast);         // B
            data.Add(p1: pad, p2: 0x133, p3: GamepadButtons.ButtonWest);         // X, which the specification calls north
            data.Add(p1: pad, p2: 0x134, p3: GamepadButtons.ButtonNorth);        // Y
            data.Add(p1: pad, p2: 0x136, p3: GamepadButtons.LeftShoulder);
            data.Add(p1: pad, p2: 0x137, p3: GamepadButtons.RightShoulder);
            data.Add(p1: pad, p2: 0x13A, p3: GamepadButtons.Back);
            data.Add(p1: pad, p2: 0x13B, p3: GamepadButtons.Start);
            data.Add(p1: pad, p2: 0x13C, p3: GamepadButtons.Guide);
            data.Add(p1: pad, p2: 0x13D, p3: GamepadButtons.LeftStickPress);
            data.Add(p1: pad, p2: 0x13E, p3: GamepadButtons.RightStickPress);
        }

        data.Add(p1: "wired", p2: 167, p3: GamepadButtons.Capture);              // Share
        data.Add(p1: "bluetooth", p2: 167, p3: GamepadButtons.Capture);

        return data;
    }
    [MemberData(memberName: nameof(XboxButtons))]
    [Theory]
    public void Every_button_of_an_Xbox_pad_and_of_Steams_pad_lands_in_its_place(string pad, int key, GamepadButtons expected) => Assert.Equal(
        expected: expected,
        actual: Held(key: ((ushort)key), node: (pad switch { "steam" => Nodes.SteamPad(slot: 0), "wired" => Nodes.XboxWired(), _ => Nodes.XboxBluetooth() }))
    );
    [Fact]
    public void A_digital_pad_without_sticks_plays_through_its_D_pad_and_face_buttons() {
        var node = Nodes.XboxWired() with {
            Axes = EvdevCodeSet.Empty,
            Keys = EvdevCodeSet.Of(EvdevCodes.ButtonSouth, EvdevCodes.ButtonEast, EvdevCodes.ButtonDpadUp),
        };
        var plan = LinuxGamepadRule.Decide(
            listing: SteamPadListing.Parse(text: null),
            scan: new LinuxGamepadScan(Events: [node], Hid: []),
            steam: Nodes.FromATerminal()
        );

        Assert.Same(expected: node, actual: Assert.Single(collection: plan.Events).Node);
        Assert.Equal(expected: GamepadButtons.DpadUp, actual: Held(node: node, key: EvdevCodes.ButtonDpadUp));
        Assert.Equal(expected: GamepadButtons.ButtonEast, actual: Held(node: node, key: EvdevCodes.ButtonEast));
    }
    [Fact]
    public void The_kernel_gamepad_spec_places_analog_shoulders_on_hat_one_and_triggers_on_hat_two() {
        var node = Nodes.XboxWired() with {
            Axes = EvdevCodeSet.Of(0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x12, 0x13, 0x14, 0x15),
            Keys = EvdevCodeSet.Of(EvdevCodes.ButtonSouth, EvdevCodes.ButtonEast),
        };
        var state = After(node, (EvdevCodes.TypeAbsolute, ((ushort)0x13), 32767), (EvdevCodes.TypeAbsolute, ((ushort)0x14), 32767));

        Assert.Equal(expected: (GamepadButtons.LeftShoulder, 0f, 1f), actual: (state.Buttons, state.LeftTrigger, state.RightTrigger));
        state = After(node, (EvdevCodes.TypeAbsolute, ((ushort)0x12), 32767), (EvdevCodes.TypeAbsolute, ((ushort)0x15), 32767));
        Assert.Equal(expected: (GamepadButtons.RightShoulder, 1f, 0f), actual: (state.Buttons, state.LeftTrigger, state.RightTrigger));
        Assert.Equal(expected: GamepadButtons.None, actual: After(Nodes.DeckKernelPad(), (EvdevCodes.TypeAbsolute, ((ushort)0x13), 32767)).Buttons);
    }
    [Fact]
    public void Sonys_and_Nintendos_drivers_name_the_face_buttons_by_place() {
        foreach (var node in (LinuxEventNode[])[Nodes.DualSensePad(transport: HidTransport.Usb), Nodes.SwitchProPad()]) {
            Assert.Equal(expected: GamepadButtons.ButtonNorth, actual: Held(key: 0x133, node: node));
            Assert.Equal(expected: GamepadButtons.ButtonWest, actual: Held(key: 0x134, node: node));
        }
    }
    [Fact]
    public void Steam_sends_a_Nintendo_pads_face_buttons_by_label_and_they_land_by_place() {
        var (map, _) = Open(byLabel: true, node: Nodes.SteamPad(slot: 0));
        var seen = new List<GamepadButtons>();

        foreach (var key in (ushort[])[0x130, 0x131, 0x133, 0x134]) {
            _ = map.Apply(input: new EvdevEvent(code: key, type: EvdevCodes.TypeKey, value: 1));
            seen.Add(item: map.Read().Buttons);
            _ = map.Apply(input: new EvdevEvent(code: key, type: EvdevCodes.TypeKey, value: 0));
        }

        // Nintendo's A is the right button, B the bottom one, X the top one and Y the left one.
        Assert.Equal(expected: [GamepadButtons.ButtonEast, GamepadButtons.ButtonSouth, GamepadButtons.ButtonNorth, GamepadButtons.ButtonWest], actual: seen);
    }
    [InlineData(0x10, -1, GamepadButtons.DpadLeft)]
    [InlineData(0x10, 1, GamepadButtons.DpadRight)]
    [InlineData(0x11, -1, GamepadButtons.DpadUp)]
    [InlineData(0x11, 1, GamepadButtons.DpadDown)]
    [Theory]
    public void The_D_pad_arrives_on_a_hat(int axis, int value, GamepadButtons expected) =>
        Assert.Equal(expected: expected, actual: After(Nodes.XboxWired(), (EvdevCodes.TypeAbsolute, ((ushort)axis), value)).Buttons);
    [InlineData("steam", 255)]
    [InlineData("wired", 1023)]
    [Theory]
    public void Sticks_and_triggers_reach_their_ends_and_rest_at_zero(string pad, int triggerEnd) {
        var node = ((pad == "steam") ? Nodes.SteamPad(slot: 0) : Nodes.XboxWired());
        var rest = Open(node: node).Map.Read();

        Assert.Equal(expected: (Vector2.Zero, Vector2.Zero, 0f, 0f), actual: (rest.LeftStick, rest.RightStick, rest.LeftTrigger, rest.RightTrigger));

        var state = After(
            node,
            (EvdevCodes.TypeAbsolute, EvdevCodes.AxisX, 32767),
            (EvdevCodes.TypeAbsolute, EvdevCodes.AxisRightY, -32768),
            (EvdevCodes.TypeAbsolute, EvdevCodes.AxisZ, triggerEnd),
            (EvdevCodes.TypeAbsolute, EvdevCodes.AxisRightZ, (triggerEnd / 2))
        );

        Assert.Equal(expected: Vector2.UnitX, actual: state.LeftStick);
        Assert.Equal(expected: Vector2.UnitY, actual: state.RightStick);    // evdev's up is negative
        Assert.Equal(expected: 1f, actual: state.LeftTrigger);
        Assert.InRange(actual: state.RightTrigger, high: 0.51f, low: 0.49f);
    }
    [Fact]
    public void A_Bluetooth_Xbox_pad_has_its_right_stick_on_Z_and_its_triggers_on_the_pedals() {
        var state = After(
            Nodes.XboxBluetooth(),
            (EvdevCodes.TypeAbsolute, EvdevCodes.AxisZ, 65535),
            (EvdevCodes.TypeAbsolute, EvdevCodes.AxisRightZ, 32768),
            (EvdevCodes.TypeAbsolute, EvdevCodes.AxisBrake, 1023),
            (EvdevCodes.TypeAbsolute, EvdevCodes.AxisGas, 0)
        );

        Assert.Equal(expected: Vector2.UnitX, actual: state.RightStick);
        Assert.Equal(expected: (1f, 0f), actual: (state.LeftTrigger, state.RightTrigger));
    }
    [Fact]
    public void A_pad_that_has_reported_nothing_yet_is_at_rest() {
        // Its axes run from 0 to 65535 and the kernel still holds 0 for each.
        var rest = Open(node: Nodes.XboxBluetooth()).Map.Read();

        Assert.Equal(expected: (Vector2.Zero, Vector2.Zero), actual: (rest.LeftStick, rest.RightStick));
    }
    [Fact]
    public void A_Switch_Pro_pulls_its_digital_triggers_whole() {
        var state = After(Nodes.SwitchProPad(), (EvdevCodes.TypeKey, EvdevCodes.ButtonLeftTrigger, 1));

        Assert.Equal(expected: (1f, 0f, GamepadButtons.None), actual: (state.LeftTrigger, state.RightTrigger, state.Buttons));
        // A DualSense has travel, and its digital bit says nothing more.
        Assert.Equal(expected: 0f, actual: After(Nodes.DualSensePad(transport: HidTransport.Usb), (EvdevCodes.TypeKey, EvdevCodes.ButtonLeftTrigger, 1)).LeftTrigger);
    }
    [Fact]
    public void The_kernels_own_Deck_pad_carries_the_back_buttons_pad_clicks_and_trigger_switches() {
        var node = Nodes.DeckKernelPad();

        Assert.Equal(
            expected: [
                GamepadButtons.LeftUpperGrip, GamepadButtons.RightUpperGrip, GamepadButtons.LeftGrip, GamepadButtons.RightGrip,
                GamepadButtons.TouchpadLeft, GamepadButtons.Touchpad, GamepadButtons.QuickAccess, GamepadButtons.LeftTriggerClick, GamepadButtons.RightTriggerClick,
                GamepadButtons.DpadUp,
            ],
            actual: ((ushort[])[0x224, 0x225, 0x226, 0x227, 0x121, 0x122, 0x126, 0x138, 0x139, 0x220]).Select(selector: key => Held(key: key, node: node))
        );
        // Linux 6.8 and others before the grip codes.
        Assert.Equal(
            expected: [GamepadButtons.LeftUpperGrip, GamepadButtons.RightUpperGrip, GamepadButtons.LeftGrip, GamepadButtons.RightGrip],
            actual: ((ushort[])[0x2C0, 0x2C1, 0x2C2, 0x2C3]).Select(selector: key => Held(key: key, node: node))
        );
        // Its first hat is a trackpad's position, not a D-pad.
        Assert.Equal(expected: GamepadButtons.None, actual: After(node, (EvdevCodes.TypeAbsolute, EvdevCodes.AxisHat0X, -20000)).Buttons);
        Assert.InRange(actual: After(node, (EvdevCodes.TypeAbsolute, EvdevCodes.AxisHat2Y, 32767)).LeftTrigger, high: 1f, low: 0.99f);
    }
    [Fact]
    public void Lost_events_are_skipped_and_the_whole_state_is_read_again() {
        var (map, device) = Open(node: Nodes.XboxWired());

        _ = map.Apply(input: new EvdevEvent(code: 0x130, type: EvdevCodes.TypeKey, value: 1));
        _ = map.Apply(input: default);
        Assert.Equal(expected: GamepadButtons.ButtonSouth, actual: map.Read().Buttons);

        // The release was among the lost events, and a press that follows the loss describes a moment in between.
        device.SetSilently((EvdevCodes.TypeAbsolute, EvdevCodes.AxisX, 32767));
        Assert.Equal(expected: EvdevOutcome.None, actual: map.Apply(input: new EvdevEvent(code: EvdevCodes.SynchronizeDropped, type: EvdevCodes.TypeSynchronize, value: 0)));
        Assert.Equal(expected: EvdevOutcome.None, actual: map.Apply(input: new EvdevEvent(code: 0x131, type: EvdevCodes.TypeKey, value: 1)));
        Assert.Equal(expected: EvdevOutcome.Reload, actual: map.Apply(input: default));
        map.Load(axis: device.ReadAxis, keys: device.ReadKeys());
        Assert.Equal(expected: (GamepadButtons.None, Vector2.UnitX), actual: (map.Read().Buttons, map.Read().LeftStick));
    }
    [Fact]
    public void Events_of_codes_a_pad_never_declared_change_nothing() => Assert.Equal(
        expected: GamepadState.Neutral with { IsMotionSample = false },
        actual: After(
            Nodes.SteamPad(slot: 0),
            (EvdevCodes.TypeKey, ((ushort)0x2FF), 1),
            (EvdevCodes.TypeKey, ushort.MaxValue, 1),
            (EvdevCodes.TypeAbsolute, ((ushort)0x3F), 5),
            (((ushort)0x04), ((ushort)4), 9)
        )
    );
}
