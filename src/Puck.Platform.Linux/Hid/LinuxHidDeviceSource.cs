using System.Globalization;
using Puck.Input.Hid;

namespace Puck.Platform.Linux.Hid;

/// <summary>
/// The Linux HID transport for the <c>Puck.Input</c> gamepad manager: enumerates <c>/sys/class/hidraw</c> and
/// opens <c>/dev/hidraw*</c> nodes. A node carries every top-level collection of its interface, where Windows gives
/// each collection a device path of its own, so each collection is enumerated separately as <c>/dev/hidrawN</c>
/// (the first) or <c>/dev/hidrawN#k</c>. Opening needs read access to the node, which the logged-in seat's
/// <c>uaccess</c> rule grants on desktop distributions and SteamOS.
/// </summary>
/// <param name="timeProvider">The clock every opened device's timed reads run on; <see langword="null"/> is
/// <see cref="TimeProvider.System"/>.</param>
public sealed class LinuxHidDeviceSource(TimeProvider? timeProvider = null) : IHidDeviceSource {
    private const string ClassDirectory = "/sys/class/hidraw";
    private const uint BusUsb = 0x03;
    private const uint BusBluetooth = 0x05;

    private readonly HidrawPollLoop m_loop = new();
    private readonly TimeProvider m_timeProvider = (timeProvider ?? TimeProvider.System);

    /// <inheritdoc />
    public IEnumerable<HidDeviceInfo> EnumerateInterfaces() {
        if (!OperatingSystem.IsLinux() || !Directory.Exists(path: ClassDirectory)) {
            yield break;
        }

        // The class directory's entries are symlinks into the device tree, which EnumerateDirectories skips.
        foreach (var node in Directory.EnumerateFileSystemEntries(path: ClassDirectory)) {
            var nodePath = ("/dev/" + Path.GetFileName(path: node));

            if (!TryDescribe(nodePath: nodePath, info: out var info, collections: out var collections, numberedReports: out _)) {
                continue;
            }

            for (var collection = 0; collection < collections.Length; ++collection) {
                yield return info with { Path = (collection == 0) ? nodePath : $"{nodePath}#{collection}" };
            }
        }
    }
    /// <inheritdoc />
    public IHidDevice? Open(string devicePath) {
        ArgumentNullException.ThrowIfNull(devicePath);

        return OperatingSystem.IsLinux()
            ? LinuxHidDevice.Open(devicePath: devicePath, loop: m_loop, timeProvider: m_timeProvider)
            : null;
    }

    /// <summary>Reads a node's identity from its sysfs <c>uevent</c> (<c>HID_ID=bus:vendor:product</c>) and its
    /// top-level collections from its sysfs <c>report_descriptor</c>.</summary>
    /// <param name="nodePath">The node, <c>/dev/hidrawN</c>.</param>
    /// <param name="info">The node's identity, its path the node's own.</param>
    /// <param name="collections">The node's top-level collections.</param>
    /// <param name="numberedReports">Whether the node's reports carry report ids.</param>
    /// <returns><see langword="true"/> if the node exists and both files were read.</returns>
    internal static bool TryDescribe(string nodePath, out HidDeviceInfo info, out HidCollectionCaps[] collections, out bool numberedReports) {
        info = default;
        collections = [];
        numberedReports = false;

        var device = Path.Combine(ClassDirectory, Path.GetFileName(path: nodePath), "device");

        try {
            var identity = File.ReadLines(path: Path.Combine(device, "uevent"))
                .FirstOrDefault(predicate: static line => line.StartsWith(value: "HID_ID=", comparisonType: StringComparison.Ordinal));
            var fields = identity?["HID_ID=".Length..].Split(separator: ':');

            if (
                (fields is not { Length: 3 }) ||
                !uint.TryParse(s: fields[0], style: NumberStyles.HexNumber, provider: CultureInfo.InvariantCulture, result: out var bus) ||
                !uint.TryParse(s: fields[1], style: NumberStyles.HexNumber, provider: CultureInfo.InvariantCulture, result: out var vendor) ||
                !uint.TryParse(s: fields[2], style: NumberStyles.HexNumber, provider: CultureInfo.InvariantCulture, result: out var product)
            ) {
                return false;
            }

            // sysfs states the attribute's size as a page while the descriptor is shorter (HID_MAX_DESCRIPTOR_SIZE
            // is 4096), so it is read to end of file rather than by its stated length.
            Span<byte> descriptor = stackalloc byte[4096];
            var length = 0;

            using (var stream = new FileStream(path: Path.Combine(device, "report_descriptor"), mode: FileMode.Open, access: FileAccess.Read, share: FileShare.ReadWrite, bufferSize: 0)) {
                for (int read; (length < descriptor.Length) && ((read = stream.Read(buffer: descriptor[length..])) > 0);) {
                    length += read;
                }
            }

            collections = HidReportDescriptor.ParseTopLevelCollections(
                descriptor: descriptor[..length],
                numberedReports: out numberedReports
            );
            info = new HidDeviceInfo(
                Path: nodePath,
                ProductId: (ushort)product,
                Transport: bus switch {
                    BusUsb => HidTransport.Usb,
                    BusBluetooth => HidTransport.Bluetooth,
                    _ => HidTransport.Unknown,
                },
                VendorId: (ushort)vendor
            );

            return true;
        } catch (IOException) {
            return false; // unplugged between listing and reading
        } catch (UnauthorizedAccessException) {
            return false;
        }
    }
}
