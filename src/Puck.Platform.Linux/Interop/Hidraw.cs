namespace Puck.Platform.Linux.Interop;

/// <summary>The <c>hidraw</c> ioctl requests (<c>linux/hidraw.h</c>) the Linux HID transport makes through
/// <see cref="Libc.Ioctl(Microsoft.Win32.SafeHandles.SafeFileHandle, nuint, void*)"/>.</summary>
internal static class Hidraw {
    // _IOC(_IOC_READ | _IOC_WRITE, 'H', nr, len): direction in bits 30-31, length in 16-29, type in 8-15.
    private static nuint FeatureIoctl(int number, int length) => (nuint)((3U << 30) | ((uint)length << 16) | ('H' << 8) | (uint)number);

    /// <summary>Returns <c>HIDIOCGFEATURE(length)</c>.</summary>
    /// <param name="length">The buffer length in bytes, report id byte included.</param>
    /// <returns>The request code.</returns>
    public static nuint GetFeature(int length) => FeatureIoctl(number: 0x07, length: length);
    /// <summary>Returns <c>HIDIOCSFEATURE(length)</c>.</summary>
    /// <param name="length">The buffer length in bytes, report id byte included.</param>
    /// <returns>The request code.</returns>
    public static nuint SetFeature(int length) => FeatureIoctl(number: 0x06, length: length);
}
