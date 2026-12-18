using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Puck.Abstractions.Pacing;
using Puck.Platform.Linux.Interop;

namespace Puck.Platform.Linux;

// On an X11 desktop, follow the active output covering most of the client. Under Gamescope a game's Xwayland mode can
// stay at its launch rate, since Gamescope moves only Steam's server's mode when it runs more than one, and never
// carries the frame limit. Leave it to the Vulkan presenter there.
internal sealed partial class XcbNativeWindow : IDisplayTimingInfo {
    private byte m_randrEvent;

    public ulong DisplayConfigurationVersion { get; private set; }

    private void WatchOutputs() {
        try {
            var name = "RANDR"u8.ToArray();
            var extension = Xcb.xcb_query_extension_reply(connection: m_connection, error: 0,
                cookie: Xcb.xcb_query_extension(connection: m_connection, name: name, nameLength: (ushort)name.Length));
            if (extension == 0) { return; }

            var first = ((Marshal.ReadByte(ptr: extension, ofs: 8) != 0) ? Marshal.ReadByte(ptr: extension, ofs: 10) : (byte)0);
            Libc.free(pointer: extension);
            if (first == 0) { return; }

            // Screen, CRTC and output changes. The two events are ScreenChangeNotify and Notify.
            _ = XcbRandR.xcb_randr_select_input(connection: m_connection, window: m_rootWindow, mask: 7);
            m_randrEvent = first;
        } catch (DllNotFoundException) {
        } catch (EntryPointNotFoundException) {
        }
    }

    public DisplayTimingSnapshot QueryDisplayTiming() {
        if ((m_randrEvent == 0) || !TryReadClientOrigin(x: out var x, y: out var y)) { return DisplayTimingSnapshot.Unknown; }

        try {
            var reply = XcbRandR.xcb_randr_get_screen_resources_current_reply(connection: m_connection, error: 0,
                cookie: XcbRandR.xcb_randr_get_screen_resources_current(connection: m_connection, window: m_rootWindow));
            if (reply == 0) { return DisplayTimingSnapshot.Unknown; }

            try {
                return DisplayTimingSnapshot.Unknown with { Signal = ReadSignal(reply: reply, x: x, y: y) };
            } finally {
                Libc.free(pointer: reply);
            }
        } catch (EntryPointNotFoundException) {
            m_randrEvent = 0;
            return DisplayTimingSnapshot.Unknown;
        }
    }

    private unsafe DisplaySignalTiming ReadSignal(nint reply, int x, int y) {
        // xcb_randr_get_screen_resources_current_reply_t: the 32-byte header is followed by
        // CRTC ids, output ids and the array of 32-byte xcb_randr_mode_info_t records.
        var words = Marshal.ReadInt32(ptr: reply, ofs: 4);
        var timestamp = (uint)Marshal.ReadInt32(ptr: reply, ofs: 12);
        var controllers = (ushort)Marshal.ReadInt16(ptr: reply, ofs: 16);
        var outputs = (ushort)Marshal.ReadInt16(ptr: reply, ofs: 18);
        var modes = (ushort)Marshal.ReadInt16(ptr: reply, ofs: 20);

        if (words < (controllers + outputs + modes * 8)) { return default; }
        var largest = 0L;
        var mode = 0U;

        for (var index = 0; index < controllers; index++) {
            var id = (uint)Marshal.ReadInt32(ptr: reply, ofs: (32 + index * 4));
            var info = XcbRandR.xcb_randr_get_crtc_info_reply(connection: m_connection, error: 0,
                cookie: XcbRandR.xcb_randr_get_crtc_info(connection: m_connection, crtc: id, timestamp: timestamp));
            if (info == 0) { continue; }

            try {
                if (Marshal.ReadByte(ptr: info, ofs: 1) != 0) { continue; }
                var left = Marshal.ReadInt16(ptr: info, ofs: 12);
                var top = Marshal.ReadInt16(ptr: info, ofs: 14);
                var right = (left + (ushort)Marshal.ReadInt16(ptr: info, ofs: 16));
                var bottom = (top + (ushort)Marshal.ReadInt16(ptr: info, ofs: 18));
                var area = Math.Max(0L, Math.Min(right, x + (long)Width) - Math.Max(left, x)) *
                    Math.Max(0L, Math.Min(bottom, y + (long)Height) - Math.Max(top, y));

                if (area > largest) {
                    largest = area;
                    mode = (uint)Marshal.ReadInt32(ptr: info, ofs: 20);
                }
            } finally {
                Libc.free(pointer: info);
            }
        }
        var start = (reply + 32 + ((controllers + outputs) * 4));
        return SignalOf(mode: mode, records: new ReadOnlySpan<byte>(pointer: (void*)start, length: (modes * 32)));
    }

    internal static DisplaySignalTiming SignalOf(uint mode, ReadOnlySpan<byte> records) {
        // The native platforms are little-endian. The dot clock counts blanking intervals too.
        while ((mode != 0) && (records.Length >= 32)) {
            if (BinaryPrimitives.ReadUInt32LittleEndian(records) == mode) {
                var clock = BinaryPrimitives.ReadUInt32LittleEndian(records[8..]);
                var horizontal = BinaryPrimitives.ReadUInt16LittleEndian(records[16..]);
                var vertical = BinaryPrimitives.ReadUInt16LittleEndian(records[24..]);
                var flags = BinaryPrimitives.ReadUInt32LittleEndian(records[28..]);
                if ((clock == 0) || (horizontal == 0) || (vertical == 0)) { break; }

                var hertz = ((double)clock / horizontal / vertical);
                if ((flags & 0x10) != 0) { hertz *= 2; } // Interlaced fields
                if ((flags & 0x20) != 0) { hertz /= 2; } // Double scan
                return new DisplaySignalTiming(hertz: hertz);
            }
            records = records[32..];
        }
        return DisplaySignalTiming.Unknown;
    }
}
