using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Puck.Platform.Linux.Interop;

namespace Puck.Platform.Linux.Gamepad;

/// <summary>A <c>/dev/input/eventN</c> node. Reads wait on the shared <see cref="DescriptorPollLoop"/>, so a pad nobody
/// touches wakes nothing.</summary>
internal sealed class LinuxEvdevDevice : IEvdevDevice {
    private readonly SafeFileHandle m_handle;
    private readonly string m_path;
    private readonly DescriptorReadiness m_readiness;

    private short m_effect = -1;
    private int m_disposed;

    private LinuxEvdevDevice(SafeFileHandle handle, string path, bool canRumble, DescriptorPollLoop loop) {
        CanRumble = canRumble;
        m_handle = handle;
        m_path = path;
        m_readiness = new DescriptorReadiness(descriptor: ((int)handle.DangerousGetHandle()), loop: loop);
    }

    /// <inheritdoc />
    public bool CanRumble { get; }

    /// <summary>Opens a node.</summary>
    /// <param name="node">The node.</param>
    /// <param name="mayWrite">Whether the engine may send the device rumble.</param>
    /// <param name="loop">The poll loop reads wait on.</param>
    /// <returns>The device, or <see langword="null"/> if the node is gone or cannot be read.</returns>
    public static LinuxEvdevDevice? Open(LinuxEventNode node, bool mayWrite, DescriptorPollLoop loop) {
        var writes = (mayWrite && node.Access.HasFlag(flag: NodeAccess.Write) && node.OffersRumble);
        var descriptor = Libc.Open(
            flags: ((writes ? Libc.OpenReadWrite : Libc.OpenReadOnly) | Libc.OpenNonBlocking | Libc.OpenCloseOnExec),
            path: node.Path
        );

        return ((descriptor < 0)
            ? null
            : new LinuxEvdevDevice(
                canRumble: writes,
                handle: new SafeFileHandle(ownsHandle: true, preexistingHandle: descriptor),
                loop: loop,
                path: node.Path
            )
        );
    }

    /// <inheritdoc />
    [OffPool(reason: OffPoolReason.Io)]
    public void Dispose() {
        if (Interlocked.Exchange(location1: ref m_disposed, value: 1) != 0) {
            return;
        }

        m_readiness.Abort();

        // The kernel stops and erases the node's rumble as it closes, and asks a virtual pad's driver to: a Steam that has
        // stopped answering would hold the close, and so the frame that dropped the pad, for up to 30 seconds.
        if (CanRumble) {
            _ = Task.Run(action: m_handle.Dispose);
        } else {
            m_handle.Dispose();
        }
    }
    /// <inheritdoc />
    public async ValueTask<int> ReadAsync(Memory<EvdevEvent> buffer, CancellationToken cancellationToken) {
        while (true) {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(condition: (Volatile.Read(location: ref m_disposed) != 0), instance: this);

            var read = Read(buffer: buffer.Span);

            if (read > 0) {
                return read;
            }

            await m_readiness.WaitAsync(cancellationToken: cancellationToken);
        }
    }
    /// <inheritdoc />
    public unsafe EvdevAxis ReadAxis(ushort axis) {
        EvdevAxis info;

        return ((Evdev.Ioctl(argument: &info, device: m_handle, request: Evdev.GetAxis(axis: axis)) < 0)
            ? default
            : info
        );
    }
    /// <inheritdoc />
    public unsafe EvdevCodeSet ReadKeys() {
        var words = new ulong[EvdevCodes.KeyCount / 64];

        fixed (ulong* pointer = words) {
            return ((Evdev.Ioctl(argument: pointer, device: m_handle, request: Evdev.GetKeys(length: (words.Length * sizeof(ulong)))) < 0)
                ? EvdevCodeSet.Empty
                : new EvdevCodeSet(words: words)
            );
        }
    }
    /// <inheritdoc />
    public unsafe bool TryRumble(ushort strong, ushort weak, ushort milliseconds) {
        if (!CanRumble) {
            return false;
        }

        var effect = new EvdevRumble {
            Id = m_effect,
            LengthMilliseconds = milliseconds,
            StrongMagnitude = strong,
            Type = Evdev.Rumble,
            WeakMagnitude = weak,
        };

        if (Evdev.Ioctl(argument: &effect, device: m_handle, request: Evdev.SetEffect) < 0) {
            // The kernel forgets an effect across some driver resets; ask for a new one (SDL).
            effect.Id = -1;

            if (Evdev.Ioctl(argument: &effect, device: m_handle, request: Evdev.SetEffect) < 0) {
                return false;
            }
        }

        m_effect = effect.Id;

        var start = new EvdevEvent(
            code: ((ushort)effect.Id),
            type: Evdev.ForceFeedback,
            value: (((strong | weak) == 0) ? 0 : 1)
        );

        return (Evdev.Write(buffer: &start, count: ((nuint)sizeof(EvdevEvent)), device: m_handle) == sizeof(EvdevEvent));
    }

    private unsafe int Read(Span<EvdevEvent> buffer) {
        nint read;

        fixed (EvdevEvent* pointer = buffer) {
            do {
                read = Evdev.Read(buffer: pointer, count: ((nuint)(buffer.Length * sizeof(EvdevEvent))), device: m_handle);
            } while ((read < 0) && (Marshal.GetLastPInvokeError() == Libc.Interrupted));
        }

        if (read > 0) {
            return ((int)(read / sizeof(EvdevEvent)));
        }

        var error = Marshal.GetLastPInvokeError();

        return (((read < 0) && (error == Libc.ErrorWouldBlock))
            ? 0
            : throw new IOException(message: ((read == 0) ? $"{m_path} ended" : $"{m_path} read failed (errno {error})"))
        );
    }
}
