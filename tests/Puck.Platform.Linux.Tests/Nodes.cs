using Puck.Input.Hid;
using Puck.Platform.Linux.Gamepad;
using Puck.Platform.Linux.Interop;

namespace Puck.Platform.Linux.Tests;

/// <summary>Controller nodes as real machines report them. The names, identities, sysfs paths and capability bitmaps of the
/// Deck, Steam's virtual pad, the DualSense, the Switch Pro and the 8BitDo are as SteamOS 3.8.28 listed them on a Deck OLED,
/// with made-up serial numbers, addresses and handles; the wired and Bluetooth Xbox pads follow the kernel's <c>xpad</c> and
/// <c>hid-generic</c> drivers.</summary>
internal static class Nodes {
    public const string DeckHidPath = "/dev/hidraw3";
    public const string DeckUnique = "1234567890ABCDE";

    private const NodeAccess Full = (NodeAccess.Read | NodeAccess.Write);

    /// <summary>The report descriptor of the Deck's controller interface (InputPlumber, from a Deck).</summary>
    public static ReadOnlySpan<byte> DeckDescriptor => [
        0x06, 0xff, 0xff, 0x09, 0x01, 0xa1, 0x01, 0x09, 0x02, 0x09, 0x03, 0x15, 0x00, 0x26, 0xff, 0x00, 0x75, 0x08, 0x95,
        0x40, 0x81, 0x02, 0x09, 0x06, 0x09, 0x07, 0x15, 0x00, 0x26, 0xff, 0x00, 0x75, 0x08, 0x95, 0x40, 0xb1, 0x02, 0xc0,
    ];

    public static LinuxHidNode Deck(NodeAccess access = Full, string path = DeckHidPath, string interfaceSuffix = "0003:28DE:1205.0003") => new(
        Access: access,
        Collections: HidReportDescriptor.ParseTopLevelCollections(descriptor: DeckDescriptor, numberedReports: out var numbered),
        Device: LinuxDeviceKey.FromSysfsPath(sysfsPath: $"/sys/devices/pci0000:00/0000:00:08.1/0000:04:00.4/usb3/3-3/3-3:1.2/{interfaceSuffix}/hidraw/hidraw3"),
        Name: "Valve Software Steam Controller",
        NumberedReports: numbered,
        Path: path,
        Physical: "usb-0000:04:00.4-3/input2",
        ProductId: 0x1205,
        Transport: HidTransport.Usb,
        Unique: DeckUnique,
        VendorId: 0x28DE
    );
    /// <summary>The Deck's keyboard and mouse emulation, which carries its identity and no controller.</summary>
    public static IEnumerable<LinuxEventNode> DeckDesktop() => [
        Event(abs: "0", bus: HidTransport.Usb, ff: false, key: "30000 0 0 0 0", name: "Valve Software Steam Controller", path: "/dev/input/event4", phys: "usb-0000:04:00.4-3/input0", product: 0x1205, sysfs: "/sys/devices/pci0000:00/0000:00:08.1/0000:04:00.4/usb3/3-3/3-3:1.0/0003:28DE:1205.0001/input/input7", unique: DeckUnique, vendor: 0x28DE),
        Event(abs: "0", bus: HidTransport.Usb, ff: false, key: "e080ffdf01cfffff fffffffffffffffe", name: "Valve Software Steam Controller", path: "/dev/input/event5", phys: "usb-0000:04:00.4-3/input1", product: 0x1205, sysfs: "/sys/devices/pci0000:00/0000:00:08.1/0000:04:00.4/usb3/3-3/3-3:1.1/0003:28DE:1205.0002/input/input8", unique: DeckUnique, vendor: 0x28DE),
    ];
    /// <summary>The gamepad <c>hid-steam</c> shows while no program has the Deck's <c>hidraw</c> node open (Linux).</summary>
    public static LinuxEventNode DeckKernelPad(NodeAccess access = Full) => Event(
        abs: "3f001b", access: access, bus: HidTransport.Usb, ff: true, key: "ff00000000 0 0 0 7fdb004600000000 0 0 0 0", name: "Steam Deck", path: "/dev/input/event14", phys: "usb-0000:04:00.4-3/input2", product: 0x1205,
        sysfs: "/sys/devices/pci0000:00/0000:00:08.1/0000:04:00.4/usb3/3-3/3-3:1.2/0003:28DE:1205.0004/input/input20", unique: DeckUnique, vendor: 0x28DE
    );
    public static LinuxEventNode SteamPad(int slot, NodeAccess access = Full, string? path = null) => Event(
        abs: "3003f", access: access, bus: HidTransport.Usb, ff: true, key: "7cdb000000000000 0 0 0 0", name: $"Microsoft X-Box 360 pad {slot}", path: (path ?? $"/dev/input/event{(10 + slot)}"), phys: string.Empty, product: 0x11FF,
        sysfs: $"/sys/devices/virtual/input/input{(29 + slot)}", unique: string.Empty, vendor: 0x28DE
    );
    public static LinuxEventNode XboxWired(int port = 1, ushort product = 0x0B12, NodeAccess access = Full) => Event(
        abs: "3003f", access: access, bus: HidTransport.Usb, ff: true, key: "7cdb000000000000 0 8000000000 0 0", name: "Microsoft Xbox Series S|X Controller", path: $"/dev/input/event{(40 + port)}", phys: $"usb-0000:04:00.3-{port}/input0", product: product,
        sysfs: $"/sys/devices/pci0000:00/0000:00:08.1/0000:04:00.3/usb1/1-{port}/1-{port}:1.0/input/input{(70 + port)}", unique: string.Empty, vendor: 0x045E
    );
    public static LinuxEventNode XboxBluetooth(string unique = "44:16:22:aa:bb:cc") => Event(
        abs: "30627", bus: HidTransport.Bluetooth, ff: true, key: "7fff000000000000 0 8000000000 0 0", name: "Xbox Wireless Controller", path: "/dev/input/event50", phys: "02:00:00:00:00:0f", product: 0x0B13,
        sysfs: "/sys/devices/virtual/misc/uhid/0005:045E:0B13.0021/input/input80", unique: unique, vendor: 0x045E
    );
    public const string DualSenseUnique = "02:00:00:00:00:01";
    public static LinuxEventNode DualSensePad(HidTransport transport, NodeAccess access = Full, string unique = DualSenseUnique) => Event(
        abs: "3003f", access: access, bus: transport, ff: true, key: "7fdb000000000000 0 0 0 0", name: "DualSense Wireless Controller", path: ((transport == HidTransport.Usb) ? "/dev/input/event30" : "/dev/input/event20"), phys: string.Empty, product: 0x0CE6,
        sysfs: $"{DualSenseSysfs(transport: transport)}/input/input58", unique: unique, vendor: 0x054C
    );
    /// <summary>The motion sensors and touchpad of a DualSense, which are nodes of their own.</summary>
    public static IEnumerable<LinuxEventNode> DualSenseExtras(HidTransport transport) => [
        Event(abs: "3f", bus: transport, ff: false, key: "0", name: "DualSense Wireless Controller Motion Sensors", path: "/dev/input/event21", phys: string.Empty, product: 0x0CE6, sysfs: $"{DualSenseSysfs(transport: transport)}/input/input59", unique: DualSenseUnique, vendor: 0x054C),
        Event(abs: "260800000000003", bus: transport, ff: false, key: "2420 10000 0 0 0 0", name: "DualSense Wireless Controller Touchpad", path: "/dev/input/event22", phys: string.Empty, product: 0x0CE6, sysfs: $"{DualSenseSysfs(transport: transport)}/input/input60", unique: DualSenseUnique, vendor: 0x054C),
    ];
    public static LinuxHidNode DualSenseHid(HidTransport transport, NodeAccess access = Full, string unique = DualSenseUnique) => Hid(
        access: access, name: "DualSense Wireless Controller", path: ((transport == HidTransport.Usb) ? "/dev/hidraw6" : "/dev/hidraw5"), product: 0x0CE6, sysfs: $"{DualSenseSysfs(transport: transport)}/hidraw/hidraw5", transport: transport, unique: unique, vendor: 0x054C
    );
    public static LinuxEventNode SwitchProPad(NodeAccess access = Full) => Event(
        abs: "3001b", access: access, bus: HidTransport.Usb, ff: true, key: "7ffb000000000000 0 0 0 0", name: "Nintendo Co., Ltd. Pro Controller", path: "/dev/input/event27", phys: "usb-0000:04:00.3-1/input0", product: 0x2009, sysfs: $"{SwitchSysfs}/input/input64", unique: "02:00:00:00:00:02", vendor: 0x057E
    );
    public static LinuxHidNode SwitchProHid(NodeAccess access = Full) => Hid(
        access: access, name: "Nintendo Co., Ltd. Pro Controller", path: "/dev/hidraw7", product: 0x2009, sysfs: $"{SwitchSysfs}/hidraw/hidraw7", transport: HidTransport.Usb, unique: "02:00:00:00:00:02", vendor: 0x057E
    );
    public static LinuxEventNode EightBitDo() => Event(
        abs: "30627", bus: HidTransport.Bluetooth, ff: false, key: "ff 0 0 0 0 0 0 ffff000000000000 0 0 0 0", name: "8BitDo Ultimate 2 Wireless", path: "/dev/input/event24", phys: "02:00:00:00:00:0f", product: 0x6012, sysfs: "/sys/devices/virtual/misc/uhid/0005:2DC8:6012.0011/input/input62", unique: "02:00:00:00:00:03", vendor: 0x2DC8
    );
    /// <summary>A slot of the Triton's puck receiver: one USB interface each.</summary>
    public static LinuxHidNode TritonSlot(int slot) => new(
        Access: Full,
        Collections: [new HidCollectionCaps(FeatureReportByteLength: 64, InputReportByteLength: 54, InputReportIds: default, OutputReportByteLength: 64, Usage: 1, UsagePage: 0xFF00)],
        Device: LinuxDeviceKey.FromSysfsPath(sysfsPath: $"/sys/devices/pci0000:00/0000:00:08.1/0000:04:00.3/usb1/1-5/1-5:1.{slot}/0003:28DE:1304.004{slot}/hidraw/hidraw{(20 + slot)}"),
        Name: "Valve Software Steam Controller Puck",
        NumberedReports: true,
        Path: $"/dev/hidraw{(20 + slot)}",
        Physical: $"usb-0000:04:00.3-5/input{slot}",
        ProductId: 0x1304,
        Transport: HidTransport.Usb,
        Unique: "FXA000000000",
        VendorId: 0x28DE
    );
    public static LinuxEventNode FlightStick() => Event(
        abs: "20f", bus: HidTransport.Usb, ff: false, key: "fff00000000 0 0 0 0", name: "Some Flight Stick", path: "/dev/input/event60", phys: "usb-0000:04:00.3-4/input0", product: 0x0001, sysfs: "/sys/devices/pci0000:00/0000:00:08.1/0000:04:00.3/usb1/1-4/1-4:1.0/0003:1234:0001.0030/input/input90", unique: string.Empty, vendor: 0x1234
    );
    /// <summary>Steam's file for a list of controllers, slot 0 first.</summary>
    public static string Listing(params ReadOnlySpan<string> sections) {
        var text = new System.Text.StringBuilder();

        for (var slot = 0; (slot < sections.Length); ++slot) {
            _ = text.Append(value: $"[slot {slot}]\n{sections[slot]}\n");
        }

        return text.ToString();
    }
    public const string ListedDeck = "name=#SettingsController_SteamController\nVID=0x28de\nPID=0x1205\nhandle=0x000000ff00000001\ntype=steam";
    public const string ListedDualSense = "name=DualSense Wireless Controller\nVID=0x054c\nPID=0x0ce6\nhandle=0x000d020000000001\ntype=ps5";
    public const string ListedSwitchPro = "name=Nintendo Switch Pro Controller\nVID=0x057e\nPID=0x2009\nhandle=0x0002020000000002\ntype=switchpro";
    public const string ListedEightBitDo = "name=8Bitdo Ultimate 2 Wireless Controller\nVID=0x2dc8\nPID=0x6012\nhandle=0x0001020000000003\ntype=unknown";
    public const string ListedXbox = "name=Xbox Series X Controller\nVID=0x045e\nPID=0x0b12\nhandle=0x1045e0b120000000\ntype=xboxone";

    /// <summary>What Steam set for a game it started on a Deck (SteamOS 3.8; its list names 793 controllers, plugged in or
    /// not, and is the same with Steam Input turned off).</summary>
    public static SteamInputEnvironment LaunchedBySteam(params ReadOnlySpan<(string Name, string? Value)> changes) {
        var variables = new Dictionary<string, string?> {
            ["HOME"] = "/home/deck",
            ["SDL_GAMECONTROLLER_ALLOW_STEAM_VIRTUAL_GAMEPAD"] = "1",
            ["SDL_GAMECONTROLLER_IGNORE_DEVICES"] = "0x2808/0x1015,0x28de/0x1205,0x28de/0x1302,0x28de/0x1304,0x045e/0x028e,0x045e/0x0b12,0x045e/0x0b13,0x054c/0x0ce6,0x054c/0x0df2,0x057e/0x2009,0x2dc8/0x6012,0x28DE/0x11E0",
            ["SteamAppId"] = "3996473244",
            ["SteamGameId"] = "17164721882352582656",
            ["SteamVirtualGamepadInfo"] = FakeLinux.ListingPath,
        };

        foreach (var (name, value) in changes) {
            variables[name] = value;
        }

        return Environment(variables: variables);
    }
    public static SteamInputEnvironment FromATerminal() => Environment(variables: new Dictionary<string, string?> { ["HOME"] = "/home/deck" });
    public static SteamInputEnvironment Environment(IReadOnlyDictionary<string, string?> variables, Func<string, string?>? file = null) => SteamInputEnvironment.Read(
        file: (file ?? (static _ => null)),
        variable: name => variables.GetValueOrDefault(key: name)
    );

    /// <summary>The ranges the drivers behind these nodes report, each axis at its resting value.</summary>
    public static IEnumerable<(ushort Axis, EvdevAxis Info)> AxisRanges(LinuxEventNode node) {
        var isBluetoothHid = node.Axes.Contains(code: EvdevCodes.AxisGas);
        var isSony = (node.VendorId == 0x054C);

        for (ushort axis = 0; (axis < EvdevCodes.AxisCount); ++axis) {
            if (!node.Axes.Contains(code: axis)) {
                continue;
            }

            yield return (axis, (axis switch {
                EvdevCodes.AxisHat0X or EvdevCodes.AxisHat0Y when (node.ProductId != 0x1205) => new EvdevAxis(Flat: 0, Fuzz: 0, Maximum: 1, Minimum: -1, Resolution: 0, Value: 0),
                EvdevCodes.AxisHat1X or EvdevCodes.AxisHat1Y when (node.ProductId != 0x1205) => new EvdevAxis(Flat: 0, Fuzz: 0, Maximum: 32767, Minimum: 0, Resolution: 0, Value: 0),
                EvdevCodes.AxisGas or EvdevCodes.AxisBrake => new EvdevAxis(Flat: 0, Fuzz: 0, Maximum: 1023, Minimum: 0, Resolution: 0, Value: 0),
                // A pad on the generic HID driver has reported nothing yet, so every axis still holds zero.
                _ when isBluetoothHid => new EvdevAxis(Flat: 4095, Fuzz: 255, Maximum: 65535, Minimum: 0, Resolution: 0, Value: 0),
                EvdevCodes.AxisZ or EvdevCodes.AxisRightZ => new EvdevAxis(Flat: 0, Fuzz: 0, Maximum: ((node.VendorId == 0x045E) ? 1023 : 255), Minimum: 0, Resolution: 0, Value: 0),
                EvdevCodes.AxisHat2X or EvdevCodes.AxisHat2Y => new EvdevAxis(Flat: 0, Fuzz: 0, Maximum: 32767, Minimum: 0, Resolution: 5461, Value: 0),
                _ when isSony => new EvdevAxis(Flat: 0, Fuzz: 0, Maximum: 255, Minimum: 0, Resolution: 0, Value: 128),
                _ => new EvdevAxis(Flat: 128, Fuzz: 16, Maximum: 32767, Minimum: -32768, Resolution: 0, Value: 0),
            }));
        }
    }

    private const string SwitchSysfs = "/sys/devices/pci0000:00/0000:00:08.1/0000:04:00.3/usb1/1-1/1-1:1.0/0003:057E:2009.0012";

    private static string DualSenseSysfs(HidTransport transport) => ((transport == HidTransport.Usb)
        ? "/sys/devices/pci0000:00/0000:00:08.1/0000:04:00.3/usb1/1-2/1-2:1.3/0003:054C:0CE6.0015"
        : "/sys/devices/virtual/misc/uhid/0005:054C:0CE6.0010"
    );
    private static LinuxHidNode Hid(string path, string sysfs, HidTransport transport, ushort vendor, ushort product, string name, string unique, NodeAccess access) => new(
        Access: access,
        Collections: [new HidCollectionCaps(FeatureReportByteLength: 64, InputReportByteLength: ((transport == HidTransport.Usb) ? 64 : 78), InputReportIds: default, OutputReportByteLength: 48, Usage: 5, UsagePage: 1)],
        Device: LinuxDeviceKey.FromSysfsPath(sysfsPath: sysfs),
        Name: name,
        NumberedReports: true,
        Path: path,
        Physical: string.Empty,
        ProductId: product,
        Transport: transport,
        Unique: unique,
        VendorId: vendor
    );
    private static LinuxEventNode Event(string path, string sysfs, HidTransport bus, ushort vendor, ushort product, string name, string unique, string phys, string key, string abs, bool ff, NodeAccess access = Full) => new(
        Access: access,
        Axes: EvdevCodeSet.Parse(text: abs),
        Device: LinuxDeviceKey.FromSysfsPath(sysfsPath: sysfs),
        Keys: EvdevCodeSet.Parse(text: key),
        Name: name,
        OffersRumble: ff,
        Path: path,
        Physical: phys,
        ProductId: product,
        Transport: bus,
        Unique: unique,
        VendorId: vendor
    );
}
