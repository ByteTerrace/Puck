using Puck.Input.Devices;
using Puck.Input.Hid;
using Puck.Platform.Linux.Gamepad;

namespace Puck.Platform.Linux.Tests;

/// <summary>One physical controller is one pad, on the path the one rule gives it.</summary>
public sealed class GamepadPathLawTests {
    private static LinuxGamepadPlan Plan(SteamInputEnvironment steam, string? listing, IEnumerable<LinuxHidNode> hid, IEnumerable<LinuxEventNode> events, IEnumerable<LinuxPowerNode>? power = null) => LinuxGamepadRule.Decide(
        listing: SteamPadListing.Parse(text: listing),
        scan: new LinuxGamepadScan(Events: [.. events], Hid: [.. hid], Power: [.. (power ?? [])]),
        steam: steam
    );
    private static string Describe(LinuxGamepadPlan plan) => string.Join(separator: " | ", values: plan.Native
        .Select(selector: static pad => $"native {pad.Node.Family} {pad.Scope}")
        .Concat(second: plan.Events.Select(selector: static pad => $"evdev {pad.Name}{(pad.MayWrite ? string.Empty : " no-writes")}{((pad.Motion is { } motion) ? $" motion:{motion.Scope}" : string.Empty)}"))
    );

    [Fact]
    public void Deck_alone_started_by_Steam_is_its_virtual_pad_with_the_Decks_own_motion() {
        var plan = Plan(events: [.. Nodes.DeckDesktop(), Nodes.SteamPad(slot: 0)], hid: [Nodes.Deck()], listing: Nodes.Listing(Nodes.ListedDeck), steam: Nodes.LaunchedBySteam());

        Assert.Equal(expected: "evdev SteamDeck motion:SteamShared", actual: Describe(plan: plan));
        Assert.Empty(collection: plan.Notices);
        Assert.Contains(collection: plan.Withheld, filter: static notice => ((notice.Controller == "SteamDeck") && notice.Reason.Contains(value: "passes it on")));
    }
    [Fact]
    public void An_active_Steam_mapping_prevents_a_second_reader_even_if_the_ignore_list_misses_it() {
        var plan = Plan(
            events: [Nodes.SteamPad(slot: 0), Nodes.SteamPad(slot: 1), Nodes.XboxWired(), Nodes.EightBitDo()],
            hid: [Nodes.Deck()],
            listing: Nodes.Listing(Nodes.ListedDeck, Nodes.ListedXbox),
            steam: Nodes.LaunchedBySteam(("SDL_GAMECONTROLLER_IGNORE_DEVICES", ""))
        );

        Assert.Equal(expected: "evdev SteamDeck motion:SteamShared | evdev XboxSeries | evdev 8BitDo Ultimate 2 Wireless", actual: Describe(plan: plan));
        Assert.True(condition: plan.Events[1].Node.IsSteamVirtualPad);
    }
    [Fact]
    public void A_cable_read_through_evdev_also_supersedes_a_native_Bluetooth_twin() {
        var plan = Plan(
            events: [Nodes.DualSensePad(transport: HidTransport.Usb)],
            hid: [Nodes.DualSenseHid(transport: HidTransport.Bluetooth), Nodes.DualSenseHid(access: NodeAccess.None, transport: HidTransport.Usb)],
            listing: null,
            steam: Nodes.FromATerminal()
        );

        Assert.Equal(expected: "evdev PlayStation5", actual: Describe(plan: plan));
    }
    [Fact]
    public void Deck_without_Steam_is_read_natively_and_whole() {
        // hid-steam's own gamepad node and the raw node are one controller.
        var plan = Plan(events: [.. Nodes.DeckDesktop(), Nodes.DeckKernelPad()], hid: [Nodes.Deck()], listing: null, steam: Nodes.FromATerminal());

        Assert.Equal(expected: "native SteamDeck All", actual: Describe(plan: plan));
        Assert.Empty(collection: plan.Notices);
    }
    [Fact]
    public void A_stale_listing_does_not_mean_that_Steam_is_running() =>
        Assert.Equal(expected: "native SteamDeck All", actual: Describe(plan: Plan(events: Nodes.DeckDesktop(), hid: [Nodes.Deck()], listing: Nodes.Listing(Nodes.ListedDeck), steam: Nodes.FromATerminal())));
    [Fact]
    public void Deck_from_a_terminal_beside_a_running_Steam_is_read_natively_with_the_two_shared_writes() {
        var plan = Plan(events: [.. Nodes.DeckDesktop(), Nodes.SteamPad(slot: 0)], hid: [Nodes.Deck()], listing: Nodes.Listing(Nodes.ListedDeck), steam: Nodes.FromATerminal());

        Assert.Equal(expected: "native SteamDeck SteamShared", actual: Describe(plan: plan));
        Assert.Contains(collection: plan.Notices, filter: static notice => notice.Reason.Contains(value: "Steam is managing it"));
        // Even when Steam's file cannot be read.
        Assert.Equal(expected: "native SteamDeck SteamShared", actual: Describe(plan: Plan(events: [Nodes.SteamPad(slot: 0)], hid: [Nodes.Deck()], listing: null, steam: Nodes.FromATerminal())));
    }
    [Fact]
    public void Docked_Deck_with_an_external_pad_is_two_pads() {
        LinuxEventNode[] events = [.. Nodes.DeckDesktop(), Nodes.SteamPad(slot: 0), Nodes.SteamPad(slot: 1), Nodes.DualSensePad(transport: HidTransport.Bluetooth), .. Nodes.DualSenseExtras(transport: HidTransport.Bluetooth)];
        LinuxHidNode[] hid = [Nodes.Deck(), Nodes.DualSenseHid(transport: HidTransport.Bluetooth)];

        Assert.Equal(
            expected: "evdev PlayStation5 | evdev SteamDeck motion:SteamShared",
            actual: Describe(plan: Plan(events: events, hid: hid, listing: Nodes.Listing(Nodes.ListedDualSense, Nodes.ListedDeck), steam: Nodes.LaunchedBySteam()))
        );
        Assert.Equal(expected: "native SteamDeck All | native PlayStation5 All", actual: Describe(plan: Plan(events: events[..2].Concat(second: events[4..]), hid: hid, listing: null, steam: Nodes.FromATerminal())));
    }
    [Fact]
    public void A_controller_Steam_does_not_support_is_read_directly_beside_Steams_pads() {
        var plan = Plan(
            events: [Nodes.SteamPad(slot: 0), Nodes.EightBitDo()],
            hid: [Nodes.Deck()],
            listing: Nodes.Listing(Nodes.ListedDeck),
            steam: Nodes.LaunchedBySteam(("SDL_GAMECONTROLLER_IGNORE_DEVICES", "0x28de/0x1205"))
        );

        Assert.Equal(expected: "evdev SteamDeck motion:SteamShared | evdev 8BitDo Ultimate 2 Wireless", actual: Describe(plan: plan));
    }
    [Fact]
    public void Two_external_pads_are_two_pads_and_keep_their_identities_on_their_ports() {
        var plan = Plan(events: [Nodes.XboxWired(port: 1), Nodes.XboxWired(port: 2)], hid: [], listing: null, steam: Nodes.FromATerminal());

        Assert.Equal(expected: "evdev XboxSeries | evdev XboxSeries", actual: Describe(plan: plan));
        Assert.NotEqual(expected: plan.Events[0].IdentityKey, actual: plan.Events[1].IdentityKey);
        Assert.Equal(expected: plan.Events[1].IdentityKey, actual: Plan(events: [(Nodes.XboxWired(port: 2) with { Path = "/dev/input/event99" })], hid: [], listing: null, steam: Nodes.FromATerminal()).Events[0].IdentityKey);
    }
    [Fact]
    public void Two_identical_pads_Steam_names_twice_are_two_pads() {
        var plan = Plan(
            events: [Nodes.SteamPad(slot: 0), Nodes.SteamPad(slot: 1)],
            hid: [],
            listing: Nodes.Listing(Nodes.ListedDualSense, Nodes.ListedDualSense.Replace(newValue: "0000000004", oldValue: "0000000001")),
            steam: Nodes.LaunchedBySteam()
        );

        Assert.Equal(expected: 2, actual: plan.Events.Select(selector: static pad => pad.IdentityKey).Distinct().Count());
    }
    [Fact]
    public void The_same_pad_on_a_cable_and_on_Bluetooth_is_the_one_on_the_cable() {
        // Through the kernel: neither raw node may be opened.
        var plan = Plan(
            events: [Nodes.DualSensePad(transport: HidTransport.Bluetooth), Nodes.DualSensePad(transport: HidTransport.Usb)],
            hid: [Nodes.DualSenseHid(access: NodeAccess.None, transport: HidTransport.Bluetooth), Nodes.DualSenseHid(access: NodeAccess.None, transport: HidTransport.Usb)],
            listing: null,
            steam: Nodes.FromATerminal()
        );

        Assert.Equal(expected: HidTransport.Usb, actual: Assert.Single(collection: plan.Events).Node.Transport);
        // Natively both are opened, under one identity, and the manager holds the Bluetooth one back while the other streams.
        var native = Plan(events: [], hid: [Nodes.DualSenseHid(transport: HidTransport.Bluetooth), Nodes.DualSenseHid(transport: HidTransport.Usb)], listing: null, steam: Nodes.FromATerminal());

        Assert.Equal(expected: native.Native[0].IdentityKey, actual: native.Native[1].IdentityKey);
    }
    [Fact]
    public void Steam_Input_off_for_the_game_reads_every_controller_directly_and_whole() {
        const string Off = "\"UserLocalConfigStore\" { \"apps\" { \"3996473244\" { \"UseSteamControllerConfig\" \"0\" } } }";
        // Steam leaves its variables, its pads and its file exactly as they were.
        var plan = Plan(
            events: [Nodes.SteamPad(slot: 0), Nodes.SteamPad(slot: 1), Nodes.XboxWired()],
            hid: [Nodes.Deck(), Nodes.DualSenseHid(transport: HidTransport.Usb)],
            listing: Nodes.Listing(Nodes.ListedDeck, Nodes.ListedDualSense),
            steam: Nodes.LaunchedBySteam().TurnedOffBy(settings: Off)
        );

        Assert.Equal(expected: "native SteamDeck All | native PlayStation5 All | evdev XboxSeries", actual: Describe(plan: plan));
    }
    [Fact]
    public void Launch_options_that_clear_Steams_variables_read_the_controller_directly() => Assert.Equal(
        expected: "native SteamDeck All",
        actual: Describe(plan: Plan(
            events: [Nodes.SteamPad(slot: 0)],
            hid: [Nodes.Deck()],
            listing: Nodes.Listing(Nodes.ListedDeck),
            steam: Nodes.LaunchedBySteam(("SDL_GAMECONTROLLER_ALLOW_STEAM_VIRTUAL_GAMEPAD", "0"), ("SDL_GAMECONTROLLER_IGNORE_DEVICES", ""))
        ))
    );
    [Fact]
    public void A_controller_Steam_withholds_before_making_its_pad_says_so() {
        var plan = Plan(events: [Nodes.SteamPad(slot: 0), Nodes.XboxWired()], hid: [Nodes.Deck()], listing: Nodes.Listing(Nodes.ListedDeck), steam: Nodes.LaunchedBySteam());

        Assert.Equal(expected: "evdev SteamDeck motion:SteamShared", actual: Describe(plan: plan));
        Assert.Contains(collection: plan.Notices, filter: static notice => ((notice.Controller == "XboxSeries") && notice.Reason.Contains(value: "press a button")));
    }
    [Fact]
    public void A_virtual_pad_Steam_no_longer_feeds_is_nothing() {
        // After a reconnect Steam made pad 0 and left pad 1 in place, listing only the live one.
        var plan = Plan(events: [Nodes.SteamPad(slot: 1), Nodes.SteamPad(slot: 0)], hid: [Nodes.Deck()], listing: Nodes.Listing(Nodes.ListedDeck), steam: Nodes.LaunchedBySteam());

        Assert.Equal(expected: 0, actual: Assert.Single(collection: plan.Events).Node.SteamSlot);
    }
    [Fact]
    public void Virtual_pads_still_play_when_Steam_gives_no_file() {
        var plan = Plan(events: [Nodes.SteamPad(slot: 0)], hid: [], listing: null, steam: Nodes.LaunchedBySteam(("SteamVirtualGamepadInfo", "")));

        Assert.Equal(expected: GamepadType.XboxOne, actual: Assert.Single(collection: plan.Events).Family);
    }
    [Fact]
    public void A_pad_Steam_manages_outside_a_game_is_read_without_a_write() {
        LinuxEventNode[] events = [Nodes.SteamPad(slot: 0), Nodes.SteamPad(slot: 1), Nodes.SteamPad(slot: 2), Nodes.DualSensePad(transport: HidTransport.Usb), Nodes.SwitchProPad(), Nodes.XboxWired(port: 3)];
        var plan = Plan(
            events: events,
            hid: [Nodes.DualSenseHid(transport: HidTransport.Usb), Nodes.SwitchProHid()],
            listing: Nodes.Listing(Nodes.ListedDualSense, Nodes.ListedSwitchPro, Nodes.ListedXbox),
            steam: Nodes.FromATerminal()
        );

        // A Switch Pro answers no reader before a handshake, so the kernel's driver, which has done it, carries it.
        Assert.Equal(expected: "native PlayStation5 None | evdev SwitchPro no-writes | evdev XboxSeries no-writes", actual: Describe(plan: plan));
        Assert.Equal(expected: 3, actual: plan.Notices.Count);
    }
    [Fact]
    public void A_receivers_slots_are_controllers_of_their_own_and_speak_once() {
        LinuxHidNode[] slots = [Nodes.TritonSlot(slot: 1), Nodes.TritonSlot(slot: 2), Nodes.TritonSlot(slot: 3), Nodes.TritonSlot(slot: 4)];
        var free = Plan(events: [], hid: slots, listing: null, steam: Nodes.FromATerminal());

        Assert.Equal(expected: 4, actual: free.Native.Select(selector: static pad => pad.IdentityKey).Distinct().Count());
        Assert.All(action: static pad => Assert.Equal(expected: HidWriteScope.All, actual: pad.Scope), collection: free.Native);
        Assert.Contains(expectedSubstring: "press a button", actualString: Assert.Single(collection: Plan(events: [], hid: slots, listing: null, steam: Nodes.LaunchedBySteam()).Notices).Reason);
        // Steam can list the controller by the product id it has on a cable.
        Assert.All(
            action: static pad => Assert.Equal(expected: HidWriteScope.None, actual: pad.Scope),
            collection: Plan(events: [Nodes.SteamPad(slot: 0)], hid: slots, listing: Nodes.Listing(Nodes.ListedDeck.Replace(newValue: "0x1302", oldValue: "0x1205")), steam: Nodes.FromATerminal()).Native
        );
    }
    [Fact]
    public void A_raw_node_nobody_granted_falls_back_to_the_kernels_driver_and_says_what_is_missing() {
        var plan = Plan(events: [Nodes.DualSensePad(transport: HidTransport.Usb)], hid: [Nodes.DualSenseHid(access: NodeAccess.None, transport: HidTransport.Usb)], listing: null, steam: Nodes.FromATerminal());

        Assert.Equal(expected: "evdev PlayStation5", actual: Describe(plan: plan));
        Assert.Contains(expectedSubstring: "udev rules", actualString: Assert.Single(collection: plan.Notices).Reason);
    }
    [Fact]
    public void Every_controller_that_does_not_work_fully_has_its_reason() {
        static string Reason(LinuxGamepadPlan plan) => Assert.Single(collection: plan.Notices).Reason;

        Assert.Contains(expectedSubstring: "is not read: this user may not open it", actualString: Reason(plan: Plan(events: [Nodes.XboxWired(access: NodeAccess.None)], hid: [], listing: null, steam: Nodes.FromATerminal())));
        Assert.Contains(expectedSubstring: "no rumble", actualString: Reason(plan: Plan(events: [Nodes.XboxWired(access: NodeAccess.Read)], hid: [], listing: null, steam: Nodes.FromATerminal())));
        Assert.Contains(expectedSubstring: "no rumble", actualString: Reason(plan: Plan(events: [Nodes.SteamPad(access: NodeAccess.Read, slot: 0)], hid: [Nodes.Deck()], listing: Nodes.Listing(Nodes.ListedDeck), steam: Nodes.LaunchedBySteam())));
        Assert.Contains(expectedSubstring: "no gyro", actualString: Reason(plan: Plan(events: [Nodes.SteamPad(slot: 0)], hid: [Nodes.Deck(access: NodeAccess.None)], listing: Nodes.Listing(Nodes.ListedDeck), steam: Nodes.LaunchedBySteam())));
        Assert.Contains(expectedSubstring: "no trackpad haptics", actualString: Reason(plan: Plan(events: [Nodes.SteamPad(slot: 0)], hid: [Nodes.Deck(access: NodeAccess.Read)], listing: Nodes.Listing(Nodes.ListedDeck), steam: Nodes.LaunchedBySteam())));
        Assert.Contains(expectedSubstring: "numbers its buttons", actualString: Reason(plan: Plan(events: [Nodes.FlightStick()], hid: [], listing: null, steam: Nodes.FromATerminal())));
        Assert.Contains(expectedSubstring: "not write it", actualString: Reason(plan: Plan(events: [], hid: [Nodes.DualSenseHid(access: NodeAccess.Read, transport: HidTransport.Usb)], listing: null, steam: Nodes.FromATerminal())));
    }
    [Fact]
    public void Nodes_that_only_share_a_controllers_identity_are_not_pads() =>
        Assert.Empty(collection: Plan(events: [.. Nodes.DeckDesktop(), .. Nodes.DualSenseExtras(transport: HidTransport.Bluetooth)], hid: [], listing: null, steam: Nodes.FromATerminal()).Events);
    [Fact]
    public void A_battery_belongs_to_the_controller_it_hangs_under_also_behind_Steams_pad() {
        var battery = new LinuxPowerNode(Device: LinuxDeviceKey.FromSysfsPath(sysfsPath: "/sys/devices/virtual/misc/uhid/0005:054C:0CE6.0010/power_supply/ps-controller-battery-02:00:00:00:00:01"), Path: "/battery");
        var plan = Plan(
            events: [Nodes.SteamPad(slot: 0), Nodes.SteamPad(slot: 1), Nodes.DualSensePad(transport: HidTransport.Bluetooth)],
            hid: [Nodes.Deck()],
            listing: Nodes.Listing(Nodes.ListedDualSense, Nodes.ListedDeck),
            power: [battery],
            steam: Nodes.LaunchedBySteam()
        );

        Assert.Equal(expected: ["/battery", null], actual: plan.Events.Select(selector: static pad => pad.Battery));
    }
    [InlineData("/sys/devices/pci0000:00/0000:00:08.1/0000:04:00.4/usb3/3-3/3-3:1.2/0003:28DE:1205.0003/hidraw/hidraw3", "/sys/devices/pci0000:00/0000:00:08.1/0000:04:00.4/usb3/3-3/3-3:1.2", 2)]
    [InlineData("/sys/devices/pci0000:00/0000:00:08.1/0000:04:00.3/usb1/1-1/1-1.4/1-1.4:1.0/input/input20/event20", "/sys/devices/pci0000:00/0000:00:08.1/0000:04:00.3/usb1/1-1/1-1.4/1-1.4:1.0", 0)]
    [InlineData("/sys/devices/virtual/misc/uhid/0005:054C:0CE6.0010/input/input58", "/sys/devices/virtual/misc/uhid/0005:054C:0CE6.0010", -1)]
    // The Bluetooth adapter is a USB device itself, and carries every Bluetooth controller.
    [InlineData("/sys/devices/pci0000:00/0000:00:14.0/usb1/1-10/1-10:1.0/bluetooth/hci0/hci0:256/0005:045E:0B13.0004/input/input33", "/sys/devices/pci0000:00/0000:00:14.0/usb1/1-10/1-10:1.0/bluetooth/hci0/hci0:256/0005:045E:0B13.0004", -1)]
    [InlineData("/sys/devices/virtual/misc/uhid/0003:28DE:1205.0002/hidraw/hidraw0", "/sys/devices/virtual/misc/uhid/0003:28DE:1205", -1)]
    // Virtual pads share nothing but the directory.
    [InlineData("/sys/devices/virtual/input/input29", "/sys/devices/virtual/input/input29", -1)]
    [Theory]
    public void Every_node_of_a_controller_agrees_on_its_place(string path, string expected, int usbInterface) {
        var key = LinuxDeviceKey.FromSysfsPath(sysfsPath: path);

        Assert.Equal(expected: expected, actual: key.Path);
        Assert.Equal(expected: usbInterface, actual: key.Interface);
    }
}
