using System.Runtime.InteropServices;

namespace Puck.Platform.Linux.Interop;

/// <summary>The inotify calls that say whether a device directory changed (<c>sys/inotify.h</c>).</summary>
internal static partial class Inotify {
    /// <summary>A node appeared, left, or changed its permissions: <c>IN_CREATE | IN_DELETE | IN_MOVED_FROM |
    /// IN_MOVED_TO | IN_ATTRIB</c>. Access is granted by a permission change after a node appears.</summary>
    public const uint DeviceChanges = (0x100 | 0x200 | 0x40 | 0x80 | 0x4);

    [LibraryImport("libc", EntryPoint = "inotify_init1", SetLastError = true)]
    public static partial int Create(int flags);
    [LibraryImport("libc", EntryPoint = "inotify_add_watch", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    public static partial int Watch(int descriptor, string path, uint mask);
}
