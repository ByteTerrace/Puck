using System.Numerics;
using Puck.Input;
using Puck.Input.Devices;
using Puck.Input.Hid;
using Puck.Input.Output;
using Puck.Platform.Linux.Gamepad;

namespace Puck.Platform.Linux.Tests;

/// <summary>Whole controllers through the manager the host runs, over a machine whose nodes come and go.</summary>
public sealed class GamepadLifecycleLawTests {
    private static readonly TimeSpan Rescan = TimeSpan.FromMilliseconds(milliseconds: EvdevGamepadSource.RescanMilliseconds);

    private sealed class Machine : IDisposable {
        private readonly List<GamepadDrain> m_drained = [];

        public Machine(FakeLinux linux, SteamInputEnvironment steam) {
            Linux = linux;
            Manager = LinuxInputTransports.CreateGamepadManager(
                clock: new ManualInputClock { NowTicks = 7UL },
                diagnostics: message => {
                    lock (Log) {
                        Log.Add(item: message);
                    }
                },
                steam: steam,
                system: linux,
                time: linux.Time
            );
            Manager.Start();
        }

        public FakeLinux Linux { get; }
        public List<string> Log { get; } = [];
        public GamepadManager Manager { get; }
        public bool MotionEnabled { get; set; }

        public void Dispose() => Manager.Dispose();
        public IReadOnlyList<GamepadDrain> Drain() {
            Manager.Drain(acceptSharedMotion: _ => MotionEnabled, buffer: m_drained);

            return [.. m_drained];
        }
        public GamepadDrain Only() => Assert.Single(collection: Drain());
        /// <summary>The one pad's state, at rest until it has reported.</summary>
        public GamepadState State() => ((Drain() is [var drain]) ? drain.Latest : GamepadState.Neutral);
        public bool HasSaid(string text) {
            lock (Log) {
                return Log.Exists(match: line => line.Contains(comparisonType: StringComparison.Ordinal, value: text));
            }
        }
        public string Names() => string.Join(separator: ", ", values: Manager.ConnectedDevices().Select(selector: id => (Manager.TryGetName(deviceId: id, name: out var name) ? name : "?")));
        /// <summary>Passes time one scan at a time until the machine's change shows.</summary>
        public Task UntilAsync(Func<bool> condition, string what) => Laws.UntilAsync(
            condition: () => {
                if (condition()) {
                    return true;
                }

                Linux.Time.Advance(by: Rescan);
                _ = Drain();

                return false;
            },
            what: what
        );
    }

    private static FakeLinux DeckUnderSteam() {
        var linux = new FakeLinux();

        linux.Hid.Add(item: Nodes.Deck());
        linux.Events.AddRange(collection: Nodes.DeckDesktop());
        linux.Events.Add(item: Nodes.SteamPad(slot: 0));
        linux.WriteFile(path: FakeLinux.ListingPath, text: Nodes.Listing(Nodes.ListedDeck));

        return linux;
    }

    [Fact]
    public async Task A_Deck_started_by_Steam_plays_through_the_virtual_pad_and_takes_only_motion_from_its_own_stream() {
        using var machine = new Machine(linux: DeckUnderSteam(), steam: Nodes.LaunchedBySteam());

        await machine.UntilAsync(condition: () => (machine.Names() == "SteamDeck"), what: "the pad");

        var pad = machine.Linux.Event(path: "/dev/input/event10");

        await pad.SendAsync((EvdevCodes.TypeKey, EvdevCodes.ButtonSouth, 1), (EvdevCodes.TypeAbsolute, EvdevCodes.AxisX, 32767));

        var drain = machine.Only();

        Assert.Equal(expected: (GamepadButtons.ButtonSouth, Vector2.UnitX, 7UL), actual: (drain.Pressed, drain.Latest.LeftStick, drain.PressEdges[0]));
        Assert.True(condition: (machine.Manager.TryGetType(deviceId: drain.DeviceId, type: out var type) && (type == GamepadType.SteamDeck)));

        // A touch-opened menu has no button edge. Even a live stick cannot grant consent.
        var deck = machine.Linux.HidDevice(path: Nodes.DeckHidPath);
        deck.EnqueueReport(report: DeckReports.State(buttons: (0x200UL << 32), gyro: (0, 0, 16384), leftStick: (-32768, 0), packet: 10));
        await Laws.UntilAsync(condition: () => deck.IsDrained && machine.HasSaid(text: "SteamDeck IMU packet=10"), what: "signed sensor evidence");
        drain = machine.Only();
        Assert.Equal(expected: (Vector3.Zero, Vector3.Zero, Quaternion.Identity), actual: (drain.Gyro, drain.Latest.Accelerometer, drain.Latest.Orientation));
        Assert.False(condition: drain.Latest.IsMotionSample);
        Assert.Equal(expected: 0u, actual: drain.Latest.SensorTimestamp);
        machine.MotionEnabled = true;
        deck.EnqueueReport(report: DeckReports.State(buttons: (0x200UL << 32), gyro: (0, 0, 16384), leftStick: (-32768, 0), packet: 11));
        await Laws.UntilAsync(condition: () => (machine.State().Gyro != Vector3.Zero), what: "motion");
        drain = machine.Only();
        Assert.Equal(expected: (GamepadButtons.ButtonSouth, Vector2.UnitX), actual: (drain.Latest.Buttons, drain.Latest.LeftStick));
        Assert.Equal(expected: 1f, actual: drain.Latest.Accelerometer.Y, precision: 3);
        machine.MotionEnabled = false;
        deck.EnqueueReport(report: DeckReports.State(gyro: (0, 0, 16384), packet: 12));
        await Laws.UntilAsync(condition: () => deck.IsDrained, what: "opted out");
        drain = machine.Only();
        Assert.Equal(expected: (Vector3.Zero, Vector3.Zero, Quaternion.Identity), actual: (drain.Gyro, drain.Latest.Gyro, drain.Latest.Orientation));
        Assert.Single(collection: machine.Log, predicate: static line => line.Contains(value: "rad/s=", comparisonType: StringComparison.Ordinal));
    }
    [Fact]
    public async Task Nothing_but_the_gyro_setting_and_trackpad_pulses_is_ever_written_beside_Steam() {
        using var machine = new Machine(linux: DeckUnderSteam(), steam: Nodes.LaunchedBySteam());

        await machine.UntilAsync(condition: () => (machine.Names() == "SteamDeck"), what: "the pad");

        var deck = machine.Linux.HidDevice(path: Nodes.DeckHidPath);
        var pad = machine.Linux.Event(path: "/dev/input/event10");

        Assert.True(condition: machine.Manager.TryGetOutput(deviceId: Assert.Single(collection: machine.Manager.ConnectedDevices()), output: out var output));
        Assert.Equal(expected: (GamepadOutputCapabilities.Rumble | GamepadOutputCapabilities.TrackpadHaptics), actual: output.Capabilities);
        Assert.True(condition: output.Rumble(effect: new RumbleEffect(DurationMilliseconds: 100u, HighFrequency: 1f, LowFrequency: 0.5f)));
        Assert.True(condition: await pad.Rumbled.WaitAsync(cancellationToken: TestContext.Current.CancellationToken, timeout: Laws.Patience));
        Assert.True(condition: output.PlayTrackpadHaptic(effect: TrackpadHapticEffect.Pulse(offMicroseconds: 300, onMicroseconds: 200, repeat: 4, side: TrackpadSide.Left)));
        // The sensors are off: the first such report asks for them.
        deck.EnqueueReport(report: DeckReports.State(accelerometer: (0, 0, 0), packet: 1));
        await Laws.UntilAsync(
            condition: () => {
                lock (deck.FeatureWrites) {
                    return (deck.FeatureWrites.Count == 2);
                }
            },
            what: "the two writes"
        );
        machine.Dispose();

        Assert.Equal(expected: ["0087033018000000000000", "008F0801C8002C01040000"], actual: deck.FeatureWrites.Select(selector: static report => Convert.ToHexString(inArray: report, length: 11, offset: 0)).Order(comparer: StringComparer.Ordinal));
        Assert.Empty(collection: deck.Writes);
        Assert.Empty(collection: deck.RefusedWrites);
        // The rumble went to Steam, which owns the motors.
        Assert.Equal(expected: (((ushort)32767), ushort.MaxValue, ((ushort)100)), actual: pad.Rumbles[0]);
    }
    [Fact]
    public async Task Motion_stops_at_the_Steam_button_and_returns_with_the_players_next_move() {
        using var machine = new Machine(linux: DeckUnderSteam(), steam: Nodes.LaunchedBySteam()) { MotionEnabled = true };

        await machine.UntilAsync(condition: () => (machine.Names() == "SteamDeck"), what: "the pad");

        var deck = machine.Linux.HidDevice(path: Nodes.DeckHidPath);

        deck.EnqueueReport(report: DeckReports.State(gyro: (1000, 0, 0), packet: 1));
        await Laws.UntilAsync(condition: () => (machine.State().SensorTimestamp == 1u), what: "motion while playing");
        deck.EnqueueReport(report: DeckReports.State(buttons: 0x2000UL, gyro: (2000, 0, 0), packet: 2));    // the Steam button
        deck.EnqueueReport(report: DeckReports.State(gyro: (3000, 0, 0), packet: 3));                       // the menu is open
        await Laws.UntilAsync(condition: () => deck.IsDrained, what: "the menu's reports read");
        var paused = machine.Only().Latest;

        Assert.Equal(expected: 1u, actual: paused.SensorTimestamp);
        Assert.Equal(expected: (Vector3.Zero, Vector3.Zero, false), actual: (paused.Accelerometer, paused.Gyro, paused.IsMotionSample));
        await machine.Linux.Event(path: "/dev/input/event10").SendAsync((EvdevCodes.TypeAbsolute, EvdevCodes.AxisX, 20000));
        deck.EnqueueReport(report: DeckReports.State(gyro: (4000, 0, 0), packet: 4));
        await Laws.UntilAsync(condition: () => (machine.State().SensorTimestamp == 4u), what: "motion after the menu");
    }
    [Fact]
    public async Task A_late_virtual_event_while_Quick_Access_is_held_does_not_reenable_motion_or_haptics() {
        using var linux = new TestHidDevice { InputReportByteLength = 65, WriteScope = HidWriteScope.SteamShared };
        using var link = new SteamDeckMotionLink(device: linux);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token: TestContext.Current.CancellationToken);
        var read = link.ReadAsync(cancellationToken: cancellation.Token).AsTask();

        linux.EnqueueReport(report: DeckReports.State(buttons: (1UL << 50), packet: 1));
        await Laws.UntilAsync(condition: () => linux.IsDrained, what: "Quick Access");
        link.ObservePad(state: GamepadState.Neutral with { Buttons = GamepadButtons.ButtonSouth });
        link.PlayTrackpadHaptic(effect: TrackpadHapticEffect.Pulse(offMicroseconds: 300, onMicroseconds: 200, repeat: 4, side: TrackpadSide.Left));
        linux.EnqueueReport(report: DeckReports.State(buttons: (1UL << 50), packet: 2));
        await Laws.UntilAsync(condition: () => (read.IsCompleted || linux.IsDrained), what: "another report with Quick Access held");
        cancellation.Cancel();
        Assert.Empty(collection: linux.FeatureWrites);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read);
    }
    [Fact]
    public async Task Sensors_going_off_clear_the_last_tilt_without_releasing_the_virtual_buttons() {
        using var machine = new Machine(linux: DeckUnderSteam(), steam: Nodes.LaunchedBySteam()) { MotionEnabled = true };

        await machine.UntilAsync(condition: () => (machine.Names() == "SteamDeck"), what: "the pad");
        await machine.Linux.Event(path: "/dev/input/event10").SendAsync((EvdevCodes.TypeKey, EvdevCodes.ButtonEast, 1));
        var deck = machine.Linux.HidDevice(path: Nodes.DeckHidPath);

        deck.EnqueueReport(report: DeckReports.State(gyro: (1000, 0, 0), packet: 1));
        await Laws.UntilAsync(condition: () => (machine.State().SensorTimestamp == 1u), what: "a tilted Deck");
        deck.EnqueueReport(report: DeckReports.State(gyro: (1000, 0, 0), packet: 2));
        deck.EnqueueReport(report: DeckReports.State(accelerometer: (0, 0, 0), packet: 3));
        await Laws.UntilAsync(condition: () => deck.IsDrained, what: "sensors off");
        var drain = machine.Only();
        var state = drain.Latest;

        Assert.Equal(expected: Vector3.Zero, actual: drain.Gyro);
        Assert.Equal(expected: (GamepadButtons.ButtonEast, Vector3.Zero, Vector3.Zero), actual: (state.Buttons, state.Accelerometer, state.Gyro));
    }
    [Fact]
    public async Task Sensors_that_go_off_during_a_Steam_menu_are_not_asked_for_until_play_resumes() {
        using var machine = new Machine(linux: DeckUnderSteam(), steam: Nodes.LaunchedBySteam());

        await machine.UntilAsync(condition: () => (machine.Names() == "SteamDeck"), what: "the pad");

        var deck = machine.Linux.HidDevice(path: Nodes.DeckHidPath);

        deck.EnqueueReport(report: DeckReports.State(buttons: 0x2000UL, gyro: (2000, 0, 0), packet: 1));
        deck.EnqueueReport(report: DeckReports.State(accelerometer: (0, 0, 0), packet: 2));
        await Laws.UntilAsync(condition: () => deck.IsDrained, what: "zeroed motion during the menu read");
        Assert.Empty(collection: deck.FeatureWrites);

        await machine.Linux.Event(path: "/dev/input/event10").SendAsync((EvdevCodes.TypeAbsolute, EvdevCodes.AxisX, 20000));
        deck.EnqueueReport(report: DeckReports.State(accelerometer: (0, 0, 0), packet: 3));
        await Laws.UntilAsync(
            condition: () => {
                lock (deck.FeatureWrites) {
                    return (deck.FeatureWrites.Count == 1);
                }
            },
            what: "the sensor enable after leaving the menu"
        );
    }
    [Fact]
    public async Task A_pad_unplugged_while_held_lets_go_and_comes_back_as_itself() {
        var linux = new FakeLinux();

        linux.Events.Add(item: Nodes.XboxWired());

        using var machine = new Machine(linux: linux, steam: Nodes.FromATerminal());

        await machine.UntilAsync(condition: () => (machine.Names() == "XboxSeries"), what: "the pad");

        var pad = linux.Event(path: "/dev/input/event41");

        await pad.SendAsync((EvdevCodes.TypeKey, EvdevCodes.ButtonSouth, 1));

        var id = machine.Only().DeviceId;

        linux.Change(change: linux.Events.Clear);
        pad.Unplug();
        // The capture path releases whatever a pad held when the pad leaves the drained set.
        await Laws.UntilAsync(condition: () => (machine.Drain().Count == 0), what: "the pad gone");
        await Laws.UntilAsync(condition: () => pad.IsDisposed, what: "its node closed");
        linux.Change(change: () => linux.Events.Add(item: (Nodes.XboxWired() with { Path = "/dev/input/event77" })));
        await machine.UntilAsync(condition: () => (machine.Names() == "XboxSeries"), what: "the pad back");
        Assert.Equal(expected: id, actual: Assert.Single(collection: machine.Manager.ConnectedDevices()));
        await Laws.UntilAsync(condition: () => (machine.Drain() is [{ Latest.Buttons: GamepadButtons.None }]), what: "the pad at rest");
    }
    [Fact]
    public async Task Steam_restarting_takes_its_pad_away_and_brings_the_same_player_back() {
        using var machine = new Machine(linux: DeckUnderSteam(), steam: Nodes.LaunchedBySteam());

        await machine.UntilAsync(condition: () => (machine.Names() == "SteamDeck"), what: "the pad");

        var id = Assert.Single(collection: machine.Manager.ConnectedDevices());

        machine.Linux.Change(change: () => machine.Linux.Events.RemoveAll(match: static node => node.IsSteamVirtualPad));
        machine.Linux.Event(path: "/dev/input/event10").Unplug();
        await machine.UntilAsync(condition: () => (machine.Manager.Notices is [{ Reason: var reason }] && reason.Contains(value: "made no pad for it yet")), what: "the reason");
        Assert.Empty(collection: machine.Manager.ConnectedDevices());

        // Steam makes the pad first and names its controller afterwards.
        machine.Linux.WriteFile(path: FakeLinux.ListingPath, text: Nodes.Listing(Nodes.ListedDualSense));
        machine.Linux.Change(change: () => machine.Linux.Events.Add(item: Nodes.SteamPad(path: "/dev/input/event33", slot: 1)));
        await machine.UntilAsync(condition: () => machine.HasSaid(text: "names no controller behind it"), what: "the unnamed pad noticed");
        Assert.Empty(collection: machine.Manager.ConnectedDevices());
        machine.Linux.WriteFile(path: FakeLinux.ListingPath, text: Nodes.Listing(Nodes.ListedDualSense, Nodes.ListedDeck));
        await machine.UntilAsync(condition: () => (machine.Names() == "SteamDeck"), what: "the pad back");
        Assert.Equal(expected: id, actual: Assert.Single(collection: machine.Manager.ConnectedDevices()));
    }
    [Fact]
    public async Task Reordering_controllers_in_Steam_moves_each_player_with_their_controller() {
        var linux = DeckUnderSteam();

        linux.Events.Add(item: Nodes.SteamPad(slot: 1));
        linux.WriteFile(path: FakeLinux.ListingPath, text: Nodes.Listing(Nodes.ListedDeck, Nodes.ListedDualSense));

        using var machine = new Machine(linux: linux, steam: Nodes.LaunchedBySteam());

        await machine.UntilAsync(condition: () => (machine.Names() == "SteamDeck, PlayStation5"), what: "both pads");

        var before = machine.Manager.ConnectedDevices();

        // The same two nodes, each now fed by the other controller.
        linux.WriteFile(path: FakeLinux.ListingPath, text: Nodes.Listing(Nodes.ListedDualSense, Nodes.ListedDeck));
        await machine.UntilAsync(condition: () => (linux.OpenedEvents.Count == 4), what: "both nodes opened again");
        await machine.UntilAsync(condition: () => (machine.Manager.ConnectedDevices().Count == 2), what: "both pads again");

        Assert.True(condition: (machine.Manager.TryGetName(deviceId: before[0], name: out var first) && (first == "SteamDeck")));
        Assert.True(condition: (machine.Manager.TryGetName(deviceId: before[1], name: out var second) && (second == "PlayStation5")));
    }
    [Fact]
    public async Task Turning_Steam_Input_off_for_the_game_hands_the_whole_Deck_over_and_on_takes_it_back() {
        const string Settings = "\"UserLocalConfigStore\" { \"apps\" { \"3996473244\" { \"UseSteamControllerConfig\" \"SETTING\" } } }";
        var linux = DeckUnderSteam();

        linux.WriteFile(path: FakeLinux.SettingsPath, text: Settings.Replace(newValue: "2", oldValue: "SETTING"));

        using var machine = new Machine(linux: linux, steam: Nodes.LaunchedBySteam());

        await machine.UntilAsync(condition: () => (machine.Names() == "SteamDeck"), what: "Steam's pad");

        var pad = linux.Event(path: "/dev/input/event10");

        // Nothing but the settings file changes: Steam keeps its pad and its list.
        linux.WriteFile(path: FakeLinux.SettingsPath, text: Settings.Replace(newValue: "0", oldValue: "SETTING"));
        await machine.UntilAsync(condition: () => (pad.IsDisposed && (linux.OpenedHid.Count == 2)), what: "the Deck opened whole");

        var deck = linux.HidDevice(path: Nodes.DeckHidPath);

        deck.EnqueueReport(report: DeckReports.State(buttons: (0x400UL << 32), packet: 1));
        await Laws.UntilAsync(condition: () => (machine.State().Buttons == GamepadButtons.RightUpperGrip), what: "a back button from the Deck itself");
        Assert.Equal(expected: HidWriteScope.All, actual: deck.WriteScope);

        linux.WriteFile(path: FakeLinux.SettingsPath, text: Settings.Replace(newValue: "2", oldValue: "SETTING"));
        await machine.UntilAsync(condition: () => (deck.IsDisposed && (linux.OpenedEvents.Count == 2) && (machine.Names() == "SteamDeck")), what: "Steam's pad again");
    }
    [Fact]
    public async Task What_is_held_when_a_pad_arrives_is_no_press_even_after_its_battery() {
        var node = Nodes.XboxWired();
        var device = new FakeEvdevDevice(canRumble: false, node: node);
        var pad = new EventGamepad(PowerDevice: node.Device, Family: GamepadType.XboxSeries, IdentityKey: "law", MayWrite: true, Motion: null, Name: "XboxSeries", Node: node, SendsFaceButtonsByLabel: false);

        using var connection = new EvdevGamepadConnection(clock: new ManualInputClock { NowTicks = 1UL }, device: device, diagnostics: null, motion: null, pad: pad, playerIndex: 0, time: new VirtualClock());

        device.SetSilently((EvdevCodes.TypeKey, EvdevCodes.ButtonSouth, 1));
        connection.ApplyPower(power: new GamepadPower(Percent: 50, State: GamepadPowerState.OnBattery));
        Assert.False(condition: connection.Coalescer.Drain(gyro: out _, latest: out _, pressEdges: out _, pressed: out _, released: out _));
        connection.Start();
        await device.SendAsync((EvdevCodes.TypeKey, EvdevCodes.ButtonEast, 1));
        Assert.True(condition: connection.Coalescer.Drain(gyro: out _, latest: out var latest, pressEdges: out _, pressed: out var pressed, released: out _));
        Assert.Equal(expected: (GamepadButtons.ButtonEast, (GamepadButtons.ButtonSouth | GamepadButtons.ButtonEast), ((byte)50)), actual: (pressed, latest.Buttons, latest.Power.Percent));
    }
    [Fact]
    public async Task Docking_adds_a_pad_and_undocking_takes_only_that_one() {
        using var machine = new Machine(linux: DeckUnderSteam(), steam: Nodes.LaunchedBySteam());

        await machine.UntilAsync(condition: () => (machine.Names() == "SteamDeck"), what: "the Deck");
        machine.Linux.WriteFile(path: FakeLinux.ListingPath, text: Nodes.Listing(Nodes.ListedDeck, Nodes.ListedXbox));
        machine.Linux.Change(change: () => machine.Linux.Events.AddRange(collection: [Nodes.XboxWired(), Nodes.SteamPad(slot: 1)]));
        await machine.UntilAsync(condition: () => (machine.Names() == "SteamDeck, XboxSeries"), what: "the docked pad");

        var deck = machine.Linux.Event(path: "/dev/input/event10");

        await deck.SendAsync((EvdevCodes.TypeKey, EvdevCodes.ButtonSouth, 1));
        machine.Linux.Change(change: () => machine.Linux.Events.RemoveAll(match: static node => ((node.SteamSlot == 1) || (node.VendorId == 0x045E))));
        machine.Linux.Event(path: "/dev/input/event11").Unplug();
        await machine.UntilAsync(condition: () => (machine.Names() == "SteamDeck"), what: "only the Deck");
        Assert.False(condition: deck.IsDisposed);
        Assert.Equal(expected: GamepadButtons.ButtonSouth, actual: machine.Only().Latest.Buttons);
    }
    [Fact]
    public async Task After_a_suspend_the_motion_sensors_return_on_their_new_node_while_the_pad_plays_on() {
        using var machine = new Machine(linux: DeckUnderSteam(), steam: Nodes.LaunchedBySteam()) { MotionEnabled = true };

        await machine.UntilAsync(condition: () => (machine.Names() == "SteamDeck"), what: "the pad");
        machine.Linux.Change(change: machine.Linux.Hid.Clear);
        machine.Linux.HidDevice(path: Nodes.DeckHidPath).Unplug();
        await Laws.UntilAsync(condition: () => machine.HasSaid(text: "lost its motion sensors"), what: "the loss noticed");
        Assert.Equal(expected: "SteamDeck", actual: machine.Names());
        machine.Linux.Change(change: () => machine.Linux.Hid.Add(item: Nodes.Deck(interfaceSuffix: "0003:28DE:1205.0009", path: "/dev/hidraw8")));
        await machine.UntilAsync(condition: () => machine.Linux.OpenedHid.Exists(match: static opened => (opened.Path == "/dev/hidraw8")), what: "the new node opened");
        machine.Linux.HidDevice(path: "/dev/hidraw8").EnqueueReport(report: DeckReports.State(gyro: (5000, 0, 0), packet: 900));
        await Laws.UntilAsync(condition: () => (machine.State().SensorTimestamp == 900u), what: "motion back");
        Assert.Single(collection: machine.Linux.OpenedEvents);
    }
    [Fact]
    public async Task Trackpad_haptics_appear_when_the_Decks_raw_node_arrives_and_vanish_when_it_leaves() {
        var linux = new FakeLinux();

        linux.Events.Add(item: Nodes.SteamPad(access: NodeAccess.Read, slot: 0));
        linux.WriteFile(path: FakeLinux.ListingPath, text: Nodes.Listing(Nodes.ListedDeck));

        using var machine = new Machine(linux: linux, steam: Nodes.LaunchedBySteam());

        await machine.UntilAsync(condition: () => (machine.Names() == "SteamDeck"), what: "the virtual pad alone");
        Assert.True(condition: machine.Manager.TryGetOutput(deviceId: Assert.Single(collection: machine.Manager.ConnectedDevices()), output: out var output));
        Assert.Equal(expected: GamepadOutputCapabilities.None, actual: output.Capabilities);
        Assert.Equal(expected: TrackpadHapticKinds.None, actual: output.TrackpadHaptics);
        Assert.False(condition: output.PlayTrackpadHaptic(effect: TrackpadHapticEffect.Pulse(offMicroseconds: 100, onMicroseconds: 100, repeat: 1, side: TrackpadSide.Left)));

        linux.Change(change: () => linux.Hid.Add(item: Nodes.Deck()));
        await machine.UntilAsync(condition: () => (output.Capabilities == GamepadOutputCapabilities.TrackpadHaptics), what: "trackpad haptics advertised");
        Assert.Equal(expected: TrackpadHapticKinds.Pulse, actual: output.TrackpadHaptics);
        Assert.True(condition: output.PlayTrackpadHaptic(effect: TrackpadHapticEffect.Pulse(offMicroseconds: 300, onMicroseconds: 200, repeat: 4, side: TrackpadSide.Left)));

        var deck = linux.HidDevice(path: Nodes.DeckHidPath);

        await Laws.UntilAsync(
            condition: () => {
                lock (deck.FeatureWrites) {
                    return (deck.FeatureWrites.Count == 1);
                }
            },
            what: "the pulse written after late motion arrival"
        );

        linux.Change(change: linux.Hid.Clear);
        deck.Unplug();
        await machine.UntilAsync(condition: () => (output.Capabilities == GamepadOutputCapabilities.None), what: "trackpad haptics dropped");
        Assert.Equal(expected: TrackpadHapticKinds.None, actual: output.TrackpadHaptics);
        Assert.False(condition: output.PlayTrackpadHaptic(effect: TrackpadHapticEffect.Pulse(offMicroseconds: 100, onMicroseconds: 100, repeat: 1, side: TrackpadSide.Left)));
    }
    [Fact]
    public async Task Steam_starting_beside_the_game_takes_the_Deck_over_and_not_even_the_goodbye_is_written() {
        var linux = new FakeLinux();

        linux.Hid.Add(item: Nodes.Deck());

        using var machine = new Machine(linux: linux, steam: Nodes.FromATerminal());

        await Laws.UntilAsync(condition: () => (machine.Names() == "SteamDeck"), what: "the native Deck");

        var owned = linux.HidDevice(path: Nodes.DeckHidPath);

        await Laws.UntilAsync(
            condition: () => {
                lock (owned.FeatureWrites) {
                    return (owned.FeatureWrites.Count >= 2);
                }
            },
            what: "the keyboard-and-mouse release"
        );
        linux.WriteFile(path: "/home/deck/.steam/steam/config/virtualgamepadinfo.txt", text: Nodes.Listing(Nodes.ListedDeck));
        linux.Change(change: () => linux.Events.Add(item: Nodes.SteamPad(slot: 0)));
        // The next scan ends the engine's hold; the parser's restore comes after it and is turned away.
        await machine.UntilAsync(condition: () => (linux.OpenedHid.Count >= 2), what: "the Deck opened again beside Steam");
        Assert.True(condition: owned.IsDisposed);
        Assert.DoesNotContain(collection: owned.FeatureWrites, filter: static report => (report[1] is 0x85 or 0x8E));

        var shared = linux.HidDevice(path: Nodes.DeckHidPath);

        shared.EnqueueReport(report: DeckReports.State(buttons: 0x80UL, packet: 1));
        await Laws.UntilAsync(condition: () => machine.Drain().Any(predicate: static drain => (drain.Latest.Buttons == GamepadButtons.ButtonSouth)), what: "the Deck playing beside Steam");
        Assert.Empty(collection: shared.FeatureWrites);
        Assert.Empty(collection: shared.RefusedWrites);
    }
    [Fact]
    public void Waiting_for_a_new_pad_ignores_non_controller_nodes_already_on_the_Deck() {
        var linux = DeckUnderSteam();
        var directory = new LinuxGamepadDirectory(diagnostics: null, steam: Nodes.LaunchedBySteam(), system: linux, time: linux.Time);

        _ = directory.Refresh();
        linux.Change(change: () => {
            linux.Events.AddRange(collection: Nodes.DualSenseExtras(transport: HidTransport.Usb));
            linux.Hid.Add(item: Nodes.DualSenseHid(access: NodeAccess.None, transport: HidTransport.Usb));
        });
        Assert.Equal(expected: GamepadType.SteamDeck, actual: Assert.Single(collection: directory.Refresh().Events).Family);
    }
    [Fact]
    public void A_new_Steam_pad_takes_ownership_even_before_its_permissions_arrive() {
        var linux = new FakeLinux();
        var directory = new LinuxGamepadDirectory(diagnostics: null, steam: Nodes.FromATerminal(), system: linux, time: linux.Time);

        linux.Hid.Add(item: Nodes.Deck());
        var owned = Assert.Single(collection: directory.Refresh().Native);

        using var device = directory.OpenNative(devicePath: LinuxGamepadDirectory.DevicePath(pad: owned));

        Assert.Equal(expected: HidWriteScope.All, actual: device!.WriteScope);
        linux.Change(change: () => linux.Events.Add(item: Nodes.SteamPad(access: NodeAccess.None, slot: 0)));
        Assert.Equal(expected: HidWriteScope.SteamShared, actual: Assert.Single(collection: directory.Refresh().Native).Scope);
        Assert.False(condition: device.TrySetFeatureReport(buffer: [0, 0x85, 0]));
    }
    [Fact]
    public void A_stale_motion_plan_cannot_replace_the_lease_on_an_owned_controller() {
        var linux = DeckUnderSteam();

        linux.WriteFile(path: FakeLinux.SettingsPath, text: "");

        var directory = new LinuxGamepadDirectory(diagnostics: null, steam: Nodes.LaunchedBySteam(), system: linux, time: linux.Time);
        var motion = Assert.Single(collection: directory.Refresh().Events).Motion!;

        linux.WriteFile(path: FakeLinux.SettingsPath, text: "\"UserLocalConfigStore\" { \"apps\" { \"3996473244\" { \"UseSteamControllerConfig\" \"0\" } } }");
        var owned = Assert.Single(collection: directory.Refresh().Native);

        using var device = directory.OpenNative(devicePath: LinuxGamepadDirectory.DevicePath(pad: owned));
        using var stale = directory.OpenMotion(motion: motion);

        linux.WriteFile(path: FakeLinux.SettingsPath, text: "");
        _ = directory.Refresh();
        Assert.False(condition: device!.TrySetFeatureReport(buffer: [0, 0x85, 0]));
        Assert.Null(stale);
    }
    [Fact]
    public void A_node_still_waiting_for_its_permissions_is_not_settled_for() {
        var linux = new FakeLinux();
        var directory = new LinuxGamepadDirectory(diagnostics: null, steam: Nodes.FromATerminal(), system: linux, time: linux.Time);

        _ = directory.Refresh();
        linux.Change(change: PlugIn);
        Assert.Empty(collection: directory.Refresh().Events);
        Assert.Empty(collection: directory.Refresh().Notices);
        // Granted in time, it is native.
        linux.Change(change: () => linux.Hid[0] = Nodes.DualSenseHid(transport: HidTransport.Usb));
        Assert.Single(collection: directory.Refresh().Native);
        // Never granted, it is the kernel driver's once the wait is over, with no further change to wake it.
        linux.Change(change: () => {
            linux.Hid.Clear();
            linux.Events.Clear();
        });
        _ = directory.Refresh();
        linux.Change(change: PlugIn);
        Assert.Empty(collection: directory.Refresh().Events);
        linux.Time.Advance(by: TimeSpan.FromMilliseconds(milliseconds: LinuxGamepadDirectory.SettleMilliseconds));
        Assert.Single(collection: directory.Refresh().Events);

        void PlugIn() {
            linux.Hid.Add(item: Nodes.DualSenseHid(access: NodeAccess.None, transport: HidTransport.Usb));
            linux.Events.Add(item: Nodes.DualSensePad(transport: HidTransport.Usb));
        }
    }
    [Fact]
    public void An_idle_directory_looks_at_nothing() {
        var linux = DeckUnderSteam();
        var directory = new LinuxGamepadDirectory(diagnostics: null, steam: Nodes.LaunchedBySteam(), system: linux, time: linux.Time);
        var plan = directory.Refresh();

        for (var look = 0; (look < 100); ++look) {
            Assert.Same(expected: plan, actual: directory.Refresh());
        }

        Assert.Equal(expected: 1, actual: linux.Scans);
    }
    [Fact]
    public void Every_controllers_path_and_every_reason_is_said_once() {
        var linux = DeckUnderSteam();
        var said = new List<string>();

        linux.Events.Add(item: Nodes.FlightStick());

        var directory = new LinuxGamepadDirectory(diagnostics: said.Add, steam: Nodes.LaunchedBySteam(), system: linux, time: linux.Time);

        _ = directory.Refresh();
        linux.Change(change: static () => { });
        _ = directory.Refresh();
        Assert.Equal(expected: said.Distinct(), actual: said);
        Assert.Contains(collection: said, filter: static line => line.Contains(value: "SteamDeck is read from /dev/input/event10"));
        Assert.Contains(collection: said, filter: static line => line.Contains(value: "motion from /dev/hidraw3"));
        Assert.Contains(collection: said, filter: static line => line.Contains(value: "Some Flight Stick is not read"));
    }
    [Fact]
    public async Task When_open_disagrees_with_permissions_the_log_says_why_and_input_recovers() {
        var linux = DeckUnderSteam();

        linux.RefuseOpen = true;
        using var machine = new Machine(linux: linux, steam: Nodes.LaunchedBySteam());

        await machine.UntilAsync(condition: () => machine.HasSaid(text: "cannot open /dev/input/event10"), what: "the failed open");
        linux.RefuseWrite = true;
        linux.RefuseOpen = false;
        await machine.UntilAsync(condition: () => (machine.Names() == "SteamDeck"), what: "read-only recovery");
        Assert.True(condition: machine.HasSaid(text: "cannot write /dev/input/event10"));
        Assert.False(condition: linux.Event(path: "/dev/input/event10").CanRumble);
    }
    [Fact]
    public async Task A_driver_refusing_rumble_says_so_without_losing_input() {
        var linux = new FakeLinux();

        linux.Events.Add(item: Nodes.XboxWired());
        using var machine = new Machine(linux: linux, steam: Nodes.FromATerminal());

        await machine.UntilAsync(condition: () => (machine.Names() == "XboxSeries"), what: "the pad");
        var pad = linux.Event(path: "/dev/input/event41");

        pad.RejectRumble = true;
        Assert.True(condition: machine.Manager.TryGetOutput(deviceId: machine.Manager.ConnectedDevices()[0], output: out var output));
        Assert.True(condition: output.Rumble(effect: new RumbleEffect(DurationMilliseconds: 80u, HighFrequency: 0f, LowFrequency: 1f)));
        Assert.True(condition: await pad.Rumbled.WaitAsync(cancellationToken: TestContext.Current.CancellationToken, timeout: Laws.Patience));
        await pad.SendAsync((EvdevCodes.TypeKey, EvdevCodes.ButtonSouth, 1));
        Assert.Equal(expected: GamepadButtons.ButtonSouth, actual: machine.Only().Latest.Buttons);
        await Laws.UntilAsync(condition: () => machine.HasSaid(text: "/dev/input/event41 refused rumble"), what: "the rumble diagnostic");
    }
    [Fact]
    public async Task Rumble_stops_when_its_time_is_up() {
        var linux = new FakeLinux();

        linux.Events.Add(item: Nodes.XboxWired());

        using var machine = new Machine(linux: linux, steam: Nodes.FromATerminal());

        await machine.UntilAsync(condition: () => (machine.Names() == "XboxSeries"), what: "the pad");
        Assert.True(condition: machine.Manager.TryGetOutput(deviceId: machine.Manager.ConnectedDevices()[0], output: out var output));
        Assert.Equal(expected: GamepadOutputCapabilities.Rumble, actual: output.Capabilities);

        var pad = linux.Event(path: "/dev/input/event41");

        Assert.True(condition: output.Rumble(effect: new RumbleEffect(DurationMilliseconds: 80u, HighFrequency: 0f, LowFrequency: 1f)));
        Assert.True(condition: await pad.Rumbled.WaitAsync(cancellationToken: TestContext.Current.CancellationToken, timeout: Laws.Patience));
        Assert.Equal(expected: (ushort.MaxValue, ((ushort)0), ((ushort)80)), actual: pad.Rumbles[0]);
        await Laws.UntilAsync(
            condition: () => {
                linux.Time.Advance(by: TimeSpan.FromMilliseconds(milliseconds: 40));

                return (pad.Rumbled.CurrentCount == 1);
            },
            what: "the stop"
        );
        Assert.Equal(expected: (((ushort)0), ((ushort)0), ((ushort)0)), actual: pad.Rumbles[1]);
    }
    [Fact]
    public async Task A_battery_that_appears_after_the_input_node_reports_without_reopening_the_pad() {
        var linux = new FakeLinux();
        var node = Nodes.XboxBluetooth();
        var expected = new GamepadPower(Percent: 34, State: GamepadPowerState.OnBattery);

        linux.Events.Add(item: node);
        linux.Batteries["/battery"] = expected;

        using var machine = new Machine(linux: linux, steam: Nodes.FromATerminal());

        await machine.UntilAsync(condition: () => (machine.Names() == "XboxSeries"), what: "the pad");
        var pad = linux.Event(path: node.Path);

        await pad.SendAsync((EvdevCodes.TypeKey, EvdevCodes.ButtonSouth, 1));
        linux.Change(change: () => linux.Power.Add(item: new LinuxPowerNode(Device: node.Device, Path: "/battery")));
        await machine.UntilAsync(condition: () => (machine.State().Power == expected), what: "the new battery");
        Assert.Equal(expected: GamepadButtons.ButtonSouth, actual: machine.State().Buttons);
        linux.Change(change: linux.Power.Clear);
        await machine.UntilAsync(condition: () => (machine.State().Power == GamepadPower.Unknown), what: "the removed battery");
        Assert.Single(collection: linux.OpenedEvents);
    }
    [Fact]
    public async Task A_battery_the_kernel_offers_reaches_the_pads_report() {
        var linux = new FakeLinux();
        var expected = new GamepadPower(Percent: 60, State: GamepadPowerState.OnBattery);

        linux.Events.Add(item: Nodes.XboxBluetooth());
        linux.Power.Add(item: new LinuxPowerNode(Device: Nodes.XboxBluetooth().Device, Path: "/battery"));
        linux.Batteries["/battery"] = expected;

        using var machine = new Machine(linux: linux, steam: Nodes.FromATerminal());

        await machine.UntilAsync(condition: () => ((machine.Manager.ConnectedDevices() is [var id]) && machine.Manager.TryGetPower(deviceId: id, power: out var power) && (power == expected)), what: "the battery");
    }
    [InlineData("Discharging", "83", null, GamepadPowerState.OnBattery, 83)]
    [InlineData("Charging", null, "Normal", GamepadPowerState.Charging, 50)]
    [InlineData("Full", "100", null, GamepadPowerState.Charged, 100)]
    [InlineData("Not charging", "40", null, GamepadPowerState.NotCharging, 40)]
    [InlineData("Unknown", "40", null, GamepadPowerState.Unknown, 0)]
    [InlineData(null, null, null, GamepadPowerState.Unknown, 0)]
    [Theory]
    public void A_kernel_battery_reads_as_its_driver_describes_it(string? status, string? capacity, string? level, GamepadPowerState state, int percent) =>
        Assert.Equal(expected: new GamepadPower(Percent: ((byte)percent), State: state), actual: LinuxGamepadSystem.DecodeBattery(capacity: capacity, level: level, status: status));
}
