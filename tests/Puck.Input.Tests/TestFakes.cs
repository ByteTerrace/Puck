using Puck.Input.Devices;
using Puck.Input.Hid;
using Puck.Input.Output;

namespace Puck.Input.Tests;

internal sealed class EmptyHidDeviceSource : IHidDeviceSource {
    public IEnumerable<HidDeviceInfo> EnumerateInterfaces() => [];
    public IHidDevice? Open(string devicePath) => null;
}
/// <summary>A HID source over fixed in-memory devices, each opened by its path.</summary>
internal sealed class TestHidDeviceSource(params TestHidDevice[] devices) : IHidDeviceSource {
    public IEnumerable<HidDeviceInfo> EnumerateInterfaces() =>
        devices.Select(device => new HidDeviceInfo(
            Path: device.DevicePath,
            ProductId: device.ProductId,
            Transport: device.Transport,
            VendorId: device.VendorId
        ));
    public IHidDevice? Open(string devicePath) => devices.FirstOrDefault(device => (device.DevicePath == devicePath));
}
internal sealed class TestParser : IGamepadParser, IRumbleParser, ITriggerEffectParser, IWirelessSlotParser, IGamepadStreamReset, IServicedGamepadParser, IStreamingParser, IDisposable {
    private readonly Lock m_gate = new();

    public List<(float Low, float High)> RumbleWrites { get; } = [];
    public List<(TriggerEffectSpec Left, TriggerEffectSpec Right)> TriggerWrites { get; } = [];

    public int DisposeCount { get; private set; }
    public int InitializeCount { get; private set; }
    public GamepadInputCapabilities InputCapabilities => GamepadInputCapabilities.None;
    public int ResetCount { get; private set; }
    public TimeSpan RumbleRefreshInterval { get; init; }
    public TimeSpan StreamSilenceTimeout { get; init; }
    public TimeSpan RumbleWriteInterval { get; init; }
    public GamepadType Type => GamepadType.Unknown;

    public WirelessSlotEvent ClassifySlotEvent(ReadOnlySpan<byte> report) =>
        ((!report.IsEmpty && (report[0] == 2))
            ? WirelessSlotEvent.Connected
            : ((!report.IsEmpty && (report[0] == 3))
                ? WirelessSlotEvent.Disconnected
                : WirelessSlotEvent.None
        ));
    public void Dispose() {
        lock (m_gate) {
            ++DisposeCount;
        }
    }
    public ValueTask InitializeAsync(int playerIndex, CancellationToken cancellationToken = default) {
        lock (m_gate) {
            ++InitializeCount;
        }

        return ValueTask.CompletedTask;
    }
    public int ServiceCount { get; private set; }

    public ValueTask ServiceAsync(long timestamp, long timestampFrequency, CancellationToken cancellationToken) {
        lock (m_gate) {
            ++ServiceCount;
        }

        return ValueTask.CompletedTask;
    }
    public void ResetStreamState() {
        lock (m_gate) {
            ++ResetCount;
        }
    }
    public ValueTask SetRumbleAsync(float lowFrequency, float highFrequency, CancellationToken cancellationToken = default) {
        lock (m_gate) {
            RumbleWrites.Add(item: (lowFrequency, highFrequency));
        }

        return ValueTask.CompletedTask;
    }
    public ValueTask SetTriggerEffectAsync(TriggerEffectSpec left, TriggerEffectSpec right, CancellationToken cancellationToken = default) {
        lock (m_gate) {
            TriggerWrites.Add(item: (left, right));
        }

        return ValueTask.CompletedTask;
    }
    public bool TryParse(ReadOnlySpan<byte> report, out GamepadState state) {
        if (
            !report.IsEmpty &&
            (report[0] == 1)
        ) {
            state = GamepadState.Neutral with {
                Buttons = ((report.Length > 1)
                ? (GamepadButtons)report[1]
                : GamepadButtons.None),
            };

            return true;
        }

        state = GamepadState.Neutral;

        return false;
    }
}
/// <summary>A parser for the typed output forms: HD rumble, Home LED patterns and trackpad haptics.</summary>
internal sealed class TestHdParser : IGamepadParser, IRumbleParser, IHdRumbleParser, IHomeLedPatternParser, ITrackpadHapticParser {
    private readonly Lock m_gate = new();

    public List<(HdRumbleSide Left, HdRumbleSide Right)> HdWrites { get; } = [];
    public List<TrackpadHapticEffect> Haptics { get; } = [];
    public GamepadInputCapabilities InputCapabilities => GamepadInputCapabilities.None;
    public List<HomeLedPattern> Patterns { get; } = [];
    public TimeSpan RumbleRefreshInterval => TimeSpan.Zero;
    public TimeSpan RumbleWriteInterval => TimeSpan.Zero;
    public TrackpadHapticKinds SupportedTrackpadHaptics => TrackpadHapticKinds.Tone;
    public GamepadType Type => GamepadType.Unknown;

    public ValueTask InitializeAsync(int playerIndex, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    public ValueTask PlayTrackpadHapticAsync(TrackpadHapticEffect effect, CancellationToken cancellationToken = default) {
        lock (m_gate) {
            Haptics.Add(item: effect);
        }

        return ValueTask.CompletedTask;
    }
    public ValueTask SetHdRumbleAsync(HdRumbleSide left, HdRumbleSide right, CancellationToken cancellationToken = default) {
        lock (m_gate) {
            HdWrites.Add(item: (left, right));
        }

        return ValueTask.CompletedTask;
    }
    public ValueTask SetHomeLedPatternAsync(HomeLedPattern pattern, CancellationToken cancellationToken = default) {
        lock (m_gate) {
            Patterns.Add(item: pattern);
        }

        return ValueTask.CompletedTask;
    }
    public ValueTask SetRumbleAsync(float lowFrequency, float highFrequency, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException(message: "An HD-rumble parser receives every rumble as HD rumble.");
    public bool TryParse(ReadOnlySpan<byte> report, out GamepadState state) {
        state = GamepadState.Neutral;

        return (!report.IsEmpty && (report[0] == 1));
    }
}
