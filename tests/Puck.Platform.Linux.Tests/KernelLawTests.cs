using System.Numerics;
using Puck.Input;
using Puck.Launcher.Setup;
using Puck.Input.Devices;
using Puck.Input.Output;
using Puck.Platform.Linux.Gamepad;

namespace Puck.Platform.Linux.Tests;

/// <summary>
/// The same controllers through the running kernel: real <c>/dev/input</c> and <c>/dev/hidraw</c> nodes, sysfs, inotify and
/// drivers, with the controllers themselves made by this process. They skip where the kernel offers no <c>/dev/uinput</c> or
/// <c>/dev/uhid</c> to this user, as on Windows and WSL; the suite's README says how to run them.
/// </summary>
public sealed class KernelLawTests {
    private const string SteamPadName = "Microsoft X-Box 360 pad 7";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class Machine : IDisposable {
        private readonly List<GamepadDrain> m_drained = [];
        private readonly string m_listing = Path.GetTempFileName();

        public Machine(Func<string, SteamInputEnvironment> steam, string listing) {
            File.WriteAllText(contents: listing, path: m_listing);
            Manager = LinuxInputTransports.CreateGamepadManager(
                clock: new ManualInputClock { NowTicks = 1UL },
                diagnostics: message => {
                    lock (Log) {
                        Log.Add(item: message);
                    }
                },
                steam: steam(arg: m_listing),
                system: new LinuxGamepadSystem(timeProvider: TimeProvider.System),
                time: TimeProvider.System
            );
            Manager.Start();
        }

        public List<string> Log { get; } = [];

        public GamepadManager Manager { get; }

        public void Dispose() {
            Manager.Dispose();
            File.Delete(path: m_listing);
        }
        /// <summary>The state of the one pad with a name, at rest while there is none.</summary>
        public GamepadState State(string name, bool motionEnabled = false) {
            Manager.Drain(acceptMotion: _ => motionEnabled, buffer: m_drained);

            foreach (var drain in m_drained) {
                if (Manager.TryGetName(deviceId: drain.DeviceId, name: out var found) && (found == name)) {
                    return drain.Latest;
                }
            }

            return GamepadState.Neutral;
        }
        public Puck.Commands.InputDeviceId? Find(string name) {
            foreach (var id in Manager.ConnectedDevices()) {
                if (Manager.TryGetName(deviceId: id, name: out var found) && (found == name)) {
                    return id;
                }
            }

            return null;
        }
        public Task UntilAsync(Func<bool> condition, string what) => Laws.UntilAsync(condition: condition, what: $"{what}; log: {string.Join(separator: '\n', values: Log)}");
    }

    private static SteamInputEnvironment Launched(string listing) => Nodes.LaunchedBySteam(("SteamVirtualGamepadInfo", listing));
    private static string Listed(string controller) => $"[slot 7]\n{controller}\n";

    [Fact]
    public async Task The_installed_check_can_find_its_pad_by_name_and_drive_both_sticks() {
        Assert.SkipUnless(condition: UinputPad.IsAvailable, reason: "this kernel offers no /dev/uinput");
        using var machine = new Machine(listing: string.Empty, steam: static _ => Nodes.FromATerminal());
        using var pad = UinputPad.CreateCheckPad();

        await machine.UntilAsync(condition: () => (machine.Find(name: UinputPad.CheckName) is not null), what: "the named check pad");
        pad.Sticks(forward: 1, turn: 0);
        await machine.UntilAsync(condition: () => (machine.State(UinputPad.CheckName).LeftStick.Y > 0.95f), what: "forward");
        pad.Sticks(forward: 0, turn: 1);
        await machine.UntilAsync(condition: () => (machine.State(UinputPad.CheckName).RightStick.X > 0.95f), what: "look");
        pad.Sticks(forward: 0, turn: 0);
        await machine.UntilAsync(condition: () => (machine.State(UinputPad.CheckName).RightStick == Vector2.Zero), what: "release");
    }
    [Fact]
    public async Task Steams_pad_plays_rumbles_leaves_and_returns_as_itself() {
        Assert.SkipUnless(condition: UinputPad.IsAvailable, reason: "this kernel offers no /dev/uinput");

        using var machine = new Machine(listing: Listed(controller: Nodes.ListedDualSense), steam: Launched);
        var pad = new UinputPad(name: SteamPadName, product: 0x11FF, vendor: 0x28DE);

        await machine.UntilAsync(condition: () => (machine.Find(name: "PlayStation5") is not null), what: "the pad");

        var id = machine.Find(name: "PlayStation5")!.Value;

        pad.Send((EvdevCodes.TypeKey, EvdevCodes.ButtonSouth, 1), (EvdevCodes.TypeKey, EvdevCodes.ButtonNorth, 1), (EvdevCodes.TypeAbsolute, EvdevCodes.AxisX, 32767), (EvdevCodes.TypeAbsolute, EvdevCodes.AxisRightZ, 255), (EvdevCodes.TypeAbsolute, EvdevCodes.AxisHat0Y, -1));
        await machine.UntilAsync(condition: () => (machine.State(name: "PlayStation5").Buttons != GamepadButtons.None), what: "the press");

        var state = machine.State(name: "PlayStation5");

        Assert.Equal(expected: GamepadButtons.ButtonSouth | GamepadButtons.ButtonWest | GamepadButtons.DpadUp, actual: state.Buttons);
        Assert.Equal(expected: (Vector2.UnitX, 1f, 0f), actual: (state.LeftStick, state.RightTrigger, state.LeftTrigger));

        Assert.True(condition: machine.Manager.TryGetOutput(deviceId: id, output: out var output));
        Assert.True(condition: output.Rumble(effect: new RumbleEffect(DurationMilliseconds: 60u, HighFrequency: 0.5f, LowFrequency: 1f)));
        await machine.UntilAsync(
            condition: () => {
                lock (pad.Rumbles) {
                    return (pad.Plays is [1, 0]);
                }
            },
            what: "the rumble and its stop"
        );
        Assert.Equal(expected: (ushort.MaxValue, ((ushort)32767), ((ushort)60)), actual: pad.Rumbles[0]);

        pad.Dispose();
        await machine.UntilAsync(
            condition: () => {
                _ = machine.State(name: "PlayStation5");

                return (machine.Find(name: "PlayStation5") is null);
            },
            what: "the pad gone"
        );

        using var again = new UinputPad(name: SteamPadName, product: 0x11FF, vendor: 0x28DE);

        await machine.UntilAsync(condition: () => (machine.Find(name: "PlayStation5") == id), what: "the same pad back");
        Assert.Equal(expected: GamepadButtons.None, actual: machine.State(name: "PlayStation5").Buttons);
    }
    [Fact]
    public async Task An_Xbox_pad_plays_without_Steam() {
        Assert.SkipUnless(condition: UinputPad.IsAvailable, reason: "this kernel offers no /dev/uinput");

        using var machine = new Machine(listing: string.Empty, steam: static _ => Nodes.FromATerminal());
        using var pad = new UinputPad(name: "Microsoft X-Box 360 pad", product: 0x028E, vendor: 0x045E);

        await machine.UntilAsync(condition: () => (machine.Find(name: "XboxOne") is not null), what: "the pad");
        pad.Send((EvdevCodes.TypeKey, EvdevCodes.ButtonEast, 1));
        await machine.UntilAsync(condition: () => (machine.State(name: "XboxOne").Buttons == GamepadButtons.ButtonEast), what: "the press");
        pad.Send((EvdevCodes.TypeKey, EvdevCodes.ButtonEast, 0));
        await machine.UntilAsync(condition: () => (machine.State(name: "XboxOne").Buttons == GamepadButtons.None), what: "the release");
    }
    [Fact]
    public async Task The_Decks_controller_is_one_native_pad_under_the_kernels_own_driver() {
        Assert.SkipUnless(condition: UhidDevice.IsAvailable, reason: "this kernel offers no /dev/uhid");

        using var deck = new UhidDevice(descriptor: Nodes.DeckDescriptor, name: "Valve Software Steam Controller", product: 0x1205, vendor: 0x28DE);
        using var machine = new Machine(listing: string.Empty, steam: static _ => Nodes.FromATerminal());
        var packet = 0u;

        await machine.UntilAsync(
            condition: () => {
                deck.Send(report: DeckReports.State(buttons: 0x80UL | (0x200UL << 32), gyro: (0, 0, 16384), packet: ++packet).AsSpan(start: 1));

                return (machine.State(name: "SteamDeck").Buttons == (GamepadButtons.ButtonSouth | GamepadButtons.LeftUpperGrip));
            },
            what: "the held buttons"
        );
        Assert.Single(collection: machine.Manager.ConnectedDevices());
        Assert.Equal(expected: Vector3.Zero, actual: machine.State(name: "SteamDeck").Gyro);
        Assert.Equal(expected: float.DegreesToRadians(degrees: 1000f), actual: machine.State(motionEnabled: true, name: "SteamDeck").Gyro.Y, precision: 2);

        // The release reached the device through the kernel as SDL and hid-steam frame it: the command first, no report id.
        lock (deck.FeatureWrites) {
            Assert.Contains(collection: deck.FeatureWrites, filter: static report => HasCommand(command: 0x81, report: report));
            Assert.Contains(collection: deck.FeatureWrites, filter: static report => HasCommand(command: 0x87, report: report));
        }

        Assert.True(condition: machine.Manager.TryGetOutput(deviceId: machine.Manager.ConnectedDevices()[0], output: out var output));
        Assert.True(condition: output.Rumble(effect: new RumbleEffect(DurationMilliseconds: 50u, HighFrequency: 1f, LowFrequency: 1f)));
        await machine.UntilAsync(
            condition: () => {
                deck.Send(report: DeckReports.State(packet: ++packet).AsSpan(start: 1));

                lock (deck.FeatureWrites) {
                    return deck.FeatureWrites.Exists(match: static report => HasCommand(command: 0xEB, report: report));
                }
            },
            what: "the rumble"
        );
    }
    [Fact]
    public async Task Beside_Steam_the_Decks_controller_gives_motion_and_takes_two_writes() {
        Assert.SkipUnless(condition: (UhidDevice.IsAvailable && UinputPad.IsAvailable), reason: "this kernel offers no /dev/uhid or no /dev/uinput");

        using var deck = new UhidDevice(descriptor: Nodes.DeckDescriptor, name: "Valve Software Steam Controller", product: 0x1205, vendor: 0x28DE);
        using var pad = new UinputPad(name: SteamPadName, product: 0x11FF, vendor: 0x28DE);

        // Whatever hid-steam sends as it binds is the kernel's; what follows is the engine's.
        await Task.Delay(cancellationToken: Token, millisecondsDelay: 500);

        lock (deck.FeatureWrites) {
            deck.FeatureWrites.Clear();
        }

        var machine = new Machine(listing: Listed(controller: Nodes.ListedDeck), steam: Launched);
        var packet = 0u;

        await machine.UntilAsync(
            condition: () => {
                deck.Send(report: DeckReports.State(accelerometer: (0, 0, 0), packet: ++packet).AsSpan(start: 1));

                lock (deck.FeatureWrites) {
                    return deck.FeatureWrites.Exists(match: static report => HasCommand(command: 0x87, report: report));
                }
            },
            what: "the sensors asked for"
        );
        await machine.UntilAsync(
            condition: () => {
                deck.Send(report: DeckReports.State(buttons: 0xFFUL, gyro: (16384, 0, 0), packet: ++packet).AsSpan(start: 1));

                return (machine.State(motionEnabled: true, name: "SteamDeck").Accelerometer.Y > 0.9f);
            },
            what: "motion"
        );
        var gated = machine.State(name: "SteamDeck");

        Assert.Equal(expected: (GamepadButtons.None, Vector3.Zero, Vector3.Zero), actual: (gated.Buttons, gated.Accelerometer, gated.Gyro));
        Assert.True(condition: machine.Manager.TryGetOutput(deviceId: machine.Find(name: "SteamDeck")!.Value, output: out var output));
        Assert.True(condition: output.PlayTrackpadHaptic(effect: TrackpadHapticEffect.Pulse(offMicroseconds: 1, onMicroseconds: 1, repeat: 1, side: TrackpadSide.Both)));
        await machine.UntilAsync(
            condition: () => {
                lock (deck.FeatureWrites) {
                    return deck.FeatureWrites.Exists(match: static report => HasCommand(command: 0x8F, report: report));
                }
            },
            what: "the trackpad pulse"
        );

        byte[][] written;

        lock (deck.FeatureWrites) {
            written = [.. deck.FeatureWrites];
        }

        machine.Dispose();
        Assert.Empty(collection: deck.OutputWrites);
        Assert.All(action: static report => Assert.True(condition: SteamSharedWrites.Permits(report: WithReportId(report: report)), userMessage: Convert.ToHexString(inArray: report)), collection: written);
    }
    [Fact]
    public async Task Inotify_reports_a_new_node_and_nothing_in_between() {
        Assert.SkipUnless(condition: UinputPad.IsAvailable, reason: "this kernel offers no /dev/uinput");

        var system = new LinuxGamepadSystem(timeProvider: TimeProvider.System);

        Assert.True(condition: system.TakeChange());
        await Laws.UntilAsync(condition: () => !system.TakeChange(), what: "a quiet /dev");

        using var pad = new UinputPad(name: "Puck law pad", product: 0x0001, vendor: 0x1234);

        await Laws.UntilAsync(condition: system.TakeChange, what: "the new node");
        // The kernel creates the node for root alone; udev grants this seat's user a moment later (its uaccess ACL),
        // a permission change the watch reports as it does an arrival. A scan before the grant reads no access.
        await Laws.UntilAsync(
            condition: () => (system.Scan().Events.SingleOrDefault(predicate: static node => (node.Name == "Puck law pad"))?.Access == (NodeAccess.Read | NodeAccess.Write)),
            what: "udev's grant of the new node"
        );

        var node = system.Scan().Events.Single(predicate: static node => (node.Name == "Puck law pad"));

        Assert.True(condition: (node.IsGamepad && node.OffersRumble));
        Assert.Equal(expected: (((ushort)0x1234), ((ushort)0x0001)), actual: (node.VendorId, node.ProductId));
        Assert.Equal(expected: NodeAccess.Read | NodeAccess.Write, actual: node.Access);
    }

    // The kernel hands an unnumbered report to the driver with its zero id in front or without it, by path.
    private static byte[] WithReportId(byte[] report) => ((report[0] == 0) ? report : [0, .. report]);
    private static bool HasCommand(byte[] report, byte command) => (WithReportId(report: report)[1] == command);
}
