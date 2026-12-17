using Puck.Input.Hid;
using Puck.Platform.Linux.Gamepad;

namespace Puck.Platform.Linux.Hid;

/// <summary>
/// The Linux HID transport for the <c>Puck.Input</c> gamepad manager. It offers the manager only the <c>hidraw</c>
/// collections the <see cref="LinuxGamepadRule"/> gives the engine's own parsers; every other controller is
/// <see cref="EvdevGamepadSource"/>'s or Steam's.
/// </summary>
/// <param name="directory">The controllers present now, shared with the evdev source.</param>
internal sealed class LinuxHidDeviceSource(LinuxGamepadDirectory directory) : IHidDeviceSource {
    /// <inheritdoc />
    public IEnumerable<HidDeviceInfo> EnumerateInterfaces() => directory.Refresh().Native.Select(selector: static pad => new HidDeviceInfo(
        IdentityKey: pad.IdentityKey,
        Path: LinuxGamepadDirectory.DevicePath(pad: pad),
        ProductId: pad.Node.ProductId,
        Transport: pad.Node.Transport,
        VendorId: pad.Node.VendorId
    ));
    /// <inheritdoc />
    public IHidDevice? Open(string devicePath) {
        ArgumentNullException.ThrowIfNull(devicePath);

        return directory.OpenNative(devicePath: devicePath);
    }
}
