using Puck.Abstractions;
using Puck.Input.Hid;
using Puck.Input.Output;

namespace Puck.Input.Devices;

/// <summary>Sends the vendor feature message both Steam controller families use: <c>[report id][command][payload
/// length][payload]</c> zero-padded to the device's feature report length. The classic pad and the Steam Deck write it under
/// report id 0 and the Triton under report id 1. One channel owns one reusable buffer, so it belongs to the one thread that
/// drives its controller.</summary>
internal sealed class SteamFeatureChannel {
    /// <summary>The left trackpad in a pulse command, which swaps the pads for legacy reasons (Linux).</summary>
    public const byte HapticPadLeft = 1;
    /// <summary>The right trackpad in a pulse command.</summary>
    public const byte HapticPadRight = 0;

    private const byte HapticPadBoth = 2;
    private const int WriteAttempts = 50;
    private const int WriteRetryDelayMilliseconds = 2;

    private readonly byte[] m_buffer;
    private readonly IHidDevice m_device;
    private readonly byte m_reportId;

    /// <summary>Initializes a new instance of the <see cref="SteamFeatureChannel"/> class.</summary>
    /// <param name="device">The opened HID device handle.</param>
    /// <param name="minimumBytes">The documented feature report length; the buffer is floored to it because messages
    /// are composed at protocol offsets.</param>
    /// <param name="reportId">The HID report id for byte 0.</param>
    public SteamFeatureChannel(IHidDevice device, int minimumBytes, byte reportId) {
        m_device = device;
        m_reportId = reportId;
        m_buffer = new byte[Math.Max(
            val1: device.FeatureReportByteLength,
            val2: minimumBytes
        )];
    }

    /// <summary>Gets the channel's buffer, which holds the last message sent and receives a feature read.</summary>
    public byte[] Buffer => m_buffer;

    /// <summary>Writes one message synchronously.</summary>
    /// <param name="command">The vendor command for byte 1.</param>
    /// <param name="payload">The command's payload, at most 255 bytes.</param>
    /// <returns>Whether the device accepted the report.</returns>
    public bool Send(byte command, ReadOnlySpan<byte> payload) {
        Compose(
            command: command,
            payload: payload
        );

        return m_device.TrySetFeatureReport(buffer: m_buffer);
    }
    /// <summary>Plays one pulse train on a trackpad actuator (Valve's <c>MsgFireHapticPulse</c>).</summary>
    /// <param name="pad">The actuator: <see cref="HapticPadLeft"/> or <see cref="HapticPadRight"/>.</param>
    /// <param name="on">Each pulse's on-time, in µs.</param>
    /// <param name="off">The gap after each pulse, in µs.</param>
    /// <param name="count">The number of pulses.</param>
    /// <param name="gainDecibels">The gain, in dB.</param>
    /// <returns>Whether the device accepted the report.</returns>
    public bool SendHapticPulse(byte pad, ushort on, ushort off, ushort count, sbyte gainDecibels) => Send(
        command: SteamSharedWrites.CommandTriggerHapticPulse,
        payload: [
            pad,
            ((byte)(on & 0xFF)), ((byte)(on >> 8)),
            ((byte)(off & 0xFF)), ((byte)(off >> 8)),
            ((byte)(count & 0xFF)), ((byte)(count >> 8)),
            unchecked((byte)gainDecibels),
        ]
    );
    /// <summary>Plays a typed pulse haptic; any other form is not sent.</summary>
    /// <param name="effect">The haptic.</param>
    /// <returns>Whether the device accepted the report.</returns>
    public bool SendHapticPulse(in TrackpadHapticEffect effect) => (
        (effect.Kind == TrackpadHapticKinds.Pulse) &&
        SendHapticPulse(
            count: effect.Repeat,
            gainDecibels: effect.GainDecibels,
            off: effect.OffMicroseconds,
            on: effect.OnMicroseconds,
            pad: effect.Side switch {
                TrackpadSide.Left => HapticPadLeft,
                TrackpadSide.Right => HapticPadRight,
                _ => HapticPadBoth,
            }
        )
    );
    /// <summary>Writes one message, retrying a transient refusal.</summary>
    /// <param name="command">The vendor command for byte 1.</param>
    /// <param name="payload">The command's payload, at most 255 bytes.</param>
    /// <param name="cancellationToken">The token that ends the retry.</param>
    /// <returns>Whether the device accepted the report.</returns>
    public async ValueTask<bool> SendAsync(byte command, byte[] payload, CancellationToken cancellationToken) {
        Compose(
            command: command,
            payload: payload
        );

        return await Retry.UntilAsync(
            attempt: () => m_device.TrySetFeatureReport(buffer: m_buffer),
            attempts: WriteAttempts,
            cancellationToken: cancellationToken,
            delay: TimeSpan.FromMilliseconds(WriteRetryDelayMilliseconds)
        );
    }

    private void Compose(byte command, ReadOnlySpan<byte> payload) {
        m_buffer.AsSpan().Clear();
        m_buffer[0] = m_reportId;
        m_buffer[1] = command;
        m_buffer[2] = ((byte)payload.Length);
        payload.CopyTo(destination: m_buffer.AsSpan(start: 3));
    }
}
