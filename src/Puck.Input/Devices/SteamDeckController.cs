// The report check, button bits, axis scales, keyboard-and-mouse ("lizard") release, its watchdog and the rumble command
// follow SDL's SDL_hidapi_steamdeck.c, which is used under the zlib license:
//
//   Simple DirectMedia Layer
//   Copyright (C) 2023 Max Maisel <max.maisel@posteo.de>
//
//   This software is provided 'as-is', without any express or implied warranty. In no event will the authors be held
//   liable for any damages arising from the use of this software. Permission is granted to anyone to use this software
//   for any purpose, including commercial applications, and to alter it and redistribute it freely, subject to the
//   following restrictions: 1. The origin of this software must not be misrepresented; you must not claim that you wrote
//   the original software. If you use this software in a product, an acknowledgment in the product documentation would be
//   appreciated but is not required. 2. Altered source versions must be plainly marked as such, and must not be
//   misrepresented as being the original software. 3. This notice may not be removed or altered from any source
//   distribution.
//
// This is an altered version.

using Puck.Input.Hid;
using Puck.Input.Output;

namespace Puck.Input.Devices;

/// <summary>
/// Parses a Steam Deck's built-in controller (USB product <c>0x1205</c>) and drives its rumble and trackpad haptics: two
/// sticks with capacitive caps, two pressure-sensing clickable trackpads, analog triggers with full-pull switches, four
/// back buttons, the Steam and quick-access buttons and a 6-axis IMU.
/// </summary>
/// <remarks>
/// The controller emulates a keyboard and mouse until a program tells it to stop, and its firmware starts again by itself
/// when that program goes quiet. <see cref="ServiceAsync"/> therefore repeats the release every second, and a game that
/// crashes leaves a working desktop controller behind within a few seconds. <see cref="Dispose"/> restores the desktop
/// state at once. When Steam owns the controller (<see cref="HidWriteScope.SteamShared"/>) the parser reads it, keeps the
/// motion sensors on and plays trackpad pulses, and writes nothing else.
/// </remarks>
public sealed class SteamDeckController : IGamepadParser, IRumbleParser, ITrackpadHapticParser, IServicedGamepadParser, IStreamingParser, IDisposable {
    private const byte CommandClearDigitalMappings = 0x81;
    private const byte CommandLoadDefaultSettings = 0x8E;
    private const byte CommandSetDefaultDigitalMappings = 0x85;
    private const byte CommandTriggerRumble = 0xEB;
    private const int FeatureReportBytes = 65;            // report id 0 + 64-byte message
    private const sbyte LeftMotorGainDecibels = 2;        // SDL and Linux drive the two motors with these gains
    private const float RumbleSpeedMax = 65535f;
    private const byte SettingLeftTrackpadClickPressure = 52;
    private const byte SettingLeftTrackpadMode = 7;
    private const byte SettingRightTrackpadClickPressure = 53;
    private const byte SettingRightTrackpadMode = 8;
    private const byte SettingSmoothAbsoluteMouse = 24;
    private const byte TrackpadModeNone = 7;
    private const int WatchdogSeconds = 1;

    // The keyboard-and-mouse release SDL sends at open, with the motion sensors on: no mouse smoothing, both trackpads
    // silent, and a click pressure neither pad reaches, so the pads' own click haptics stay off.
    private static readonly byte[] ReleaseSettings = [
        SettingSmoothAbsoluteMouse, 0, 0,
        SettingLeftTrackpadMode, TrackpadModeNone, 0,
        SettingRightTrackpadMode, TrackpadModeNone, 0,
        SettingLeftTrackpadClickPressure, 0xFF, 0xFF,
        SettingRightTrackpadClickPressure, 0xFF, 0xFF,
        SteamSharedWrites.SettingImuMode, SteamSharedWrites.ImuModeRaw, 0,
    ];
    private static readonly byte[] WatchdogSettings = [SettingRightTrackpadMode, TrackpadModeNone, 0];

    private readonly IHidDevice m_device;
    private readonly SteamFeatureChannel m_feature;
    private readonly SteamDeckMotion m_motion;

    private long m_watchdogDue = long.MinValue;

    /// <summary>Initializes a new instance of the <see cref="SteamDeckController"/> class.</summary>
    /// <param name="device">The opened HID device handle for the controller's vendor input collection.</param>
    /// <param name="diagnostics">The host log for the first sensor observations.</param>
    /// <exception cref="ArgumentNullException"><paramref name="device"/> is <see langword="null"/>.</exception>
    public SteamDeckController(IHidDevice device, Action<string>? diagnostics = null) {
        ArgumentNullException.ThrowIfNull(device);

        m_device = device;
        m_feature = new SteamFeatureChannel(
            device: device,
            minimumBytes: FeatureReportBytes,
            reportId: 0
        );
        m_motion = new SteamDeckMotion(diagnostics: diagnostics, feature: m_feature);
    }

    /// <inheritdoc />
    public GamepadInputCapabilities InputCapabilities => (
        GamepadInputCapabilities.Gyro | GamepadInputCapabilities.AnalogTriggers |
        ((m_device.WriteScope == HidWriteScope.All) ? GamepadInputCapabilities.None : GamepadInputCapabilities.SharedMotion)
    );
    /// <inheritdoc />
    /// <remarks>Linux repeats a running rumble at this period, and Steam sends no faster.</remarks>
    public TimeSpan RumbleRefreshInterval => TimeSpan.FromMilliseconds(value: 50);
    /// <inheritdoc />
    public TimeSpan RumbleWriteInterval => TimeSpan.FromMilliseconds(value: 50);
    /// <inheritdoc />
    /// <remarks>The controller reports every 4 ms, so a silence this long is a suspend or a lost device.</remarks>
    public TimeSpan StreamSilenceTimeout => TimeSpan.FromSeconds(value: 2);
    /// <inheritdoc />
    public TrackpadHapticKinds SupportedTrackpadHaptics => TrackpadHapticKinds.Pulse;
    /// <inheritdoc />
    public GamepadType Type => GamepadType.SteamDeck;

    /// <summary>Gives the controller its keyboard-and-mouse emulation and default settings back, if the engine took them.</summary>
    public void Dispose() {
        if (m_device.WriteScope != HidWriteScope.All) {
            return;
        }

        _ = m_feature.Send(
            command: CommandSetDefaultDigitalMappings,
            payload: []
        );
        _ = m_feature.Send(
            command: CommandLoadDefaultSettings,
            payload: []
        );
    }
    /// <inheritdoc />
    public async ValueTask InitializeAsync(int playerIndex, CancellationToken cancellationToken = default) {
        if (m_device.WriteScope != HidWriteScope.All) {
            return;
        }

        _ = await m_feature.SendAsync(
            cancellationToken: cancellationToken,
            command: CommandClearDigitalMappings,
            payload: []
        );
        _ = await m_feature.SendAsync(
            cancellationToken: cancellationToken,
            command: SteamSharedWrites.CommandSetSettings,
            payload: ReleaseSettings
        );
    }
    /// <inheritdoc />
    public ValueTask PlayTrackpadHapticAsync(TrackpadHapticEffect effect, CancellationToken cancellationToken = default) {
        _ = m_feature.SendHapticPulse(effect: in effect);

        return ValueTask.CompletedTask;
    }
    /// <inheritdoc />
    /// <remarks>Repeats the keyboard-and-mouse release before the firmware's watchdog would undo it.</remarks>
    public ValueTask ServiceAsync(long timestamp, long timestampFrequency, CancellationToken cancellationToken) {
        if (
            (timestamp < m_watchdogDue) ||
            (m_device.WriteScope != HidWriteScope.All)
        ) {
            return ValueTask.CompletedTask;
        }

        // The open itself has just sent the release, so the first call only starts the clock.
        var started = (m_watchdogDue != long.MinValue);

        m_watchdogDue = (timestamp + (WatchdogSeconds * timestampFrequency));

        if (started) {
            _ = m_feature.Send(
                command: CommandClearDigitalMappings,
                payload: []
            );
            _ = m_feature.Send(
                command: SteamSharedWrites.CommandSetSettings,
                payload: WatchdogSettings
            );
        }

        return ValueTask.CompletedTask;
    }
    /// <inheritdoc />
    /// <remarks>The low band drives the left motor and the high band the right.</remarks>
    public ValueTask SetRumbleAsync(float lowFrequency, float highFrequency, CancellationToken cancellationToken = default) {
        var left = ((ushort)(lowFrequency * RumbleSpeedMax));
        var right = ((ushort)(highFrequency * RumbleSpeedMax));

        // MsgSimpleRumbleCmd: type (u8), intensity (u16, zero for the player's own setting), a speed (u16) per motor,
        // then a gain (i8) per motor.
        _ = m_feature.Send(
            command: CommandTriggerRumble,
            payload: [
                0,
                0, 0,
                ((byte)(left & 0xFF)), ((byte)(left >> 8)),
                ((byte)(right & 0xFF)), ((byte)(right >> 8)),
                unchecked((byte)LeftMotorGainDecibels),
                0,
            ]
        );

        return ValueTask.CompletedTask;
    }
    /// <inheritdoc />
    public bool TryParse(ReadOnlySpan<byte> report, out GamepadState state) {
        if (!SteamDeckReport.TryFind(
            report: report,
            state: out var found
        )) {
            state = GamepadState.Neutral;

            return false;
        }

        var isMotionSample = m_motion.Take(state: found);
        var motion = m_motion.Latest;

        state = SteamDeckReport.ReadControls(state: found) with {
            Accelerometer = motion.Accelerometer,
            Gyro = motion.Gyro,
            IsMotionSample = isMotionSample,
            Orientation = motion.Orientation,
            SensorTimestamp = motion.PacketNumber,
        };

        return true;
    }
}
