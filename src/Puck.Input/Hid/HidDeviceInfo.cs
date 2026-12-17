namespace Puck.Input.Hid;

/// <summary>
/// A lightweight description of a present HID device interface — its path and parsed VID/PID — produced by a
/// <see cref="IHidDeviceSource"/> during enumeration without opening the device.
/// </summary>
/// <param name="Path">The device interface path used to open the device.</param>
/// <param name="VendorId">The USB vendor id parsed from the path.</param>
/// <param name="ProductId">The USB product id parsed from the path.</param>
/// <param name="Transport">The transport (USB / Bluetooth) inferred from the path.</param>
/// <param name="IdentityKey">A key that names the same controller across reconnects, when the transport knows a steadier
/// one than <paramref name="Path"/> (a Linux <c>/dev/hidrawN</c> number changes on every reconnect);
/// <see langword="null"/> when the path is that key.</param>
public readonly record struct HidDeviceInfo(string Path, ushort VendorId, ushort ProductId, HidTransport Transport, string? IdentityKey = null);
