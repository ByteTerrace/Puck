namespace Puck.Input.Devices;

/// <summary>
/// The two feature reports the engine may send to a Steam Deck's built-in controller while Steam manages it: the one
/// setting that turns the motion sensors on, and a trackpad haptic pulse. Both leave Steam's own state alone: Steam turns
/// the sensors off when its layout uses no gyro, and a pulse plays once. chiaki-ng and SteamDeckGyroDSU have sent these
/// beside a running Steam for years; theirs also writes both trackpad modes, which Steam owns, so this one does not.
/// </summary>
public static class SteamSharedWrites {
    /// <summary>The feature command that writes controller settings, as <c>[setting][value low][value high]</c> triples.</summary>
    internal const byte CommandSetSettings = 0x87;
    /// <summary>The feature command that plays one trackpad pulse train.</summary>
    internal const byte CommandTriggerHapticPulse = 0x8F;
    /// <summary>The length of a trackpad pulse's payload: pad, on-time, off-time, count and gain.</summary>
    internal const byte HapticPulseBytes = 8;
    /// <summary>Raw accelerometer (<c>0x08</c>) and raw gyro (<c>0x10</c>) in the state report.</summary>
    internal const byte ImuModeRaw = 0x18;
    /// <summary>The setting that selects what the motion sensors report.</summary>
    internal const byte SettingImuMode = 0x30;

    private const byte HighestPad = 2;

    /// <summary>The payload that turns the motion sensors on, for <see cref="CommandSetSettings"/>.</summary>
    internal static ReadOnlySpan<byte> EnableMotionPayload => [SettingImuMode, ImuModeRaw, 0];

    /// <summary>Whether a feature report is one of the two.</summary>
    /// <param name="report">The report: its id byte (zero), the command, the payload length and the payload.</param>
    /// <returns><see langword="true"/> for the motion-sensor setting alone, or one trackpad pulse.</returns>
    public static bool Permits(ReadOnlySpan<byte> report) {
        if (
            (report.Length < (3 + HapticPulseBytes)) ||
            (report[0] != 0)
        ) {
            return false;
        }

        var payload = report[3..];

        return report[1] switch {
            CommandSetSettings => (
                (report[2] == EnableMotionPayload.Length) &&
                payload[..EnableMotionPayload.Length].SequenceEqual(other: EnableMotionPayload)
            ),
            CommandTriggerHapticPulse => (
                (report[2] == HapticPulseBytes) &&
                (payload[0] <= HighestPad)
            ),
            _ => false,
        };
    }
}
