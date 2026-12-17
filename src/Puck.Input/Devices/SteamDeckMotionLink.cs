using Puck.Input.Hid;
using Puck.Input.Output;

namespace Puck.Input.Devices;

/// <summary>
/// Reads a Steam Deck's motion sensors, and plays its trackpad haptics, beside a Steam that manages the controller. Steam's
/// virtual pad carries every button, stick and trackpad the player's layout maps, but no motion, so the engine reads the
/// controller's own reports for the gyro and accelerometer alone, the way chiaki-ng and SteamDeckGyroDSU do.
/// </summary>
/// <remarks>
/// <para>No control in the raw report reaches the game: the reports go on while a Steam menu is open and know nothing of the
/// player's layout. The link reads two of them for itself. A press of the Steam or quick-access button may open a menu, so
/// it holds motion back until the player is seen playing again, which is the first press or push on Steam's virtual pad
/// after that pad has been at rest. A menu opened another way, such as a swipe on the touchscreen, leaves no mark in
/// either stream. The manager therefore withholds shared motion until the seat opts in.</para>
/// <para>The transport lets the link write only what <see cref="SteamSharedWrites"/> names.</para>
/// </remarks>
public sealed class SteamDeckMotionLink : IDisposable {
    private const int FeatureReportBytes = 65;

    private readonly byte[] m_buffer;
    private readonly IHidDevice m_device;
    private readonly SteamFeatureChannel m_feature;
    private readonly Lock m_gate = new();
    private readonly SteamDeckMotion m_motion;

    private bool m_heldMenuButton;
    private bool m_hasMotion;
    private bool m_isPaused;
    private bool m_padIsAtRest = true;
    private bool m_padRestedSincePause;

    /// <summary>Initializes a new instance of the <see cref="SteamDeckMotionLink"/> class.</summary>
    /// <param name="device">The opened vendor input collection of the Deck's controller; the link owns it.</param>
    /// <param name="diagnostics">The host log for the first sensor observations.</param>
    /// <exception cref="ArgumentNullException"><paramref name="device"/> is <see langword="null"/>.</exception>
    public SteamDeckMotionLink(IHidDevice device, Action<string>? diagnostics = null) {
        ArgumentNullException.ThrowIfNull(device);

        m_device = device;
        m_buffer = new byte[Math.Max(val1: device.InputReportByteLength, val2: FeatureReportBytes)];
        m_feature = new SteamFeatureChannel(
            device: device,
            minimumBytes: FeatureReportBytes,
            reportId: 0
        );
        m_motion = new SteamDeckMotion(diagnostics: diagnostics, feature: m_feature);
    }

    /// <summary>The path of the node the link reads.</summary>
    public string DevicePath => m_device.DevicePath;
    /// <summary>The haptic forms the link plays: pulses, or none when the node cannot be written.</summary>
    public TrackpadHapticKinds SupportedTrackpadHaptics => ((m_device.WriteScope == HidWriteScope.None)
        ? TrackpadHapticKinds.None
        : TrackpadHapticKinds.Pulse
    );

    /// <inheritdoc />
    public void Dispose() => m_device.Dispose();
    /// <summary>Plays one trackpad pulse train.</summary>
    /// <param name="effect">The haptic; any other form is not sent.</param>
    public void PlayTrackpadHaptic(TrackpadHapticEffect effect) {
        lock (m_gate) {
            if (!m_isPaused) {
                _ = m_feature.SendHapticPulse(effect: in effect);
            }
        }
    }
    /// <summary>Reads until the game has a new sample or must let go of its last pose.</summary>
    /// <param name="cancellationToken">The token that ends the wait.</param>
    /// <returns>The sample, or <see langword="null"/> once when motion stops.</returns>
    /// <exception cref="IOException">The controller is gone or was taken away.</exception>
    public async ValueTask<SteamDeckMotionSample?> ReadAsync(CancellationToken cancellationToken) {
        while (true) {
            var read = await m_device.ReadAsync(
                buffer: m_buffer,
                cancellationToken: cancellationToken
            );

            if (
                (read > 0) &&
                Take(report: m_buffer.AsSpan(start: 0, length: read), sample: out var sample)
            ) {
                return sample;
            }
        }
    }
    /// <summary>Tells the link what Steam's virtual pad now shows, which is how a paused link learns that the player is
    /// back in the game.</summary>
    /// <param name="state">The virtual pad's state.</param>
    public void ObservePad(in GamepadState state) {
        var isAtRest = (
            (state.Buttons == GamepadButtons.None) &&
            (state.LeftStick.LengthSquared() < RestStickSquared) &&
            (state.RightStick.LengthSquared() < RestStickSquared) &&
            (state.LeftTrigger == 0f) &&
            (state.RightTrigger == 0f)
        );

        lock (m_gate) {
            m_padIsAtRest = isAtRest;

            if (isAtRest) {
                m_padRestedSincePause = true;
            } else if (!m_heldMenuButton && m_padRestedSincePause) {
                m_isPaused = false;
            } else {
                // A queued event from before Steam took the pad cannot resume a menu that is opening now.
                m_padRestedSincePause = false;
            }
        }
    }

    // A thumb resting on a stick is not play: the virtual pad reports a stick's own noise.
    private const float RestStickSquared = (0.25f * 0.25f);

    private bool Take(ReadOnlySpan<byte> report, out SteamDeckMotionSample? sample) {
        sample = default;

        if (!SteamDeckReport.TryFind(
            report: report,
            state: out var state
        )) {
            return false;
        }

        lock (m_gate) {
            var holdsMenuButton = SteamDeckReport.HoldsMenuButton(state: state);

            if (holdsMenuButton && !m_heldMenuButton) {
                m_isPaused = true;
                m_padRestedSincePause = m_padIsAtRest;
            }

            m_heldMenuButton = holdsMenuButton;

            // The fusion runs on while paused, so the pose is right when motion comes back.
            var fresh = m_motion.Take(mayEnable: !m_isPaused, state: state);

            if (m_isPaused || SteamDeckReport.IsMotionOff(state: state)) {
                var clear = m_hasMotion;

                m_hasMotion = false;

                return clear;
            }

            if (!fresh) {
                return false;
            }

            m_hasMotion = true;
            sample = m_motion.Latest;

            return true;
        }
    }
}
