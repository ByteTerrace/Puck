using System.Threading.Channels;
using Puck.Input.Devices;
using Puck.Input.Hid;
using Puck.Platform.Linux.Gamepad;
using Puck.Platform.Linux.Interop;

namespace Puck.Platform.Linux.Tests;

/// <summary>A Linux machine in memory: its nodes change when a law changes them, and every device it opens is a fake that
/// records what reaches it.</summary>
internal sealed class FakeLinux : ILinuxGamepadSystem {
    public const string ListingPath = "/home/deck/.local/share/Steam/config/virtualgamepadinfo.txt";
    public const string SettingsPath = "/home/deck/.local/share/Steam/userdata/1/config/localconfig.vdf";

    private readonly Lock m_gate = new();
    private bool m_changed = true;
    private long m_stamp = 1L;

    public VirtualClock Time { get; } = new();
    public Dictionary<string, GamepadPower> Batteries { get; } = [];
    public List<LinuxEventNode> Events { get; } = [];
    public Dictionary<string, (string Text, long Stamp)> Files { get; } = [];
    public List<LinuxHidNode> Hid { get; } = [];
    public List<LinuxPowerNode> Power { get; } = [];
    public bool RefuseOpen { get; set; }
    public bool RefuseWrite { get; set; }
    public List<(string Path, FakeEvdevDevice Device)> OpenedEvents { get; } = [];
    public List<(string Path, TestHidDevice Device)> OpenedHid { get; } = [];
    public int Scans { get; private set; }

    /// <summary>Changes the machine and raises the notification a real one would.</summary>
    public void Change(Action change) {
        lock (m_gate) {
            change();
            m_changed = true;
        }
    }
    public void WriteFile(string path, string text) {
        lock (m_gate) {
            Files[path] = (text, ++m_stamp);
        }
    }
    public FakeEvdevDevice Event(string path) {
        lock (m_gate) {
            return OpenedEvents.FindLast(match: opened => (opened.Path == path)).Device;
        }
    }
    public TestHidDevice HidDevice(string path) {
        lock (m_gate) {
            return OpenedHid.FindLast(match: opened => (opened.Path == path)).Device;
        }
    }

    public string? FindSteamSettings(string steamDirectory) => (Files.ContainsKey(key: SettingsPath) ? SettingsPath : null);
    public IEvdevDevice? OpenEvent(EventGamepad pad, out int error) {
        lock (m_gate) {
            if (RefuseOpen || (RefuseWrite && pad.MayWrite)) {
                error = 13;

                return null;
            }

            error = 0;
            var device = new FakeEvdevDevice(canRumble: (pad.MayWrite && pad.Node.OffersRumble && pad.Node.Access.HasFlag(flag: NodeAccess.Write)), node: pad.Node);

            OpenedEvents.Add(item: (pad.Node.Path, device));

            return device;
        }
    }
    public IHidDevice? OpenHid(NativeGamepad pad, GamepadNodeLease lease, out int error) {
        lock (m_gate) {
            if (RefuseOpen) {
                error = 13;

                return null;
            }

            error = 0;
            var caps = pad.Node.Collections[pad.Collection];
            var device = new TestHidDevice {
                DevicePath = LinuxGamepadDirectory.DevicePath(pad: pad),
                FeatureReportByteLength = caps.FeatureReportByteLength,
                InputReportByteLength = caps.InputReportByteLength,
                ProductId = pad.Node.ProductId,
                Time = Time,
                Transport = pad.Node.Transport,
                Usage = caps.Usage,
                UsagePage = caps.UsagePage,
                VendorId = pad.Node.VendorId,
            };

            OpenedHid.Add(item: (pad.Node.Path, device));

            return new LeasedHidDevice(device: device, lease: lease);
        }
    }
    IReadOnlyList<LinuxPowerNode> ILinuxGamepadSystem.Batteries() {
        lock (m_gate) {
            return [.. Power];
        }
    }
    public GamepadPower ReadBattery(string path) => Batteries.GetValueOrDefault(key: path);
    public string? ReadText(string path) {
        lock (m_gate) {
            return (Files.TryGetValue(key: path, value: out var file) ? file.Text : null);
        }
    }
    public LinuxGamepadScan Scan() {
        lock (m_gate) {
            ++Scans;

            return new LinuxGamepadScan(Events: [.. Events], Hid: [.. Hid]);
        }
    }
    public long StampOf(string path) {
        lock (m_gate) {
            return (Files.TryGetValue(key: path, value: out var file) ? file.Stamp : 0L);
        }
    }
    public bool TakeChange() {
        lock (m_gate) {
            var changed = m_changed;

            m_changed = false;

            return changed;
        }
    }

    // What LinuxHidDevice does with a lease, over the in-memory transport.
    private sealed class LeasedHidDevice(TestHidDevice device, GamepadNodeLease lease) : IHidDevice {
        public string DevicePath => device.DevicePath;
        public ushort VendorId => device.VendorId;
        public ushort ProductId => device.ProductId;
        public ushort UsagePage => device.UsagePage;
        public ushort Usage => device.Usage;
        public HidTransport Transport => device.Transport;
        public HidWriteScope WriteScope => (device.WriteScope = lease.Scope);
        public int InputReportByteLength => device.InputReportByteLength;
        public int OutputReportByteLength => device.OutputReportByteLength;
        public int FeatureReportByteLength => device.FeatureReportByteLength;

        public void Dispose() => device.Dispose();
        public async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) {
            ThrowIfEnded();

            var read = await device.ReadAsync(buffer: buffer, cancellationToken: cancellationToken);

            ThrowIfEnded();

            return read;
        }
        public async ValueTask<int> ReadAsync(Memory<byte> buffer, bool throwOnTimeout = false, int timeoutInMilliseconds = 120, CancellationToken cancellationToken = default) {
            ThrowIfEnded();

            var read = await device.ReadAsync(buffer: buffer, cancellationToken: cancellationToken, throwOnTimeout: throwOnTimeout, timeoutInMilliseconds: timeoutInMilliseconds);

            ThrowIfEnded();

            return read;
        }
        public bool TryGetFeatureReport(Span<byte> buffer) => device.TryGetFeatureReport(buffer: buffer);
        public bool TrySetFeatureReport(ReadOnlySpan<byte> buffer) {
            _ = WriteScope;

            return device.TrySetFeatureReport(buffer: buffer);
        }
        public ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) {
            _ = WriteScope;

            return device.WriteAsync(buffer: buffer, cancellationToken: cancellationToken);
        }

        private void ThrowIfEnded() {
            if (lease.Ended is { } reason) {
                throw new IOException(message: reason);
            }
        }
    }
}
/// <summary>An evdev node in memory. Events reach its reader as a law sends them.</summary>
internal sealed class FakeEvdevDevice : IEvdevDevice {
    private readonly Channel<EvdevEvent[]> m_events = Channel.CreateUnbounded<EvdevEvent[]>();
    private readonly Lock m_gate = new();
    private readonly Dictionary<ushort, EvdevAxis> m_axes = [];
    private readonly HashSet<ushort> m_keys = [];
    private int m_reads;
    private TaskCompletionSource m_readStarted = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

    public FakeEvdevDevice(LinuxEventNode node, bool canRumble) {
        CanRumble = canRumble;

        foreach (var (axis, info) in Nodes.AxisRanges(node: node)) {
            m_axes[axis] = info;
        }
    }

    public bool CanRumble { get; }
    public bool RejectRumble { get; set; }
    public bool IsDisposed { get; private set; }
    public List<(ushort Strong, ushort Weak, ushort Milliseconds)> Rumbles { get; } = [];
    public SemaphoreSlim Rumbled { get; } = new(initialCount: 0);

    public void Dispose() => IsDisposed = true;
    public EvdevAxis ReadAxis(ushort axis) {
        lock (m_gate) {
            return m_axes.GetValueOrDefault(key: axis);
        }
    }
    public async ValueTask<int> ReadAsync(Memory<EvdevEvent> buffer, CancellationToken cancellationToken) {
        lock (m_gate) {
            ++m_reads;
            m_readStarted.TrySetResult();
            m_readStarted = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        }

        EvdevEvent[] events;

        try {
            events = await m_events.Reader.ReadAsync(cancellationToken: cancellationToken);
        } catch (ChannelClosedException) {
            throw new IOException(message: "errno 19");
        }

        events.AsSpan().CopyTo(destination: buffer.Span);

        return events.Length;
    }
    public EvdevCodeSet ReadKeys() {
        lock (m_gate) {
            return EvdevCodeSet.Of(codes: [.. m_keys]);
        }
    }
    public bool TryRumble(ushort strong, ushort weak, ushort milliseconds) {
        Rumbles.Add(item: (strong, weak, milliseconds));
        _ = Rumbled.Release();

        return (CanRumble && !RejectRumble);
    }

    /// <summary>Moves the device without telling the reader, as events lost to a full buffer do.</summary>
    public void SetSilently(params ReadOnlySpan<(ushort Type, ushort Code, int Value)> events) {
        lock (m_gate) {
            foreach (var (type, code, value) in events) {
                if (type == EvdevCodes.TypeAbsolute) {
                    m_axes[code] = (m_axes.GetValueOrDefault(key: code) with { Value = value });
                } else if (type == EvdevCodes.TypeKey) {
                    _ = ((value == 0) ? m_keys.Remove(item: code) : m_keys.Add(item: code));
                }
            }
        }
    }
    /// <summary>Sends one report, and returns once the reader has taken it and come back for more.</summary>
    public async Task SendAsync(params (ushort Type, ushort Code, int Value)[] events) {
        // The reader takes what is held when it starts as its baseline, so nothing moves before that.
        var next = await NextReadAsync();

        SetSilently(events: events);
        _ = m_events.Writer.TryWrite(item: [
            .. events.Select(selector: static input => new EvdevEvent(code: input.Code, type: input.Type, value: input.Value)),
            new EvdevEvent(code: EvdevCodes.SynchronizeReport, type: EvdevCodes.TypeSynchronize, value: 0),
        ]);
        await next.WaitAsync(cancellationToken: TestContext.Current.CancellationToken, timeout: Laws.Patience);
    }
    // Once the reader is waiting, the task that completes at its next read.
    private async Task<Task> NextReadAsync() {
        while (true) {
            Task next;

            lock (m_gate) {
                next = m_readStarted.Task;

                if (m_reads > 0) {
                    return next;
                }
            }

            await next.WaitAsync(cancellationToken: TestContext.Current.CancellationToken, timeout: Laws.Patience);
        }
    }
    /// <summary>Takes the device away.</summary>
    public void Unplug() => m_events.Writer.Complete();
}
internal static class Laws {
    /// <summary>The bound on a wait that only a broken law reaches.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(seconds: 20);

    /// <summary>Waits for work on another thread to show.</summary>
    public static async Task UntilAsync(Func<bool> condition, string what) {
        var deadline = (DateTime.UtcNow + Patience);

        while (!condition()) {
            Assert.True(condition: (DateTime.UtcNow < deadline), userMessage: $"never happened: {what}");
            await Task.Delay(millisecondsDelay: 2);
        }
    }
}
