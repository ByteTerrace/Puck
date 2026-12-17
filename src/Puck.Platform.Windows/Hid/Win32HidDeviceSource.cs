using Puck.Input.Devices;
using Puck.Input.Hid;

namespace Puck.Platform.Windows.Hid;

/// <summary>
/// The Windows HID transport for the <c>Puck.Input</c> gamepad manager: enumerates and opens HID device
/// interfaces via CsWin32 (SetupAPI / overlapped <c>CreateFile</c>). On a non-Windows OS it reports no devices,
/// so the manager simply finds nothing rather than failing.
/// </summary>
/// <param name="timeProvider">The clock every opened device's timed reads run on; <see langword="null"/> is
/// <see cref="TimeProvider.System"/>.</param>
public sealed class Win32HidDeviceSource(TimeProvider? timeProvider = null) : IHidDeviceSource {
    private readonly TimeProvider m_timeProvider = (timeProvider ?? TimeProvider.System);

    /// <inheritdoc />
    public IEnumerable<HidDeviceInfo> EnumerateInterfaces() {
        return (OperatingSystem.IsWindowsVersionAtLeast(
            major: 5,
            minor: 1,
            build: 2600
        )
            // Only the Linux source arbitrates the built-in Deck against Steam. Feeding it to the shared parser here
            // would disable desktop mappings and start a watchdog with unrestricted writes.
            ? Win32HumanInterfaceDevice.EnumerateInterfaces().Where(predicate: static info => (
                GamepadFamilyCatalog.Classify(productId: info.ProductId, vendorId: info.VendorId) != GamepadType.SteamDeck
            ))
            : []
        );
    }
    /// <inheritdoc />
    public IHidDevice? Open(string devicePath) {
        ArgumentNullException.ThrowIfNull(devicePath);

        return (OperatingSystem.IsWindowsVersionAtLeast(
            major: 5,
            minor: 1,
            build: 2600
        )
            ? Win32HumanInterfaceDevice.Open(
                devicePath: devicePath,
                timeProvider: m_timeProvider
            )
            : null
        );
    }
}
