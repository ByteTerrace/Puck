using System.Text.RegularExpressions;
using Puck.Input.Devices;
using Puck.Input.Hid;

namespace Puck.Platform.Linux.Gamepad;

/// <summary>What this process may do with a device node.</summary>
[Flags]
internal enum NodeAccess {
    /// <summary>Nothing: the node's permissions name someone else.</summary>
    None = 0,
    /// <summary>Read it.</summary>
    Read = 1,
    /// <summary>Write it.</summary>
    Write = 2,
}
/// <summary>A <c>/dev/hidrawN</c> node.</summary>
/// <param name="Path">The node.</param>
/// <param name="Device">Where the node hangs in the device tree.</param>
/// <param name="VendorId">The vendor id.</param>
/// <param name="ProductId">The product id.</param>
/// <param name="Transport">How the device is connected.</param>
/// <param name="Name">The kernel's name for the device.</param>
/// <param name="Unique">The device's own serial number or address, or empty.</param>
/// <param name="Physical">The port the device hangs on, or empty.</param>
/// <param name="Collections">The node's top-level collections.</param>
/// <param name="NumberedReports">Whether its reports carry report ids.</param>
/// <param name="Access">What this process may do with it.</param>
internal sealed record LinuxHidNode(
    string Path,
    LinuxDeviceKey Device,
    ushort VendorId,
    ushort ProductId,
    HidTransport Transport,
    string Name,
    string Unique,
    string Physical,
    IReadOnlyList<HidCollectionCaps> Collections,
    bool NumberedReports,
    NodeAccess Access
) {
    /// <summary>The controller family the identity names.</summary>
    public GamepadType Family => GamepadFamilyCatalog.Classify(productId: ProductId, vendorId: VendorId);

    /// <summary>Finds the collection that carries the controller's state.</summary>
    /// <returns>Its index, or -1.</returns>
    public int FindInputCollection() {
        for (var index = 0; (index < Collections.Count); ++index) {
            if (GamepadFamilyCatalog.IsInputCollection(
                family: Family,
                usage: Collections[index].Usage,
                usagePage: Collections[index].UsagePage
            )) {
                return index;
            }
        }

        return -1;
    }
}
/// <summary>A <c>/dev/input/eventN</c> node.</summary>
/// <param name="Path">The node.</param>
/// <param name="Device">Where the node hangs in the device tree.</param>
/// <param name="VendorId">The vendor id.</param>
/// <param name="ProductId">The product id.</param>
/// <param name="Transport">How the device is connected.</param>
/// <param name="Name">The driver's name for the device.</param>
/// <param name="Unique">The device's own serial number or address, or empty.</param>
/// <param name="Physical">The port the device hangs on, or empty.</param>
/// <param name="Keys">The keys and buttons it can report.</param>
/// <param name="Axes">The absolute axes it can report.</param>
/// <param name="OffersRumble">Whether its driver plays dual-motor rumble.</param>
/// <param name="Access">What this process may do with it.</param>
internal sealed record LinuxEventNode(
    string Path,
    LinuxDeviceKey Device,
    ushort VendorId,
    ushort ProductId,
    HidTransport Transport,
    string Name,
    string Unique,
    string Physical,
    EvdevCodeSet Keys,
    EvdevCodeSet Axes,
    bool OffersRumble,
    NodeAccess Access
) {
    private const ushort SteamVirtualPadProduct = 0x11FF;

    private bool HasStick => (Axes.Contains(code: EvdevCodes.AxisX) && Axes.Contains(code: EvdevCodes.AxisY));

    /// <summary>Whether the node reports the layout every Linux gamepad driver shares (<c>BTN_GAMEPAD</c>), which names
    /// each control; a gamepad's motion sensors and touchpad are nodes of their own without it.</summary>
    public bool IsGamepad => (HasStick && Keys.Contains(code: EvdevCodes.ButtonSouth));
    /// <summary>Whether the node is a joystick whose buttons only have numbers.</summary>
    public bool IsJoystick => (!IsGamepad && HasStick && Keys.ContainsAny(first: EvdevCodes.ButtonJoystick, last: EvdevCodes.ButtonDead));
    /// <summary>Whether this is a pad Steam made, which carries what a player's layout maps from a real controller.</summary>
    public bool IsSteamVirtualPad => ((VendorId == GamepadFamilyCatalog.VendorValve) && (ProductId == SteamVirtualPadProduct));
    /// <summary>The slot Steam's virtual pad names (<c>Microsoft X-Box 360 pad N</c>), or -1.</summary>
    public int SteamSlot {
        get {
            var marker = Name.LastIndexOf(comparisonType: StringComparison.Ordinal, value: "pad ");

            return (((marker >= 0) && int.TryParse(result: out var slot, s: Name.AsSpan(start: (marker + 4)))) ? slot : -1);
        }
    }
}
/// <summary>A battery the kernel reports under a device.</summary>
/// <param name="Path">Its <c>/sys/class/power_supply</c> directory.</param>
/// <param name="Device">Where it hangs in the device tree.</param>
internal sealed record LinuxPowerNode(string Path, LinuxDeviceKey Device);
/// <summary>Every node a gamepad can appear as, at one moment.</summary>
/// <param name="Hid">The <c>hidraw</c> nodes.</param>
/// <param name="Events">The evdev nodes.</param>
/// <param name="Power">The device batteries.</param>
internal sealed record LinuxGamepadScan(
    IReadOnlyList<LinuxHidNode> Hid,
    IReadOnlyList<LinuxEventNode> Events,
    IReadOnlyList<LinuxPowerNode> Power
);
/// <summary>
/// One controller's place in the device tree, read from the resolved sysfs path of any of its nodes, so its
/// <c>hidraw</c>, evdev and battery nodes agree on it. A USB controller is its interface, since one receiver carries a
/// controller on each; a Bluetooth one is its HID device, since its adapter's USB interface carries them all. A Valve
/// controller some program emulates has neither, and <c>hid-steam</c> shows it as two HID devices side by side, the one with
/// the gamepad and the one with the raw node, which differ in their number alone.
/// </summary>
/// <param name="Path">The sysfs path of that place.</param>
/// <param name="Interface">The USB interface number, or -1.</param>
internal readonly partial record struct LinuxDeviceKey(string Path, int Interface) {
    private const string BluetoothBus = "0005";
    private const string ValveHidDevice = "0003:28DE:";

    [GeneratedRegex(@"^([0-9A-F]{4}):[0-9A-F]{4}:[0-9A-F]{4}\.[0-9A-F]{4}$")]
    private static partial Regex HidDevice { get; }
    [GeneratedRegex(@"^\d+-[\d.]+:\d+\.(\d+)$")]
    private static partial Regex UsbInterface { get; }

    /// <summary>Reads the key from a node's resolved sysfs path.</summary>
    /// <param name="sysfsPath">The path, such as <c>/sys/devices/…/3-3:1.2/0003:28DE:1205.0003/hidraw/hidraw3</c>.</param>
    /// <returns>The key.</returns>
    public static LinuxDeviceKey FromSysfsPath(string sysfsPath) {
        var usbEnd = -1;
        var usbInterface = -1;
        var hidEnd = -1;
        var isBluetooth = false;

        for (var start = 0; (start < sysfsPath.Length);) {
            var end = sysfsPath.IndexOf(startIndex: start, value: '/');

            end = ((end < 0) ? sysfsPath.Length : end);

            var segment = sysfsPath[start..end];

            if (UsbInterface.Match(input: segment) is { Success: true } usb) {
                usbEnd = end;
                usbInterface = int.Parse(provider: System.Globalization.CultureInfo.InvariantCulture, s: usb.Groups[1].ValueSpan);
            } else if (HidDevice.Match(input: segment) is { Success: true } hid) {
                hidEnd = end;
                isBluetooth = (hid.Groups[1].Value == BluetoothBus);
            }

            start = (end + 1);
        }

        if ((usbEnd >= 0) && !isBluetooth) {
            return new LinuxDeviceKey(Interface: usbInterface, Path: sysfsPath[..usbEnd]);
        }

        if (hidEnd < 0) {
            // Neither USB nor HID: a virtual pad, whose own input device is its place.
            return new LinuxDeviceKey(Interface: -1, Path: sysfsPath);
        }

        var place = sysfsPath[..hidEnd];

        return new LinuxDeviceKey(
            Interface: -1,
            Path: (place.AsSpan(start: (place.LastIndexOf(value: '/') + 1)).StartsWith(comparisonType: StringComparison.Ordinal, value: ValveHidDevice)
                ? place[..place.LastIndexOf(value: '.')]
                : place
            )
        );
    }
}
