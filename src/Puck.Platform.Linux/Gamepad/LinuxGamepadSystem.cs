using System.Globalization;
using System.Runtime.InteropServices;
using Puck.Input.Devices;
using Puck.Input.Hid;
using Puck.Platform.Linux.Hid;
using Puck.Platform.Linux.Interop;

namespace Puck.Platform.Linux.Gamepad;

/// <summary>The running Linux system: controller nodes from sysfs, their changes from inotify, and their devices from
/// <c>/dev</c>.</summary>
/// <param name="timeProvider">The clock every opened device's timed reads run on.</param>
internal sealed class LinuxGamepadSystem(TimeProvider timeProvider) : ILinuxGamepadSystem {
    private const uint BusBluetooth = 0x05;
    private const uint BusUsb = 0x03;
    private const int DescriptorBytes = 4096;    // HID_MAX_DESCRIPTOR_SIZE
    private const string EventClass = "/sys/class/input";
    private const string HidClass = "/sys/class/hidraw";
    private const string PowerClass = "/sys/class/power_supply";

    private static readonly string[] WatchedDirectories = ["/dev", "/dev/input"];

    private readonly DescriptorPollLoop m_loop = new();

    private bool m_hasScanned;
    private int m_watch = -1;

    /// <inheritdoc />
    public string? FindSteamSettings(string steamDirectory) {
        try {
            return new DirectoryInfo(path: $"{steamDirectory}/userdata")
                .EnumerateDirectories()
                .Select(selector: static account => new FileInfo(fileName: $"{account.FullName}/config/localconfig.vdf"))
                .Where(predicate: static file => file.Exists)
                .MaxBy(keySelector: static file => file.LastWriteTimeUtc)?
                .FullName;
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            return null;
        }
    }
    /// <inheritdoc />
    public IEvdevDevice? OpenEvent(EventGamepad pad, out int error) {
        var device = LinuxEvdevDevice.Open(loop: m_loop, mayWrite: pad.MayWrite, node: pad.Node);

        error = ((device is null) ? Marshal.GetLastPInvokeError() : 0);

        return device;
    }
    /// <inheritdoc />
    public IHidDevice? OpenHid(NativeGamepad pad, GamepadNodeLease lease, out int error) {
        var device = LinuxHidDevice.Open(lease: lease, loop: m_loop, pad: pad, timeProvider: timeProvider);

        error = ((device is null) ? Marshal.GetLastPInvokeError() : 0);

        return device;
    }
    /// <inheritdoc />
    public IReadOnlyList<LinuxPowerNode> Batteries() => [.. Entries(directory: PowerClass)
        .Select(selector: static path => new LinuxPowerNode(Device: LinuxDeviceKey.FromSysfsPath(sysfsPath: path), Path: path))];
    /// <inheritdoc />
    public GamepadPower ReadBattery(string path) => DecodeBattery(
        capacity: ReadAttribute(path: $"{path}/capacity"),
        level: ReadAttribute(path: $"{path}/capacity_level"),
        status: ReadAttribute(path: $"{path}/status")
    );
    /// <inheritdoc />
    public string? ReadText(string path) {
        try {
            return File.ReadAllText(path: path);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            return null;
        }
    }
    /// <inheritdoc />
    public LinuxGamepadScan Scan() {
        var hid = new List<LinuxHidNode>();
        var events = new List<LinuxEventNode>();

        foreach (var path in Entries(directory: HidClass)) {
            if (DescribeHid(sysfsPath: path) is { } node) {
                hid.Add(item: node);
            }
        }

        foreach (var path in Entries(directory: EventClass)) {
            if (
                Path.GetFileName(path: path).StartsWith(comparisonType: StringComparison.Ordinal, value: "event") &&
                (DescribeEvent(sysfsPath: path) is { } node)
            ) {
                events.Add(item: node);
            }
        }

        return new LinuxGamepadScan(Events: events, Hid: hid);
    }
    /// <inheritdoc />
    public long StampOf(string path) {
        var file = new FileInfo(fileName: path);

        return (file.Exists ? HashCode.Combine(value1: file.LastWriteTimeUtc.Ticks, value2: file.Length, value3: 1) : 0L);
    }
    /// <inheritdoc />
    public unsafe bool TakeChange() {
        var isFirst = !m_hasScanned;

        m_hasScanned = true;

        if (m_watch < 0) {
            m_watch = Inotify.Create(flags: (Libc.OpenNonBlocking | Libc.OpenCloseOnExec));

            // No watch to be had: every look is a full one.
            if (m_watch < 0) {
                return true;
            }
        }

        var changed = isFirst;
        var buffer = stackalloc byte[4096];

        while (Libc.Read(buffer: buffer, count: 4096, descriptor: m_watch) > 0) {
            changed = true;
        }

        // /dev/input is made with the first input device. Watching a directory again changes nothing, so it is asked for
        // whenever something did.
        if (changed) {
            foreach (var directory in WatchedDirectories) {
                _ = Inotify.Watch(descriptor: m_watch, mask: Inotify.DeviceChanges, path: directory);
            }
        }

        return changed;
    }

    /// <summary>Reads a kernel battery's attributes.</summary>
    /// <param name="status">Its <c>status</c>.</param>
    /// <param name="capacity">Its <c>capacity</c> in percent, when the driver reports one.</param>
    /// <param name="level">Its <c>capacity_level</c>, all some drivers report (hid-nintendo among them).</param>
    /// <returns>The power report.</returns>
    internal static GamepadPower DecodeBattery(string? status, string? capacity, string? level) {
        int? charge = (int.TryParse(provider: CultureInfo.InvariantCulture, result: out var exact, s: capacity)
            ? Math.Clamp(max: 100, min: 0, value: exact)
            : (level switch {
                "Critical" => 5,
                "Low" => 25,
                "Normal" => 50,
                "High" => 75,
                "Full" => 100,
                _ => null,
            })
        );

        if (charge is not { } percent) {
            return GamepadPower.Unknown;
        }

        GamepadPowerState? state = (status switch {
            "Charging" => GamepadPowerState.Charging,
            "Discharging" => GamepadPowerState.OnBattery,
            "Full" => GamepadPowerState.Charged,
            "Not charging" => GamepadPowerState.NotCharging,
            _ => null,
        });

        return ((state is { } known) ? new GamepadPower(Percent: ((byte)percent), State: known) : GamepadPower.Unknown);
    }

    private static NodeAccess AccessOf(string path) => (
        ((Libc.Access(mode: Libc.AccessRead, path: path) == 0) ? NodeAccess.Read : NodeAccess.None) |
        ((Libc.Access(mode: Libc.AccessWrite, path: path) == 0) ? NodeAccess.Write : NodeAccess.None)
    );
    private static LinuxEventNode? DescribeEvent(string sysfsPath) {
        var device = $"{Path.GetDirectoryName(path: sysfsPath)}";
        var path = $"/dev/input/{Path.GetFileName(path: sysfsPath)}";

        if (
            !TryReadHexadecimal(path: $"{device}/id/vendor", value: out var vendor) ||
            !TryReadHexadecimal(path: $"{device}/id/product", value: out var product)
        ) {
            return null; // unplugged between listing and reading
        }

        _ = TryReadHexadecimal(path: $"{device}/id/bustype", value: out var bus);

        return new LinuxEventNode(
            Access: AccessOf(path: path),
            Axes: EvdevCodeSet.Parse(text: ReadAttribute(path: $"{device}/capabilities/abs")),
            Device: LinuxDeviceKey.FromSysfsPath(sysfsPath: device),
            Keys: EvdevCodeSet.Parse(text: ReadAttribute(path: $"{device}/capabilities/key")),
            Name: (ReadAttribute(path: $"{device}/name") ?? string.Empty),
            OffersRumble: EvdevCodeSet.Parse(text: ReadAttribute(path: $"{device}/capabilities/ff")).Contains(code: Evdev.Rumble),
            Path: path,
            Physical: (ReadAttribute(path: $"{device}/phys") ?? string.Empty),
            ProductId: ((ushort)product),
            Transport: TransportOf(bus: bus),
            Unique: (ReadAttribute(path: $"{device}/uniq") ?? string.Empty),
            VendorId: ((ushort)vendor)
        );
    }
    // A node's identity is in its device's uevent (HID_ID=bus:vendor:product), its collections in its report descriptor.
    private static LinuxHidNode? DescribeHid(string sysfsPath) {
        var device = $"{sysfsPath}/device";
        var path = $"/dev/{Path.GetFileName(path: sysfsPath)}";
        var facts = new Dictionary<string, string>();

        foreach (var line in (ReadAttribute(path: $"{device}/uevent") ?? string.Empty).Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n')) {
            if (line.IndexOf(value: '=') is (> 0 and var equals)) {
                facts[line[..equals]] = line[(equals + 1)..];
            }
        }

        var fields = facts.GetValueOrDefault(key: "HID_ID", defaultValue: string.Empty).Split(separator: ':');

        if (
            (fields.Length != 3) ||
            !TryParseHexadecimal(text: fields[0], value: out var bus) ||
            !TryParseHexadecimal(text: fields[1], value: out var vendor) ||
            !TryParseHexadecimal(text: fields[2], value: out var product) ||
            (ReadDescriptor(path: $"{device}/report_descriptor") is not { } descriptor)
        ) {
            return null;
        }

        var collections = HidReportDescriptor.ParseTopLevelCollections(
            descriptor: descriptor,
            numberedReports: out var numberedReports
        );

        return new LinuxHidNode(
            Access: AccessOf(path: path),
            Collections: collections,
            Device: LinuxDeviceKey.FromSysfsPath(sysfsPath: sysfsPath),
            Name: facts.GetValueOrDefault(key: "HID_NAME", defaultValue: string.Empty),
            NumberedReports: numberedReports,
            Path: path,
            Physical: facts.GetValueOrDefault(key: "HID_PHYS", defaultValue: string.Empty),
            ProductId: ((ushort)product),
            Transport: TransportOf(bus: bus),
            Unique: facts.GetValueOrDefault(key: "HID_UNIQ", defaultValue: string.Empty),
            VendorId: ((ushort)vendor)
        );
    }
    // A class directory holds links into the device tree; the resolved path says where the node hangs.
    private static IEnumerable<string> Entries(string directory) {
        if (!Directory.Exists(path: directory)) {
            yield break;
        }

        foreach (var entry in Directory.EnumerateFileSystemEntries(path: directory)) {
            string? resolved = null;

            try {
                resolved = File.ResolveLinkTarget(linkPath: entry, returnFinalTarget: true)?.FullName;
            } catch (IOException) {
                // Unplugged between listing and resolving.
            }

            if (resolved is not null) {
                yield return resolved;
            }
        }
    }
    private static string? ReadAttribute(string path) {
        try {
            return File.ReadAllText(path: path).Trim();
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            return null;
        }
    }
    // sysfs states an attribute's size as a page, so the descriptor is read to end of file rather than by its stated length.
    private static byte[]? ReadDescriptor(string path) {
        try {
            var bytes = new byte[DescriptorBytes];
            var length = 0;

            using var stream = new FileStream(
                access: FileAccess.Read,
                bufferSize: 0,
                mode: FileMode.Open,
                path: path,
                share: FileShare.ReadWrite
            );

            for (int read; ((length < bytes.Length) && ((read = stream.Read(buffer: bytes.AsSpan(start: length))) > 0));) {
                length += read;
            }

            return bytes[..length];
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            return null;
        }
    }
    private static HidTransport TransportOf(uint bus) => bus switch {
        BusUsb => HidTransport.Usb,
        BusBluetooth => HidTransport.Bluetooth,
        _ => HidTransport.Unknown,
    };
    private static bool TryParseHexadecimal(string? text, out uint value) => uint.TryParse(
        provider: CultureInfo.InvariantCulture,
        result: out value,
        s: text,
        style: NumberStyles.HexNumber
    );
    private static bool TryReadHexadecimal(string path, out uint value) => TryParseHexadecimal(
        text: ReadAttribute(path: path),
        value: out value
    );
}
