using System.Numerics;
using Puck.Commands;
using Puck.Input.Devices;
using Puck.Input.Hid;
using Puck.Input.Output;

namespace Puck.Input.Tests;

/// <summary>The Steam Deck's built-in controller, pinned to the byte layouts of SDL's <c>SDL_hidapi_steamdeck.c</c> and
/// <c>controller_structs.h</c> and the table in the Linux <c>hid-steam</c> driver.</summary>
public sealed class SteamDeckLawTests {
    private static TestHidDevice Deck(HidWriteScope scope = HidWriteScope.All) => new() {
        FeatureReportByteLength = 65,
        InputReportByteLength = 65,
        ProductId = 0x1205,
        Usage = 0x0001,
        UsagePage = 0xFFFF,
        VendorId = 0x28DE,
        WriteScope = scope,
    };
    private static GamepadState Parse(byte[] report) {
        using var hid = Deck();
        using var parser = new SteamDeckController(device: hid);

        Assert.True(condition: parser.TryParse(report: report, state: out var state));

        return state;
    }
    private static string Head(byte[] report) => Convert.ToHexString(inArray: report, length: (3 + report[2]), offset: 0);

    public static TheoryData<ulong, GamepadButtons> Buttons() => new() {
        { 0x0000_0001UL, GamepadButtons.RightTriggerClick },
        { 0x0000_0002UL, GamepadButtons.LeftTriggerClick },
        { 0x0000_0004UL, GamepadButtons.RightShoulder },
        { 0x0000_0008UL, GamepadButtons.LeftShoulder },
        { 0x0000_0010UL, GamepadButtons.ButtonNorth },
        { 0x0000_0020UL, GamepadButtons.ButtonEast },
        { 0x0000_0040UL, GamepadButtons.ButtonWest },
        { 0x0000_0080UL, GamepadButtons.ButtonSouth },
        { 0x0000_0100UL, GamepadButtons.DpadUp },
        { 0x0000_0200UL, GamepadButtons.DpadRight },
        { 0x0000_0400UL, GamepadButtons.DpadLeft },
        { 0x0000_0800UL, GamepadButtons.DpadDown },
        { 0x0000_1000UL, GamepadButtons.Back },
        { 0x0000_2000UL, GamepadButtons.Guide },
        { 0x0000_4000UL, GamepadButtons.Start },
        { 0x0000_8000UL, GamepadButtons.LeftGrip },
        { 0x0001_0000UL, GamepadButtons.RightGrip },
        { 0x0002_0000UL, GamepadButtons.TouchpadLeft },
        { 0x0004_0000UL, GamepadButtons.Touchpad },
        { 0x0040_0000UL, GamepadButtons.LeftStickPress },
        { 0x0400_0000UL, GamepadButtons.RightStickPress },
        { 0x0000_0200_0000_0000UL, GamepadButtons.LeftUpperGrip },
        { 0x0000_0400_0000_0000UL, GamepadButtons.RightUpperGrip },
        { 0x0000_4000_0000_0000UL, GamepadButtons.LeftStickTouch },
        { 0x0000_8000_0000_0000UL, GamepadButtons.RightStickTouch },
        { 0x0004_0000_0000_0000UL, GamepadButtons.QuickAccess },
    };
    [MemberData(memberName: nameof(Buttons))]
    [Theory]
    public void Every_button_has_its_bit(ulong bit, GamepadButtons expected) => Assert.Equal(
        actual: Parse(report: DeckReports.State(buttons: bit, packet: 1)).Buttons,
        expected: expected
    );
    [Fact]
    public void Sticks_triggers_and_trackpads_reach_their_ends() {
        var state = Parse(report: DeckReports.State(
            buttons: (0x0008_0000UL | 0x0010_0000UL),
            leftPad: (-32768, 32767),
            leftStick: (32767, 0),
            packet: 1,
            pressures: (32767, 16384),
            rightPad: (0, 0),
            rightStick: (0, -32768),
            triggers: (32767, 0)
        ));

        Assert.Equal(actual: state.LeftStick.X, expected: 1f, precision: 3);
        Assert.Equal(actual: state.RightStick.Y, expected: -1f, precision: 3);
        Assert.Equal(actual: state.LeftTrigger, expected: 1f, precision: 3);
        Assert.Equal(actual: state.RightTrigger, expected: 0f);
        // Right pad on Touch0, left on Touch1, the origin at the top left.
        Assert.True(condition: (state.Touch0.IsActive && state.Touch1.IsActive));
        Assert.Equal(actual: state.Touch0.Position, expected: new Vector2(x: 0.5f, y: 0.5f));
        Assert.Equal(actual: state.Touch1.Position.X, expected: 0f, precision: 3);
        Assert.Equal(actual: state.Touch1.Position.Y, expected: 0f, precision: 3);
        Assert.Equal(actual: state.Touch0.Pressure, expected: 0.5f, precision: 3);
        Assert.False(condition: Parse(report: DeckReports.State(leftPad: (5, 5), packet: 1)).Touch1.IsActive);
    }
    [Fact]
    public void Motion_is_two_thousand_degrees_and_two_g_over_the_range_in_the_fusion_frame() {
        var state = Parse(report: DeckReports.State(accelerometer: (0, 0, 16384), gyro: (16384, 16384, -16384), packet: 1));
        var thousandDegrees = float.DegreesToRadians(degrees: 1000f);

        Assert.Equal(actual: state.Accelerometer, expected: Vector3.UnitY);
        Assert.Equal(actual: state.Gyro.X, expected: thousandDegrees, precision: 3);
        Assert.Equal(actual: state.Gyro.Y, expected: -thousandDegrees, precision: 3);
        Assert.Equal(actual: state.Gyro.Z, expected: -thousandDegrees, precision: 3);
        Assert.True(condition: state.IsMotionSample);
    }
    [Fact]
    public void A_repeated_packet_is_no_new_motion() {
        using var hid = Deck();
        using var parser = new SteamDeckController(device: hid);

        Assert.True(condition: parser.TryParse(report: DeckReports.State(packet: 5), state: out _));
        Assert.True(condition: parser.TryParse(report: DeckReports.State(buttons: 0x80UL, packet: 5), state: out var repeated));
        Assert.Equal(actual: (repeated.IsMotionSample, repeated.Buttons), expected: (false, GamepadButtons.ButtonSouth));
    }
    [Fact]
    public void Only_a_whole_Deck_state_report_is_one() {
        using var hid = Deck();
        using var parser = new SteamDeckController(device: hid);
        var report = DeckReports.State(packet: 1);

        // With the transport's report id and without it.
        Assert.True(condition: parser.TryParse(report: report, state: out _));
        Assert.True(condition: parser.TryParse(report: report.AsSpan(start: 1), state: out _));

        for (var length = 0; (length < 60); ++length) {
            Assert.False(condition: parser.TryParse(report: report.AsSpan(length: length, start: 0), state: out _));
        }

        foreach (var (offset, value) in ((int Offset, byte Value)[])[(1, 2), (2, 1), (3, 1), (3, 4)]) {
            var other = ((byte[])report.Clone());

            other[offset] = value;
            Assert.False(condition: parser.TryParse(report: other, state: out _));
        }
    }
    [Fact]
    public async Task The_native_Deck_stops_its_desktop_emulation_keeps_it_stopped_and_gives_it_back() {
        using var hid = Deck();
        var parser = new SteamDeckController(device: hid);
        var cancellationToken = TestContext.Current.CancellationToken;

        await parser.InitializeAsync(cancellationToken: cancellationToken, playerIndex: 0);
        Assert.Equal(
            actual: hid.FeatureWrites.Select(selector: Head),
            expected: [
                "008100",
                // Mouse smoothing, both trackpad modes, both click pressures, and the motion sensors.
                "008712180000070700080700" + "34FFFF" + "35FFFF" + "301800",
            ]
        );
        hid.FeatureWrites.Clear();

        // The firmware resumes when the engine goes quiet, so the release repeats every second and no more often.
        for (var millisecond = 0; (millisecond <= 2000); millisecond += 16) {
            await parser.ServiceAsync(cancellationToken: cancellationToken, timestamp: millisecond, timestampFrequency: 1000);
        }

        Assert.InRange(actual: hid.FeatureWrites.Count, high: 4, low: 2);
        Assert.Equal(actual: hid.FeatureWrites.Take(count: 2).Select(selector: Head), expected: ["008100", "008703080700"]);
        hid.FeatureWrites.Clear();
        parser.Dispose();
        Assert.Equal(actual: hid.FeatureWrites.Select(selector: Head), expected: ["008500", "008E00"]);
    }
    [Fact]
    public async Task The_native_Deck_rumbles_and_clicks_as_SDL_and_Linux_ask_it_to() {
        using var hid = Deck();
        using var parser = new SteamDeckController(device: hid);

        await parser.SetRumbleAsync(cancellationToken: TestContext.Current.CancellationToken, highFrequency: 1f, lowFrequency: 0.5f);
        await parser.PlayTrackpadHapticAsync(cancellationToken: TestContext.Current.CancellationToken, effect: TrackpadHapticEffect.Pulse(gainDecibels: -3, offMicroseconds: 0x0102, onMicroseconds: 0x0304, repeat: 7, side: TrackpadSide.Right));

        Assert.Equal(
            actual: hid.FeatureWrites.Select(selector: Head),
            expected: ["00EB09" + "00" + "0000" + "FF7F" + "FFFF" + "02" + "00", "008F08" + "00" + "0403" + "0201" + "0700" + "FD"]
        );
    }
    [Fact]
    public async Task Beside_Steam_the_parser_writes_nothing_of_its_own() {
        using var hid = Deck(scope: HidWriteScope.SteamShared);
        var parser = new SteamDeckController(device: hid);
        var cancellationToken = TestContext.Current.CancellationToken;

        await parser.InitializeAsync(cancellationToken: cancellationToken, playerIndex: 0);

        for (var second = 0; (second < 10); ++second) {
            await parser.ServiceAsync(cancellationToken: cancellationToken, timestamp: second, timestampFrequency: 1);
        }

        Assert.True(condition: parser.TryParse(report: DeckReports.State(packet: 1), state: out _));
        await parser.SetRumbleAsync(cancellationToken: cancellationToken, highFrequency: 1f, lowFrequency: 1f);
        parser.Dispose();

        Assert.Empty(collection: hid.FeatureWrites);
        Assert.Empty(collection: hid.Writes);
        // The rumble a caller asked for past the advertised capabilities stopped at the transport.
        Assert.Equal(actual: Assert.Single(collection: hid.RefusedWrites)[1], expected: 0xEB);
    }
    [Fact]
    public void Sensors_that_are_off_are_asked_for_at_once_and_then_every_four_seconds() {
        using var hid = Deck(scope: HidWriteScope.SteamShared);
        using var parser = new SteamDeckController(device: hid);

        for (var packet = 1u; (packet <= 2500u); ++packet) {
            Assert.True(condition: parser.TryParse(report: DeckReports.State(accelerometer: (0, 0, 0), packet: packet), state: out var state));
            Assert.Equal(actual: (state.IsMotionSample, state.Accelerometer), expected: (false, Vector3.Zero));
        }

        // Ten seconds of reports, 4 ms apart.
        Assert.Equal(actual: hid.FeatureWrites.Select(selector: Head), expected: ["008703301800", "008703301800", "008703301800"]);
        Assert.True(condition: parser.TryParse(report: DeckReports.State(packet: 2501), state: out var alive));
        Assert.True(condition: alive.IsMotionSample);
        Assert.Equal(actual: hid.FeatureWrites.Count, expected: 3);
    }
    [Fact]
    public void The_shared_writes_are_exactly_two() {
        var report = new byte[65];

        for (var command = 0; (command <= byte.MaxValue); ++command) {
            report[1] = ((byte)command);

            for (var length = 0; (length <= 62); ++length) {
                report[2] = ((byte)length);
                Assert.Equal(actual: SteamSharedWrites.Permits(report: report), expected: ((command == 0x8F) && (length == 8)));
            }
        }

        byte[] gyro = [0, 0x87, 3, 0x30, 0x18, 0, .. new byte[59]];

        Assert.True(condition: SteamSharedWrites.Permits(report: gyro));

        // Any other setting, value, report id or a second setting behind the first is Steam's.
        foreach (var (offset, value) in ((int Offset, byte Value)[])[(0, 1), (2, 6), (3, 0x08), (4, 0), (4, 0x07), (5, 1)]) {
            var other = ((byte[])gyro.Clone());

            other[offset] = value;
            Assert.False(condition: SteamSharedWrites.Permits(report: other));
        }

        Assert.False(condition: SteamSharedWrites.Permits(report: [0, 0x87, 3, 0x30, 0x18, 0]));
        Assert.False(condition: HidWriteScope.None.PermitsFeatureReport(report: gyro));
        Assert.True(condition: HidWriteScope.All.PermitsFeatureReport(report: report));
    }
    [Fact]
    public void The_log_keeps_only_the_first_live_zero_and_signed_turns() {
        using var hid = Deck();
        var log = new List<string>();
        using var parser = new SteamDeckController(device: hid, diagnostics: log.Add);
        var packet = 0u;

        for (var pass = 0; (pass < 2); pass++) {
            _ = parser.TryParse(report: DeckReports.State(accelerometer: (0, 0, 0), packet: ++packet), state: out _);
            _ = parser.TryParse(report: DeckReports.State(packet: ++packet), state: out _);
            foreach (var rate in new[] { 16384, -16384 }) {
                _ = parser.TryParse(report: DeckReports.State(gyro: (rate, 0, 0), packet: ++packet), state: out _);
                _ = parser.TryParse(report: DeckReports.State(gyro: (0, rate, 0), packet: ++packet), state: out _);
                _ = parser.TryParse(report: DeckReports.State(gyro: (0, 0, rate), packet: ++packet), state: out _);
            }
        }

        Assert.Equal(expected: 8, actual: log.Count);
        Assert.Contains(expectedSubstring: "packet=8 accel+gyroLE=0000000000400000000000C0", actualString: log[^1]);
        Assert.Contains(expectedSubstring: "-17.453", actualString: log[^1]);
    }
    [Fact]
    public async Task The_manager_opens_the_Deck_by_its_vendor_collection_and_drives_it_whole() {
        var hid = Deck();

        using var manager = new GamepadManager(clock: new ManualInputClock(), hidSource: new TestHidDeviceSource(hid));

        hid.EnqueueReport(report: DeckReports.State(buttons: 0x0000_0200_0000_0000UL, packet: 1));
        manager.Start();

        var id = Assert.Single(collection: manager.ConnectedDevices());
        var drained = new List<GamepadDrain>();

        await hid.WhenReadAsync(cancellationToken: TestContext.Current.CancellationToken, ordinal: 2);
        manager.Drain(buffer: drained);
        Assert.Equal(actual: Assert.Single(collection: drained).Latest.Buttons, expected: GamepadButtons.LeftUpperGrip);
        Assert.True(condition: (manager.TryGetName(deviceId: id, name: out var name) && (name == "SteamDeck")));
        Assert.True(condition: manager.TryGetOutput(deviceId: id, output: out var output));
        Assert.True(condition: output.Capabilities.HasFlag(flag: (GamepadOutputCapabilities.Rumble | GamepadOutputCapabilities.TrackpadHaptics)));
        Assert.Equal(actual: output.TrackpadHaptics, expected: TrackpadHapticKinds.Pulse);
    }
    [InlineData(HidWriteScope.SteamShared, GamepadOutputCapabilities.TrackpadHaptics)]
    [InlineData(HidWriteScope.None, GamepadOutputCapabilities.None)]
    [Theory]
    public void A_controller_that_may_not_be_written_advertises_only_what_it_can_do(HidWriteScope scope, GamepadOutputCapabilities expected) {
        var hid = Deck(scope: scope);

        using var device = new GamepadDevice(
            clock: new ManualInputClock(),
            deviceId: InputDeviceId.FromKey(key: "deck"),
            hid: hid,
            parser: new SteamDeckController(device: hid),
            playerIndex: 0
        );

        Assert.Equal(actual: device.Output.Capabilities, expected: expected);
    }
}
